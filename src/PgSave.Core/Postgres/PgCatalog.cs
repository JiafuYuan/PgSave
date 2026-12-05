using System.Text;
using PgSave.Core.Execution;

namespace PgSave.Core.Postgres;

public sealed record ServerInfo(string Version, int VersionNum)
{
    public int MajorVersion => VersionNum > 0 ? VersionNum / 10000 : 0;
}

public sealed record DatabaseInfo(string Name, long SizeBytes, string Owner, string Encoding, bool AllowConnect);

/// <summary>通过 psql 读取实例元数据：版本、库列表、对象数量，以及建库/删库。</summary>
public sealed class PgCatalog
{
    private readonly PgConnectionOptions _connection;
    private readonly IProgressSink? _sink;

    public PgCatalog(PgToolset tools, PgConnectionOptions connection, IProgressSink? sink = null)
    {
        Tools = tools;
        _connection = connection;
        _sink = sink;
    }

    public PgToolset Tools { get; }

    public PgConnectionOptions Connection => _connection;

    public async Task<ServerInfo> GetServerInfoAsync(CancellationToken cancellationToken = default)
    {
        var rows = await QueryAsync(
            "SELECT current_setting('server_version'), current_setting('server_version_num');",
            _connection.MaintenanceDatabase,
            cancellationToken);

        var row = rows.FirstOrDefault();
        if (row is null || row.Length < 2 || !int.TryParse(row[1], out var versionNum))
            throw new PgCommandException("无法读取服务端版本", Array.Empty<string>(), -1, string.Empty);

        _sink?.Log(LogLevel.Debug, $"[pg] server_version={row[0]} ({versionNum})");
        return new ServerInfo(row[0], versionNum);
    }

    public async Task<IReadOnlyList<DatabaseInfo>> ListDatabasesAsync(CancellationToken cancellationToken = default)
    {
        const string sql = """
            SELECT datname,
                   CASE WHEN has_database_privilege(datname, 'CONNECT')
                        THEN pg_database_size(datname) ELSE 0 END,
                   pg_get_userbyid(datdba),
                   pg_encoding_to_char(encoding),
                   datallowconn
            FROM pg_database
            WHERE NOT datistemplate
            ORDER BY datname;
            """;

        var rows = await QueryAsync(sql, _connection.MaintenanceDatabase, cancellationToken);
        var result = new List<DatabaseInfo>(rows.Count);
        foreach (var row in rows)
        {
            if (row.Length < 5) continue;
            _ = long.TryParse(row[1], out var size);
            result.Add(new DatabaseInfo(row[0], size, row[2], row[3], row[4] is "t" or "true"));
        }

        return result;
    }

    public async Task<bool> DatabaseExistsAsync(string database, CancellationToken cancellationToken = default)
    {
        var rows = await QueryAsync(
            $"SELECT 1 FROM pg_database WHERE datname = {QuoteLiteral(database)};",
            _connection.MaintenanceDatabase,
            cancellationToken);
        return rows.Count > 0;
    }

    public async Task<int> RelationCountAsync(string database, CancellationToken cancellationToken = default)
    {
        const string sql = """
            SELECT count(*) FROM pg_class c
            JOIN pg_namespace n ON n.oid = c.relnamespace
            WHERE c.relkind IN ('r','p','v','m','S','f','c')
              AND n.nspname NOT IN ('pg_catalog','information_schema');
            """;
        var rows = await QueryAsync(sql, database, cancellationToken);
        return rows.Count > 0 && int.TryParse(rows[0][0], out var count) ? count : 0;
    }

    public async Task CreateDatabaseAsync(string database, CancellationToken cancellationToken = default)
    {
        await ExecuteAsync($"CREATE DATABASE {QuoteIdent(database)};", _connection.MaintenanceDatabase, cancellationToken);
    }

    public async Task DropDatabaseAsync(string database, CancellationToken cancellationToken = default)
    {
        var maintenance = _connection.MaintenanceDatabase;
        await ExecuteAsync(
            $"SELECT pg_terminate_backend(pid) FROM pg_stat_activity WHERE datname = {QuoteLiteral(database)} AND pid <> pg_backend_pid();",
            maintenance, cancellationToken);
        await ExecuteAsync($"DROP DATABASE IF EXISTS {QuoteIdent(database)};", maintenance, cancellationToken);
    }

    /// <summary>用于「测试连接」：顺带返回服务端版本，失败则抛异常。</summary>
    public async Task<ServerInfo> TestConnectionAsync(CancellationToken cancellationToken = default)
    {
        var info = await GetServerInfoAsync(cancellationToken);
        _sink?.Log(LogLevel.Info, $"连接成功：PostgreSQL {info.Version}");
        return info;
    }

    private async Task ExecuteAsync(string sql, string database, CancellationToken cancellationToken)
    {
        var argv = BuildPsqlArgv(database, sql);
        await ProcessRunner.RunAsync(argv, _connection.BuildEnvironment(), _sink, cancellationToken);
    }

    private async Task<List<string[]>> QueryAsync(string sql, string database, CancellationToken cancellationToken)
    {
        var argv = BuildPsqlArgv(database, sql);
        var result = await ProcessRunner.RunAsync(argv, _connection.BuildEnvironment(), _sink, cancellationToken);
        var rows = new List<string[]>();
        foreach (var line in result.StandardOutput.Split('\n'))
        {
            var trimmed = line.TrimEnd('\r');
            if (trimmed.Length == 0) continue;
            rows.Add(trimmed.Split('\t'));
        }

        return rows;
    }

    private List<string> BuildPsqlArgv(string database, string sql)
    {
        var argv = new List<string> { Tools.Psql };
        argv.AddRange(_connection.BuildArguments(database));
        argv.AddRange(new[]
        {
            "--no-psqlrc", "--quiet", "--tuples-only", "--no-align",
            "--field-separator", "\t", "--set", "ON_ERROR_STOP=1",
            "--command", sql,
        });
        return argv;
    }

    public static string QuoteIdent(string name) => "\"" + name.Replace("\"", "\"\"") + "\"";

    public static string QuoteLiteral(string value) => "'" + value.Replace("'", "''") + "'";

    public static string Decode(string bytes) => Encoding.UTF8.GetString(Encoding.UTF8.GetBytes(bytes));
}
