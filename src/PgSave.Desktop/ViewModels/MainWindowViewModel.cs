using System.Collections.ObjectModel;
using Avalonia.Media;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PgSave.Core;
using PgSave.Core.Config;
using PgSave.Core.Execution;
using PgSave.Desktop.Services;

namespace PgSave.Desktop.ViewModels;

public partial class MainWindowViewModel : ObservableObject
{
    private readonly AppSettings _settings;
    private readonly DispatcherTimer _timer;

    public MainWindowViewModel()
    {
        _settings = AppSettings.Load();

        if (Program.StartPage == "settings") _currentPage = "settings";

        Sink = new UiProgressSink(LogLines);

        Connect = new ConnectViewModel(_settings, Session, Sink, SetConnectionStatus);
        Backup = new BackupViewModel(Session, _settings, Sink);
        Restore = new RestoreViewModel(Session, _settings, Sink);
        Schedule = new ScheduleViewModel(_settings, Session, Sink);
        Repository = new RepositoryViewModel(_settings, Sink);
        Settings = new SettingsViewModel(_settings, ApplySettingsChange);

        if (Program.StartTab is { } tab) _selectedTabIndex = tab;

        Session.ConnectionChanged += (_, _) => UpdateConnectionStatus();
        Session.SelectionChanged += (_, _) => UpdateConnectionStatus();

        if (Program.AutoConnect)
        {
            Dispatcher.UIThread.Post(async () =>
            {
                try
                {
                    await Connect.TestConnectionCommand.ExecuteAsync(null);
                }
                catch (Exception ex)
                {
                    Sink.Log(LogLevel.Error, $"自动连接失败：{ex.Message}");
                }
            });
        }

        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(30) };
        _timer.Tick += async (_, _) =>
        {
            try
            {
                await Schedule.TickAsync();
            }
            catch (Exception ex)
            {
                Sink.Log(LogLevel.Error, $"定时任务异常：{ex.Message}");
            }
        };
        _timer.Start();

        UpdateConnectionStatus();
        Sink.Log(LogLevel.Info, $"PgSave v{AppInfo.Version} 已启动");
        Sink.Log(LogLevel.Info, $"备份目录：{_settings.BackupRoot}");

        if (_settings.Schedules.Any(item => item.Enabled))
        {
            Sink.Log(LogLevel.Info, $"已启用 {_settings.Schedules.Count(item => item.Enabled)} 个定时任务");
        }
    }

    public AppSession Session { get; } = new();

    public UiProgressSink Sink { get; }

    public ObservableCollection<string> LogLines { get; } = new();

    public ConnectViewModel Connect { get; }

    public BackupViewModel Backup { get; }

    public RestoreViewModel Restore { get; }

    public RepositoryViewModel Repository { get; }

    public ScheduleViewModel Schedule { get; }

    public SettingsViewModel Settings { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsWorkspace))]
    [NotifyPropertyChangedFor(nameof(IsSettings))]
    [NotifyPropertyChangedFor(nameof(IsBackupTab))]
    [NotifyPropertyChangedFor(nameof(IsRestoreTab))]
    [NotifyPropertyChangedFor(nameof(IsRepositoryTab))]
    [NotifyPropertyChangedFor(nameof(IsScheduleTab))]
    private string _currentPage = "workspace";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsBackupTab))]
    [NotifyPropertyChangedFor(nameof(IsRestoreTab))]
    [NotifyPropertyChangedFor(nameof(IsRepositoryTab))]
    [NotifyPropertyChangedFor(nameof(IsScheduleTab))]
    private int _selectedTabIndex;

    [ObservableProperty]
    private string _connectionStatus = "未连接";

    // 日志默认收起，把垂直空间留给主操作
    [ObservableProperty]
    private bool _isLogVisible;

    [ObservableProperty]
    private string _appVersion = $"v{AppInfo.Version}";

    /// <summary>顶栏状态圆点：绿色=已连接，灰色=未连接。</summary>
    public IBrush ConnectionDotBrush => Session.IsReady ? Brush.Parse("#0E9F6E") : Brush.Parse("#CBD5E1");

    public bool IsWorkspace => CurrentPage == "workspace";

    public bool IsSettings => CurrentPage == "settings";

    public bool IsBackupTab => IsWorkspace && SelectedTabIndex == 0;

    public bool IsRestoreTab => IsWorkspace && SelectedTabIndex == 1;

    public bool IsRepositoryTab => IsWorkspace && SelectedTabIndex == 2;

    public bool IsScheduleTab => IsWorkspace && SelectedTabIndex == 3;

    public string LogToggleText => IsLogVisible ? "隐藏日志" : "运行日志";

    /// <summary>关闭窗口时是否退到托盘（定时任务需要进程常驻）。</summary>
    public bool MinimizeToTray => _settings.MinimizeToTray;

    private bool _trayHintShown;

    public void NotifyHiddenToTray()
    {
        if (_trayHintShown) return;
        _trayHintShown = true;
        Sink.Log(LogLevel.Info, "已最小化到系统托盘，定时任务继续运行；托盘右键菜单可退出");
    }

    partial void OnIsLogVisibleChanged(bool value) => OnPropertyChanged(nameof(LogToggleText));

    [RelayCommand]
    private void ShowSettings() => CurrentPage = "settings";

    [RelayCommand]
    private void ShowWorkspace() => CurrentPage = "workspace";

    [RelayCommand]
    private void GoBackup()
    {
        SelectedTabIndex = 0;
        CurrentPage = "workspace";
    }

    [RelayCommand]
    private void GoRestore()
    {
        SelectedTabIndex = 1;
        CurrentPage = "workspace";
    }

    [RelayCommand]
    private void GoRepository()
    {
        SelectedTabIndex = 2;
        CurrentPage = "workspace";
    }

    [RelayCommand]
    private void GoSchedule()
    {
        SelectedTabIndex = 3;
        CurrentPage = "workspace";
    }

    [RelayCommand]
    private void ToggleLog() => IsLogVisible = !IsLogVisible;

    [RelayCommand]
    private void ClearLog() => LogLines.Clear();

    private void SetConnectionStatus(string status) => ConnectionStatus = status;

    private void UpdateConnectionStatus()
    {
        if (!Session.IsReady)
        {
            ConnectionStatus = "未连接";
            OnPropertyChanged(nameof(ConnectionDotBrush));
            return;
        }

        var parts = new List<string>
        {
            Session.Connection!.Label,
            $"PostgreSQL {Session.Server?.Version}",
        };
        if (Session.SelectedDatabases.Count > 0)
            parts.Add($"已选 {Session.SelectedDatabases.Count} 个库");

        ConnectionStatus = string.Join(" · ", parts);
        OnPropertyChanged(nameof(ConnectionDotBrush));
    }

    /// <summary>设置页保存后，把目录同步给各操作页并刷新列表。</summary>
    private void ApplySettingsChange()
    {
        Backup.BackupRoot = _settings.BackupRoot;
        Restore.BackupRoot = _settings.BackupRoot;
        Repository.BackupRoot = _settings.BackupRoot;

        _ = Restore.RefreshCommand.ExecuteAsync(null);
        _ = Repository.RefreshCommand.ExecuteAsync(null);

        Sink.Log(LogLevel.Info, $"设置已更新：备份目录 {_settings.BackupRoot}");
    }
}
