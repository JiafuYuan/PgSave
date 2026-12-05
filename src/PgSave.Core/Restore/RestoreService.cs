using System.Diagnostics;
using System.IO.Compression;
using PgSave.Core.Backup;
using PgSave.Core.Execution;
using PgSave.Core.Integrity;
using PgSave.Core.Manifest;
using PgSave.Core.Postgres;

namespace PgSave.Core.Restore;

/// <summary>
/// 还原执行器。流程：完整性校验 → 版本闸门 → 目标库安全检查 → 建库/重建 → 回放。
/// 安全检查不通过时抛 <see cref="SafetyException"/>，由界面弹确认后带 AllowOverwrite 重试。
/// </summary>
public sealed class RestoreService
{
    private readonly IProgressSink _sink;

    public RestoreService(PgToolset tools, IProgressSink? sink = null)
    {
        Tools = tools;
        _sink = sink ?? NullProgressSink.Instance;
    }

    public PgToolset Tools { get; }

    public async Task<RestorePreflight> PreflightAsync(RestoreRequest request, CancellationToken cancellationToken = default)
    {
        var backup = request.Backup;
        var catalog = new PgCatalog(Tools, request.Connection, _sink);

        var dataPath = backup.DataPath;
        if (dataPath is null || (!File.Exists(dataPath) && !Directory.Exists(dataPath)))
            throw new RestoreException($"备份数据缺失：{backup.DirectoryPath}");

        var requiredMajor = RestorePlanner.RequiredServerMajor(backup);
        var clientMajor = Tools.MajorVersion;
        var versionBlocked = requiredMajor > 0 && clientMajor > 0 && clientMajor < requiredMajor;
        var blockReason = versionBlocked
            ? $"本地客户端为 PostgreSQL {clientMajor}，备份来自 {requiredMajor}，pg_restore 无法读取更高版本的归档。请升级客户端工具。"
            : null;

        var checksumOk = true;
        string? checksumMessage = null;
        if (!request.SkipVerify)
        {
            (checksumOk, checksumMessage) = await VerifyChecksumAsync(backup, cancellationToken);
        }

        var server = await catalog.GetServerInfoAsync(cancellationToken);
        var exists = await catalog.DatabaseExistsAsync(request.TargetDatabase, cancellationToken);
        var relations = exists ? await catalog.RelationCountAsync(request.TargetDatabase, cancellationToken) : 0;

        if (!versionBlocked && requiredMajor > 0 && server.MajorVersion > 0 && server.MajorVersion < requiredMajor)
        {
            _sink.Log(LogLevel.Warn,
                $"目标服务端 PostgreSQL {server.Version} 低于备份来源 {requiredMajor}，还原可能因语法/系统表差异失败");
        }

        var needsConfirmation = exists && relations > 0
                                && !request.Clean && !request.DropDatabaseFirst && !request.AllowOverwrite;

        return new RestorePreflight(
            exists, relations, requiredMajor, clientMajor, server.MajorVersion,
            versionBlocked, blockReason, backup.SizeBytes, checksumOk, checksumMessage, needsConfirmation);
    }

    public async Task<RestoreResult> ExecuteAsync(RestoreRequest request, CancellationToken cancellationToken = default)
    {
        var backup = request.Backup;
        var startedAt = DateTimeOffset.UtcNow;

        var preflight = request.KnownPreflight ?? await PreflightAsync(request, cancellationToken);
        if (preflight.VersionBlocked)
            throw new RestoreException(preflight.BlockReason ?? "客户端版本不足");
        if (!preflight.ChecksumOk)
            throw new RestoreException(preflight.ChecksumMessage ?? "备份校验失败");
        if (preflight.NeedsOverwriteConfirmation)
        {
            throw new SafetyException(
                $"目标库 {request.TargetDatabase} 已存在且有 {preflight.Relations} 个对象。" +
                "请选择「先清理再还原」「重建数据库」，或确认接受覆盖风险。");
        }

        var catalog = new PgCatalog(Tools, request.Connection, _sink);
        var plan = RestorePlanner.Build(request, Tools);
        foreach (var note in plan.Notes) _sink.Log(LogLevel.Warn, note);

        try
        {
            if (request.DropDatabaseFirst)
            {
                _sink.Status($"重建数据库 {request.TargetDatabase}");
                await catalog.DropDatabaseAsync(request.TargetDatabase, cancellationToken);
                await catalog.CreateDatabaseAsync(request.TargetDatabase, cancellationToken);
            }
            else if (!preflight.Exists && request.CreateIfMissing)
            {
                _sink.Status($"创建数据库 {request.TargetDatabase}");
                await catalog.CreateDatabaseAsync(request.TargetDatabase, cancellationToken);
            }
            else if (!preflight.Exists)
            {
                throw new RestoreException($"目标库 {request.TargetDatabase} 不存在，且未允许自动创建");
            }

            _sink.Status($"还原 {backup.Display} → {request.TargetDatabase}");
            var stderr = await RunPlanAsync(plan, request, cancellationToken);
            var (errors, warnings) = CountIssues(stderr);

            var duration = (DateTimeOffset.UtcNow - startedAt).TotalSeconds;
            if (errors > 0)
            {
                _sink.Log(LogLevel.Warn, $"还原结束，但日志中有 {errors} 条 ERROR");
                return new RestoreResult(false, request.TargetDatabase, backup.Id, errors, warnings,
                    Math.Round(duration, 3), null);
            }

            _sink.Log(LogLevel.Info, $"还原完成：{request.TargetDatabase}，耗时 {duration:F1}s");
            return new RestoreResult(true, request.TargetDatabase, backup.Id, 0, warnings, Math.Round(duration, 3), null);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (SafetyException)
        {
            throw;
        }
        catch (PgCommandException ex)
        {
            var (errors, warnings) = CountIssues(ex.StandardError);
            return new RestoreResult(false, request.TargetDatabase, backup.Id, Math.Max(1, errors), warnings,
                Math.Round((DateTimeOffset.UtcNow - startedAt).TotalSeconds, 3), ex.ErrorTail());
        }
    }

    private async Task<string> RunPlanAsync(RestorePlan plan, RestoreRequest request, CancellationToken cancellationToken)
    {
        var environment = request.Connection.BuildEnvironment();
        var dataPath = request.Backup.DataPath!;

        switch (plan.Decompress)
        {
            case "gzip":
                {
                    var total = new FileInfo(dataPath).Length;
                    var startedAt = DateTimeOffset.UtcNow;
                    var result = await ProcessRunner.RunWithStdinStreamAsync(plan.Argv, environment,
                        async (stdin, token) =>
                        {
                            await using var file = File.OpenRead(dataPath);
                            await using var gzip = new GZipStream(file, CompressionMode.Decompress);
                            await CopyWithProgressAsync(gzip, stdin, total, startedAt, token);
                        }, _sink, cancellationToken);
                    return result.StandardError;
                }

            case "zstd":
                return (await RunExternalDecompressAsync("zstd", plan.Argv, environment, dataPath, cancellationToken))
                    .StandardError;

            case "lz4":
                return (await RunExternalDecompressAsync("lz4", plan.Argv, environment, dataPath, cancellationToken))
                    .StandardError;

            default:
                {
                    var result = plan.StdinPath is not null
                        ? await WithElapsedAsync(plan.Argv, environment, plan.StdinPath, cancellationToken)
                        : await WithElapsedAsync(plan.Argv, environment, null, cancellationToken);
                    return result.StandardError;
                }
        }
    }

    private async Task<ProcessResult> RunExternalDecompressAsync(
        string executable,
        IReadOnlyList<string> psqlArgv,
        IReadOnlyDictionary<string, string> environment,
        string dataPath,
        CancellationToken cancellationToken)
    {
        var tool = FindExecutable(executable)
                   ?? throw new RestoreException(
                       $"该备份使用 {executable} 压缩，需要系统安装 {executable} 命令。");

        return await ProcessRunner.RunWithStdinStreamAsync(psqlArgv, environment,
            (stdin, token) => ProcessRunner.PumpExternalAsync(tool, ["-dc", dataPath], stdin, _sink, token),
            _sink, cancellationToken);
    }

    private async Task<ProcessResult> WithElapsedAsync(
        IReadOnlyList<string> argv,
        IReadOnlyDictionary<string, string> environment,
        string? stdinFile,
        CancellationToken cancellationToken)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var startedAt = DateTimeOffset.UtcNow;
        var ticker = Task.Run(async () =>
        {
            while (!cts.IsCancellationRequested)
            {
                try
                {
                    await Task.Delay(900, cts.Token);
                }
                catch (OperationCanceledException)
                {
                    break;
                }

                _sink.Progress("还原中", 0, DateTimeOffset.UtcNow - startedAt);
            }
        }, CancellationToken.None);

        try
        {
            return await ProcessRunner.RunAsync(argv, environment, _sink, cts.Token, stdinFile);
        }
        finally
        {
            cts.Cancel();
            await ticker;
        }
    }

    private static async Task CopyWithProgressAsync(
        Stream source,
        Stream destination,
        long total,
        DateTimeOffset startedAt,
        CancellationToken cancellationToken)
    {
        var buffer = new byte[128 * 1024];
        long done = 0;
        int read;
        while ((read = await source.ReadAsync(buffer, cancellationToken)) > 0)
        {
            await destination.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
            done += read;
        }

        await destination.FlushAsync(cancellationToken);
        _ = total;
        _ = startedAt;
    }

    private async Task<(bool Ok, string? Message)> VerifyChecksumAsync(BackupEntry backup, CancellationToken cancellationToken)
    {
        var expected = backup.Manifest.Checksum;
        if (string.IsNullOrEmpty(expected) || !expected.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase))
        {
            _sink.Log(LogLevel.Warn, "清单里没有校验和，跳过完整性校验");
            return (true, null);
        }

        expected = expected["sha256:".Length..];
        var startedAt = DateTimeOffset.UtcNow;
        var lastReport = DateTimeOffset.MinValue;
        var dataPath = backup.DataPath!;

        _sink.Status("校验备份完整性");
        string actual;
        if (Directory.Exists(dataPath))
        {
            var progress = new Progress<long>(_ =>
            {
                if (DateTimeOffset.UtcNow - lastReport < TimeSpan.FromSeconds(1)) return;
                lastReport = DateTimeOffset.UtcNow;
                _sink.Progress("校验", 0, DateTimeOffset.UtcNow - startedAt);
            });
            actual = await Checksums.TreeSha256Async(dataPath, progress, cancellationToken);
        }
        else
        {
            var total = new FileInfo(dataPath).Length;
            actual = await Checksums.FileSha256Async(dataPath, bytes =>
            {
                if (DateTimeOffset.UtcNow - lastReport < TimeSpan.FromSeconds(1)) return;
                lastReport = DateTimeOffset.UtcNow;
                _sink.Progress("校验", bytes, DateTimeOffset.UtcNow - startedAt);
            }, cancellationToken);
            _sink.Progress("校验", total, DateTimeOffset.UtcNow - startedAt);
        }

        if (!string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase))
        {
            return (false,
                $"备份校验失败：{backup.Display} 的 SHA-256 与清单不一致，文件可能已损坏。" +
                Environment.NewLine + $"期望 {expected}" + Environment.NewLine + $"实际 {actual}");
        }

        backup.Manifest.VerifiedAt = BackupService.Iso(DateTimeOffset.UtcNow);
        backup.Manifest.Verify = new ManifestVerify
        {
            Ok = true,
            CheckedAt = backup.Manifest.VerifiedAt,
            By = $"{AppInfo.Name} {AppInfo.Version}",
            TocEntries = backup.Manifest.Verify?.TocEntries ?? 0,
        };
        BackupRepository.Write(Path.Combine(backup.DirectoryPath, BackupRepository.ManifestFileName), backup.Manifest);

        return (true, null);
    }

    private static (int Errors, int Warnings) CountIssues(string stderr)
    {
        var errors = 0;
        var warnings = 0;
        foreach (var line in stderr.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (line.StartsWith("ERROR", StringComparison.OrdinalIgnoreCase) || line.Contains("错误", StringComparison.Ordinal))
                errors++;
            else if (line.Contains("WARNING", StringComparison.OrdinalIgnoreCase) || line.Contains("警告", StringComparison.Ordinal))
                warnings++;
        }

        return (errors, warnings);
    }

    private static string? FindExecutable(string name)
    {
        var suffix = OperatingSystem.IsWindows() ? ".exe" : string.Empty;
        var path = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
        foreach (var directory in path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            try
            {
                var candidate = Path.Combine(directory, name + suffix);
                if (File.Exists(candidate)) return candidate;
            }
            catch (Exception)
            {
                // 忽略非法的 PATH 项
            }
        }

        return null;
    }
}
