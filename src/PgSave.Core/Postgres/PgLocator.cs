using System.Text.RegularExpressions;

namespace PgSave.Core.Postgres;

/// <summary>一组可用的 PostgreSQL 客户端工具。</summary>
public sealed class PgToolset
{
    public PgToolset(string binDirectory, string pgDump, string pgRestore, string psql, string pgDumpVersion)
    {
        BinDirectory = binDirectory;
        PgDump = pgDump;
        PgRestore = pgRestore;
        Psql = psql;
        PgDumpVersion = pgDumpVersion;
        MajorVersion = ParseMajor(pgDumpVersion);
    }

    public string BinDirectory { get; }

    public string PgDump { get; }

    public string PgRestore { get; }

    public string Psql { get; }

    public string PgDumpVersion { get; }

    public int MajorVersion { get; }

    public string Summary => $"pg_dump {PgDumpVersion} · {BinDirectory}";

    private static int ParseMajor(string version)
    {
        var match = Regex.Match(version, @"(\d+)(?:\.(\d+))?");
        return match.Success && int.TryParse(match.Groups[1].Value, out var major) ? major : 0;
    }
}

/// <summary>在各平台常见安装位置与 PATH 中寻找 pg_dump / pg_restore / psql。</summary>
public static class PgLocator
{
    private static readonly string ExeSuffix = OperatingSystem.IsWindows() ? ".exe" : string.Empty;

    public static bool TryLocate(out PgToolset? toolset, out string error, string? binDirectory = null)
    {
        toolset = null;
        error = string.Empty;
        try
        {
            toolset = Locate(binDirectory);
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }

    public static PgToolset Locate(string? binDirectory = null)
    {
        var directory = ResolveBinDirectory(binDirectory);
        var dump = Path.Combine(directory, "pg_dump" + ExeSuffix);
        var restore = Path.Combine(directory, "pg_restore" + ExeSuffix);
        var psql = Path.Combine(directory, "psql" + ExeSuffix);

        if (!File.Exists(dump))
            throw new FileNotFoundException($"目录中找不到 pg_dump：{directory}");

        var version = ProcessRunnerShort(Path.Combine(directory, "pg_dump" + ExeSuffix));
        return new PgToolset(directory, dump, restore, psql, version);
    }

    public static string ResolveBinDirectory(string? explicitDirectory)
    {
        if (!string.IsNullOrWhiteSpace(explicitDirectory))
        {
            var path = Path.GetFullPath(explicitDirectory.Trim());
            if (!Directory.Exists(path)) throw new DirectoryNotFoundException($"指定的 PostgreSQL bin 目录不存在：{path}");
            return path;
        }

        var fromEnv = Environment.GetEnvironmentVariable("PGSAVE_PG_BIN");
        if (!string.IsNullOrWhiteSpace(fromEnv) && File.Exists(Path.Combine(fromEnv, "pg_dump" + ExeSuffix)))
            return Path.GetFullPath(fromEnv);

        var fromPath = FindInPath();
        if (fromPath != null) return fromPath;

        foreach (var candidate in CandidateDirectories())
        {
            if (File.Exists(Path.Combine(candidate, "pg_dump" + ExeSuffix))) return candidate;
        }

        throw new FileNotFoundException(
            "未找到 PostgreSQL 客户端工具（pg_dump / pg_restore / psql）。" +
            "请安装 PostgreSQL 客户端，或在设置里指定 bin 目录。");
    }

    /// <summary>各平台常见安装目录，按版本从高到低。</summary>
    public static IEnumerable<string> CandidateDirectories()
    {
        var roots = new List<string>();

        if (OperatingSystem.IsWindows())
        {
            roots.AddRange(new[]
            {
                @"C:\Program Files\PostgreSQL",
                @"C:\Program Files (x86)\PostgreSQL",
            });
            var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (!string.IsNullOrEmpty(local)) roots.Add(Path.Combine(local, "Programs", "PostgreSQL"));
        }
        else if (OperatingSystem.IsMacOS())
        {
            roots.AddRange(new[]
            {
                "/opt/homebrew/opt", "/usr/local/opt",
                "/Applications/Postgres.app/Contents/Versions",
                "/Library/PostgreSQL",
            });
        }
        else
        {
            roots.AddRange(new[]
            {
                "/usr/lib/postgresql", "/usr/pgsql", "/usr/local/pgsql", "/opt/pgsql",
            });
        }

        var candidates = new List<(string Path, Version Version)>();
        foreach (var root in roots)
        {
            if (!Directory.Exists(root)) continue;

            // Windows: C:\Program Files\PostgreSQL\17\bin
            foreach (var versionDir in SafeEnumerate(root))
            {
                var bin = Path.Combine(versionDir, "bin");
                if (Directory.Exists(bin)) candidates.Add((bin, ExtractVersion(versionDir)));
            }

            // macOS homebrew: /opt/homebrew/opt/postgresql@17/bin
            if (root.EndsWith("opt", StringComparison.Ordinal))
            {
                foreach (var packageDir in SafeEnumerate(root).Where(d =>
                             Path.GetFileName(d).StartsWith("postgresql", StringComparison.OrdinalIgnoreCase)))
                {
                    var bin = Path.Combine(packageDir, "bin");
                    if (Directory.Exists(bin)) candidates.Add((bin, ExtractVersion(packageDir)));
                }
            }
        }

        return candidates
            .OrderByDescending(c => c.Version)
            .Select(c => c.Path)
            .Distinct(StringComparer.OrdinalIgnoreCase);
    }

    private static string? FindInPath()
    {
        var path = Environment.GetEnvironmentVariable("PATH");
        if (string.IsNullOrWhiteSpace(path)) return null;

        foreach (var entry in path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            try
            {
                if (File.Exists(Path.Combine(entry, "pg_dump" + ExeSuffix))) return Path.GetFullPath(entry);
            }
            catch (Exception)
            {
                // PATH 里可能有非法路径
            }
        }

        return null;
    }

    private static IEnumerable<string> SafeEnumerate(string directory)
    {
        try
        {
            return Directory.EnumerateDirectories(directory);
        }
        catch (Exception)
        {
            return Array.Empty<string>();
        }
    }

    private static Version ExtractVersion(string path)
    {
        var match = Regex.Match(path, @"(\d+)(?:[._-](\d+))?");
        if (!match.Success) return new Version(0, 0);
        _ = int.TryParse(match.Groups[1].Value, out var major);
        _ = int.TryParse(match.Groups[2].Value, out var minor);
        return new Version(major, minor);
    }

    private static string ProcessRunnerShort(string pgDumpPath)
    {
        var output = Execution.ProcessRunner.RunShort([pgDumpPath, "--version"]);
        // "pg_dump (PostgreSQL) 17.7"
        var match = Regex.Match(output, @"(\d+\.\d+(?:\.\d+)?)");
        return match.Success ? match.Groups[1].Value : output;
    }
}
