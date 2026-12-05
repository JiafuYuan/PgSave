using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace PgSave.Core.Manifest;

/// <summary>
/// 备份清单。字段名与既有 Python 版逐字对齐，两套实现可共用同一个备份目录。
/// </summary>
public sealed class BackupManifest
{
    public const string StatusRunning = "running";
    public const string StatusOk = "ok";
    public const string StatusFailed = "failed";

    [JsonPropertyName("schema")]
    public int Schema { get; set; } = 1;

    [JsonPropertyName("id")]
    public string Id { get; set; } = string.Empty;

    [JsonPropertyName("database")]
    public string Database { get; set; } = string.Empty;

    [JsonPropertyName("created_at")]
    public string? CreatedAt { get; set; }

    [JsonPropertyName("status")]
    public string Status { get; set; } = StatusRunning;

    [JsonPropertyName("tool")]
    public ManifestTool? Tool { get; set; }

    [JsonPropertyName("started_at")]
    public string? StartedAt { get; set; }

    [JsonPropertyName("finished_at")]
    public string? FinishedAt { get; set; }

    [JsonPropertyName("duration_seconds")]
    public double? DurationSeconds { get; set; }

    [JsonPropertyName("format")]
    public string Format { get; set; } = "custom";

    [JsonPropertyName("compression")]
    public string? Compression { get; set; }

    [JsonPropertyName("jobs")]
    public int Jobs { get; set; } = 1;

    [JsonPropertyName("data_path")]
    public string? DataPath { get; set; }

    [JsonPropertyName("size_bytes")]
    public long? SizeBytes { get; set; }

    [JsonPropertyName("checksum")]
    public string? Checksum { get; set; }

    [JsonPropertyName("checksum_scope")]
    public string? ChecksumScope { get; set; }

    [JsonPropertyName("server_version")]
    public string? ServerVersion { get; set; }

    [JsonPropertyName("server_version_num")]
    public int? ServerVersionNum { get; set; }

    [JsonPropertyName("pg_dump_version")]
    public string? PgDumpVersion { get; set; }

    [JsonPropertyName("source")]
    public ManifestSource? Source { get; set; }

    [JsonPropertyName("pgsave_version")]
    public string? PgSaveVersion { get; set; }

    [JsonPropertyName("argv")]
    public List<string>? Argv { get; set; }

    [JsonPropertyName("notes")]
    public List<string>? Notes { get; set; }

    [JsonPropertyName("error")]
    public string? Error { get; set; }

    [JsonPropertyName("verified_at")]
    public string? VerifiedAt { get; set; }

    [JsonPropertyName("verify")]
    public ManifestVerify? Verify { get; set; }

    [JsonExtensionData]
    public Dictionary<string, JsonElement>? Extra { get; set; }
}

public sealed class ManifestTool
{
    [JsonPropertyName("name")]
    public string Name { get; set; } = "PgSave";

    [JsonPropertyName("version")]
    public string Version { get; set; } = "0.1.0";
}

public sealed class ManifestSource
{
    [JsonPropertyName("host")]
    public string Host { get; set; } = string.Empty;

    [JsonPropertyName("port")]
    public int Port { get; set; }

    [JsonPropertyName("user")]
    public string User { get; set; } = string.Empty;
}

public sealed class ManifestVerify
{
    [JsonPropertyName("ok")]
    public bool Ok { get; set; }

    [JsonPropertyName("toc_entries")]
    public int TocEntries { get; set; }

    [JsonPropertyName("checked_at")]
    public string? CheckedAt { get; set; }

    [JsonPropertyName("by")]
    public string? By { get; set; }
}

public static class ManifestJson
{
    public static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public static string Serialize(BackupManifest manifest) => JsonSerializer.Serialize(manifest, Options);

    public static BackupManifest? Deserialize(string json) =>
        JsonSerializer.Deserialize<BackupManifest>(json, Options);
}
