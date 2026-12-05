using PgSave.Core.Backup;

namespace PgSave.Desktop.ViewModels;

/// <summary>下拉选项集中在一处，避免备份页与设置页各维护一份而漂移。</summary>
public static class OptionsCatalog
{
    public static readonly (string Text, BackupFormat Format)[] Formats =
    {
        ("custom（单文件归档，推荐）", BackupFormat.Custom),
        ("directory（目录，可并行）", BackupFormat.Directory),
        ("plain（纯 SQL 文本）", BackupFormat.Plain),
        ("tar（归档）", BackupFormat.Tar),
    };

    public static IReadOnlyList<string> FormatTexts { get; } =
        Formats.Select(option => option.Text).ToList();

    public static IReadOnlyList<string> Compressions { get; } = new[]
    {
        "zstd:3", "zstd:1", "zstd:6", "gzip:6", "gzip:9", "lz4:1", "none",
    };

    public static IReadOnlyList<string> PlainCompressions { get; } = new[] { "gzip", "zstd", "none" };

    public static BackupFormat FormatOf(string? text) =>
        Formats.FirstOrDefault(option => option.Text == text).Text is null
            ? BackupFormat.Custom
            : Formats.First(option => option.Text == text).Format;

    public static string TextOf(BackupFormat format) =>
        Formats.First(option => option.Format == format).Text;
}
