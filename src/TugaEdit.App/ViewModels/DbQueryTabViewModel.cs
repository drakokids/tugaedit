using System.Collections.ObjectModel;
using System.Data;
using System.Data.Common;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using TugaEdit.App.Localization;
using TugaEdit.App.Services;
using TugaEdit.Core.Database;

namespace TugaEdit.App.ViewModels;

/// <summary>What a query tab needs from the window.</summary>
public interface IDbQueryHost
{
    IDialogService Dialogs { get; }

    /// <summary>Rows read per result (setting shared by every query tab).</summary>
    int MaxRows { get; set; }

    /// <summary>An open connection (asks for the password when needed); null when the user gave up.</summary>
    Task<DbConnection?> OpenAsync(DbConnectionInfo info, string projectRoot, CancellationToken cancel);

    Task AddHistoryAsync(string projectRoot, string connection, string sql);
    Task<IReadOnlyList<string>> HistoryAsync(string projectRoot, string connection);
}

/// <summary>
/// A query tab of the Database page: SQL editor, run all / selection, cancel, history and the results.
/// It keeps its own connection open, so session state (USE, SET, temporary tables, transactions) carries on
/// from one run to the next.
/// </summary>
public sealed partial class DbQueryTabViewModel : TabViewModel
{
    private readonly IDbQueryHost _host;
    private readonly int _number;
    private DbConnection? _connection;
    private CancellationTokenSource? _cancel;

    public DbQueryTabViewModel(DbConnectionInfo info, string projectRoot, IDbQueryHost host, string sql, int number)
        : base(null, false)
    {
        Info = info;
        ProjectRoot = projectRoot;
        _host = host;
        _number = number;
        _sql = sql;
        _ = LoadHistoryAsync();
    }

    public DbConnectionInfo Info { get; }
    public string ProjectRoot { get; }

    public override string Title => Loc.Instance.Format("Db_QueryTitle", Info.Name, _number);

    public string ConnectionText => DbConnectionInfo.EngineName(Info.Engine) + " · " + Info.Summary;

    [ObservableProperty] private string _sql;

    /// <summary>The editor's selection (set by the view). Run uses it when not empty.</summary>
    [ObservableProperty] private string _selectedSql = "";

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RunCommand), nameof(RunAllCommand), nameof(CancelCommand))]
    private bool _isRunning;

    [ObservableProperty] private string? _statusMessage;
    [ObservableProperty] private string? _errorMessage;
    [ObservableProperty] private DbResultViewModel? _selectedResult;

    public ObservableCollection<DbResultViewModel> Results { get; } = [];
    public ObservableCollection<string> History { get; } = [];

    public bool HasHistory => History.Count > 0;

    public bool HasResults => Results.Count > 0;

    public IReadOnlyList<int> RowLimits { get; } = [100, 500, 1000, 5000, 10000, 50000];

    public int MaxRows
    {
        get => _host.MaxRows;
        set
        {
            if (value <= 0 || value == _host.MaxRows) return;
            _host.MaxRows = value;
            OnPropertyChanged();
        }
    }

    /// <summary>Completes when the last run is done (tests wait on it).</summary>
    public Task Running { get; private set; } = Task.CompletedTask;

    private bool CanRun => !IsRunning;

    /// <summary>Runs the selection, or everything when nothing is selected.</summary>
    [RelayCommand(CanExecute = nameof(CanRun))]
    private Task Run() => Execute(SelectedSql.Trim().Length > 0 ? SelectedSql : Sql);

    [RelayCommand(CanExecute = nameof(CanRun))]
    private Task RunAll() => Execute(Sql);

    [RelayCommand(CanExecute = nameof(IsRunning))]
    private void Cancel() => _cancel?.Cancel();

    [RelayCommand]
    private void UseHistory(string? sql)
    {
        if (sql is not null) Sql = sql;
    }

    [RelayCommand]
    private async Task CopyCsv(DbResultViewModel? result)
    {
        if ((result ?? SelectedResult) is { HasRows: true } r) await _host.Dialogs.SetClipboardTextAsync(r.Set.ToCsv());
    }

    [RelayCommand]
    private async Task CopyJson(DbResultViewModel? result)
    {
        if ((result ?? SelectedResult) is { HasRows: true } r) await _host.Dialogs.SetClipboardTextAsync(r.Set.ToJson());
    }

    private Task Execute(string sql)
    {
        Running = ExecuteAsync(sql);
        return Running;
    }

    private async Task ExecuteAsync(string sql)
    {
        if (sql.Trim().Length == 0 || IsRunning) return;

        var risks = SqlSafety.Check(sql);
        if (risks.Count > 0)
        {
            var lines = risks.Select(r => "• " + Loc.Instance.Plain("Db_Risk_" + r.Risk) + "\n   " + r.Statement);
            if (!await _host.Dialogs.ConfirmAsync(Loc.Instance.Plain("Db_RiskTitle"),
                    Loc.Instance.Plain("Db_RiskQuestion") + "\n\n" + string.Join("\n", lines), Loc.Instance.Plain("Db_RunAnyway")))
                return;
        }

        IsRunning = true;
        ErrorMessage = null;
        Results.Clear();
        SelectedResult = null;
        OnPropertyChanged(nameof(HasResults));
        StatusMessage = Loc.Instance.Plain("Db_Running");
        using var cancel = _cancel = new CancellationTokenSource();
        try
        {
            if (_connection is not { State: ConnectionState.Open })
            {
                if (_connection is not null) await _connection.DisposeAsync();
                _connection = await _host.OpenAsync(Info, ProjectRoot, cancel.Token);
                if (_connection is null)
                {
                    StatusMessage = null;
                    return;
                }
            }
            var connection = _connection;
            var maxRows = MaxRows;
            var result = await Task.Run(() => DbQueryRunner.ExecuteAsync(connection, Info.Engine, sql, maxRows, cancel.Token), cancel.Token);
            ShowResult(result);
            await _host.AddHistoryAsync(ProjectRoot, Info.Name, sql.Trim());
            await LoadHistoryAsync();
        }
        catch (OperationCanceledException)
        {
            StatusMessage = Loc.Instance.Plain("Db_Cancelled");
        }
        catch (Exception e) when (e is DbException or InvalidOperationException or IOException or TimeoutException
                                      or System.Net.Sockets.SocketException or ArgumentException or NotSupportedException)
        {
            StatusMessage = null;
            ErrorMessage = e.Message;
            if (_connection is { State: not ConnectionState.Open }) _connection = null;
        }
        finally
        {
            _cancel = null;
            IsRunning = false;
        }
    }

    private void ShowResult(DbQueryResult result)
    {
        Results.Clear();
        var index = 0;
        foreach (var set in result.Sets.Where(s => s.HasRows))
            Results.Add(new DbResultViewModel(set, ++index));
        SelectedResult = Results.FirstOrDefault();
        OnPropertyChanged(nameof(HasResults));

        var parts = new List<string>();
        if (result.Sets.Any(s => s.HasRows))
        {
            var rows = result.TotalRows;
            parts.Add(Loc.Instance.Format(rows == 1 ? "Db_OneRow" : "Db_Rows", rows));
            if (result.Sets.Any(s => s.Truncated)) parts.Add(Loc.Instance.Format("Db_Truncated", MaxRows));
        }
        if (result.Sets.Any(s => s.RecordsAffected >= 0))
            parts.Add(Loc.Instance.Format("Db_Affected", result.TotalAffected));
        if (parts.Count == 0) parts.Add(Loc.Instance.Plain("Db_Done"));
        parts.Add(FormatElapsed(result.Elapsed));
        StatusMessage = string.Join(" · ", parts);
    }

    internal static string FormatElapsed(TimeSpan elapsed) => elapsed.TotalSeconds < 1
        ? $"{elapsed.TotalMilliseconds:0} ms"
        : elapsed.TotalSeconds.ToString("0.00", CultureInfo.InvariantCulture) + " s";

    private async Task LoadHistoryAsync()
    {
        try
        {
            var history = await _host.HistoryAsync(ProjectRoot, Info.Name);
            History.Clear();
            foreach (var sql in history) History.Add(sql);
            OnPropertyChanged(nameof(HasHistory));
        }
        catch (Exception e) when (e is DbException or IOException or InvalidOperationException)
        {
            // History is a convenience: never in the way.
        }
    }

    public override void Dispose()
    {
        _cancel?.Cancel();
        _connection?.Dispose();
        _connection = null;
        base.Dispose();
    }
}

/// <summary>One grid of results (a query may return several).</summary>
public sealed class DbResultViewModel(DbResultSet set, int index)
{
    public DbResultSet Set { get; } = set;
    public int Index { get; } = index;

    public IReadOnlyList<string> Columns => Set.Columns;
    public bool HasRows => Set.HasRows;

    /// <summary>The values as shown (one string per column).</summary>
    public IReadOnlyList<string[]> Rows { get; } =
        set.Rows.Select(r => r.Select(DbResultSet.Display).ToArray()).ToList();

    public string Title => Loc.Instance.Format("Db_ResultTitle", Index, Set.Rows.Count) + (Set.Truncated ? "+" : "");
}
