using System.Collections.ObjectModel;
using Avalonia.Threading;
using PgSave.Core.Execution;

namespace PgSave.Desktop.Services;

/// <summary>把 Core 的日志/进度回调转到 UI 线程，避免后台线程碰控件。</summary>
public sealed class UiProgressSink : IProgressSink
{
    private const int MaxLines = 800;

    private readonly ObservableCollection<string> _lines;

    public UiProgressSink(ObservableCollection<string> lines) => _lines = lines;

    /// <summary>由当前活动的任务页设置，用于更新「已写入 / 耗时」。</summary>
    public Action<string, long, TimeSpan>? ProgressHandler { get; set; }

    public void Log(LogLevel level, string message)
    {
        var prefix = level switch
        {
            LogLevel.Debug => "[调试] ",
            LogLevel.Warn => "[警告] ",
            LogLevel.Error => "[错误] ",
            _ => string.Empty,
        };
        var line = $"{DateTime.Now:HH:mm:ss} {prefix}{message}";
        Dispatcher.UIThread.Post(() =>
        {
            _lines.Add(line);
            while (_lines.Count > MaxLines) _lines.RemoveAt(0);
        });
    }

    public void Progress(string label, long bytes, TimeSpan elapsed)
    {
        var handler = ProgressHandler;
        if (handler is null) return;
        Dispatcher.UIThread.Post(() => handler(label, bytes, elapsed));
    }

    public void Status(string message) => Log(LogLevel.Info, message);
}
