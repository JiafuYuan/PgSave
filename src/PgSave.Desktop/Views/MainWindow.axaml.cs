using System.Collections.Specialized;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using PgSave.Desktop.Services;
using PgSave.Desktop.ViewModels;

namespace PgSave.Desktop.Views;

public partial class MainWindow : Window
{
    private INotifyCollectionChanged? _observed;

    public MainWindow()
    {
        InitializeComponent();
        Dialogs.Owner = this;
        DataContextChanged += OnDataContextChanged;
    }

    private void OnDataContextChanged(object? sender, EventArgs e)
    {
        if (DataContext is not MainWindowViewModel viewModel) return;

        if (_observed is not null) _observed.CollectionChanged -= OnLogChanged;
        _observed = viewModel.LogLines;
        _observed.CollectionChanged += OnLogChanged;
    }

    protected override void OnClosing(WindowClosingEventArgs e)
    {
        if (Application.Current is App app && !app.Exiting)
        {
            if (app.HasTray && DataContext is MainWindowViewModel { MinimizeToTray: true } viewModel)
            {
                // 定时任务依赖进程常驻：关窗口只收进托盘
                e.Cancel = true;
                Hide();
                viewModel.NotifyHiddenToTray();
                return;
            }

            base.OnClosing(e);
            app.Exit();
            return;
        }

        base.OnClosing(e);
    }

    private void OnLogChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.Action != NotifyCollectionChangedAction.Add) return;
        Dispatcher.UIThread.Post(() => LogScroll.ScrollToEnd(), DispatcherPriority.Background);
    }
}
