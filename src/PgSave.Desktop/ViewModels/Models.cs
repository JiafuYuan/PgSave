using CommunityToolkit.Mvvm.ComponentModel;
using PgSave.Core.Manifest;
using PgSave.Core.Postgres;

namespace PgSave.Desktop.ViewModels;

/// <summary>数据库列表的一行（带勾选状态）。</summary>
public partial class DatabaseItem : ObservableObject
{
    public DatabaseItem(DatabaseInfo info) => Info = info;

    public DatabaseInfo Info { get; }

    public string Name => Info.Name;

    public string SizeText => BackupEntry.FormatSize(Info.SizeBytes);

    public string Owner => Info.Owner;

    public string Encoding => Info.Encoding;

    public bool AllowConnect => Info.AllowConnect;

    [ObservableProperty]
    private bool _isSelected;

    public event EventHandler? SelectionChanged;

    partial void OnIsSelectedChanged(bool value) => SelectionChanged?.Invoke(this, EventArgs.Empty);
}

/// <summary>备份仓库里的一行（带勾选与目标库名）。</summary>
public partial class BackupListItem : ObservableObject
{
    public BackupListItem(BackupEntry entry, string targetDatabase)
    {
        Entry = entry;
        _targetDatabase = targetDatabase;
    }

    public BackupEntry Entry { get; }

    public string Database => Entry.Database;

    public string Id => Entry.Id;

    public string TimeText => Entry.TimestampLocal;

    public string Format => Entry.Format;

    public string SizeText => Entry.SizeText;

    public string StatusText => Entry.StatusText;

    public string ChecksumText => Entry.ChecksumStatusText;

    public bool IsOk => Entry.IsOk;

    public string Path => Entry.DirectoryPath;

    [ObservableProperty]
    private bool _isSelected;

    [ObservableProperty]
    private string _targetDatabase;
}

/// <summary>任务队列的一行：备份 / 还原共用。</summary>
public partial class JobItem : ObservableObject
{
    public JobItem(string name, string subtitle = "")
    {
        Name = name;
        Subtitle = subtitle;
    }

    public string Name { get; }

    public string Subtitle { get; }

    [ObservableProperty]
    private string _status = "等待";

    [ObservableProperty]
    private bool _isRunning;

    [ObservableProperty]
    private string _sizeText = "-";

    [ObservableProperty]
    private string _durationText = "-";

    [ObservableProperty]
    private string _progressText = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasMessage))]
    private string _message = string.Empty;

    public bool HasMessage => !string.IsNullOrEmpty(Message);
}
