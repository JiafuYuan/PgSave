using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using PgSave.Desktop.ViewModels;
using PgSave.Desktop.Views;

namespace PgSave.Desktop;

public partial class App : Application
{
    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var viewModel = new MainWindowViewModel();
            var window = new MainWindow { DataContext = viewModel };
            desktop.MainWindow = window;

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
}
