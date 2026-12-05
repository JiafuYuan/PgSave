using System.Text.Json;
using System.Text.Json.Serialization;
using PgSave.Core.Postgres;
using PgSave.Core.Scheduling;

namespace PgSave.Core.Config;

/// <summary>桌面端持久化设置：只存连接参数与偏好，密码不落盘。</summary>
public sealed class AppSettings
{
    public string BackupRoot { get; set; } = DefaultBackupRoot();

    public string? PgBinDirectory { get; set; }

    public ConnectionProfile LastConnection { get; set; } = new();

    public string DefaultFormat { get; set; } = "custom";

    public string DefaultCompression { get; set; } = "zstd:3";

    public string DefaultPlainCompression { get; set; } = "gzip";

    public int DefaultJobs { get; set; } = 1;

    public RetentionPolicySettings DefaultRetention { get; set; } = new();

    public bool MinimizeToTray { get; set; } = true;

    public List<ScheduleDefinition> Schedules { get; set; } = new();

    [JsonIgnore]
    public string ConfigPath => Path.Combine(ConfigDirectory, "settings.json");

    public static string ConfigDirectory =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "PgSave");

    private static string DefaultBackupRoot() =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "PgSave", "backups");

    public PgConnectionOptions ToConnectionOptions(string password) => new()
    {
        Host = LastConnection.Host,
        Port = LastConnection.Port,
        User = LastConnection.User,
        MaintenanceDatabase = LastConnection.MaintenanceDatabase,
        SslMode = LastConnection.SslMode,
        Password = password,
    };

    public static AppSettings Load()
    {
        try
        {
            var path = Path.Combine(ConfigDirectory, "settings.json");
            if (!File.Exists(path)) return new AppSettings();
            var settings = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(path), JsonOptions) ?? new AppSettings();
            settings.Schedules ??= new List<ScheduleDefinition>();
            settings.DefaultRetention ??= new RetentionPolicySettings();
            return settings;
        }
        catch (Exception)
        {
            return new AppSettings();
        }
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(ConfigDirectory);
            var path = Path.Combine(ConfigDirectory, "settings.json");
            var temp = path + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(this, JsonOptions));
            File.Move(temp, path, overwrite: true);
        }
        catch (Exception)
        {
            // 设置保存失败不应影响主流程
        }
    }

    internal static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };
}

public sealed class ConnectionProfile
{
    public string Host { get; set; } = "127.0.0.1";

    public int Port { get; set; } = 5432;

    public string User { get; set; } = "postgres";

    public string MaintenanceDatabase { get; set; } = "postgres";

    public string SslMode { get; set; } = string.Empty;
}

public sealed class RetentionPolicySettings
{
    public int KeepLast { get; set; } = 7;

    public int KeepDays { get; set; }

    public int KeepDaily { get; set; }

    public int KeepWeekly { get; set; } = 4;

    public int KeepMonthly { get; set; }

    public int KeepYearly { get; set; }

    public Retention.RetentionPolicy ToPolicy() => new()
    {
        KeepLast = KeepLast,
        KeepDays = KeepDays,
        KeepDaily = KeepDaily,
        KeepWeekly = KeepWeekly,
        KeepMonthly = KeepMonthly,
        KeepYearly = KeepYearly,
    };

    public static RetentionPolicySettings FromPolicy(Retention.RetentionPolicy policy) => new()
    {
        KeepLast = policy.KeepLast,
        KeepDays = policy.KeepDays,
        KeepDaily = policy.KeepDaily,
        KeepWeekly = policy.KeepWeekly,
        KeepMonthly = policy.KeepMonthly,
        KeepYearly = policy.KeepYearly,
    };
}
