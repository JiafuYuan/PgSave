using PgSave.Core.Backup;
using PgSave.Core.Manifest;
using PgSave.Core.Postgres;

namespace PgSave.Core.Restore;

public class RestoreException : Exception
{
    public RestoreException(string message, string? detail = null) : base(message) => Detail = detail;

    public string? Detail { get; }
}

/// <summary>目标库非空且未确认时抛出，界面据此弹确认框。</summary>
public sealed class SafetyException : RestoreException
{
    public SafetyException(string message) : base(message) { }
}

public sealed class RestoreRequest
{
    public BackupEntry Backup { get; set; } = null!;

    public PgConnectionOptions Connection { get; set; } = new();

    public string TargetDatabase { get; set; } = string.Empty;

    public bool Clean { get; set; }

    public bool DropDatabaseFirst { get; set; }

    public bool CreateIfMissing { get; set; } = true;

    public bool NoOwner { get; set; } = true;

    public bool NoPrivileges { get; set; } = true;

    public int Jobs { get; set; } = 1;

    public bool SchemaOnly { get; set; }

    public bool DataOnly { get; set; }

    public bool ExitOnError { get; set; }

    public bool SingleTransaction { get; set; }

    public bool SkipVerify { get; set; }

    /// <summary>用户已经明确接受覆盖风险（对应 --yes）。</summary>
    public bool AllowOverwrite { get; set; }

    public IReadOnlyList<string> Tables { get; set; } = Array.Empty<string>();

    /// <summary>界面已经跑过 preflight 时传入，避免重复计算 SHA-256。</summary>
    public RestorePreflight? KnownPreflight { get; set; }
}

public sealed record RestorePlan(
    string Mode,
    IReadOnlyList<string> Argv,
    string? StdinPath,
    string? Decompress,
    IReadOnlyList<string> Notes);

public sealed record RestorePreflight(
    bool Exists,
    int Relations,
    int RequiredMajor,
    int ClientMajor,
    int TargetServerMajor,
    bool VersionBlocked,
    string? BlockReason,
    long SizeBytes,
    bool ChecksumOk,
    string? ChecksumMessage,
    bool NeedsOverwriteConfirmation);

public sealed record RestoreResult(
    bool Ok,
    string Database,
    string BackupId,
    int Errors,
    int Warnings,
    double DurationSeconds,
    string? Error);

/// <summary>还原命令构建：归档走 pg_restore，plain 走 psql 回放。</summary>
public static class RestorePlanner
{
    private static readonly string[] ArchiveFormats = ["custom", "directory", "tar"];

    public static bool IsArchive(BackupEntry backup) =>
        ArchiveFormats.Contains(backup.Format, StringComparer.OrdinalIgnoreCase);

    public static RestorePlan Build(RestoreRequest request, PgToolset tools)
    {
        var backup = request.Backup;
        var dataPath = backup.DataPath;
        if (dataPath is null || (!File.Exists(dataPath) && !Directory.Exists(dataPath)))
            throw new RestoreException($"备份数据缺失：{backup.DirectoryPath}");

        var notes = new List<string>();

        if (IsArchive(backup))
        {
            var argv = new List<string> { tools.PgRestore };
            argv.AddRange(request.Connection.BuildArguments(request.TargetDatabase));

            if (request.Clean) argv.AddRange(["--clean", "--if-exists"]);
            if (request.NoOwner) argv.Add("--no-owner");
            if (request.NoPrivileges) argv.Add("--no-privileges");

            if (request.Jobs > 1)
            {
                if (backup.Format.Equals("directory", StringComparison.OrdinalIgnoreCase))
                {
                    argv.AddRange(["--jobs", request.Jobs.ToString()]);
                }
                else
                {
                    notes.Add("并行还原（--jobs）仅支持 directory 格式，已忽略");
                }
            }

            if (request.SchemaOnly) argv.Add("--schema-only");
            if (request.DataOnly) argv.Add("--data-only");
            if (request.ExitOnError) argv.Add("--exit-on-error");

            if (request.SingleTransaction)
            {
                if (request.Jobs > 1 && backup.Format.Equals("directory", StringComparison.OrdinalIgnoreCase))
                    notes.Add("--single-transaction 与并行还原互斥，已忽略");
                else
                {
                    argv.Add("--single-transaction");
                    notes.Add("--single-transaction 隐含遇错即停");
                }
            }

            foreach (var table in request.Tables.Where(t => !string.IsNullOrWhiteSpace(t)))
            {
                argv.Add("--table");
                argv.Add(table);
            }

            argv.Add(dataPath);
            return new RestorePlan("archive", argv, null, null, notes);
        }

        var psqlArgv = new List<string> { tools.Psql };
        psqlArgv.AddRange(request.Connection.BuildArguments(request.TargetDatabase));
        psqlArgv.AddRange(["--no-psqlrc", "--quiet", "--set", "ON_ERROR_STOP=1"]);
        if (request.SingleTransaction) psqlArgv.Add("--single-transaction");

        if (request.Clean) notes.Add("plain 格式无法逐对象 DROP，--clean 已忽略；如需干净还原请用「重建数据库」");
        if (request.Jobs > 1) notes.Add("plain 格式不支持并行还原，已忽略 --jobs");
        if (request.SchemaOnly || request.DataOnly || request.Tables.Count > 0)
            notes.Add("plain 格式不支持对象级筛选，已忽略相关选项");

        var name = Path.GetFileName(dataPath).ToLowerInvariant();
        if (name.EndsWith(".gz", StringComparison.Ordinal))
            return new RestorePlan("psql", psqlArgv, null, "gzip", notes);
        if (name.EndsWith(".zst", StringComparison.Ordinal))
            return new RestorePlan("psql", psqlArgv, null, "zstd", notes);
        if (name.EndsWith(".lz4", StringComparison.Ordinal))
            return new RestorePlan("psql", psqlArgv, null, "lz4", notes);

        return new RestorePlan("psql", psqlArgv, dataPath, null, notes);
    }

    /// <summary>导出归档需要的 pg_restore 版本下限（主版本）。</summary>
    public static int RequiredServerMajor(BackupEntry backup)
    {
        if (backup.Manifest.ServerVersionNum is { } versionNum && versionNum > 0) return versionNum / 10000;
        var text = backup.Manifest.ServerVersion ?? string.Empty;
        var digits = new string(text.Where(ch => char.IsDigit(ch) || ch == '.').ToArray());
        var first = digits.Split('.', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
        return int.TryParse(first, out var major) ? major : 0;
    }
}
