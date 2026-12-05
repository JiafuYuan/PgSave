using System.Collections.ObjectModel;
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

        if (Program.StartPage is { } page && page is "connect" or "backup" or "restore" or "repository" or "schedule")
        {
            _currentPage = page;
        }

        Sink = new UiProgressSink(LogLines);

        Connect = new ConnectViewModel(_settings, Session, Sink, SetConnectionStatus);
        Backup = new BackupViewModel(Session, _settings, Sink);
        Restore = new RestoreViewModel(Session, _settings, Sink);
        Schedule = new ScheduleViewModel(_settings, Session, Sink);
        Repository = new RepositoryViewModel(_settings, Sink);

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

        Session.ConnectionChanged += (_, _) => UpdateConnectionStatus();
        Session.SelectionChanged += (_, _) => UpdateConnectionStatus();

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

    public ScheduleViewModel Schedule { get; }

    public RepositoryViewModel Repository { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsConnectPage))]
    [NotifyPropertyChangedFor(nameof(IsBackupPage))]
    [NotifyPropertyChangedFor(nameof(IsRestorePage))]
    [NotifyPropertyChangedFor(nameof(IsRepositoryPage))]
    [NotifyPropertyChangedFor(nameof(IsSchedulePage))]
    private string _currentPage = "connect";

    [ObservableProperty]
    private string _connectionStatus = "未连接";

    [ObservableProperty]
    // 日志默认收起，把垂直空间留给主操作；顶部「显示日志」随时展开
    private bool _isLogVisible;

    [ObservableProperty]
    private string _appVersion = $"v{AppInfo.Version}";

    public bool IsConnectPage => CurrentPage == "connect";

    public bool IsBackupPage => CurrentPage == "backup";

    public bool IsRestorePage => CurrentPage == "restore";

    public bool IsRepositoryPage => CurrentPage == "repository";

    public bool IsSchedulePage => CurrentPage == "schedule";

    public string LogToggleText => IsLogVisible ? "隐藏日志" : "显示日志";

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
    private void Navigate(string? page)
    {
        if (page is not null) CurrentPage = page;
    }

    [RelayCommand]
    private void ToggleLog() => IsLogVisible = !IsLogVisible;

    [RelayCommand]
    private void ClearLog() => LogLines.Clear();

    private void SetConnectionStatus(string status)
    {
        ConnectionStatus = status;
    }

    private void UpdateConnectionStatus()
    {
        if (!Session.IsReady)
        {
            ConnectionStatus = "未连接";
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
    }
}
