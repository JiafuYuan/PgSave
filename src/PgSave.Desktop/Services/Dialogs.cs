using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;

namespace PgSave.Desktop.Services;

/// <summary>Avalonia 没有内置 MessageBox，这里用代码构建小对话框。</summary>
public static class Dialogs
{
    public static Window? Owner { get; set; }

    public static async Task<bool> ConfirmAsync(string title, string message,
        string okText = "确定", string cancelText = "取消", bool danger = false)
    {
        var window = CreateWindow(title, 460);

        var body = new TextBlock
        {
            Text = message,
            TextWrapping = TextWrapping.Wrap,
            FontSize = 13,
            Foreground = Brush.Parse("#374151"),
            Margin = new Thickness(0, 0, 0, 18),
        };

        var ok = new Button
        {
            Content = okText,
            MinWidth = 88,
            HorizontalContentAlignment = HorizontalAlignment.Center,
        };
        ok.Classes.Add(danger ? "danger" : "primary");

        var cancel = new Button { Content = cancelText, MinWidth = 88, HorizontalContentAlignment = HorizontalAlignment.Center };
        cancel.Classes.Add("ghost");

        ok.Click += (_, _) => window.Close(true);
        cancel.Click += (_, _) => window.Close(false);

        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Spacing = 10,
            Children = { cancel, ok },
        };

        window.Content = new StackPanel { Margin = new Thickness(22), Spacing = 0, Children = { body, buttons } };

        return Owner is null ? false : await window.ShowDialog<bool>(Owner);
    }

    public static async Task AlertAsync(string title, string message, string okText = "知道了")
    {
        var window = CreateWindow(title, 460);
        var body = new TextBlock
        {
            Text = message,
            TextWrapping = TextWrapping.Wrap,
            FontSize = 13,
            Foreground = Brush.Parse("#374151"),
            Margin = new Thickness(0, 0, 0, 18),
        };
        var ok = new Button { Content = okText, MinWidth = 88, HorizontalAlignment = HorizontalAlignment.Right };
        ok.Classes.Add("primary");
        ok.Click += (_, _) => window.Close(true);

        window.Content = new StackPanel { Margin = new Thickness(22), Children = { body, ok } };
        if (Owner is not null) await window.ShowDialog<bool>(Owner);
    }

    public static async Task<string?> PickFolderAsync(string title, string? startPath)
    {
        if (Owner is null) return null;
        var options = new FolderPickerOpenOptions { Title = title, AllowMultiple = false };
        if (!string.IsNullOrWhiteSpace(startPath) && Directory.Exists(startPath))
        {
            try
            {
                var folder = await Owner.StorageProvider.TryGetFolderFromPathAsync(Path.GetFullPath(startPath));
                if (folder is not null) options.SuggestedStartLocation = folder;
            }
            catch (Exception)
            {
                // 起始目录不可用时忽略
            }
        }

        var folders = await Owner.StorageProvider.OpenFolderPickerAsync(options);
        return folders.Count > 0 ? folders[0].TryGetLocalPath() : null;
    }

    private static Window CreateWindow(string title, double width) => new()
    {
        Title = title,
        Width = width,
        SizeToContent = SizeToContent.Height,
        CanResize = false,
        ShowInTaskbar = false,
        WindowStartupLocation = WindowStartupLocation.CenterOwner,
        Background = Brushes.White,
    };
}
