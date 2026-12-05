using PgSave.Core.Manifest;

namespace PgSave.Core.Tests;

public sealed class BackupRepositoryTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "pgsave-tests", Guid.NewGuid().ToString("n"));

    public BackupRepositoryTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
        }
        catch (Exception)
        {
            // 忽略清理失败
        }
    }

    private string Write(string database, string id, string createdAt, string status = "ok", long size = 10,
        string? checksum = "sha256:abc", string? dataPath = "data.dump")
    {
        var directory = Path.Combine(_root, database, id);
        Directory.CreateDirectory(directory);
        if (dataPath is not null) File.WriteAllText(Path.Combine(directory, dataPath), "x");

        var manifest = new BackupManifest
        {
            Id = id,
            Database = database,
            CreatedAt = createdAt,
            Status = status,
            SizeBytes = size,
            Checksum = checksum,
            DataPath = dataPath,
        };
        BackupRepository.Write(Path.Combine(directory, BackupRepository.ManifestFileName), manifest);
        return directory;
    }

    [Fact]
    public void Allocate_creates_sanitized_directory()
    {
        var repository = new BackupRepository(_root);
        var (id, path) = repository.Allocate("my/app");

        Assert.True(Directory.Exists(path));
        Assert.Equal("my_app", Path.GetFileName(Path.GetDirectoryName(path)));
        Assert.StartsWith(id[..4], DateTimeOffset.UtcNow.Year.ToString());
    }

    [Fact]
    public void Roundtrip_preserves_fields()
    {
        var path = Write("shop", "20261101T000000Z-abc123", "2026-11-01T00:00:00Z");
        var entry = new BackupRepository(_root).Find("20261101T000000Z-abc123");

        Assert.NotNull(entry);
        Assert.Equal("shop", entry!.Database);
        Assert.Equal("20261101T000000Z-abc123", entry.Id);
        Assert.Equal("sha256:abc", entry.Checksum);
        Assert.Equal(10, entry.SizeBytes);
        Assert.Equal(path, entry.DirectoryPath);
    }

    [Fact]
    public void LoadAll_sorts_desc()
    {
        Write("shop", "20261101T000000Z-aaa111", "2026-11-01T00:00:00Z");
        Write("shop", "20261103T000000Z-bbb222", "2026-11-03T00:00:00Z");
        Write("shop", "20261102T000000Z-ccc333", "2026-11-02T00:00:00Z");

        var entries = new BackupRepository(_root).LoadAll();
        Assert.Equal(new[] { "20261103T000000Z-bbb222", "20261102T000000Z-ccc333", "20261101T000000Z-aaa111" },
            entries.Select(entry => entry.Id));
    }

    [Fact]
    public void Latest_skips_failed()
    {
        Write("shop", "20261101T000000Z-aaa111", "2026-11-01T00:00:00Z");
        Write("shop", "20261102T000000Z-bbb222", "2026-11-02T00:00:00Z", status: "failed");

        var latest = new BackupRepository(_root).Latest("shop");
        Assert.Equal("20261101T000000Z-aaa111", latest!.Id);
    }

    [Fact]
    public void Find_by_directory_path()
    {
        var path = Write("shop", "20261101T000000Z-aaa111", "2026-11-01T00:00:00Z");
        var entry = new BackupRepository(_root).Find(path);
        Assert.Equal("20261101T000000Z-aaa111", entry!.Id);
    }

    [Fact]
    public void Corrupt_manifest_is_skipped()
    {
        Write("shop", "20261101T000000Z-aaa111", "2026-11-01T00:00:00Z");
        var broken = Path.Combine(_root, "shop", "broken");
        Directory.CreateDirectory(broken);
        File.WriteAllText(Path.Combine(broken, BackupRepository.ManifestFileName), "{not json");

        Assert.Single(new BackupRepository(_root).LoadAll());
    }

    [Fact]
    public void Manifest_json_uses_snake_case_for_python_compatibility()
    {
        var json = ManifestJson.Serialize(new BackupManifest { Id = "x", SizeBytes = 5, ServerVersionNum = 170007 });

        Assert.Contains("\"id\":", json);
        Assert.Contains("\"size_bytes\":", json);
        Assert.Contains("\"server_version_num\":", json);
    }

    [Fact]
    public void Sanitize_replaces_invalid_chars()
    {
        Assert.Equal("my_app", BackupRepository.Sanitize("my/app"));
        Assert.Equal("db", BackupRepository.Sanitize("  ..  "));
        Assert.Equal("正常库名", BackupRepository.Sanitize("正常库名"));
    }
}
