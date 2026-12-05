using System.Globalization;
using PgSave.Core.Config;

namespace PgSave.Core.Scheduling;

public enum ScheduleFrequency
{
    Daily,
    Weekly,
    Interval,
}

/// <summary>一条定时备份规则，持久化在 settings.json 里。</summary>
public sealed class ScheduleDefinition
{
    public string Id { get; set; } = Guid.NewGuid().ToString("n")[..8];

    public string Name { get; set; } = "每日备份";

    public bool Enabled { get; set; } = true;

    public List<string> Databases { get; set; } = new();

    public ScheduleFrequency Frequency { get; set; } = ScheduleFrequency.Daily;

    public int Hour { get; set; } = 2;

    public int Minute { get; set; }

    /// <summary>1=周一 … 7=周日，仅 Weekly 使用。</summary>
    public int DayOfWeek { get; set; } = 1;

    /// <summary>仅 Interval 使用。</summary>
    public int IntervalHours { get; set; } = 6;

    public string? OutputRoot { get; set; }

    public string Format { get; set; } = "custom";

    public string Compression { get; set; } = "zstd:3";

    public string PlainCompression { get; set; } = "gzip";

    public int Jobs { get; set; } = 1;

    public RetentionPolicySettings Retention { get; set; } = new();

    public string CreatedAt { get; set; } = DateTimeOffset.UtcNow.ToString("o", CultureInfo.InvariantCulture);

    public string? LastRunAt { get; set; }

    public string? LastResult { get; set; }

    public string FrequencyText => Frequency switch
    {
        ScheduleFrequency.Weekly => $"每周{WeekdayName(DayOfWeek)} {Hour:00}:{Minute:00}",
        ScheduleFrequency.Interval => $"每 {IntervalHours} 小时",
        _ => $"每天 {Hour:00}:{Minute:00}",
    };

    public string DatabasesText => Databases.Count == 0 ? "（未选择数据库）" : string.Join(", ", Databases);

    public string LastRunText
    {
        get
        {
            if (LastRunAt is null) return "从未运行";
            return DateTimeOffset.TryParse(LastRunAt, CultureInfo.InvariantCulture,
                DateTimeStyles.RoundtripKind, out var parsed)
                ? $"{parsed.ToLocalTime():MM-dd HH:mm} · {LastResult}"
                : LastResult ?? "未知";
        }
    }

    public static string WeekdayName(int day) => day switch
    {
        1 => "一",
        2 => "二",
        3 => "三",
        4 => "四",
        5 => "五",
        6 => "六",
        7 => "日",
        _ => "一",
    };
}

/// <summary>下次运行时间与「是否到点」的计算（纯函数，便于单测）。</summary>
public static class ScheduleCalculator
{
    /// <summary>距离 now 之后最近的一次计划时间；Interval 模式返回 null。</summary>
    public static DateTimeOffset? NextRun(ScheduleDefinition definition, DateTimeOffset now)
    {
        var after = LastRun(definition) ?? now.AddDays(-1);
        var baseline = after > now ? after : now;

        return definition.Frequency switch
        {
            ScheduleFrequency.Daily => NextDaily(definition, baseline),
            ScheduleFrequency.Weekly => NextWeekly(definition, baseline),
            _ => null,
        };
    }

    public static bool IsDue(ScheduleDefinition definition, DateTimeOffset now)
    {
        if (!definition.Enabled) return false;

        if (definition.Frequency == ScheduleFrequency.Interval)
        {
            var last = LastRun(definition);
            if (last is null) return true;
            return now - last.Value >= TimeSpan.FromHours(Math.Max(1, definition.IntervalHours));
        }

        var lastRun = LastRun(definition);
        if (lastRun is null)
        {
            // 首次：只有当天计划时间已过才补跑，避免刚建任务就立刻备份
            var todaySlot = NextDailyOrToday(definition, now);
            return todaySlot is not null && now >= todaySlot;
        }

        var next = definition.Frequency == ScheduleFrequency.Daily
            ? NextDaily(definition, lastRun.Value)
            : NextWeekly(definition, lastRun.Value);

        return now >= next;
    }

    private static DateTimeOffset? LastRun(ScheduleDefinition definition)
    {
        if (definition.LastRunAt is null) return null;
        return DateTimeOffset.TryParse(definition.LastRunAt, CultureInfo.InvariantCulture,
            DateTimeStyles.RoundtripKind, out var parsed)
            ? parsed
            : null;
    }

    private static DateTimeOffset NextDaily(ScheduleDefinition definition, DateTimeOffset after) =>
        Build(definition, after.ToLocalTime(), 0);

    private static DateTimeOffset NextWeekly(ScheduleDefinition definition, DateTimeOffset after)
    {
        var local = after.ToLocalTime();
        var target = definition.DayOfWeek is >= 1 and <= 7
            ? (DayOfWeek)(definition.DayOfWeek % 7)
            : DayOfWeek.Monday;

        var delta = ((int)target - (int)local.DayOfWeek + 7) % 7;
        return Build(definition, local.AddDays(delta), delta == 0 ? 0 : -1);
    }

    private static DateTimeOffset? NextDailyOrToday(ScheduleDefinition definition, DateTimeOffset now)
    {
        var local = now.ToLocalTime();
        var candidate = local.Date.AddHours(definition.Hour).AddMinutes(definition.Minute);
        return candidate <= local ? Offset(candidate) : null;
    }

    private static DateTimeOffset Build(ScheduleDefinition definition, DateTimeOffset localAnchor, int adjustDays)
    {
        var candidate = localAnchor.Date.AddHours(definition.Hour).AddMinutes(definition.Minute);
        if (adjustDays >= 0)
        {
            while (candidate <= localAnchor) candidate = candidate.AddDays(1);
        }
        else
        {
            while (candidate < localAnchor) candidate = candidate.AddDays(7);
        }

        return Offset(candidate);
    }

    private static DateTimeOffset Offset(DateTime local) =>
        new(local, TimeZoneInfo.Local.GetUtcOffset(local));

    public static string DescribeNext(ScheduleDefinition definition, DateTimeOffset now)
    {
        var next = NextRun(definition, now);
        return next is null ? "按间隔轮询" : next.Value.ToLocalTime().ToString("MM-dd HH:mm");
    }
}
