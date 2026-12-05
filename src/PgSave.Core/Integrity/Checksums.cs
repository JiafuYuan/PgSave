using System.Security.Cryptography;

namespace PgSave.Core.Integrity;

/// <summary>
/// 备份指纹：单文件取 SHA-256；directory 格式按相对路径排序后聚合每个文件的摘要，
/// 与文件创建顺序无关，两端实现（CLI / 桌面）结果一致。
/// </summary>
public static class Checksums
{
    public static async Task<string> FileSha256Async(
        string path,
        Action<long>? onProgress = null,
        CancellationToken cancellationToken = default)
    {
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 128 * 1024, true);
        using var sha = SHA256.Create();
        var buffer = new byte[128 * 1024];
        long total = 0;
        int read;
        while ((read = await stream.ReadAsync(buffer, cancellationToken)) > 0)
        {
            sha.TransformBlock(buffer, 0, read, null, 0);
            total += read;
            onProgress?.Invoke(total);
        }

        sha.TransformFinalBlock(buffer, 0, 0);
        return Convert.ToHexString(sha.Hash!).ToLowerInvariant();
    }

    public static async Task<string> TreeSha256Async(
        string directory,
        IProgress<long>? onProgress = null,
        CancellationToken cancellationToken = default)
    {
        var files = Directory
            .EnumerateFiles(directory, "*", SearchOption.AllDirectories)
            .Select(path => (Absolute: path, Relative: Path.GetRelativePath(directory, path).Replace('\\', '/')))
            .OrderBy(item => item.Relative, StringComparer.Ordinal)
            .ToList();

        using var outer = SHA256.Create();
        long done = 0;
        foreach (var (absolute, relative) in files)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var digest = await FileSha256Async(absolute, cancellationToken: cancellationToken);
            var payload = System.Text.Encoding.UTF8.GetBytes("\0" + relative + "\0" + digest);
            outer.TransformBlock(payload, 0, payload.Length, null, 0);
            onProgress?.Report(++done);
        }

        outer.TransformFinalBlock(Array.Empty<byte>(), 0, 0);
        return Convert.ToHexString(outer.Hash!).ToLowerInvariant();
    }

    public static long DirectorySize(string path)
    {
        if (File.Exists(path)) return new FileInfo(path).Length;
        if (!Directory.Exists(path)) return 0;
        return Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories)
            .Sum(file => new FileInfo(file).Length);
    }
}
