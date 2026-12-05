using System.Globalization;
using PgSave.Core;
using PgSave.Core.Backup;
using PgSave.Core.Config;
using PgSave.Core.Execution;
using PgSave.Core.Manifest;
using PgSave.Core.Postgres;
using PgSave.Core.Restore;
using PgSave.Core.Retention;

namespace PgSave.Cli;

internal static class Program
{
    private const int ExitOk = 0;
    private const int ExitError = 1;
    private const int ExitUsage = 2;
    private const int ExitPg = 3;
    private const int ExitSafety = 4;
    private const int ExitVerify = 5;

    private static async Task<int> Main(string[] args)
    {
        try
        {
            Console.OutputEncoding = new System.Text.UTF8Encoding(false);
        }
        catch (Exception)
        {
            // 某些重定向场景不允许改编码
        }

        if (args.Length == 0 || args[0] is "-h" or "--help")
        {
            PrintUsage();
            return args.Length == 0 ? ExitUsage : ExitOk;
        }

        if (args[0] is "--version")
        {
            Console.WriteLine($"{AppInfo.Name} {AppInfo.Version}");
            return ExitOk;
        }

        var command = args[0];
        var options = Options.Parse(args.Skip(1));

        try
        {
            return command switch
            {
                "backup" => await BackupAsync(options),
                "restore" => await RestoreAsync(options),
                "list" => List(options),
                "verify" => await VerifyAsync(options),
                "prune" => Prune(options),
                _ => Unknown(command),
            };
        }
        catch (UsageException ex)
        {
            Console.Error.WriteLine($"用法错误：{ex.Message}");
            return ExitUsage;
        }
        catch (SafetyException ex)
        {
            Console.Error.WriteLine($"已拒绝：{ex.Message}");
            return ExitSafety;
        }
        catch (LockException ex)
        {
            Console.Error.WriteLine($"✖ {ex.Message}");
            return ExitError;
        }
        catch (PgCommandException ex)
        {
            Console.Error.WriteLine($"✖ {ex.Message}");
            var tail = ex.ErrorTail();
            if (!string.IsNullOrWhiteSpace(tail)) Console.Error.WriteLine(tail);
            return ExitPg;
        }
        catch (RestoreException ex)
        {
            Console.Error.WriteLine($"✖ {ex.Message}");
            return ExitError;
        }
        catch (OperationCanceledException)
        {
            Console.Error.WriteLine("已中断");
            return 130;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"✖ {ex.Message}");
            return ExitError;
        }
    }

    // ---------------------------------------------------------------- 命令
    private static async Task<int> BackupAsync(Options options)
    {
        var tools = LocateTools(options);
        var connection = BuildConnection(options);
        var root = Require(options, "out");
        var databases = options.List("db");
        if (databases.Count == 0)
        {
            if (!options.Flag("all")) throw new UsageException("请用 --db 指定数据库，或加 --all");
            var catalog = new PgCatalog(tools, connection);
            databases = (await catalog.ListDatabasesAsync()).Select(info => info.Name).ToList();
        }

        var request = new BackupRequest
        {
            Connection = connection,
            Databases = databases,
            OutputRoot = root,
            Format = BackupFormats.Parse(options.Get("format") ?? "custom"),
            Compression = options.Get("compress") ?? "zstd:3",
            PlainCompression = options.Get("plain-compress") ?? "gzip",
            Jobs = options.Int("jobs", 1),
            ExcludeTables = options.List("exclude-table"),
        };

        var sink = new CliSink(options.Flag("verbose"));
        var outcome = await new BackupService(tools, sink).RunAsync(request);

        foreach (var result in outcome.Results)
        {
            Console.WriteLine(result.Error is null
                ? $"✔ {result.Database}  {BackupEntry.FormatSize(result.SizeBytes)}  {result.DurationSeconds:F1}s  {result.DirectoryPath}"
                : $"✖ {result.Database}  {result.Error}");
        }

        Console.WriteLine($"合计：成功 {outcome.OkCount}，失败 {outcome.Results.Count - outcome.OkCount}，" +
                          $"{BackupEntry.FormatSize(outcome.TotalSize)}");
        return outcome.AllOk ? ExitOk : ExitPg;
    }

    private static async Task<int> RestoreAsync(Options options)
    {
        var tools = LocateTools(options);
        var connection = BuildConnection(options);
        var root = Require(options, "out");
        var repository = new BackupRepository(root);

        var entry = repository.Find(options.Get("backup"), options.Get("db"));
        if (entry is null)
        {
            Console.Error.WriteLine($"✖ 在 {root} 中找不到备份：{options.Get("backup") ?? options.Get("db") ?? "最新一份"}");
            return ExitError;
        }

        var target = options.Get("target-db") ?? entry.Database;
        var request = new RestoreRequest
        {
            Backup = entry,
            Connection = connection,
            TargetDatabase = target,
            Clean = options.Flag("clean"),
            DropDatabaseFirst = options.Flag("drop-db"),
            NoOwner = !options.Flag("with-owner"),
            NoPrivileges = !options.Flag("with-privileges"),
            Jobs = options.Int("jobs", 1),
            SkipVerify = options.Flag("skip-verify"),
            AllowOverwrite = options.Flag("yes"),
        };

        var sink = new CliSink(options.Flag("verbose"));
        var service = new RestoreService(tools, sink);

        var preflight = await service.PreflightAsync(request);
        if (preflight.VersionBlocked)
        {
            Console.Error.WriteLine($"✖ {preflight.BlockReason}");
            return ExitPg;
        }

        if (!preflight.ChecksumOk)
        {
            Console.Error.WriteLine($"✖ {preflight.ChecksumMessage}");
            return ExitVerify;
        }

        if (preflight.NeedsOverwriteConfirmation)
        {
            Console.Error.WriteLine($"目标库 {target} 已存在且有 {preflight.Relations} 个对象。");
            Console.Error.WriteLine("请选择：--clean / --drop-db / --yes（非交互环境必须显式指定）");
            return ExitSafety;
        }

        if (request.DropDatabaseFirst && !options.Flag("yes"))
        {
            Console.Error.WriteLine($"重建数据库 {target} 需要 --yes 确认");
            return ExitSafety;
        }

        request.KnownPreflight = preflight;
        var result = await service.ExecuteAsync(request);
        Console.WriteLine(result.Ok
            ? $"✔ 还原完成：{target}  {result.DurationSeconds:F1}s"
            : $"✖ 还原未完全成功：{target}  错误 {result.Errors} 条\n{result.Error}");
        return result.Ok ? ExitOk : ExitPg;
    }

    private static int List(Options options)
    {
        var root = Require(options, "out");
        var repository = new BackupRepository(root);
        var entries = repository.LoadAll(options.Get("db"));
        if (entries.Count == 0)
        {
            Console.WriteLine($"没有备份：{root}");
            return ExitOk;
        }

        Console.WriteLine($"{"数据库",-14} {"备份 ID",-26} {"时间",-19} {"格式",-10} {"大小",10}  状态");
        foreach (var entry in entries)
        {
            Console.WriteLine($"{entry.Database,-14} {entry.Id,-26} {entry.TimestampLocal,-19} " +
                              $"{entry.Format,-10} {entry.SizeText,10}  {entry.StatusText}");
        }

        Console.WriteLine($"共 {entries.Count} 份，合计 {BackupEntry.FormatSize(entries.Sum(entry => entry.SizeBytes))}");
        return ExitOk;
    }

    private static async Task<int> VerifyAsync(Options options)
    {
        var root = Require(options, "out");
        var repository = new BackupRepository(root);
        var entries = options.Flag("all")
            ? repository.LoadAll(options.Get("db")).ToList()
            : new List<BackupEntry>();
        if (!options.Flag("all"))
        {
            var entry = repository.Find(options.Get("backup"), options.Get("db"));
            if (entry is null)
            {
                Console.Error.WriteLine("✖ 找不到备份");
                return ExitError;
            }

            entries.Add(entry);
        }

        var failures = 0;
        foreach (var entry in entries)
        {
            var expected = entry.Manifest.Checksum ?? string.Empty;
            if (!expected.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase))
            {
                Console.WriteLine($"… {entry.Display} 没有校验和，跳过");
                continue;
            }

            var actual = entry.DataPath is not null && Directory.Exists(entry.DataPath)
                ? await ChecksumsAsync(() => Core.Integrity.Checksums.TreeSha256Async(entry.DataPath))
                : await ChecksumsAsync(() => Core.Integrity.Checksums.FileSha256Async(entry.DataPath!));

            var ok = string.Equals("sha256:" + actual, expected, StringComparison.OrdinalIgnoreCase);
            Console.WriteLine(ok ? $"✔ {entry.Display}" : $"✖ {entry.Display} 校验不一致");
            if (!ok) failures++;
        }

        return failures == 0 ? ExitOk : ExitVerify;
    }

    private static async Task<string> ChecksumsAsync(Func<Task<string>> factory) => await factory();

    private static int Prune(Options options)
    {
        var root = Require(options, "out");
        var policy = new RetentionPolicy
        {
            KeepLast = options.Int("keep-last", 7),
            KeepDays = options.Int("keep-days", 0),
            KeepDaily = options.Int("keep-daily", 0),
            KeepWeekly = options.Int("keep-weekly", 0),
            KeepMonthly = options.Int("keep-monthly", 0),
            KeepYearly = options.Int("keep-yearly", 0),
        };

        var repository = new BackupRepository(root);
        var entries = repository.LoadAll(options.Get("db"));
        if (entries.Count == 0)
        {
            Console.WriteLine("没有备份");
            return ExitOk;
        }

        var grouped = entries.GroupBy(entry => entry.Database);
        var toDelete = new List<BackupEntry>();
        foreach (var group in grouped)
        {
            var plan = RetentionPlanner.Plan(group, policy);
            toDelete.AddRange(plan.ToDelete);
        }

        if (toDelete.Count == 0)
        {
            Console.WriteLine("无需清理");
            return ExitOk;
        }

        if (options.Flag("dry-run"))
        {
            foreach (var entry in toDelete)
                Console.WriteLine($"将删除 {entry.Display}  {entry.SizeText}");
            return ExitOk;
        }

        if (!options.Flag("yes"))
        {
            Console.Error.WriteLine($"将删除 {toDelete.Count} 份备份，请加 --yes 确认");
            return ExitSafety;
        }

        using var gate = new FileLock(FileLock.PathFor(root), "prune").Acquire();
        var (deleted, freed) = new RetentionService().Apply(toDelete, new CliSink(options.Flag("verbose")));
        Console.WriteLine($"✔ 删除 {deleted} 份，释放 {BackupEntry.FormatSize(freed)}");
        return ExitOk;
    }

    private static int Unknown(string command)
    {
        Console.Error.WriteLine($"未知命令：{command}\n");
        PrintUsage();
        return ExitUsage;
    }

    // ---------------------------------------------------------------- 辅助
    private static PgToolset LocateTools(Options options)
    {
        if (!PgLocator.TryLocate(out var tools, out var error, options.Get("pg-bin")) || tools is null)
            throw new InvalidOperationException(error);
        return tools;
    }

    private static PgConnectionOptions BuildConnection(Options options)
    {
        var passwordEnv = options.Get("password-env") ?? "PGPASSWORD";
        var portText = options.Get("port") ?? "5432";
        if (!int.TryParse(portText, out var port)) throw new UsageException($"端口不合法：{portText}");

        return new PgConnectionOptions
        {
            Host = options.Get("host") ?? "127.0.0.1",
            Port = port,
            User = options.Get("user") ?? "postgres",
            Password = Environment.GetEnvironmentVariable(passwordEnv) ?? string.Empty,
            MaintenanceDatabase = options.Get("maintenance-db") ?? "postgres",
        };
    }

    private static string Require(Options options, string name) =>
        options.Get(name) ?? throw new UsageException($"缺少必填参数 --{name}");

    private static void PrintUsage() => Console.WriteLine("""
        PgSave — 跨平台 PostgreSQL 备份还原（CLI）

        用法：
          pgsave backup  --out DIR --db shop[,audit] [--all] [--format custom|directory|plain|tar]
                          [--compress zstd:3] [--jobs N] [--host H] [--port P] [--user U] [--pg-bin DIR]
          pgsave restore --out DIR (--db shop | --backup ID) [--target-db NAME] [--clean] [--drop-db]
                          [--yes] [--skip-verify] [--host H] [--port P] [--user U]
          pgsave list    --out DIR [--db shop]
          pgsave verify  --out DIR (--all | --backup ID | --db shop)
          pgsave prune   --out DIR [--keep-last 7] [--keep-weekly 4] [--db shop] [--yes] [--dry-run]

        密码：默认从环境变量 PGPASSWORD 读取，可用 --password-env 改名；不落盘、不进命令行。
        退出码：0 成功 / 1 一般错误 / 2 用法错误 / 3 pg 命令失败 / 4 安全拒绝 / 5 校验未通过
        """);

    private sealed class UsageException : Exception
    {
        public UsageException(string message) : base(message) { }
    }

    private sealed class Options
    {
        private readonly Dictionary<string, List<string>> _values = new(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _flags = new(StringComparer.OrdinalIgnoreCase);

        public static Options Parse(IEnumerable<string> args)
        {
            var tokens = args.ToList();
            var options = new Options();
            for (var index = 0; index < tokens.Count; index++)
            {
                var arg = tokens[index];
                if (!arg.StartsWith("--", StringComparison.Ordinal)) continue;

                var text = arg[2..];
                var separator = text.IndexOf('=');
                if (separator >= 0)
                {
                    options.Add(text[..separator], text[(separator + 1)..]);
                    continue;
                }

                // 支持 "--out DIR" 这种空格分隔写法：下一个不以 -- 开头的 token 即为值
                if (index + 1 < tokens.Count && !tokens[index + 1].StartsWith("--", StringComparison.Ordinal))
                {
                    options.Add(text, tokens[index + 1]);
                    index++;
                    continue;
                }

                options._flags.Add(text);
            }

            return options;
        }

        private void Add(string key, string value)
        {
            if (!_values.TryGetValue(key, out var list))
            {
                list = new List<string>();
                _values[key] = list;
            }

            list.Add(value);
        }

        public string? Get(string key) => _values.TryGetValue(key, out var list) ? list[^1] : null;

        public List<string> List(string key) =>
            _values.TryGetValue(key, out var list)
                ? list.SelectMany(value => value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)).ToList()
                : new List<string>();

        public bool Flag(string key) => _flags.Contains(key) || _values.ContainsKey(key);

        public int Int(string key, int fallback) =>
            int.TryParse(Get(key), NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) ? value : fallback;
    }

    /// <summary>CLI 用：只打印关键日志，进度按 5 秒节流，避免 cron 日志被刷爆。</summary>
    private sealed class CliSink : IProgressSink
    {
        private readonly bool _verbose;
        private DateTimeOffset _lastProgress = DateTimeOffset.MinValue;

        public CliSink(bool verbose = false) => _verbose = verbose;

        public void Log(LogLevel level, string message)
        {
            if (level == LogLevel.Debug && !_verbose) return;
            var prefix = level switch
            {
                LogLevel.Debug => "[debug] ",
                LogLevel.Warn => "[warn] ",
                LogLevel.Error => "[error] ",
                _ => string.Empty,
            };
            Console.Error.WriteLine(prefix + message);
        }

        public void Progress(string label, long bytes, TimeSpan elapsed)
        {
            var now = DateTimeOffset.UtcNow;
            if (now - _lastProgress < TimeSpan.FromSeconds(5)) return;
            _lastProgress = now;
            Console.Error.WriteLine($"        {label} · {BackupEntry.FormatSize(bytes)} · {elapsed.TotalSeconds:F0}s");
        }

        public void Status(string message) => Log(LogLevel.Info, message);
    }
}
