using System.Globalization;
using PgSave.Core.Manifest;

namespace PgSave.Core.Retention;

public sealed class RetentionPolicy
{
    public int KeepLast { get; set; } = 7;

    public int KeepDays { get; set; }

    public int KeepDaily { get; set; }

    public int KeepWeekly { get; set; } = 4;

    public int KeepMonthly { get; set; }

    public int KeepYearly { get; set; }

    public bool IsEmpty => KeepLast == 0 && KeepDays == 0 && KeepDaily == 0
                           && KeepWeekly == 0 && KeepMonthly == 0 && KeepYearly == 0;

    public RetentionPolicy Clone() => (RetentionPolicy)MemberwiseClone();

    public string Describe()
    {
        var parts = new List<string>();
        if (KeepLast > 0) parts.Add($"最近 {KeepLast} 份");
        if (KeepDays > 0) parts.Add($"{KeepDays} 天内");
        if (KeepDaily > 0) parts.Add($"每天 {KeepDaily} 个");
        if (KeepWeekly > 0) parts.Add($"每周 {KeepWeekly} 个");
        if (KeepMonthly > 0) parts.Add($"每月 {KeepMonthly} 个");
        if (KeepYearly > 0) parts.Add($"每年 {KeepYearly} 个");
        return parts.Count == 0 ? "（空，不删除）" : string.Join(" + ", parts);
    }
}

public sealed record RetentionDecision(BackupEntry Backup, bool Keep, IReadOnlyList<string> Reasons);

public sealed record RetentionPlanResult(
    IReadOnlyList<RetentionDecision> Decisions,
    IReadOnlyList<BackupEntry> ToDelete,
    long DeleteBytes)
{
    public int KeepCount => Decisions.Count(decision => decision.Keep);
}

/// <summary>
/// 规则取并集（满足任意一条即保留），并且每个库永远保留最新一份。
/// 与 Python 版语义一致，避免策略配错把所有备份删光。
/// </summary>
public static class RetentionPlanner
{
    public static RetentionPlanResult Plan(
        IEnumerable<BackupEntry> backups,
        RetentionPolicy policy,
        DateTimeOffset? now = null)
    {
        var reference = now ?? DateTimeOffset.UtcNow;
        var ordered = backups.OrderByDescending(entry => entry.Timestamp).ToList();
        var reasons = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        var keep = new HashSet<string>(StringComparer.Ordinal);

        void Protect(BackupEntry entry, string reason)
        {
            keep.Add(entry.Id);
            if (!reasons.TryGetValue(entry.Id, out var list))
            {
                list = new List<string>();
                reasons[entry.Id] = list;
            }

            if (!list.Contains(reason)) list.Add(reason);
        }

        if (ordered.Count > 0) Protect(ordered[0], "最新一份");

        if (policy.KeepLast > 0)
        {
            foreach (var entry in ordered.Take(policy.KeepLast)) Protect(entry, $"最近 {policy.KeepLast} 份");
        }

        if (policy.KeepDays > 0)
        {
            foreach (var entry in ordered.Where(entry => (reference - entry.Timestamp).TotalDays <= policy.KeepDays))
                Protect(entry, $"{policy.KeepDays} 天内");
        }

        var calendars = new (int Count, Func<DateTime, object> Key, string Label)[]
        {
            (policy.KeepDaily, dt => new { dt.Year, dt.Month, dt.Day }, "按天"),
            (policy.KeepWeekly, dt => new { Year = ISOWeek.GetYear(dt), Week = ISOWeek.GetWeekOfYear(dt) }, "按周"),
            (policy.KeepMonthly, dt => new { dt.Year, dt.Month }, "按月"),
            (policy.KeepYearly, dt => (object)dt.Year, "按年"),
        };

        foreach (var (count, keySelector, label) in calendars)
        {
            if (count <= 0) continue;

            var seen = new HashSet<string>(StringComparer.Ordinal);
            var buckets = new List<(object Key, BackupEntry Entry)>();
            foreach (var entry in ordered) // 已按时间倒序，首次出现即该周期内最新
            {
                var key = keySelector(entry.Timestamp.ToLocalTime().DateTime);
                var text = key.ToString() ?? string.Empty;
                if (!seen.Add(text)) continue;
                buckets.Add((key, entry));
            }

            foreach (var (_, entry) in buckets.Take(count)) Protect(entry, $"{label}保留 {count} 个");
        }

        var decisions = new List<RetentionDecision>(ordered.Count);
        var toDelete = new List<BackupEntry>();
        long deleteBytes = 0;
        foreach (var entry in ordered)
        {
            var kept = keep.Contains(entry.Id);
            var entryReasons = kept
                ? reasons[entry.Id]
                : new List<string> { "超出保留策略" };
            decisions.Add(new RetentionDecision(entry, kept, entryReasons));
            if (!kept)
            {
                toDelete.Add(entry);
                deleteBytes += entry.SizeBytes;
            }
        }

        return new RetentionPlanResult(decisions, toDelete, deleteBytes);
    }
}
