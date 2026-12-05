using System.Text.Json.Serialization;

namespace PgSave.Core.Postgres;

/// <summary>连接参数。密码只用于构造子进程环境变量，不写日志、不落盘。</summary>
public sealed class PgConnectionOptions
{
    public string Host { get; set; } = "127.0.0.1";

    public int Port { get; set; } = 5432;

    public string User { get; set; } = "postgres";

    public string Password { get; set; } = string.Empty;

    public string MaintenanceDatabase { get; set; } = "postgres";

    public string SslMode { get; set; } = string.Empty;

    public int ConnectTimeoutSeconds { get; set; } = 10;

    [JsonIgnore]
    public string Label => $"{User}@{Host}:{Port}";

    public PgConnectionOptions Clone() => (PgConnectionOptions)MemberwiseClone();

    /// <summary>密码走 PGPASSWORD 环境变量，绝不出现在命令行参数里。</summary>
    public Dictionary<string, string> BuildEnvironment()
    {
        var environment = new Dictionary<string, string>
        {
            ["PGAPPNAME"] = "PgSave",
            ["PGCONNECT_TIMEOUT"] = ConnectTimeoutSeconds.ToString(),
            ["PGCLIENTENCODING"] = "UTF8",
        };

        if (!string.IsNullOrEmpty(SslMode)) environment["PGSSLMODE"] = SslMode;
        if (!string.IsNullOrEmpty(Password)) environment["PGPASSWORD"] = Password;

        return environment;
    }

    /// <summary>--no-password 让缺密码时立即失败，而不是卡在交互提示。</summary>
    public List<string> BuildArguments(string? database = null)
    {
        var args = new List<string>
        {
            "--host", Host,
            "--port", Port.ToString(),
            "--username", User,
            "--no-password",
        };
        if (!string.IsNullOrEmpty(database))
        {
            args.Add("--dbname");
            args.Add(database);
        }

        return args;
    }

    public string Describe() => $"user={User} host={Host} port={Port} db={MaintenanceDatabase}";
}
