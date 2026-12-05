using System.Globalization;
using System.Text.Json;
using PgSave.Core.Integrity;

namespace PgSave.Core.Manifest;

/// <summary>一份备份：清单 + 它所在的目录。</summary>
public sealed class BackupEntry
{
    private long? _sizeCache;

    public BackupEntry(string directoryPath, BackupManifest manifest)
    {
        DirectoryPath = directoryPath;
        Manifest = manifest;
    }

    public string DirectoryPath { get; }

    public BackupManifest Manifest { get; }

    public string Id => string.IsNullOrEmpty(Manifest.Id) ? Path.GetFileName(DirectoryPath) : Manifest.Id;

    public string Database => string.IsNullOrEmpty(Manifest.Database)
        ? Path.GetFileName(Path.GetDirectoryName(DirectoryPath)) ?? "?"
        : Manifest.Database;

    public string Status => Manifest.Status ?? BackupManifest.StatusRunning;

    public string Format => Manifest.Format ?? "custom";

    public string Compression => Manifest.Compression ?? "-";

    public DateTimeOffset Timestamp
    {
        get
        {
            if (DateTimeOffset.TryParse(Manifest.CreatedAt, CultureInfo.InvariantCulture,
                    DateTimeStyles.AdjustToUniversal, out var parsed))
                return parsed;
            var prefix = Id.Split('-')[0];
            if (DateTimeOffset.TryParseExact(prefix, "yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture,
                    DateTimeStyles.AdjustToUniversal, out var fallback))
                return fallback;
            return DateTimeOffset.UtcNow;
        }
    }

    public TimeSpan? Duration => Manifest.DurationSeconds is { } seconds
        ? TimeSpan.FromSeconds(seconds)
        : null;

    public long SizeBytes
    {
        get
        {
            if (Manifest.SizeBytes is { } size) return size;
            _sizeCache ??= Checksums.DirectorySize(DataFullPath ?? DirectoryPath);
            return _sizeCache.Value;
        }
    }

    private string? DataFullPath => string.IsNullOrEmpty(Manifest.DataPath)
        ? null
        : Path.Combine(DirectoryPath, Manifest.DataPath);

    /// <summary>数据文件（directory 格式时是目录）的绝对路径。</summary>
    public string? DataPath => DataFullPath;

    public bool IsOk => Status == BackupManifest.StatusOk;

    public double AgeDays() => Math.Max(0, (DateTimeOffset.UtcNow - Timestamp).TotalDays);

    public string Display => $"{Database}/{Id}";

    public string TimestampLocal => Timestamp.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss");

    public string SizeText => FormatSize(SizeBytes);

    public string DurationText => Duration is { } d ? $"{d.TotalSeconds:F1}s" : "-";

    public string StatusText => Status switch
    {
        BackupManifest.StatusOk => "正常",
        BackupManifest.StatusFailed => "失败",
        BackupManifest.StatusRunning => "未完成",
        _ => Status,
    };

    public string ChecksumStatusText => Manifest.VerifiedAt is null ? "未校验" : "已校验";

    public string Checksum => Manifest.Checksum ?? string.Empty;

    public static string FormatSize(long bytes)
    {
        string[] units = ["B", "KB", "MB", "GB", "TB"];
        double value = bytes;
        var index = 0;
        while (value >= 1024 && index < units.Length - 1)
        {
            value /= 1024;
            index++;
        }

        return index == 0 ? $"{bytes} B" : $"{value:F1} {units[index]}";
    }
}

/// <summary>备份仓库：负责目录布局、清单读写、按 ID / 路径 / 最新查找。</summary>
public sealed class BackupRepository
{
    public const string ManifestFileName = "manifest.json";

    public BackupRepository(string root) => Root = Path.GetFullPath(root);

    public string Root { get; }

    public string DatabaseDirectory(string database) =>
        Path.Combine(Root, Sanitize(database));

    public IReadOnlyList<BackupEntry> LoadAll(string? database = null)
    {
        var baseDirectory = database is null ? Root : DatabaseDirectory(database);
        if (!Directory.Exists(baseDirectory)) return Array.Empty<BackupEntry>();

        IEnumerable<string> manifests;
        try
        {
            manifests = Directory.EnumerateFiles(baseDirectory, ManifestFileName, SearchOption.AllDirectories);
        }
        catch (Exception)
        {
            return Array.Empty<BackupEntry>();
        }

        var entries = new List<BackupEntry>();
        foreach (var manifestPath in manifests)
        {
            var manifest = Read(manifestPath);
            if (manifest is null) continue;
            entries.Add(new BackupEntry(Path.GetDirectoryName(manifestPath)!, manifest));
        }

        return entries.OrderByDescending(entry => entry.Timestamp).ToList();
    }

    public BackupEntry? Latest(string? database = null, bool onlyOk = true) =>
        LoadAll(database).FirstOrDefault(entry => !onlyOk || entry.IsOk);

    /// <summary>reference 可以是备份 ID、备份目录路径，或 null 表示最新一份。</summary>
    public BackupEntry? Find(string? reference, string? database = null)
    {
        if (string.IsNullOrWhiteSpace(reference)) return Latest(database);

        var trimmed = reference.Trim();
        if (Directory.Exists(trimmed))
        {
            var manifestPath = Path.Combine(trimmed, ManifestFileName);
            var manifest = Read(manifestPath);
            return manifest is null ? null : new BackupEntry(Path.GetFullPath(trimmed), manifest);
        }

        if (File.Exists(trimmed) && Path.GetFileName(trimmed) == ManifestFileName)
        {
            var manifest = Read(trimmed);
            return manifest is null ? null : new BackupEntry(Path.GetDirectoryName(Path.GetFullPath(trimmed))!, manifest);
        }

        return LoadAll(database).FirstOrDefault(entry =>
            string.Equals(entry.Id, trimmed, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>为一次新备份分配目录（已创建）。</summary>
    public (string Id, string Path) Allocate(string database)
    {
        var id = DateTimeOffset.UtcNow.ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture)
                 + "-" + Random.Shared.Next(0x100000, 0xFFFFFF).ToString("x6");
        var path = Path.Combine(DatabaseDirectory(database), id);
        Directory.CreateDirectory(path);
        return (id, path);
    }

    public static string NewBackupId() =>
        DateTimeOffset.UtcNow.ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture)
        + "-" + Random.Shared.Next(0x100000, 0xFFFFFF).ToString("x6");

    public static void Write(string manifestPath, BackupManifest manifest)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(manifestPath)!);
        var temp = manifestPath + ".tmp";
        File.WriteAllText(temp, ManifestJson.Serialize(manifest) + "\n");
        File.Move(temp, manifestPath, overwrite: true);
    }

    public static BackupManifest? Read(string manifestPath)
    {
        try
        {
            if (!File.Exists(manifestPath)) return null;
            return ManifestJson.Deserialize(File.ReadAllText(manifestPath));
        }
        catch (JsonException)
        {
            return null;
        }
        catch (IOException)
        {
            return null;
        }
    }

    public static string Sanitize(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var cleaned = new string(name.Select(ch => invalid.Contains(ch) ? '_' : ch).ToArray()).Trim(' ', '.');
        return string.IsNullOrEmpty(cleaned) ? "db" : cleaned;
    }

}
