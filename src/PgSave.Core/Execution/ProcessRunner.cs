using System.Diagnostics;
using System.Text;

namespace PgSave.Core.Execution;

public enum LogLevel
{
    Debug,
    Info,
    Warn,
    Error,
}

/// <summary>进度回调契约：Core 不依赖任何 UI，界面与 CLI 各自实现。</summary>
public interface IProgressSink
{
    void Log(LogLevel level, string message);

    /// <summary>汇报已写入字节数与已耗时，由调用方决定如何呈现（进度条 / 文本）。</summary>
    void Progress(string label, long bytes, TimeSpan elapsed);

    /// <summary>阶段性状态，如「正在还原 shop」。</summary>
    void Status(string message);
}

public sealed class NullProgressSink : IProgressSink
{
    public static readonly NullProgressSink Instance = new();

    public void Log(LogLevel level, string message) { }

    public void Progress(string label, long bytes, TimeSpan elapsed) { }

    public void Status(string message) { }
}

public sealed class ConsoleProgressSink : IProgressSink
{
    private readonly TextWriter _writer;

    public ConsoleProgressSink(TextWriter? writer = null) => _writer = writer ?? Console.Error;

    public void Log(LogLevel level, string message)
    {
        var prefix = level switch
        {
            LogLevel.Debug => "[debug]",
            LogLevel.Warn => "[warn ]",
            LogLevel.Error => "[error]",
            _ => "[info ]",
        };
        _writer.WriteLine($"{prefix} {message}");
    }

    public void Progress(string label, long bytes, TimeSpan elapsed)
    {
        if (bytes <= 0) return;
        _writer.WriteLine($"        {label} · {FormatSize(bytes)} · {elapsed.TotalSeconds:F1}s");
    }

    public void Status(string message) => _writer.WriteLine($"  -> {message}");

    public static string FormatSize(long bytes)
    {
        string[] units = ["B", "KB", "MB", "GB", "TB"];
        double value = bytes;
        var index = 0;
        while (value >= 1024 && index < units.Length - 1)
        {
            value /= 1024;
            index++;
        }

        return index == 0 ? $"{bytes} B" : $"{value:F1} {units[index]}";
    }
}

public sealed record ProcessResult(int ExitCode, string StandardOutput, string StandardError)
{
    public string ErrorTail(int lines = 6) =>
        string.Join(Environment.NewLine, StandardError
            .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .TakeLast(lines));
}

public sealed class PgCommandException : Exception
{
    public PgCommandException(string message, IReadOnlyList<string> argv, int exitCode, string stderr)
        : base(message)
    {
        Argv = argv;
        ExitCode = exitCode;
        StandardError = stderr;
    }

    public IReadOnlyList<string> Argv { get; }

    public int ExitCode { get; }

    public string StandardError { get; }

    public string ErrorTail(int lines = 8) => string.Join(Environment.NewLine, StandardError
        .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
        .TakeLast(lines));
}

/// <summary>
/// 统一的子进程封装：参数走 ArgumentList（空格/中文路径安全），stderr 逐行上报，
/// 取消时连同子进程树一起杀掉（pg_dump 的并行 worker 也会被清理）。
/// </summary>
public static class ProcessRunner
{
    private static readonly Encoding Utf8 = new UTF8Encoding(false);

    public static async Task<ProcessResult> RunAsync(
        IReadOnlyList<string> argv,
        IReadOnlyDictionary<string, string>? environment = null,
        IProgressSink? sink = null,
        CancellationToken cancellationToken = default,
        string? stdinFile = null,
        Stream? stdoutSink = null,
        string? workingDirectory = null)
    {
        if (argv.Count == 0) throw new ArgumentException("命令不能为空", nameof(argv));

        var psi = new ProcessStartInfo(argv[0])
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = stdinFile != null,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = Utf8,
            StandardErrorEncoding = Utf8,
        };
        foreach (var argument in argv.Skip(1)) psi.ArgumentList.Add(argument);
        if (workingDirectory != null) psi.WorkingDirectory = workingDirectory;
        if (environment != null)
        {
            foreach (var (key, value) in environment) psi.Environment[key] = value;
        }

        using var process = new Process { StartInfo = psi };
        try
        {
            if (!process.Start()) throw new PgCommandException($"无法启动进程：{argv[0]}", argv, -1, string.Empty);
        }
        catch (Exception ex) when (ex is not PgCommandException)
        {
            throw new PgCommandException($"无法启动 {Path.GetFileName(argv[0])}：{ex.Message}", argv, -1, string.Empty);
        }

        var stderr = new StringBuilder();
        var stderrLock = new object();

        Task<string>? stdoutReader = null;
        Task stdoutTask;
        if (stdoutSink != null)
        {
            stdoutTask = process.StandardOutput.BaseStream.CopyToAsync(stdoutSink, 128 * 1024, cancellationToken);
        }
        else
        {
            stdoutReader = process.StandardOutput.ReadToEndAsync();
            stdoutTask = stdoutReader;
        }

        var stderrTask = Task.Run(async () =>
        {
            string? line;
            while ((line = await process.StandardError.ReadLineAsync()) != null)
            {
                lock (stderrLock) stderr.Append(line).Append('\n');
                sink?.Log(LogLevel.Debug, $"[pg] {line}");
            }
        });

        var stdinTask = Task.CompletedTask;
        if (stdinFile != null)
        {
            stdinTask = Task.Run(async () =>
            {
                await using var file = new FileStream(stdinFile, FileMode.Open, FileAccess.Read, FileShare.Read);
                await file.CopyToAsync(process.StandardInput.BaseStream, 128 * 1024, cancellationToken);
                await process.StandardInput.BaseStream.FlushAsync(cancellationToken);
                process.StandardInput.Close();
            }, CancellationToken.None);
        }

        using var registration = cancellationToken.Register(() => TryKill(process));
        try
        {
            await process.WaitForExitAsync(cancellationToken);
        }
        catch (OperationCanceledException)
        {
            TryKill(process);
            throw;
        }
        finally
        {
            // 等待输出排空，避免丢失最后几行错误信息
            await SafeWhenAll(stdoutTask, stderrTask, stdinTask);
        }

        var stdoutText = stdoutSink == null && stdoutTask is Task<string> reader
            ? await reader
            : string.Empty;

        var errorText = stderr.ToString();
        if (process.ExitCode != 0)
        {
            throw new PgCommandException(
                $"{Path.GetFileName(argv[0])} 执行失败（退出码 {process.ExitCode}）",
                argv, process.ExitCode, errorText);
        }

        return new ProcessResult(process.ExitCode, stdoutText, errorText);
    }

    /// <summary>把命令 stdout 直接写入另一个命令的 stdin（用于 zstd -dc | psql 之外的场景）。</summary>
    public static async Task<ProcessResult> RunWithStdinStreamAsync(
        IReadOnlyList<string> argv,
        IReadOnlyDictionary<string, string>? environment,
        Func<Stream, CancellationToken, Task> writeInput,
        IProgressSink? sink = null,
        CancellationToken cancellationToken = default)
    {
        var psi = new ProcessStartInfo(argv[0])
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardErrorEncoding = Utf8,
        };
        foreach (var argument in argv.Skip(1)) psi.ArgumentList.Add(argument);
        if (environment != null)
        {
            foreach (var (key, value) in environment) psi.Environment[key] = value;
        }

        using var process = new Process { StartInfo = psi };
        process.Start();

        var stderr = new StringBuilder();
        var stderrTask = Task.Run(async () =>
        {
            while (await process.StandardError.ReadLineAsync() is { } line)
            {
                lock (stderr) stderr.Append(line).Append('\n');
                sink?.Log(LogLevel.Debug, $"[pg] {line}");
            }
        });

        using var registration = cancellationToken.Register(() => TryKill(process));
        try
        {
            await writeInput(process.StandardInput.BaseStream, cancellationToken);
            process.StandardInput.Close();
            await process.WaitForExitAsync(cancellationToken);
        }
        catch (OperationCanceledException)
        {
            TryKill(process);
            throw;
        }
        finally
        {
            await SafeWhenAll(stderrTask);
        }

        if (process.ExitCode != 0)
        {
            throw new PgCommandException(
                $"{Path.GetFileName(argv[0])} 执行失败（退出码 {process.ExitCode}）",
                argv, process.ExitCode, stderr.ToString());
        }

        return new ProcessResult(process.ExitCode, string.Empty, stderr.ToString());
    }

    /// <summary>把外部解压工具的 stdout 直接灌进目标流（zstd/lz4 解压用）。</summary>
    public static async Task PumpExternalAsync(
        string executable,
        IReadOnlyList<string> arguments,
        Stream destination,
        IProgressSink? sink = null,
        CancellationToken cancellationToken = default)
    {
        var psi = new ProcessStartInfo(executable)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (var argument in arguments) psi.ArgumentList.Add(argument);

        using var process = new Process { StartInfo = psi };
        try
        {
            process.Start();
        }
        catch (Exception ex)
        {
            throw new PgCommandException($"无法启动 {Path.GetFileName(executable)}：{ex.Message}", arguments, -1, string.Empty);
        }

        var stderr = new StringBuilder();
        var stderrTask = Task.Run(async () =>
        {
            string? line;
            while ((line = await process.StandardError.ReadLineAsync()) != null)
            {
                lock (stderr) stderr.Append(line).Append('\n');
                sink?.Log(LogLevel.Debug, $"[{Path.GetFileName(executable)}] {line}");
            }
        });

        using var registration = cancellationToken.Register(() => TryKill(process));
        try
        {
            await process.StandardOutput.BaseStream.CopyToAsync(destination, 128 * 1024, cancellationToken);
            await destination.FlushAsync(cancellationToken);
            await process.WaitForExitAsync(cancellationToken);
        }
        catch (OperationCanceledException)
        {
            TryKill(process);
            throw;
        }
        finally
        {
            await SafeWhenAll(stderrTask);
        }

        if (process.ExitCode != 0)
        {
            throw new PgCommandException(
                $"{Path.GetFileName(executable)} 解压失败（退出码 {process.ExitCode}）",
                arguments, process.ExitCode, stderr.ToString());
        }
    }

    /// <summary>同步读取短命令输出（--version 这类），避免把 async 污染到定位代码里。</summary>
    public static string RunShort(IReadOnlyList<string> argv)
    {
        var psi = new ProcessStartInfo(argv[0])
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (var argument in argv.Skip(1)) psi.ArgumentList.Add(argument);

        using var process = Process.Start(psi) ?? throw new InvalidOperationException($"无法启动 {argv[0]}");
        var output = process.StandardOutput.ReadToEnd();
        process.WaitForExit(10_000);
        return output.Trim();
    }

    private static async Task<string> ReadAllAsync(StreamReader reader) => await reader.ReadToEndAsync();

    private static async Task SafeWhenAll(params Task[] tasks)
    {
        foreach (var task in tasks)
        {
            try
            {
                await task;
            }
            catch (Exception)
            {
                // 输出读取失败不应掩盖真正的退出码问题
            }
        }
    }

    private static void TryKill(Process process)
    {
        try
        {
            if (!process.HasExited) process.Kill(entireProcessTree: true);
        }
        catch (Exception)
        {
            // 进程可能刚好自己退出
        }
    }
}
