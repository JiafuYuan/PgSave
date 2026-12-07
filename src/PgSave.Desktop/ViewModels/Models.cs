using Avalonia.Media;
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

    public IBrush StatusBrush => IsOk ? Brush.Parse("#0E9F6E") : Brush.Parse("#DC2626");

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

    /// <summary>状态文字用颜色区分：完成绿、失败红、进行中蓝、跳过灰。</summary>
    public IBrush StatusBrush => Status switch
    {
        "完成" => Brush.Parse("#0E9F6E"),
        "失败" or "已中止" => Brush.Parse("#DC2626"),
        "部分完成" or "已拒绝" or "校验失败" or "已阻止" => Brush.Parse("#B45309"),
        "运行中" or "还原中" or "检查中" => Brush.Parse("#1D4ED8"),
        _ => Brush.Parse("#8A94A6"),
    };

    partial void OnStatusChanged(string value) => OnPropertyChanged(nameof(StatusBrush));
}
