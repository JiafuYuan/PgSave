using Avalonia;

namespace PgSave.Desktop;

internal static class Program
{
    /// <summary>--smoke 用于 CI / 冒烟：启动应用后 1.5 秒自动退出。</summary>
    public static bool SmokeTest { get; private set; }

    /// <summary>--page backup|restore|schedule 可直接打开指定页面。</summary>
    public static string? StartPage { get; private set; }

    /// <summary>--connect 启动后用已保存的连接参数自动连接（密码读 PGPASSWORD）。</summary>
    public static bool AutoConnect { get; private set; }

    [STAThread]
    public static void Main(string[] args)
    {
        SmokeTest = args.Contains("--smoke", StringComparer.OrdinalIgnoreCase);
        AutoConnect = args.Contains("--connect", StringComparer.OrdinalIgnoreCase);

        var pageIndex = Array.FindIndex(args, arg => arg.Equals("--page", StringComparison.OrdinalIgnoreCase));
        if (pageIndex >= 0 && pageIndex + 1 < args.Length)
        {
            StartPage = args[pageIndex + 1].ToLowerInvariant();
        }

        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .LogToTrace();
}
