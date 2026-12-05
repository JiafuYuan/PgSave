using PgSave.Core.Scheduling;

namespace PgSave.Core.Tests;

public class ScheduleTests
{
    private static DateTimeOffset Local(int year, int month, int day, int hour, int minute = 0)
    {
        var naive = new DateTime(year, month, day, hour, minute, 0, DateTimeKind.Unspecified);
        return new DateTimeOffset(naive, TimeZoneInfo.Local.GetUtcOffset(naive));
    }

    private static ScheduleDefinition Daily(int hour = 2, int minute = 30, string? lastRun = null) => new()
    {
        Frequency = ScheduleFrequency.Daily,
        Hour = hour,
        Minute = minute,
        LastRunAt = lastRun,
        Enabled = true,
    };

    [Fact]
    public void Daily_next_run_is_tomorrow_when_time_passed()
    {
        var definition = Daily(lastRun: Local(2026, 11, 1, 12).ToString("o"));
        var next = ScheduleCalculator.NextRun(definition, Local(2026, 11, 1, 12));

        Assert.NotNull(next);
        Assert.Equal(2, next!.Value.Hour);
        Assert.Equal(30, next.Value.Minute);
        Assert.Equal(2, next.Value.Day);
    }

    [Fact]
    public void Daily_is_due_after_slot()
    {
        var definition = Daily(lastRun: Local(2026, 11, 1, 2, 30).ToString("o"));

        Assert.True(ScheduleCalculator.IsDue(definition, Local(2026, 11, 2, 3)));
        Assert.False(ScheduleCalculator.IsDue(definition, Local(2026, 11, 1, 23)));
    }

    [Fact]
    public void First_run_waits_until_slot_passes()
    {
        var definition = Daily();

        Assert.False(ScheduleCalculator.IsDue(definition, Local(2026, 11, 2, 1, 0)));
        Assert.True(ScheduleCalculator.IsDue(definition, Local(2026, 11, 2, 3, 0)));
    }

    [Fact]
    public void Weekly_lands_on_requested_weekday()
    {
        var definition = new ScheduleDefinition
        {
            Frequency = ScheduleFrequency.Weekly,
            DayOfWeek = 5, // 周五
            Hour = 4,
            LastRunAt = Local(2026, 11, 2, 10).ToString("o"), // 周一
        };

        var next = ScheduleCalculator.NextRun(definition, Local(2026, 11, 2, 10));

        Assert.NotNull(next);
        Assert.Equal(DayOfWeek.Friday, next!.Value.DayOfWeek);
        Assert.Equal(4, next.Value.Hour);
    }

    [Fact]
    public void Interval_uses_last_run_delta()
    {
        var definition = new ScheduleDefinition
        {
            Frequency = ScheduleFrequency.Interval,
            IntervalHours = 6,
            LastRunAt = Local(2026, 11, 2, 0).ToString("o"),
        };

        Assert.False(ScheduleCalculator.IsDue(definition, Local(2026, 11, 2, 5)));
        Assert.True(ScheduleCalculator.IsDue(definition, Local(2026, 11, 2, 7)));
    }

    [Fact]
    public void Interval_without_history_is_due()
    {
        var definition = new ScheduleDefinition { Frequency = ScheduleFrequency.Interval, IntervalHours = 2 };
        Assert.True(ScheduleCalculator.IsDue(definition, Local(2026, 11, 2, 0)));
    }

    [Fact]
    public void Disabled_schedule_never_due()
    {
        var definition = Daily();
        definition.Enabled = false;
        Assert.False(ScheduleCalculator.IsDue(definition, Local(2026, 11, 2, 3)));
    }

    [Fact]
    public void Frequency_text_is_human_readable()
    {
        Assert.Equal("每天 02:30", Daily().FrequencyText);
        Assert.Equal("每 6 小时", new ScheduleDefinition { Frequency = ScheduleFrequency.Interval, IntervalHours = 6 }.FrequencyText);
        Assert.Equal("每周五 04:00",
            new ScheduleDefinition { Frequency = ScheduleFrequency.Weekly, DayOfWeek = 5, Hour = 4 }.FrequencyText);
    }
}
