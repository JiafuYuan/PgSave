using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PgSave.Core.Config;
using PgSave.Core.Execution;
using PgSave.Core.Postgres;
using PgSave.Desktop.Services;

namespace PgSave.Desktop.ViewModels;

/// <summary>连接页：填写连接参数 → 测试连接 → 勾选要操作的数据库。</summary>
public partial class ConnectViewModel : ObservableObject
{
    private readonly AppSettings _settings;
    private readonly AppSession _session;
    private readonly UiProgressSink _sink;
    private readonly Action<string> _setStatus;

    public ConnectViewModel(AppSettings settings, AppSession session, UiProgressSink sink, Action<string> setStatus)
    {
        _settings = settings;
        _session = session;
        _sink = sink;
        _setStatus = setStatus;

        _host = settings.LastConnection.Host;
        _portText = settings.LastConnection.Port.ToString();
        _user = settings.LastConnection.User;
        _maintenanceDatabase = settings.LastConnection.MaintenanceDatabase;
        _sslMode = string.IsNullOrEmpty(settings.LastConnection.SslMode) ? "默认" : settings.LastConnection.SslMode;
        _pgBinDirectory = settings.PgBinDirectory ?? string.Empty;

        TryAutoDetectTools(quiet: true);
        ApplyFilter();
    }

    // ---------------------------------------------------------------- 连接参数
    [ObservableProperty]
    private string _host = "127.0.0.1";

    [ObservableProperty]
    private string _portText = "5432";

    [ObservableProperty]
    private string _user = "postgres";

    [ObservableProperty]
    private string _password = string.Empty;

    [ObservableProperty]
    private string _maintenanceDatabase = "postgres";

    [ObservableProperty]
    private string _sslMode = string.Empty;

    [ObservableProperty]
    private string _pgBinDirectory = string.Empty;

    [ObservableProperty]
    private bool _showPassword;

    // ---------------------------------------------------------------- 状态
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanTest))]
    [NotifyPropertyChangedFor(nameof(CanRefresh))]
    private bool _isBusy;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanRefresh))]
    [NotifyPropertyChangedFor(nameof(EmptyHint))]
    [NotifyPropertyChangedFor(nameof(IsFormVisible))]
    [NotifyPropertyChangedFor(nameof(IsCompactVisible))]
    private bool _isConnected;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsFormVisible))]
    [NotifyPropertyChangedFor(nameof(IsCompactVisible))]
    private bool _isExpanded = true;

    [ObservableProperty]
    private string _connectionLabel = string.Empty;

    [ObservableProperty]
    private string _statusText = "未连接";

    [ObservableProperty]
    private string _toolsText = "未检测到 PostgreSQL 客户端";

    [ObservableProperty]
    private string _serverText = string.Empty;

    [ObservableProperty]
    private string _filterText = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasNoSelection))]
    [NotifyPropertyChangedFor(nameof(HasSelection))]
    private int _selectedCount;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEmpty))]
    [NotifyPropertyChangedFor(nameof(HasDatabases))]
    private int _totalCount;

    // ---------------------------------------------------------------- 数据
    public ObservableCollection<DatabaseItem> Databases { get; } = new();

    public ObservableCollection<DatabaseItem> VisibleDatabases { get; } = new();

    public ObservableCollection<string> SslModes { get; } = new()
    {
        "默认", "disable", "allow", "prefer", "require", "verify-ca", "verify-full",
    };

    public bool CanTest => !IsBusy;

    public bool CanRefresh => IsConnected && !IsBusy;

    public bool HasDatabases => TotalCount > 0;

    public bool IsEmpty => TotalCount == 0;

    public bool HasNoSelection => SelectedCount == 0;

    public bool HasSelection => SelectedCount > 0;

    /// <summary>未连接时始终展开表单；已连接后默认折叠，按需展开。</summary>
    public bool IsFormVisible => !IsConnected || IsExpanded;

    public bool IsCompactVisible => IsConnected && !IsExpanded;

    public string EmptyHint => IsConnected
        ? "实例上没有可访问的数据库（检查该用户的 CONNECT 权限）"
        : "尚未读取到数据库列表，请先点击「测试连接」";

    partial void OnFilterTextChanged(string value) => ApplyFilter();

    // ---------------------------------------------------------------- 命令
    [RelayCommand]
    private async Task TestConnectionAsync()
    {
        if (IsBusy) return;
        IsBusy = true;
        StatusText = "正在连接…";
        try
        {
            var tools = PgLocator.Locate(NullIfEmpty(PgBinDirectory));
            var connection = BuildConnection();
            var catalog = new PgCatalog(tools, connection, _sink);
            var info = await Task.Run(() => catalog.TestConnectionAsync());

            _session.SetConnection(tools, connection, info);
            ConnectionLabel = connection.Label;
            IsConnected = true;
            IsExpanded = false;
            ToolsText = $"pg_dump {tools.PgDumpVersion} · {tools.BinDirectory}";
            ServerText = $"PostgreSQL {info.Version}";
            StatusText = $"已连接 {connection.Label}";
            _setStatus($"已连接 {connection.Label} · PostgreSQL {info.Version}");
            Persist();

            await LoadDatabasesAsync();
        }
        catch (Exception ex)
        {
            IsConnected = false;
            _session.ClearConnection();
            StatusText = ex is PgCommandException pg ? pg.ErrorTail(3) : ex.Message;
            _setStatus("未连接");
            await Dialogs.AlertAsync("连接失败", StatusText);
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private async Task RefreshDatabasesAsync()
    {
        if (!_session.IsReady || IsBusy) return;
        IsBusy = true;
        try
        {
            await LoadDatabasesAsync();
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>真正读取库列表（不加忙碌判断，供「连接成功后」直接调用）。</summary>
    private async Task LoadDatabasesAsync()
    {
        if (!_session.IsReady) return;
        try
        {
            var catalog = new PgCatalog(_session.Tools!, _session.Connection!, _sink);
            var list = await Task.Run(() => catalog.ListDatabasesAsync());
            var previous = new HashSet<string>(_session.SelectedDatabases, StringComparer.Ordinal);

            foreach (var item in Databases) item.SelectionChanged -= OnItemSelectionChanged;
            Databases.Clear();

            foreach (var info in list)
            {
                var item = new DatabaseItem(info) { IsSelected = previous.Contains(info.Name) };
                item.SelectionChanged += OnItemSelectionChanged;
                Databases.Add(item);
            }

            TotalCount = Databases.Count;
            ApplyFilter();
            UpdateSelection();
        }
        catch (Exception ex)
        {
            StatusText = ex.Message;
            await Dialogs.AlertAsync("读取数据库列表失败", ex.Message);
        }
    }

    [RelayCommand]
    private void SelectAll() => SetVisibleSelection(_ => true);

    [RelayCommand]
    private void InvertSelection() => SetVisibleSelection(item => !item.IsSelected);

    [RelayCommand]
    private void ClearSelection() => SetVisibleSelection(_ => false);

    [RelayCommand]
    private async Task BrowsePgBinAsync()
    {
        var folder = await Dialogs.PickFolderAsync("选择 PostgreSQL 的 bin 目录", PgBinDirectory);
        if (folder is null) return;
        PgBinDirectory = folder;
        TryAutoDetectTools(quiet: false);
    }

    [RelayCommand]
    private void AutoDetectTools() => TryAutoDetectTools(quiet: false);

    [RelayCommand]
    private void ExpandForm() => IsExpanded = true;

    [RelayCommand]
    private void CollapseForm() => IsExpanded = false;

    [RelayCommand]
    private void Disconnect()
    {
        _session.ClearConnection();
        IsConnected = false;
        IsExpanded = true;
        ConnectionLabel = string.Empty;
        StatusText = "未连接";
        ServerText = string.Empty;
        Databases.Clear();
        VisibleDatabases.Clear();
        TotalCount = 0;
        UpdateSelection();
        _setStatus("未连接");
    }

    // ---------------------------------------------------------------- 内部
    private void TryAutoDetectTools(bool quiet)
    {
        if (PgLocator.TryLocate(out var tools, out var error, NullIfEmpty(PgBinDirectory)) && tools is not null)
        {
            ToolsText = $"pg_dump {tools.PgDumpVersion} · {tools.BinDirectory}";
            if (string.IsNullOrWhiteSpace(PgBinDirectory)) PgBinDirectory = tools.BinDirectory;
            return;
        }

        ToolsText = quiet ? "未检测到 PostgreSQL 客户端，请指定 bin 目录" : error;
        if (!quiet) _ = Dialogs.AlertAsync("找不到 PostgreSQL 客户端", error);
    }

    private PgConnectionOptions BuildConnection()
    {
        if (!int.TryParse(PortText, out var port) || port is <= 0 or > 65535)
            throw new InvalidOperationException("端口必须是 1-65535 之间的数字");
        if (string.IsNullOrWhiteSpace(Host)) throw new InvalidOperationException("请填写主机地址");
        if (string.IsNullOrWhiteSpace(User)) throw new InvalidOperationException("请填写用户名");

        return new PgConnectionOptions
        {
            Host = Host.Trim(),
            Port = port,
            User = User.Trim(),
            Password = Password,
            MaintenanceDatabase = string.IsNullOrWhiteSpace(MaintenanceDatabase) ? "postgres" : MaintenanceDatabase.Trim(),
            SslMode = SslDisplayToValue(SslMode),
        };
    }

    private void Persist()
    {
        _settings.LastConnection = new ConnectionProfile
        {
            Host = Host.Trim(),
            Port = int.TryParse(PortText, out var port) ? port : 5432,
            User = User.Trim(),
            MaintenanceDatabase = MaintenanceDatabase,
            SslMode = SslDisplayToValue(SslMode),
        };
        _settings.PgBinDirectory = NullIfEmpty(PgBinDirectory);
        _settings.Save();
    }

    private void ApplyFilter()
    {
        var keyword = (FilterText ?? string.Empty).Trim();
        var matches = string.IsNullOrEmpty(keyword)
            ? Databases
            : Databases.Where(item => item.Name.Contains(keyword, StringComparison.OrdinalIgnoreCase));

        VisibleDatabases.Clear();
        foreach (var item in matches) VisibleDatabases.Add(item);
    }

    private void SetVisibleSelection(Func<DatabaseItem, bool> predicate)
    {
        foreach (var item in VisibleDatabases.ToList()) item.IsSelected = predicate(item);
        UpdateSelection();
    }

    private void OnItemSelectionChanged(object? sender, EventArgs e) => UpdateSelection();

    private void UpdateSelection()
    {
        SelectedCount = Databases.Count(item => item.IsSelected);
        _session.SetSelection(Databases.Where(item => item.IsSelected).Select(item => item.Name));
    }

    private static string SslDisplayToValue(string? display) =>
        string.IsNullOrEmpty(display) || display == "默认" ? string.Empty : display;

    private static string? NullIfEmpty(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
