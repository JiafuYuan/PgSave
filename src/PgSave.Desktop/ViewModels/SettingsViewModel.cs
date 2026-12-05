using System.Collections.ObjectModel;
using System.Diagnostics;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PgSave.Core;
using PgSave.Core.Config;
using PgSave.Core.Postgres;
using PgSave.Desktop.Services;

namespace PgSave.Desktop.ViewModels;

/// <summary>设置页：默认目录、pg 客户端位置、默认格式/压缩、托盘行为。</summary>
public partial class SettingsViewModel : ObservableObject
{
    private readonly AppSettings _settings;
    private readonly Action _onSaved;

    public SettingsViewModel(AppSettings settings, Action onSaved)
    {
        _settings = settings;
        _onSaved = onSaved;

        _backupRoot = settings.BackupRoot;
        _pgBinDirectory = settings.PgBinDirectory ?? string.Empty;
        _selectedFormat = OptionsCatalog.TextOf(Core.Backup.BackupFormats.Parse(settings.DefaultFormat));
        _selectedCompression = settings.DefaultCompression;
        _jobsText = settings.DefaultJobs.ToString();
        _minimizeToTray = settings.MinimizeToTray;
    }

    [ObservableProperty]
    private string _backupRoot = string.Empty;

    [ObservableProperty]
    private string _pgBinDirectory = string.Empty;

    [ObservableProperty]
    private string _selectedFormat = string.Empty;

    [ObservableProperty]
    private string _selectedCompression = string.Empty;

    [ObservableProperty]
    private string _jobsText = "1";

    [ObservableProperty]
    private bool _minimizeToTray = true;

    [ObservableProperty]
    private string _statusText = string.Empty;

    public ObservableCollection<string> Formats { get; } = new(OptionsCatalog.FormatTexts);

    public ObservableCollection<string> Compressions { get; } = new(OptionsCatalog.Compressions);

    public string ConfigDirectory => AppSettings.ConfigDirectory;

    public string VersionText => $"{AppInfo.Name} v{AppInfo.Version}";

    public string RepositoryUrl => AppInfo.Repository;

    [RelayCommand]
    private void Save()
    {
        if (!int.TryParse(JobsText, out var jobs) || jobs < 1) jobs = 1;

        _settings.BackupRoot = BackupRoot?.Trim() ?? string.Empty;
        _settings.PgBinDirectory = string.IsNullOrWhiteSpace(PgBinDirectory) ? null : PgBinDirectory.Trim();
        _settings.DefaultFormat = Core.Backup.BackupFormats.ToArg(OptionsCatalog.FormatOf(SelectedFormat));
        _settings.DefaultCompression = SelectedCompression;
        _settings.DefaultJobs = jobs;
        _settings.MinimizeToTray = MinimizeToTray;
        _settings.Save();

        _onSaved();
        StatusText = "已保存";
    }

    [RelayCommand]
    private async Task BrowseBackupRootAsync()
    {
        var folder = await Dialogs.PickFolderAsync("选择默认备份目录", BackupRoot);
        if (folder is null) return;
        BackupRoot = folder;
        StatusText = "已选择目录，点「保存」生效";
    }

    [RelayCommand]
    private async Task BrowsePgBinAsync()
    {
        var folder = await Dialogs.PickFolderAsync("选择 PostgreSQL 的 bin 目录", PgBinDirectory);
        if (folder is null) return;
        PgBinDirectory = folder;
        StatusText = "已选择目录，点「保存」生效";
    }

    [RelayCommand]
    private void DetectTools()
    {
        if (PgLocator.TryLocate(out var tools, out var error, null) && tools is not null)
        {
            PgBinDirectory = tools.BinDirectory;
            StatusText = $"检测到 pg_dump {tools.PgDumpVersion}";
            return;
        }

        StatusText = error;
    }

    [RelayCommand]
    private void OpenConfigFolder() => OpenFolder(ConfigDirectory);

    [RelayCommand]
    private void OpenBackupFolder() => OpenFolder(BackupRoot);

    private void OpenFolder(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return;
        try
        {
            if (!Directory.Exists(path)) Directory.CreateDirectory(path);
            Process.Start(new ProcessStartInfo { FileName = path, UseShellExecute = true });
        }
        catch (Exception ex)
        {
            StatusText = $"打不开目录：{ex.Message}";
        }
    }
}
