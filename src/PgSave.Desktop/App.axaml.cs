using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Platform;
using Avalonia.Threading;
using PgSave.Desktop.ViewModels;
using PgSave.Desktop.Views;

namespace PgSave.Desktop;

public partial class App : Application
{
    private TrayIcon? _tray;

    public static App? Instance { get; private set; }

    /// <summary>true 表示用户明确要求退出（托盘菜单，或未开启「最小化到托盘」时关闭窗口）。</summary>
    public bool Exiting { get; private set; }

    /// <summary>托盘是否创建成功。失败时关闭窗口必须真正退出，否则窗口藏起来就找不回来了。</summary>
    public bool HasTray => _tray is not null;

    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        Instance = this;

        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            // 关闭窗口时最小化到托盘，调度器继续工作；真正退出走托盘菜单
            desktop.ShutdownMode = ShutdownMode.OnExplicitShutdown;

            var viewModel = new MainWindowViewModel();
            var window = new MainWindow { DataContext = viewModel };
            desktop.MainWindow = window;

            CreateTrayIcon(window);

            if (Program.SmokeTest)
            {
                var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.5) };
                timer.Tick += (_, _) =>
                {
                    timer.Stop();
                    Console.WriteLine("SMOKE_OK");
                    desktop.Shutdown(0);
                };
                timer.Start();
            }
        }

        base.OnFrameworkInitializationCompleted();
    }

    public void ShowMainWindow()
    {
        if (ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime { MainWindow: { } window }) return;
        window.Show();
        if (window.WindowState == WindowState.Minimized) window.WindowState = WindowState.Normal;
        window.Activate();
    }

    /// <summary>真正退出进程。</summary>
    public void Exit()
    {
        Exiting = true;
        _tray?.Dispose();
        _tray = null;

        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop) desktop.Shutdown();
    }

    private void CreateTrayIcon(Window window)
    {
        try
        {
            var icon = new WindowIcon(AssetLoader.Open(new Uri("avares://PgSave/Assets/pgsave.ico")));
            _tray = new TrayIcon
            {
                Icon = icon,
                ToolTipText = "PgSave · PostgreSQL 备份还原",
                IsVisible = true,
            };

            var show = new NativeMenuItem("显示主窗口");
            show.Click += (_, _) => ShowMainWindow();

            var backupNow = new NativeMenuItem("立即备份当前勾选");
            backupNow.Click += (_, _) =>
            {
                ShowMainWindow();
                if (window.DataContext is not MainWindowViewModel viewModel) return;
                Dispatcher.UIThread.Post(async () =>
                {
                    if (viewModel.Backup.StartBackupCommand.CanExecute(null))
                        await viewModel.Backup.StartBackupCommand.ExecuteAsync(null);
                });
            };

            var exit = new NativeMenuItem("退出");
            exit.Click += (_, _) => Exit();

            _tray.Menu = new NativeMenu
            {
                Items =
                {
                    show,
                    backupNow,
                    new NativeMenuItemSeparator(),
                    exit,
                },
            };

            _tray.Clicked += (_, _) => ShowMainWindow();

            TrayIcon.SetIcons(this, new TrayIcons { _tray });
            Console.WriteLine("TRAY_OK");
        }
        catch (Exception ex)
        {
            // 无系统托盘的桌面环境下创建失败不应影响主流程
            Console.Error.WriteLine($"托盘图标创建失败：{ex.Message}");
            _tray = null;
        }
    }
}
