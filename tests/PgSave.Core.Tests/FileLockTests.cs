using PgSave.Core.Execution;

namespace PgSave.Core.Tests;

public sealed class FileLockTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "pgsave-lock", Guid.NewGuid().ToString("n"));

    public FileLockTests() => Directory.CreateDirectory(_directory);

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_directory)) Directory.Delete(_directory, recursive: true);
        }
        catch (Exception)
        {
            // 忽略清理失败
        }
    }

    private string LockPath => Path.Combine(_directory, FileLock.FileName);

    private void WriteLock(int pid, DateTimeOffset at)
    {
        var json = $$"""{"Pid":{{pid}},"At":"{{at:O}}","Host":"test","Purpose":"unit"}""";
        File.WriteAllText(LockPath, json);
    }

    [Fact]
    public void Acquire_creates_file_and_release_removes_it()
    {
        using (var gate = new FileLock(LockPath, "backup").Acquire())
        {
            Assert.True(File.Exists(LockPath));
            Assert.Contains("\"Pid\"", File.ReadAllText(LockPath));
            _ = gate;
        }

        Assert.False(File.Exists(LockPath));
    }

    [Fact]
    public void Second_acquire_is_rejected_while_owner_alive()
    {
        WriteLock(Environment.ProcessId, DateTimeOffset.UtcNow);

        var error = Assert.Throws<LockException>(() => new FileLock(LockPath, "backup").Acquire());
        Assert.Contains("正在被另一个进程使用", error.Message);
    }

    [Fact]
    public void Stale_lock_from_dead_process_is_taken_over()
    {
        WriteLock(999_999, DateTimeOffset.UtcNow.AddHours(-1));

        using var gate = new FileLock(LockPath, "backup").Acquire();
        Assert.True(File.Exists(LockPath));
        _ = gate;
    }

    [Fact]
    public void Expired_lock_is_taken_over_even_if_pid_alive()
    {
        // 同一 PID 但时间戳超过 12 小时：视为残留（例如 PID 被系统复用）
        WriteLock(Environment.ProcessId, DateTimeOffset.UtcNow.AddHours(-13));

        using var gate = new FileLock(LockPath, "backup").Acquire();
        Assert.True(File.Exists(LockPath));
        _ = gate;
    }

    [Fact]
    public void Corrupt_lock_file_is_treated_as_stale()
    {
        File.WriteAllText(LockPath, "{not json");

        using var gate = new FileLock(LockPath, "backup").Acquire();
        Assert.True(File.Exists(LockPath));
        _ = gate;
    }

    [Fact]
    public void PathFor_points_into_backup_root()
    {
        Assert.Equal(Path.Combine("/data/backups", FileLock.FileName), FileLock.PathFor("/data/backups"));
    }
}
