using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PgSave.Core.Config;
using PgSave.Core.Manifest;
using PgSave.Core.Postgres;
using PgSave.Core.Restore;
using PgSave.Desktop.Services;

namespace PgSave.Desktop.ViewModels;

/// <summary>还原页：勾选备份包 → 映射目标库 → 还原（带校验与危险操作确认）。</summary>
public partial class RestoreViewModel : ObservableObject
{
    private readonly AppSession _session;
    private readonly AppSettings _settings;
    private readonly UiProgressSink _sink;
    private CancellationTokenSource? _cts;
    private JobItem? _activeJob;

    public RestoreViewModel(AppSession session, AppSettings settings, UiProgressSink sink)
    {
        _session = session;
        _settings = settings;
        _sink = sink;
        _backupRoot = settings.BackupRoot;
        _targetPortText = settings.LastConnection.Port.ToString();
        _targetUser = settings.LastConnection.User;

        _session.ConnectionChanged += (_, _) => OnPropertyChanged(nameof(CanRestore));

        Jobs.CollectionChanged += (_, _) => OnPropertyChanged(nameof(HasJobs));

        // 打开应用时就加载已有备份，少一次点击
        Avalonia.Threading.Dispatcher.UIThread.Post(async () => await RefreshAsync());
    }

    // ---------------------------------------------------------------- 备份源
    [ObservableProperty]
    private string _backupRoot = string.Empty;

    [ObservableProperty]
    private bool _isBusy;

    [ObservableProperty]
    private string _statusText = "选择要还原的备份";

    [ObservableProperty]
    private int _selectedBackupCount;

    public ObservableCollection<BackupListItem> Backups { get; } = new();

    // ---------------------------------------------------------------- 目标
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsCustomTarget))]
    private string _selectedTargetMode = "当前连接";

    [ObservableProperty]
    private string _targetHost = "127.0.0.1";

    [ObservableProperty]
    private string _targetPortText = "5432";

    [ObservableProperty]
    private string _targetUser = "postgres";

    [ObservableProperty]
    private string _targetPassword = string.Empty;

    [ObservableProperty]
    private string _targetSuffix = "_restore";

    // ---------------------------------------------------------------- 选项
    [ObservableProperty]
    private bool _clean;

    [ObservableProperty]
    private bool _dropDatabase;

    [ObservableProperty]
    private bool _noOwner = true;

    [ObservableProperty]
    private bool _noPrivileges = true;

    [ObservableProperty]
    private bool _skipVerify;

    [ObservableProperty]
    private string _jobsText = "1";

    public ObservableCollection<JobItem> Jobs { get; } = new();

    public ObservableCollection<string> TargetModes { get; } = new() { "当前连接", "指定服务器" };

    public bool IsCustomTarget => SelectedTargetMode == "指定服务器";

    public bool CanRestore => !IsBusy && SelectedBackupCount > 0;

    public bool CanCancel => IsBusy;

    public bool HasBackups => Backups.Count > 0;

    public bool HasJobs => Jobs.Count > 0;

    // ---------------------------------------------------------------- 命令
    [RelayCommand]
    private async Task RefreshAsync()
    {
        if (IsBusy) return;
        var root = BackupRoot?.Trim();
        if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root))
        {
            StatusText = "备份目录不存在";
            Backups.Clear();
            OnPropertyChanged(nameof(HasBackups));
            return;
        }

        IsBusy = true;
        try
        {
            var repository = new BackupRepository(root);
            var entries = await Task.Run(() => repository.LoadAll());
            var previous = Backups.Where(item => item.IsSelected).Select(item => item.Id).ToHashSet(StringComparer.Ordinal);

            // 先解绑旧行，避免反复刷新时事件订阅把旧对象留在内存里
            foreach (var item in Backups) item.PropertyChanged -= OnBackupItemChanged;
            Backups.Clear();
            foreach (var entry in entries)
            {
                var item = new BackupListItem(entry, entry.Database + TargetSuffix)
                {
                    IsSelected = previous.Contains(entry.Id),
                };
                item.PropertyChanged += OnBackupItemChanged;
                Backups.Add(item);
            }

            OnPropertyChanged(nameof(HasBackups));
            UpdateSelectedCount();
            StatusText = entries.Count == 0
                ? "该目录下还没有备份"
                : $"共 {entries.Count} 份备份";
        }
        catch (Exception ex)
        {
            StatusText = ex.Message;
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private void SelectAll()
    {
        foreach (var item in Backups) item.IsSelected = true;
        UpdateSelectedCount();
    }

    [RelayCommand]
    private void ClearSelection()
    {
        foreach (var item in Backups) item.IsSelected = false;
        UpdateSelectedCount();
    }

    [RelayCommand]
    private void ApplySuffix()
    {
        foreach (var item in Backups) item.TargetDatabase = item.Database + TargetSuffix;
    }

    [RelayCommand]
    private async Task BrowseRootAsync()
    {
        var folder = await Dialogs.PickFolderAsync("选择备份目录", BackupRoot);
        if (folder is null) return;
        BackupRoot = folder;
        _settings.BackupRoot = folder;
        _settings.Save();
        await RefreshAsync();
    }

    [RelayCommand]
    private async Task StartRestoreAsync()
    {
        if (!CanRestore)
        {
            await Dialogs.AlertAsync("无法开始", "请先勾选要还原的备份");
            return;
        }

        PgConnectionOptions connection;
        try
        {
            connection = BuildTargetConnection();
        }
        catch (Exception ex)
        {
            await Dialogs.AlertAsync("目标服务器参数有误", ex.Message);
            return;
        }

        var tools = _session.Tools;
        if (tools is null)
        {
            await Dialogs.AlertAsync("无法开始", "请先在「连接与数据库」页连接服务器（用于获取 pg 工具）");
            return;
        }

        if (!int.TryParse(JobsText, out var jobs) || jobs < 1) jobs = 1;

        IsBusy = true;
        Jobs.Clear();
        OnPropertyChanged(nameof(HasJobs));
        _cts = new CancellationTokenSource();
        var okCount = 0;
        var failedCount = 0;
        var startedAt = DateTimeOffset.Now;

        _sink.ProgressHandler = (_, bytes, elapsed) =>
        {
            if (_activeJob is null) return;
            _activeJob.ProgressText = bytes > 0
                ? $"{BackupEntry.FormatSize(bytes)} · {elapsed.TotalSeconds:F0}s"
                : $"{elapsed.TotalSeconds:F0}s";
        };

        try
        {
            var selected = Backups.Where(item => item.IsSelected).ToList();
            foreach (var item in selected)
            {
                if (_cts.IsCancellationRequested) break;

                var job = new JobItem($"{item.Database} → {item.TargetDatabase}", item.TimeText)
                {
                    Status = "检查中",
                    IsRunning = true,
                };
                Jobs.Add(job);
                _activeJob = job;

                var request = new RestoreRequest
                {
                    Backup = item.Entry,
                    Connection = connection,
                    TargetDatabase = string.IsNullOrWhiteSpace(item.TargetDatabase) ? item.Database : item.TargetDatabase.Trim(),
                    Clean = Clean,
                    DropDatabaseFirst = DropDatabase,
                    NoOwner = NoOwner,
                    NoPrivileges = NoPrivileges,
                    SkipVerify = SkipVerify,
                    Jobs = jobs,
                };

                var service = new RestoreService(tools, _sink);
                try
                {
                    var preflight = await Task.Run(() => service.PreflightAsync(request, _cts.Token));

                    if (preflight.VersionBlocked)
                    {
                        job.Status = "已阻止";
                        job.Message = preflight.BlockReason ?? "客户端版本不足";
                        failedCount++;
                        continue;
                    }

                    if (!preflight.ChecksumOk)
                    {
                        job.Status = "校验失败";
                        job.Message = preflight.ChecksumMessage ?? "备份已损坏";
                        failedCount++;
                        continue;
                    }

                    if (preflight.NeedsOverwriteConfirmation)
                    {
                        var proceed = await Dialogs.ConfirmAsync(
                            "目标库非空",
                            $"目标库 {request.TargetDatabase} 已存在且有 {preflight.Relations} 个对象。\n" +
                            "继续将尝试覆盖写入，可能产生对象冲突。建议改用「先清理」或「重建数据库」。\n\n确定继续？",
                            "继续还原", "取消", danger: true);
                        if (!proceed)
                        {
                            job.Status = "已跳过";
                            failedCount++;
                            continue;
                        }

                        request.AllowOverwrite = true;
                    }

                    if (DropDatabase)
                    {
                        var proceed = await Dialogs.ConfirmAsync(
                            "重建数据库",
                            $"将删除并重建数据库 {request.TargetDatabase}（{connection.Label}），\n" +
                            "现有连接会被强制断开。此操作不可撤销。",
                            "删除并重建", "取消", danger: true);
                        if (!proceed)
                        {
                            job.Status = "已跳过";
                            failedCount++;
                            continue;
                        }
                    }

                    request.KnownPreflight = preflight;
                    job.Status = "还原中";
                    var result = await Task.Run(() => service.ExecuteAsync(request, _cts.Token));

                    job.Status = result.Ok ? "完成" : "部分完成";
                    job.DurationText = $"{result.DurationSeconds:F1}s";
                    job.Message = result.Error ?? (result.Warnings > 0 ? $"{result.Warnings} 条警告" : string.Empty);
                    if (result.Ok) okCount++;
                    else failedCount++;
                }
                catch (OperationCanceledException)
                {
                    job.Status = "已取消";
                    break;
                }
                catch (SafetyException ex)
                {
                    job.Status = "已拒绝";
                    job.Message = ex.Message;
                    failedCount++;
                }
                catch (Exception ex)
                {
                    job.Status = "失败";
                    job.Message = ex.Message;
                    failedCount++;
                }
                finally
                {
                    job.IsRunning = false;
                    job.ProgressText = string.Empty;
                    _activeJob = null;
                }
            }
        }
        finally
        {
            _sink.ProgressHandler = null;
            IsBusy = false;
            _cts?.Dispose();
            _cts = null;
            StatusText = $"还原完成 {okCount} 个，未完成 {failedCount} 个，" +
                         $"耗时 {(DateTimeOffset.Now - startedAt).TotalSeconds:F0}s";
            OnPropertyChanged(nameof(CanRestore));
            OnPropertyChanged(nameof(CanCancel));
        }
    }

    [RelayCommand]
    private void Cancel() => _cts?.Cancel();

    // ---------------------------------------------------------------- 内部
    private PgConnectionOptions BuildTargetConnection()
    {
        if (!IsCustomTarget)
        {
            if (_session.Connection is null) throw new InvalidOperationException("当前尚未连接服务器");
            var clone = _session.Connection.Clone();
            if (clone.MaintenanceDatabase.Length == 0) clone.MaintenanceDatabase = "postgres";
            return clone;
        }

        if (!int.TryParse(TargetPortText, out var port) || port is <= 0 or > 65535)
            throw new InvalidOperationException("端口必须是 1-65535 之间的数字");

        return new PgConnectionOptions
        {
            Host = string.IsNullOrWhiteSpace(TargetHost) ? "127.0.0.1" : TargetHost.Trim(),
            Port = port,
            User = string.IsNullOrWhiteSpace(TargetUser) ? "postgres" : TargetUser.Trim(),
            Password = TargetPassword,
            MaintenanceDatabase = "postgres",
        };
    }

    private void UpdateSelectedCount()
    {
        SelectedBackupCount = Backups.Count(item => item.IsSelected);
        OnPropertyChanged(nameof(CanRestore));
    }

    partial void OnSelectedBackupCountChanged(int value) => OnPropertyChanged(nameof(CanRestore));

    private void OnBackupItemChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(BackupListItem.IsSelected)) UpdateSelectedCount();
    }
}
