using PgSave.Core.Backup;
using PgSave.Core.Postgres;

namespace PgSave.Core.Tests;

public class DumpPlannerTests
{
    private static readonly PgToolset Tools = new("/pg/bin", "/pg/bin/pg_dump", "/pg/bin/pg_restore", "/pg/bin/psql", "17.7");

    private static BackupRequest Request(params string[] databases) => new()
    {
        Connection = new PgConnectionOptions { Host = "db.local", Port = 5433, User = "app" },
        Databases = databases.Length == 0 ? new[] { "shop" } : databases,
        OutputRoot = "/tmp/backups",
    };

    private static int IndexOf(IReadOnlyList<string> argv, string flag) =>
        argv.ToList().IndexOf(flag);

    [Fact]
    public void Custom_is_default_and_db_name_is_last()
    {
        var plan = DumpPlanner.Build(Request(), Tools, "/out", 17);

        Assert.Equal("/pg/bin/pg_dump", plan.Argv[0]);
        Assert.Equal("custom", plan.Argv[IndexOf(plan.Argv, "--format") + 1]);
        Assert.Equal("zstd:3", plan.Argv[IndexOf(plan.Argv, "--compress") + 1]);
        Assert.Equal("data.dump", plan.DataRelPath);
        Assert.Equal("shop", plan.Argv[^1]);
        Assert.Contains("--no-password", plan.Argv);
    }

    [Fact]
    public void Directory_format_passes_jobs()
    {
        var request = Request();
        request.Format = BackupFormat.Directory;
        request.Jobs = 4;

        var plan = DumpPlanner.Build(request, Tools, "/out", 17);

        Assert.Equal("directory", plan.Argv[IndexOf(plan.Argv, "--format") + 1]);
        Assert.Equal("4", plan.Argv[IndexOf(plan.Argv, "--jobs") + 1]);
        Assert.Equal("data", plan.DataRelPath);
    }

    [Fact]
    public void Plain_gzip_is_piped_not_filed()
    {
        var request = Request();
        request.Format = BackupFormat.Plain;
        request.PlainCompression = "gzip:9";

        var plan = DumpPlanner.Build(request, Tools, "/out", 17);

        Assert.True(plan.PipeGzip);
        Assert.Equal("data.sql.gz", plan.DataRelPath);
        Assert.Equal(-1, IndexOf(plan.Argv, "--file"));
        Assert.Equal(9, plan.GzipLevel);
    }

    [Fact]
    public void Old_pg_dump_falls_back_to_gzip()
    {
        var request = Request();
        request.Compression = "zstd:5";

        var plan = DumpPlanner.Build(request, Tools, "/out", 15);

        Assert.Equal("6", plan.Argv[IndexOf(plan.Argv, "--compress") + 1]);
        Assert.Contains(plan.Notes, note => note.Contains("回退"));
    }

    [Fact]
    public void Plain_zstd_uses_pg_dump_compression_on_modern_server()
    {
        var request = Request();
        request.Format = BackupFormat.Plain;
        request.PlainCompression = "zstd:4";

        var plan = DumpPlanner.Build(request, Tools, "/out", 17);

        Assert.Equal("data.sql.zst", plan.DataRelPath);
        Assert.Equal("zstd:4", plan.Argv[IndexOf(plan.Argv, "--compress") + 1]);
        Assert.False(plan.PipeGzip);
    }

    [Fact]
    public void Filters_are_emitted_before_database()
    {
        var request = Request();
        request.Schemas = new[] { "public", "billing" };
        request.ExcludeTables = new[] { "public.tmp_*" };
        request.ExtraArgs = new[] { "--no-comments" };

        var plan = DumpPlanner.Build(request, Tools, "/out", 17);

        Assert.Equal(2, plan.Argv.Count(arg => arg == "--schema"));
        Assert.Contains("--exclude-table", plan.Argv);
        Assert.Contains("--no-comments", plan.Argv);
        Assert.Equal("shop", plan.Argv[^1]);
    }

    [Theory]
    [InlineData("none", "none", 0)]
    [InlineData("", "none", 0)]
    [InlineData("9", "gzip", 9)]
    [InlineData("gzip", "gzip", 6)]
    [InlineData("zstd:3", "zstd", 3)]
    [InlineData("ZSTD", "zstd", 3)]
    [InlineData("lz4:1", "lz4", 1)]
    public void Compression_parsing(string spec, string kind, int level)
    {
        var parsed = CompressionSpec.Parse(spec);
        Assert.Equal(kind, parsed.Kind);
        Assert.Equal(level, parsed.Level);
    }

    [Theory]
    [InlineData("brotli")]
    [InlineData("zstd:x")]
    [InlineData("gzip:99")]
    public void Compression_rejects_unknown(string spec) =>
        Assert.Throws<ArgumentException>(() => CompressionSpec.Parse(spec));
}
