using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PgSave.Core.Config;
using PgSave.Core.Execution;
using PgSave.Core.Manifest;
using PgSave.Core.Retention;
using PgSave.Core.Scheduling;
using PgSave.Desktop.Services;

namespace PgSave.Desktop.ViewModels;

/// <summary>
/// 定时备份页：应用内常驻调度（窗口最小化到托盘后仍然计时），
/// 同时提供「导出系统计划任务」的命令行，便于不依赖应用开机自启。
/// </summary>
public partial class ScheduleViewModel : ObservableObject
{
    private readonly AppSettings _settings;
    private readonly AppSession _session;
    private readonly UiProgressSink _sink;
    private bool _ticking;

    public ScheduleViewModel(AppSettings settings, AppSession session, UiProgressSink sink)
    {
        _settings = settings;
        _session = session;
        _sink = sink;
        Schedules.CollectionChanged += (_, _) => OnPropertyChanged(nameof(HasSchedules));
        _session.SelectionChanged += (_, _) => OnPropertyChanged(nameof(SelectionHint));
        Reload();
    }

    public ObservableCollection<ScheduleDefinition> Schedules { get; } = new();

    public ObservableCollection<string> Frequencies { get; } = new() { "每天", "每周", "每 N 小时" };

    public ObservableCollection<string> Weekdays { get; } = new()
    {
        "周一", "周二", "周三", "周四", "周五", "周六", "周日",
    };

    [ObservableProperty]
    private ScheduleDefinition? _selected;

    [ObservableProperty]
    private string _name = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsWeekly))]
    [NotifyPropertyChangedFor(nameof(IsInterval))]
    private string _selectedFrequency = "每天";

    [ObservableProperty]
    private string _hourText = "2";

    [ObservableProperty]
    private string _minuteText = "30";

    [ObservableProperty]
    private string _selectedWeekday = "周一";

    [ObservableProperty]
    private string _intervalText = "6";

    [ObservableProperty]
    private bool _enabled = true;

    [ObservableProperty]
    private string _databasesText = "（未选择）";

    [ObservableProperty]
    private string _nextRunText = string.Empty;

    [ObservableProperty]
    private string _statusText = string.Empty;

    [ObservableProperty]
    private bool _isBusy;

    public bool IsWeekly => SelectedFrequency == "每周";

    public bool IsInterval => SelectedFrequency == "每 N 小时";

    public bool HasSelection => Selected is not null;

    public bool HasSchedules => Schedules.Count > 0;

    public string SelectionHint => _session.SelectedDatabases.Count == 0
        ? "当前没有勾选数据库"
        : $"当前勾选：{string.Join(", ", _session.SelectedDatabases.Take(4))}"
          + (_session.SelectedDatabases.Count > 4 ? " …" : string.Empty);

    partial void OnSelectedChanged(ScheduleDefinition? value) => LoadEditor(value);

    // ---------------------------------------------------------------- 命令
    [RelayCommand]
    private void NewSchedule()
    {
        var definition = new ScheduleDefinition
        {
            Name = $"每日备份 {_settings.Schedules.Count + 1}",
            Databases = _session.SelectedDatabases.ToList(),
            Format = _settings.DefaultFormat,
            Compression = _settings.DefaultCompression,
            PlainCompression = _settings.DefaultPlainCompression,
            Jobs = _settings.DefaultJobs,
            Retention = _settings.DefaultRetention,
        };

        _settings.Schedules.Add(definition);
        _settings.Save();
        Reload();
        Selected = Schedules.FirstOrDefault(item => item.Id == definition.Id);
        StatusText = "已新建，请确认时间与数据库后保存";
    }

    [RelayCommand]
    private void SaveSchedule()
    {
        if (Selected is null) return;

        if (!int.TryParse(HourText, out var hour) || hour is < 0 or > 23)
        {
            StatusText = "小时必须是 0-23";
            return;
        }

        if (!int.TryParse(MinuteText, out var minute) || minute is < 0 or > 59)
        {
            StatusText = "分钟必须是 0-59";
            return;
        }

        if (!int.TryParse(IntervalText, out var interval) || interval < 1)
        {
            StatusText = "间隔小时数必须 ≥ 1";
            return;
        }

        Selected.Name = string.IsNullOrWhiteSpace(Name) ? "定时备份" : Name.Trim();
        Selected.Frequency = SelectedFrequency switch
        {
            "每周" => ScheduleFrequency.Weekly,
            "每 N 小时" => ScheduleFrequency.Interval,
            _ => ScheduleFrequency.Daily,
        };
        Selected.Hour = hour;
        Selected.Minute = minute;
        Selected.DayOfWeek = Math.Max(1, Weekdays.IndexOf(SelectedWeekday) + 1);
        Selected.IntervalHours = interval;
        Selected.Enabled = Enabled;
        Selected.Databases = ParseDatabases(DatabasesText);

        _settings.Save();
        Reload();
        Selected = Schedules.FirstOrDefault(item => item.Id == Selected?.Id);
        StatusText = "已保存";
    }

    [RelayCommand]
    private void DeleteSchedule()
    {
        if (Selected is null) return;
        var name = Selected.Name;
        _settings.Schedules.RemoveAll(item => item.Id == Selected.Id);
        _settings.Save();
        Reload();
        Selected = Schedules.FirstOrDefault();
        StatusText = $"已删除「{name}」";
    }

    [RelayCommand]
    private void UseCurrentSelection()
    {
        if (Selected is null)
        {
            StatusText = "请先选择或新建一个任务";
            return;
        }

        Selected.Databases = _session.SelectedDatabases.ToList();
        DatabasesText = string.Join(", ", Selected.Databases);
        _settings.Save();
        StatusText = "已同步当前勾选的数据库";
    }

    [RelayCommand]
    private async Task RunNowAsync()
    {
        if (Selected is null) return;
        await RunScheduleAsync(Selected, manual: true);
    }

    [RelayCommand]
    private void ToggleEnabled()
    {
        if (Selected is null) return;
        Selected.Enabled = !Selected.Enabled;
        Enabled = Selected.Enabled;
        _settings.Save();
        Reload();
        Selected = Schedules.FirstOrDefault(item => item.Id == Selected?.Id);
    }

    /// <summary>由主窗口的计时器调用：把到点的任务依次跑掉。</summary>
    public async Task TickAsync()
    {
        if (_ticking) return;
        _ticking = true;
        try
        {
            var now = DateTimeOffset.Now;
            foreach (var definition in _settings.Schedules.Where(item => item.Enabled).ToList())
            {
                if (!ScheduleCalculator.IsDue(definition, now)) continue;
                await RunScheduleAsync(definition, manual: false);
            }
        }
        finally
        {
            _ticking = false;
        }
    }

    private async Task RunScheduleAsync(ScheduleDefinition definition, bool manual)
    {
        if (!_session.IsReady)
        {
            _sink.Log(LogLevel.Warn, "定时任务触发，但当前未连接数据库，已跳过");
            StatusText = "未连接数据库，无法执行";
            return;
        }

        if (definition.Databases.Count == 0)
        {
            StatusText = $"「{definition.Name}」没有选择数据库";
            return;
        }

        IsBusy = true;
        StatusText = $"正在执行「{definition.Name}」…";
        try
        {
            var runner = new ScheduleRunner(_session.Tools!, _sink);
            var outcome = await Task.Run(() =>
                runner.RunAsync(definition, _settings, _session.Connection!, CancellationToken.None));

            StatusText = outcome.AllOk
                ? $"「{definition.Name}」完成：{outcome.OkCount} 个库，{BackupEntry.FormatSize(outcome.TotalSize)}"
                : $"「{definition.Name}」有 {outcome.Results.Count(result => result.Error is not null)} 个库失败";
            _sink.Log(outcome.AllOk ? LogLevel.Info : LogLevel.Warn, StatusText);
        }
        catch (Exception ex)
        {
            StatusText = $"「{definition.Name}」失败：{ex.Message}";
            _sink.Log(LogLevel.Error, StatusText);
            if (manual)
            {
                await Dialogs.AlertAsync("定时任务失败", ex.Message);
            }
        }
        finally
        {
            IsBusy = false;
            Reload();
            Selected = Schedules.FirstOrDefault(item => item.Id == definition.Id);
        }
    }

    // ---------------------------------------------------------------- 内部
    private void Reload()
    {
        var selectedId = Selected?.Id;
        Schedules.Clear();
        foreach (var definition in _settings.Schedules.OrderBy(item => item.Name, StringComparer.CurrentCulture))
        {
            Schedules.Add(definition);
        }

        OnPropertyChanged(nameof(HasSelection));
        OnPropertyChanged(nameof(HasSchedules));
        OnPropertyChanged(nameof(SelectionHint));
        Selected = Schedules.FirstOrDefault(item => item.Id == selectedId) ?? Schedules.FirstOrDefault();
    }

    private void LoadEditor(ScheduleDefinition? definition)
    {
        OnPropertyChanged(nameof(HasSelection));
        if (definition is null)
        {
            Name = string.Empty;
            DatabasesText = "（未选择）";
            NextRunText = string.Empty;
            return;
        }

        Name = definition.Name;
        SelectedFrequency = definition.Frequency switch
        {
            ScheduleFrequency.Weekly => "每周",
            ScheduleFrequency.Interval => "每 N 小时",
            _ => "每天",
        };
        HourText = definition.Hour.ToString();
        MinuteText = definition.Minute.ToString();
        IntervalText = Math.Max(1, definition.IntervalHours).ToString();
        SelectedWeekday = Weekdays.ElementAtOrDefault(Math.Clamp(definition.DayOfWeek - 1, 0, 6)) ?? "周一";
        Enabled = definition.Enabled;
        DatabasesText = definition.Databases.Count == 0
            ? "（未选择）"
            : string.Join(", ", definition.Databases);
        NextRunText = definition.Enabled
            ? ScheduleCalculator.DescribeNext(definition, DateTimeOffset.Now)
            : "已停用";
    }

    private static List<string> ParseDatabases(string text) => text
        .Split(new[] { ',', '，', '\n', ' ' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
        .Where(name => name is not "（未选择）")
        .Distinct(StringComparer.Ordinal)
        .ToList();
}
