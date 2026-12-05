using System.Collections.ObjectModel;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PgSave.Core.Config;
using PgSave.Core.Execution;
using PgSave.Core.Manifest;
using PgSave.Core.Retention;
using PgSave.Desktop.Services;

namespace PgSave.Desktop.ViewModels;

/// <summary>
/// 备份仓库页：看清占了多少磁盘、按策略清理、手动删掉选错的备份。
/// 删除是破坏性操作，全部走二次确认；删除期间持有目录锁。
/// </summary>
public partial class RepositoryViewModel : ObservableObject
{
    private readonly AppSettings _settings;
    private readonly UiProgressSink _sink;
    private List<BackupEntry> _pendingDelete = new();

    public RepositoryViewModel(AppSettings settings, UiProgressSink sink)
    {
        _settings = settings;
        _sink = sink;

        _backupRoot = settings.BackupRoot;
        _keepLastText = settings.DefaultRetention.KeepLast.ToString();
        _keepDaysText = settings.DefaultRetention.KeepDays.ToString();
        _keepDailyText = settings.DefaultRetention.KeepDaily.ToString();
        _keepWeeklyText = settings.DefaultRetention.KeepWeekly.ToString();
        _keepMonthlyText = settings.DefaultRetention.KeepMonthly.ToString();
        _keepYearlyText = settings.DefaultRetention.KeepYearly.ToString();

        Items.CollectionChanged += (_, _) => OnPropertyChanged(nameof(HasItems));

        Dispatcher.UIThread.Post(async () => await RefreshAsync());
    }

    [ObservableProperty]
    private string _backupRoot = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanDeleteSelected))]
    private bool _isBusy;

    [ObservableProperty]
    private string _statusText = string.Empty;

    [ObservableProperty]
    private string _summaryText = "尚未加载";

    [ObservableProperty]
    private string _planText = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanDeleteSelected))]
    private int _selectedCount;

    [ObservableProperty]
    private string _keepLastText = "7";

    [ObservableProperty]
    private string _keepDaysText = "0";

    [ObservableProperty]
    private string _keepDailyText = "0";

    [ObservableProperty]
    private string _keepWeeklyText = "4";

    [ObservableProperty]
    private string _keepMonthlyText = "0";

    [ObservableProperty]
    private string _keepYearlyText = "0";

    public ObservableCollection<BackupListItem> Items { get; } = new();

    public bool HasItems => Items.Count > 0;

    public bool CanDeleteSelected => !IsBusy && SelectedCount > 0;

    [RelayCommand]
    private async Task RefreshAsync()
    {
        if (IsBusy) return;
        var root = BackupRoot?.Trim();
        if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root))
        {
            Items.Clear();
            SummaryText = "备份目录不存在";
            PlanText = string.Empty;
            _pendingDelete.Clear();
            return;
        }

        IsBusy = true;
        try
        {
            var repository = new BackupRepository(root);
            var entries = await Task.Run(() => repository.LoadAll());

            foreach (var item in Items) item.PropertyChanged -= OnItemChanged;
            Items.Clear();
            foreach (var entry in entries)
            {
                var item = new BackupListItem(entry, entry.Database);
                item.PropertyChanged += OnItemChanged;
                Items.Add(item);
            }

            UpdateSummary(entries);
            PlanText = string.Empty;
            _pendingDelete.Clear();
            UpdateSelectedCount();

            StatusText = entries.Count == 0 ? "该目录下还没有备份" : $"已加载 {entries.Count} 份备份";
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
    private void SelectAll()
    {
        foreach (var item in Items) item.IsSelected = true;
        UpdateSelectedCount();
    }

    [RelayCommand]
    private void ClearSelection()
    {
        foreach (var item in Items) item.IsSelected = false;
        UpdateSelectedCount();
    }

    /// <summary>按当前输入的策略算出「会删哪些」，只预览、不动文件。</summary>
    [RelayCommand]
    private async Task PreviewAsync()
    {
        if (IsBusy) return;
        if (!TryBuildPolicy(out var policy, out var error))
        {
            StatusText = error;
            return;
        }

        IsBusy = true;
        try
        {
            var entries = Items.Select(item => item.Entry).ToList();
            var outcome = await Task.Run(() => BuildPlan(entries, policy));
            _pendingDelete = outcome.ToDelete;

            if (outcome.ToDelete.Count == 0)
            {
                PlanText = $"按「{policy.Describe()}」没有需要删除的备份，当前 {outcome.KeepCount} 份都在保留范围内";
            }
            else
            {
                PlanText = $"按「{policy.Describe()}」将删除 {outcome.ToDelete.Count} 份，" +
                           $"释放 {BackupEntry.FormatSize(outcome.Bytes)}，保留 {outcome.KeepCount} 份";
            }

            StatusText = "预览完成，点击「执行清理」才会真正删除";
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private async Task ApplyAsync()
    {
        if (IsBusy) return;

        if (_pendingDelete.Count == 0)
        {
            await PreviewAsync();
            if (_pendingDelete.Count == 0)
            {
                StatusText = "没有需要删除的备份";
                return;
            }
        }

        var bytes = _pendingDelete.Sum(entry => entry.SizeBytes);
        var confirmed = await Dialogs.ConfirmAsync(
            "清理旧备份",
            $"将永久删除 {_pendingDelete.Count} 份备份（{BackupEntry.FormatSize(bytes)}），此操作不可撤销。",
            "删除", "取消", danger: true);
        if (!confirmed) return;

        await DeleteEntriesAsync(_pendingDelete, "清理完成");
        await RefreshAsync();
    }

    [RelayCommand]
    private async Task DeleteSelectedAsync()
    {
        if (!CanDeleteSelected) return;
        var selected = Items.Where(item => item.IsSelected).Select(item => item.Entry).ToList();
        if (selected.Count == 0) return;

        var bytes = selected.Sum(entry => entry.SizeBytes);
        var confirmed = await Dialogs.ConfirmAsync(
            "删除选中的备份",
            $"将永久删除 {selected.Count} 份备份（{BackupEntry.FormatSize(bytes)}）。\n" +
            string.Join("\n", selected.Take(6).Select(entry => "· " + entry.Display + "  " + entry.TimestampLocal)) +
            (selected.Count > 6 ? "\n…" : string.Empty),
            "删除", "取消", danger: true);
        if (!confirmed) return;

        await DeleteEntriesAsync(selected, "删除完成");
        await RefreshAsync();
    }

    [RelayCommand]
    private void OpenRoot()
    {
        var path = BackupRoot;
        if (string.IsNullOrWhiteSpace(path) || !Directory.Exists(path)) return;
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = path,
                UseShellExecute = true,
            });
        }
        catch (Exception)
        {
            // 打不开文件管理器时忽略
        }
    }

    // ---------------------------------------------------------------- 内部
    private async Task DeleteEntriesAsync(IReadOnlyList<BackupEntry> entries, string doneText)
    {
        if (entries.Count == 0) return;

        IsBusy = true;
        FileLock? gate = null;
        try
        {
            gate = await Task.Run(() => new FileLock(FileLock.PathFor(BackupRoot), "prune").Acquire());
            var (deleted, freed) = await Task.Run(() => new RetentionService().Apply(entries, _sink));
            StatusText = $"{doneText}：删除 {deleted} 份，释放 {BackupEntry.FormatSize(freed)}";
            _pendingDelete.Clear();
            PlanText = string.Empty;
        }
        catch (LockException ex)
        {
            StatusText = "备份目录正被占用，已取消删除";
            await Dialogs.AlertAsync("备份目录被占用", ex.Message);
        }
        catch (Exception ex)
        {
            StatusText = $"删除失败：{ex.Message}";
        }
        finally
        {
            gate?.Dispose();
            IsBusy = false;
        }
    }

    private sealed record PlanOutcome(int KeepCount, List<BackupEntry> ToDelete, long Bytes);

    /// <summary>按库分别套用策略（业务库的备份不该被另一个库的数量挤掉）。</summary>
    private static PlanOutcome BuildPlan(List<BackupEntry> entries, RetentionPolicy policy)
    {
        var toDelete = new List<BackupEntry>();
        long bytes = 0;
        var keepCount = 0;
        foreach (var group in entries.GroupBy(entry => entry.Database))
        {
            var plan = RetentionPlanner.Plan(group, policy);
            keepCount += plan.KeepCount;
            toDelete.AddRange(plan.ToDelete);
            bytes += plan.DeleteBytes;
        }

        return new PlanOutcome(keepCount, toDelete, bytes);
    }

    private bool TryBuildPolicy(out RetentionPolicy policy, out string error)
    {
        policy = new RetentionPolicy();
        error = string.Empty;

        if (!TryParse(KeepLastText, out var keepLast, 0)) { error = "「最近 N 份」必须是非负整数"; return false; }
        if (!TryParse(KeepDaysText, out var keepDays, 0)) { error = "「天数窗口」必须是非负整数"; return false; }
        if (!TryParse(KeepDailyText, out var keepDaily, 0)) { error = "「按天」必须是非负整数"; return false; }
        if (!TryParse(KeepWeeklyText, out var keepWeekly, 0)) { error = "「按周」必须是非负整数"; return false; }
        if (!TryParse(KeepMonthlyText, out var keepMonthly, 0)) { error = "「按月」必须是非负整数"; return false; }
        if (!TryParse(KeepYearlyText, out var keepYearly, 0)) { error = "「按年」必须是非负整数"; return false; }

        policy = new RetentionPolicy
        {
            KeepLast = keepLast,
            KeepDays = keepDays,
            KeepDaily = keepDaily,
            KeepWeekly = keepWeekly,
            KeepMonthly = keepMonthly,
            KeepYearly = keepYearly,
        };

        if (policy.IsEmpty)
        {
            error = "策略全为 0，什么都不会删；至少给一项非零值";
            return false;
        }

        _settings.DefaultRetention = RetentionPolicySettings.FromPolicy(policy);
        _settings.Save();
        return true;
    }

    private static bool TryParse(string text, out int value, int minimum) =>
        int.TryParse((text ?? string.Empty).Trim(), out value) && value >= minimum;

    private void UpdateSummary(IReadOnlyList<BackupEntry> entries)
    {
        if (entries.Count == 0)
        {
            SummaryText = "共 0 份备份";
            return;
        }

        var total = entries.Sum(entry => entry.SizeBytes);
        var perDatabase = entries
            .GroupBy(entry => entry.Database)
            .OrderByDescending(group => group.Sum(entry => entry.SizeBytes))
            .Select(group => $"{group.Key} {group.Count()} 份 · {BackupEntry.FormatSize(group.Sum(entry => entry.SizeBytes))}");

        SummaryText = $"共 {entries.Count} 份，合计 {BackupEntry.FormatSize(total)}　|　" + string.Join("；", perDatabase);
    }

    private void OnItemChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(BackupListItem.IsSelected)) UpdateSelectedCount();
    }

    private void UpdateSelectedCount() => SelectedCount = Items.Count(item => item.IsSelected);
}
