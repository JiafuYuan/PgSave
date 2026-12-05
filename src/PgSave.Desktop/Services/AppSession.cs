using PgSave.Core.Postgres;

namespace PgSave.Desktop.Services;

/// <summary>连接状态与勾选结果的共享模型，连接页写、备份/还原/定时页读。</summary>
public sealed class AppSession
{
    public PgToolset? Tools { get; set; }

    public PgConnectionOptions? Connection { get; set; }

    public ServerInfo? Server { get; set; }

    public List<string> SelectedDatabases { get; } = new();

    public event EventHandler? SelectionChanged;

    public event EventHandler? ConnectionChanged;

    public bool IsReady => Tools is not null && Connection is not null;

    public string SelectedSummary => SelectedDatabases.Count == 0
        ? "未勾选数据库"
        : $"已勾选 {SelectedDatabases.Count} 个库：{string.Join(", ", SelectedDatabases.Take(4))}"
          + (SelectedDatabases.Count > 4 ? " …" : string.Empty);

    public void SetConnection(PgToolset tools, PgConnectionOptions connection, ServerInfo server)
    {
        Tools = tools;
        Connection = connection;
        Server = server;
        ConnectionChanged?.Invoke(this, EventArgs.Empty);
    }

    public void ClearConnection()
    {
        Tools = null;
        Connection = null;
        Server = null;
        SelectedDatabases.Clear();
        ConnectionChanged?.Invoke(this, EventArgs.Empty);
        SelectionChanged?.Invoke(this, EventArgs.Empty);
    }

    public void SetSelection(IEnumerable<string> names)
    {
        var incoming = names.Distinct(StringComparer.Ordinal).ToList();
        if (incoming.SequenceEqual(SelectedDatabases))
        {
            SelectionChanged?.Invoke(this, EventArgs.Empty);
            return;
        }

        SelectedDatabases.Clear();
        SelectedDatabases.AddRange(incoming);
        SelectionChanged?.Invoke(this, EventArgs.Empty);
    }

    public void RaiseSelectionChanged() => SelectionChanged?.Invoke(this, EventArgs.Empty);
}
