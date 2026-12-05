using System.Collections.Specialized;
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

    private void OnLogChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.Action != NotifyCollectionChangedAction.Add) return;
        Dispatcher.UIThread.Post(() => LogScroll.ScrollToEnd(), DispatcherPriority.Background);
    }
}
