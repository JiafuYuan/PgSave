using System.Globalization;
using PgSave.Core.Backup;
using PgSave.Core.Config;
using PgSave.Core.Execution;
using PgSave.Core.Postgres;
using PgSave.Core.Scheduling;
using PgSave.Core.Manifest;

namespace PgSave.Core.Retention;

/// <summary>按策略真正删除备份目录（界面与调度器共用）。</summary>
public sealed class RetentionService
{
    public RetentionPlanResult Plan(BackupRepository repository, RetentionPolicy policy, string? database = null) =>
        RetentionPlanner.Plan(repository.LoadAll(database), policy);

    public (int Deleted, long FreedBytes) Apply(
        IReadOnlyList<BackupEntry> entries,
        IProgressSink sink)
    {
        var deleted = 0;
        long freed = 0;
        foreach (var entry in entries)
        {
            try
            {
                Directory.Delete(entry.DirectoryPath, recursive: true);
                deleted++;
                freed += entry.SizeBytes;
                sink.Log(Execution.LogLevel.Debug, $"已删除 {entry.Display}（{entry.SizeText}）");
                RemoveEmptyParent(entry.DirectoryPath);
            }
            catch (Exception ex)
            {
                sink.Log(Execution.LogLevel.Warn, $"删除失败 {entry.DirectoryPath}：{ex.Message}");
            }
        }

        if (deleted > 0)
            sink.Log(Execution.LogLevel.Info, $"清理完成：删除 {deleted} 份，释放 {BackupEntry.FormatSize(freed)}");

        return (deleted, freed);
    }

    private static void RemoveEmptyParent(string directory)
    {
        try
        {
            var parent = Path.GetDirectoryName(directory);
            if (parent != null && Directory.Exists(parent) && !Directory.EnumerateFileSystemEntries(parent).Any())
                Directory.Delete(parent);
        }
        catch (Exception)
        {
            // 目录非空或权限不足，忽略
        }
    }
}

/// <summary>定时任务的执行体：备份 → 按策略清理 → 记录结果。</summary>
public sealed class ScheduleRunner
{
    private readonly PgToolset _tools;
    private readonly IProgressSink _sink;

    public ScheduleRunner(PgToolset tools, IProgressSink? sink = null)
    {
        _tools = tools;
        _sink = sink ?? Execution.NullProgressSink.Instance;
    }

    public async Task<BackupOutcome> RunAsync(
        ScheduleDefinition definition,
        AppSettings settings,
        Postgres.PgConnectionOptions connection,
        CancellationToken cancellationToken = default)
    {
        var root = string.IsNullOrWhiteSpace(definition.OutputRoot) ? settings.BackupRoot : definition.OutputRoot!;
        var request = new Backup.BackupRequest
        {
            Connection = connection,
            Databases = definition.Databases.ToList(),
            OutputRoot = root,
            Format = Backup.BackupFormats.Parse(definition.Format),
            Compression = definition.Compression,
            PlainCompression = definition.PlainCompression,
            Jobs = definition.Jobs,
        };

        _sink.Status($"定时任务「{definition.Name}」开始备份 {string.Join(", ", definition.Databases)}");
        var service = new Backup.BackupService(_tools, _sink);
        var outcome = await service.RunAsync(request, cancellationToken);

        if (!outcome.AllOk)
        {
            definition.LastRunAt = DateTimeOffset.UtcNow.ToString("o", CultureInfo.InvariantCulture);
            definition.LastResult = $"失败 {outcome.Results.Count(result => result.Error is not null)} 个";
            settings.Save();
            return outcome;
        }

        var policy = definition.Retention.ToPolicy();
        if (!policy.IsEmpty)
        {
            var repository = new BackupRepository(root);
            foreach (var database in definition.Databases.Distinct())
            {
                var repo = new BackupRepository(root);
                var dbBackups = repo.LoadAll(database);
                var plan = RetentionPlanner.Plan(dbBackups, policy);
                if (plan.ToDelete.Count > 0)
                {
                    new RetentionService().Apply(plan.ToDelete, _sink);
                }
            }

            _ = repository;
        }

        definition.LastRunAt = DateTimeOffset.UtcNow.ToString("o", CultureInfo.InvariantCulture);
        definition.LastResult = $"成功 {outcome.OkCount} 个，{BackupEntry.FormatSize(outcome.TotalSize)}";
        settings.Save();
        return outcome;
    }
}
