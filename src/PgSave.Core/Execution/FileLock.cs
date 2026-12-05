using System.ComponentModel;
using System.Diagnostics;
using System.Text.Json;

namespace PgSave.Core.Execution;

public sealed class LockException : Exception
{
    public LockException(string message) : base(message) { }
}

/// <summary>
/// 备份目录级互斥锁。桌面端与计划任务里的 CLI 可能同时运行，
/// 若不互斥会向同一个库目录写两份半成品。进程被强杀留下的锁会被识别为过期并自动接管。
/// </summary>
public sealed class FileLock : IDisposable
{
    public const string FileName = ".pgsave.lock";

    private readonly TimeSpan _staleAfter;
    private bool _acquired;

    public FileLock(string path, string purpose = "backup", TimeSpan? staleAfter = null)
    {
        Path = path;
        Purpose = purpose;
        _staleAfter = staleAfter ?? TimeSpan.FromHours(12);
    }

    public string Path { get; }

    public string Purpose { get; }

    public static string PathFor(string root) => System.IO.Path.Combine(root, FileName);

    /// <summary>获取锁；已被活着的进程持有时抛 <see cref="LockException"/>。</summary>
    public FileLock Acquire()
    {
        var directory = System.IO.Path.GetDirectoryName(Path);
        if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);

        for (var attempt = 0; attempt < 2; attempt++)
        {
            try
            {
                using var stream = new FileStream(Path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                using var writer = new StreamWriter(stream);
                writer.Write(JsonSerializer.Serialize(new LockOwner
                {
                    Pid = Environment.ProcessId,
                    At = DateTimeOffset.UtcNow,
                    Host = Environment.MachineName,
                    Purpose = Purpose,
                }));
                writer.Flush();
                _acquired = true;
                return this;
            }
            catch (IOException) when (File.Exists(Path))
            {
                var owner = ReadOwner();
                if (attempt == 0 && IsStale(owner))
                {
                    TryDelete();
                    continue;
                }

                var who = owner is null ? "未知进程" : $"pid={owner.Pid}（{owner.Purpose}，开始于 {owner.At.ToLocalTime():MM-dd HH:mm}）";
                throw new LockException(
                    $"备份目录正在被另一个进程使用：{who}。\n" +
                    $"如果确认没有任务在运行，可以删除锁文件后重试：{Path}");
            }
        }

        throw new LockException($"无法获取备份目录锁：{Path}");
    }

    public void Dispose()
    {
        if (!_acquired) return;
        TryDelete();
        _acquired = false;
    }

    private LockOwner? ReadOwner()
    {
        try
        {
            return JsonSerializer.Deserialize<LockOwner>(File.ReadAllText(Path));
        }
        catch (Exception)
        {
            return null;
        }
    }

    private bool IsStale(LockOwner? owner)
    {
        if (owner is null) return true;
        if (!IsProcessAlive(owner.Pid)) return true;
        return DateTimeOffset.UtcNow - owner.At > _staleAfter;
    }

    private void TryDelete()
    {
        try
        {
            File.Delete(Path);
        }
        catch (Exception)
        {
            // 已被其它进程清理，忽略
        }
    }

    private static bool IsProcessAlive(int pid)
    {
        if (pid <= 0) return false;
        try
        {
            using var process = Process.GetProcessById(pid);
            return !process.HasExited;
        }
        catch (ArgumentException)
        {
            return false; // 进程不存在
        }
        catch (InvalidOperationException)
        {
            return false;
        }
        catch (Win32Exception)
        {
            return true; // 权限不足说明进程还在
        }
    }

    private sealed class LockOwner
    {
        public int Pid { get; set; }

        public DateTimeOffset At { get; set; }

        public string Host { get; set; } = string.Empty;

        public string Purpose { get; set; } = string.Empty;
    }
}
