using System.Collections.ObjectModel;
using System.Diagnostics;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PgSave.Core.Backup;
using PgSave.Core.Config;
using PgSave.Core.Execution;
using PgSave.Core.Manifest;
using PgSave.Desktop.Services;

namespace PgSave.Desktop.ViewModels;

/// <summary>备份页：继承勾选结果，选格式/压缩/目录，逐库执行并显示进度。</summary>
public partial class BackupViewModel : ObservableObject
{
    private static readonly (string Text, BackupFormat Format)[] FormatOptions =
    {
        ("custom（单文件归档，推荐）", BackupFormat.Custom),
        ("directory（目录，可并行）", BackupFormat.Directory),
        ("plain（纯 SQL 文本）", BackupFormat.Plain),
        ("tar（归档）", BackupFormat.Tar),
    };

    private readonly AppSession _session;
    private readonly AppSettings _settings;
    private readonly UiProgressSink _sink;
    private CancellationTokenSource? _cts;
    private JobItem? _activeJob;

    public BackupViewModel(AppSession session, AppSettings settings, UiProgressSink sink)
    {
        _session = session;
        _settings = settings;
        _sink = sink;

        _backupRoot = settings.BackupRoot;
        _selectedCompression = settings.DefaultCompression;
        _selectedPlainCompression = settings.DefaultPlainCompression;
        _jobsText = settings.DefaultJobs.ToString();

        // 任务增删都要通知空状态，否则「还没有任务」的提示会一直挂在列表下面
        Jobs.CollectionChanged += (_, _) => OnPropertyChanged(nameof(HasJobs));

        _session.SelectionChanged += (_, _) =>
        {
            OnPropertyChanged(nameof(DatabasesText));
            OnPropertyChanged(nameof(HasSelection));
            OnPropertyChanged(nameof(CanStart));
            OnPropertyChanged(nameof(DatabaseCount));
        };
    }

    // ---------------------------------------------------------------- 选项
    [ObservableProperty]
    private string _backupRoot = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsDirectoryFormat))]
    [NotifyPropertyChangedFor(nameof(IsPlainFormat))]
    private string _selectedFormat = FormatOptions[0].Text;

    [ObservableProperty]
    private string _selectedCompression = "zstd:3";

    [ObservableProperty]
    private string _selectedPlainCompression = "gzip";

    [ObservableProperty]
    private string _jobsText = "1";

    [ObservableProperty]
    private string _excludeTables = string.Empty;

    // ---------------------------------------------------------------- 状态
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanStart))]
    [NotifyPropertyChangedFor(nameof(CanCancel))]
    private bool _isBusy;

    [ObservableProperty]
    private string _statusText = string.Empty;

    public ObservableCollection<JobItem> Jobs { get; } = new();

    public ObservableCollection<string> Formats { get; } = new(FormatOptions.Select(option => option.Text));

    public ObservableCollection<string> Compressions { get; } = new()
    {
        "zstd:3", "zstd:1", "zstd:6", "gzip:6", "gzip:9", "lz4:1", "none",
    };

    public ObservableCollection<string> PlainCompressions { get; } = new() { "gzip", "zstd", "none" };

    public string DatabasesText => _session.SelectedSummary;

    public int DatabaseCount => _session.SelectedDatabases.Count;

    public bool HasSelection => DatabaseCount > 0;

    public bool IsDirectoryFormat => SelectedFormat == FormatOptions[1].Text;

    public bool IsPlainFormat => SelectedFormat == FormatOptions[2].Text;

    public bool CanStart => !IsBusy && HasSelection && _session.IsReady;

    public bool CanCancel => IsBusy;

    public bool HasJobs => Jobs.Count > 0;

    // ---------------------------------------------------------------- 命令
    [RelayCommand]
    private async Task StartBackupAsync()
    {
        if (!CanStart)
        {
            await Dialogs.AlertAsync("无法开始", _session.IsReady ? "请先勾选要备份的数据库" : "请先在「连接与数据库」页连接服务器");
            return;
        }

        if (!int.TryParse(JobsText, out var jobs) || jobs < 1) jobs = 1;
        var format = FormatOptions.First(option => option.Text == SelectedFormat).Format;
        var excludes = SplitLines(ExcludeTables);

        if (string.IsNullOrWhiteSpace(BackupRoot))
        {
            await Dialogs.AlertAsync("无法开始", "请选择备份输出目录");
            return;
        }

        IsBusy = true;
        Jobs.Clear();
        _cts = new CancellationTokenSource();
        var startedAt = DateTimeOffset.Now;
        var okCount = 0;
        var failedCount = 0;

        _sink.ProgressHandler = (_, bytes, elapsed) =>
        {
            if (_activeJob is null) return;
            _activeJob.ProgressText = bytes > 0
                ? $"{BackupEntry.FormatSize(bytes)} · {elapsed.TotalSeconds:F0}s"
                : $"{elapsed.TotalSeconds:F0}s";
        };

        try
        {
            var service = new BackupService(_session.Tools!, _sink);

            foreach (var database in _session.SelectedDatabases.ToList())
            {
                if (_cts.IsCancellationRequested) break;

                var job = new JobItem(database) { Status = "运行中", IsRunning = true };
                Jobs.Add(job);
                _activeJob = job;

                var request = new BackupRequest
                {
                    Connection = _session.Connection!,
                    Databases = new[] { database },
                    OutputRoot = BackupRoot.Trim(),
                    Format = format,
                    Compression = SelectedCompression,
                    PlainCompression = SelectedPlainCompression,
                    Jobs = jobs,
                    ExcludeTables = excludes,
                };

                try
                {
                    var outcome = await Task.Run(() => service.RunAsync(request, _cts.Token));
                    var result = outcome.Results.FirstOrDefault();
                    if (result is null)
                    {
                        job.Status = "失败";
                        job.Message = "未返回结果";
                        failedCount++;
                    }
                    else if (result.Error is null)
                    {
                        job.Status = "完成";
                        job.SizeText = BackupEntry.FormatSize(result.SizeBytes);
                        job.DurationText = $"{result.DurationSeconds:F1}s";
                        okCount++;
                    }
                    else
                    {
                        job.Status = "失败";
                        job.Message = result.Error;
                        failedCount++;
                    }
                }
                catch (OperationCanceledException)
                {
                    job.Status = "已取消";
                    break;
                }
                catch (LockException ex)
                {
                    job.Status = "已中止";
                    job.Message = ex.Message;
                    failedCount++;
                    await Dialogs.AlertAsync("备份目录被占用", ex.Message);
                    break;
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
            var elapsed = (DateTimeOffset.Now - startedAt).TotalSeconds;
            StatusText = $"完成 {okCount} 个，失败 {failedCount} 个，耗时 {elapsed:F0}s";
            OnPropertyChanged(nameof(CanStart));
            OnPropertyChanged(nameof(CanCancel));
        }
    }

    [RelayCommand]
    private void Cancel() => _cts?.Cancel();

    [RelayCommand]
    private async Task BrowseRootAsync()
    {
        var folder = await Dialogs.PickFolderAsync("选择备份输出目录", BackupRoot);
        if (folder is null) return;
        BackupRoot = folder;
        _settings.BackupRoot = folder;
        _settings.Save();
    }

    [RelayCommand]
    private void OpenRoot()
    {
        var path = BackupRoot;
        if (string.IsNullOrWhiteSpace(path) || !Directory.Exists(path)) return;
        try
        {
            Process.Start(new ProcessStartInfo { FileName = path, UseShellExecute = true });
        }
        catch (Exception)
        {
            // 打不开资源管理器时忽略
        }
    }

    private static List<string> SplitLines(string text) => text
        .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
        .Where(line => !line.StartsWith('#'))
        .ToList();
}
