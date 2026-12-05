using PgSave.Core.Manifest;
using PgSave.Core.Retention;

namespace PgSave.Core.Tests;

public class RetentionTests
{
    private static readonly DateTimeOffset Base = new(2026, 11, 1, 12, 0, 0, TimeSpan.Zero);

    private static BackupEntry Entry(DateTimeOffset when, long size = 100)
    {
        var id = when.ToString("yyyyMMdd'T'HHmmss'Z'") + "-abcdef";
        var manifest = new BackupManifest
        {
            Id = id,
            Database = "app",
            CreatedAt = when.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'"),
            Status = BackupManifest.StatusOk,
            SizeBytes = size,
        };
        return new BackupEntry(Path.Combine(Path.GetTempPath(), "app", id), manifest);
    }

    private static List<BackupEntry> Daily(int count) =>
        Enumerable.Range(0, count).Select(offset => Entry(Base.AddDays(offset))).ToList();

    [Fact]
    public void Keep_last_keeps_newest_and_counts_bytes()
    {
        var result = RetentionPlanner.Plan(Daily(10), new RetentionPolicy { KeepLast = 3, KeepWeekly = 0 });

        Assert.Equal(3, result.KeepCount);
        Assert.Equal(7, result.ToDelete.Count);
        Assert.Equal(700, result.DeleteBytes);

        var newest = Daily(10).OrderByDescending(entry => entry.Timestamp).Take(3).Select(entry => entry.Id);
        Assert.Equal(newest.ToHashSet(), result.Decisions.Where(d => d.Keep).Select(d => d.Backup.Id).ToHashSet());
    }

    [Fact]
    public void Newest_survives_even_with_empty_policy()
    {
        var result = RetentionPlanner.Plan(Daily(5), new RetentionPolicy { KeepLast = 0, KeepWeekly = 0 });

        Assert.Equal(1, result.KeepCount);
        Assert.Contains("最新一份", result.Decisions[0].Reasons);
    }

    [Fact]
    public void Keep_days_window()
    {
        var now = Base.AddDays(10);
        var result = RetentionPlanner.Plan(Daily(10),
            new RetentionPolicy { KeepLast = 0, KeepWeekly = 0, KeepDays = 3 }, now);

        Assert.Equal(3, result.KeepCount);
    }

    [Fact]
    public void Weekly_buckets_keep_latest_of_each_week()
    {
        var all = Daily(28);
        var result = RetentionPlanner.Plan(all, new RetentionPolicy { KeepLast = 0, KeepWeekly = 4 });

        Assert.Equal(4, result.KeepCount);

        static (int Year, int Week) Bucket(DateTimeOffset stamp)
        {
            var local = stamp.ToLocalTime().DateTime;
            return (System.Globalization.ISOWeek.GetYear(local), System.Globalization.ISOWeek.GetWeekOfYear(local));
        }

        foreach (var kept in result.Decisions.Where(decision => decision.Keep))
        {
            var newestInWeek = all.Where(entry => Bucket(entry.Timestamp) == Bucket(kept.Backup.Timestamp))
                .Max(entry => entry.Timestamp);
            Assert.Equal(newestInWeek, kept.Backup.Timestamp);
        }
    }

    [Fact]
    public void Monthly_keeps_one_per_month()
    {
        var entries = new[] { 1, 2, 3, 4, 5 }
            .Select(month => Entry(new DateTimeOffset(2026, month, 15, 12, 0, 0, TimeSpan.Zero)))
            .ToList();

        var result = RetentionPlanner.Plan(entries,
            new RetentionPolicy { KeepLast = 0, KeepWeekly = 0, KeepMonthly = 2 });

        Assert.Equal(2, result.KeepCount);
    }

    [Fact]
    public void Rules_are_additive()
    {
        var result = RetentionPlanner.Plan(Daily(30), new RetentionPolicy { KeepLast = 2, KeepWeekly = 3 });

        Assert.InRange(result.KeepCount, 3, 29);
    }

    [Fact]
    public void Policy_describe_lists_rules()
    {
        var text = new RetentionPolicy { KeepLast = 7, KeepWeekly = 4 }.Describe();
        Assert.Contains("最近 7 份", text);
        Assert.Contains("每周 4 个", text);
    }
}
