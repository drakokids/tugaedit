using System.Collections.ObjectModel;
using System.Data.Common;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using TugaEdit.App.Localization;
using TugaEdit.App.Services;
using TugaEdit.Core.Database;
using TugaEdit.Core.Projects;

namespace TugaEdit.App.ViewModels;

/// <summary>
/// The Database page (sidebar): the project's connections (project.json "databases") as a schema tree, and
/// query tabs. Passwords stay in the app's database (or only in memory, when not remembered).
/// </summary>
public sealed partial class MainWindowViewModel : IDbQueryHost
{
    /// <summary>Passwords typed but not remembered: kept until the app closes. Key: project folder + connection.</summary>
    private readonly Dictionary<(string, string), string> _sessionPasswords = [];

    private string _dbSignature = "";

    public ObservableCollection<DbNodeViewModel> DbConnections { get; } = [];

    public bool HasDbConnections => DbConnections.Count > 0;

    /// <summary>Rebuilds the tree when the project's connections changed (keeps it, and what is expanded, otherwise).</summary>
    private void RebuildDatabases()
    {
        var databases = ActiveProject.Config?.Databases ?? [];
        var signature = (ActiveProject.RootFolder ?? "") + JsonSerializer.Serialize(databases, ProjectConfig.Options);
        if (signature == _dbSignature) return;
        _dbSignature = signature;
        DbConnections.Clear();
        foreach (var info in databases) DbConnections.Add(DbNodeViewModel.ForConnection(info, this));
        OnPropertyChanged(nameof(HasDbConnections));
    }

    // ---- connections

    private string DbProjectKey => ActiveProject.RootFolder ?? "";

    /// <summary>Opens a connection, asking for the password when none is known. Null when the user gave up.</summary>
    public async Task<DbConnection?> OpenDbAsync(DbConnectionInfo info, string projectRoot, CancellationToken cancel = default)
    {
        string? password = null;
        if (info.NeedsPassword)
        {
            password = await KnownPasswordAsync(projectRoot, info.Name);
            if (password is null)
            {
                var answer = await _dialogs.AskPasswordAsync(Loc.Instance.Plain("Db_PasswordTitle"),
                    Loc.Instance.Format("Db_PasswordPrompt", info.Name, info.Summary));
                if (answer is null) return null;
                password = answer.Password;
                await RememberPasswordAsync(projectRoot, info.Name, password, answer.Remember);
            }
        }
        if (info.Engine == DbEngine.Sqlite && !File.Exists(info.ResolveFile(projectRoot)))
            throw new FileNotFoundException(Loc.Instance.Format("Db_FileMissing", info.ResolveFile(projectRoot)));
        var connection = info.CreateConnection(projectRoot, password);
        try
        {
            await connection.OpenAsync(cancel);
            return connection;
        }
        catch
        {
            await connection.DisposeAsync();
            throw;
        }
    }

    private async Task<string?> KnownPasswordAsync(string projectRoot, string name)
    {
        if (_sessionPasswords.TryGetValue((projectRoot, name), out var session)) return session;
        return _dbSecrets is null ? null : await _dbSecrets.GetPasswordAsync(projectRoot, name);
    }

    private async Task RememberPasswordAsync(string projectRoot, string name, string password, bool remember)
    {
        _sessionPasswords[(projectRoot, name)] = password;
        if (_dbSecrets is null) return;
        if (remember) await _dbSecrets.SetPasswordAsync(projectRoot, name, password);
        else await _dbSecrets.RemovePasswordAsync(projectRoot, name);
    }

    private async Task ForgetPasswordAsync(string projectRoot, string name)
    {
        _sessionPasswords.Remove((projectRoot, name));
        if (_dbSecrets is not null) await _dbSecrets.RemovePasswordAsync(projectRoot, name);
    }

    /// <summary>For "Test" in the connection window: null when it connects, else the error.</summary>
    private async Task<string?> TestDbConnectionAsync(string projectRoot, string? oldName, DbConnectionInfo info, string? typedPassword)
    {
        try
        {
            var password = typedPassword ?? (oldName is null ? null : await KnownPasswordAsync(projectRoot, oldName)) ?? "";
            if (info.Engine == DbEngine.Sqlite && !File.Exists(info.ResolveFile(projectRoot)))
                return Loc.Instance.Format("Db_FileMissing", info.ResolveFile(projectRoot));
            await using var connection = info.CreateConnection(projectRoot, info.NeedsPassword ? password : null);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            await Task.Run(() => connection.OpenAsync(timeout.Token));
            return null;
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            return e.Message;
        }
    }

    [RelayCommand]
    private async Task AddDbConnection()
    {
        if (RootFolder is not { } root) return;
        var existing = ActiveProject.Config?.Databases ?? [];
        var info = new DbConnectionInfo { Name = existing.Count == 0 ? "dev" : "", Engine = DbEngine.MySql, Host = "localhost" };
        var editor = new DbConnectionEditViewModel(info, isNew: true, existing.Select(d => d.Name).ToList(), hasStoredPassword: false,
            (i, pw) => TestDbConnectionAsync(root, null, i, pw));
        if (!await _dialogs.EditDbConnectionAsync(editor)) return;
        var added = editor.ToInfo();
        if (added.NeedsPassword) await RememberPasswordAsync(root, added.Name, editor.Password, editor.RememberPassword);
        await SaveDatabasesAsync([.. existing.Select(d => d.Clone()), added]);
    }

    [RelayCommand]
    private async Task EditDbConnection(DbNodeViewModel? node)
    {
        if (RootFolder is not { } root || node?.Connection is not { } info) return;
        var list = (ActiveProject.Config?.Databases ?? []).Select(d => d.Clone()).ToList();
        var index = list.FindIndex(d => d.Name == info.Name);
        if (index < 0) return;
        var stored = await KnownPasswordAsync(root, info.Name) is not null;
        var editor = new DbConnectionEditViewModel(info, isNew: false,
            list.Where((_, i) => i != index).Select(d => d.Name).ToList(), stored,
            (i, pw) => TestDbConnectionAsync(root, info.Name, i, pw));
        if (!await _dialogs.EditDbConnectionAsync(editor)) return;
        var updated = editor.ToInfo();

        var password = editor.Password.Length > 0 ? editor.Password : await KnownPasswordAsync(root, info.Name);
        await ForgetPasswordAsync(root, info.Name);
        // Not remembered and none typed: it will be asked when connecting. Remembered and none known: no password.
        if (updated.NeedsPassword && (password is not null || editor.RememberPassword))
            await RememberPasswordAsync(root, updated.Name, password ?? "", editor.RememberPassword);

        list[index] = updated;
        await SaveDatabasesAsync(list);
    }

    [RelayCommand]
    private async Task RemoveDbConnection(DbNodeViewModel? node)
    {
        if (RootFolder is not { } root || node?.Connection is not { } info) return;
        if (!await _dialogs.ConfirmAsync(Loc.Instance.Plain("Db_RemoveTitle"), Loc.Instance.Format("Db_RemoveQuestion", info.Name),
                Loc.Instance.Plain("Db_Remove")))
            return;
        await ForgetPasswordAsync(root, info.Name);
        await SaveDatabasesAsync((ActiveProject.Config?.Databases ?? []).Where(d => d.Name != info.Name).Select(d => d.Clone()).ToList());
    }

    [RelayCommand]
    private async Task ForgetDbPassword(DbNodeViewModel? node)
    {
        if (RootFolder is not { } root || node?.Connection is not { } info) return;
        await ForgetPasswordAsync(root, info.Name);
        StatusText = Loc.Instance.Format("Db_PasswordForgotten", info.Name);
    }

    [RelayCommand]
    private async Task RefreshDbNode(DbNodeViewModel? node)
    {
        if (node is null) return;
        await node.ReloadAsync();
    }

    private async Task SaveDatabasesAsync(List<DbConnectionInfo> databases)
    {
        if (RootFolder is not { } root) return;
        var config = ActiveProject.Config ?? new ProjectConfig();
        config.Databases = databases;
        try
        {
            config.Save(root);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            StatusText = Loc.Instance.Format("Status_SaveError", e.Message);
            return;
        }
        await OfferGitIgnoreAsync(root);
        await ActiveProject.ReloadRunConfigAsync();
    }

    // ---- tree

    /// <summary>Children of a tree node, read from the database.</summary>
    internal async Task<IReadOnlyList<DbNodeViewModel>> LoadDbChildrenAsync(DbNodeViewModel node)
    {
        var root = DbProjectKey;
        var info = node.Connection!;
        await using var connection = await OpenDbAsync(info, root);
        if (connection is null) return [];
        return await Task.Run(async () =>
        {
            IReadOnlyList<DbObject> objects = node.Kind switch
            {
                DbNodeKind.Connection => await DbSchemaReader.TopLevelAsync(connection, info.Engine),
                DbNodeKind.Schema => await DbSchemaReader.TablesAsync(connection, info.Engine, node.Name),
                DbNodeKind.Columns => await DbSchemaReader.ColumnsAsync(connection, info.Engine, node.Schema, node.Table!),
                DbNodeKind.Indexes => await DbSchemaReader.IndexesAsync(connection, info.Engine, node.Schema, node.Table!),
                _ => [],
            };
            return (IReadOnlyList<DbNodeViewModel>)objects.Select(o => DbNodeViewModel.For(o, info, this)).ToList();
        });
    }

    // ---- queries

    private int _queryNumber;

    [RelayCommand]
    private void NewDbQuery(DbNodeViewModel? node)
    {
        if (node?.Connection is not { } info) return;
        OpenQueryTab(info, "");
    }

    [RelayCommand]
    private async Task OpenDbTable(DbNodeViewModel? node)
    {
        if (node is not { Kind: DbNodeKind.Table or DbNodeKind.View, Connection: { } info }) return;
        var tab = OpenQueryTab(info, DbConnectionInfo.SelectTop(info.Engine, node.Schema, node.Name, 100));
        await tab.RunAllCommand.ExecuteAsync(null);
    }

    [RelayCommand]
    private async Task CopyDbName(DbNodeViewModel? node)
    {
        if (node is null) return;
        await _dialogs.SetClipboardTextAsync(node.Name);
    }

    public DbQueryTabViewModel OpenQueryTab(DbConnectionInfo info, string sql)
    {
        var tab = new DbQueryTabViewModel(info.Clone(), DbProjectKey, this, sql, ++_queryNumber);
        Tabs.Add(tab);
        ActiveTab = tab;
        return tab;
    }

    // ---- IDbQueryHost

    IDialogService IDbQueryHost.Dialogs => _dialogs;

    int IDbQueryHost.MaxRows
    {
        get => _settings.Current.DbMaxRows;
        set => _ = _settings.UpdateAsync(s => s.DbMaxRows = value);
    }

    Task<DbConnection?> IDbQueryHost.OpenAsync(DbConnectionInfo info, string projectRoot, CancellationToken cancel) =>
        OpenDbAsync(info, projectRoot, cancel);

    async Task IDbQueryHost.AddHistoryAsync(string projectRoot, string connection, string sql)
    {
        if (_dbSecrets is not null) await _dbSecrets.AddHistoryAsync(projectRoot, connection, sql);
    }

    async Task<IReadOnlyList<string>> IDbQueryHost.HistoryAsync(string projectRoot, string connection) =>
        _dbSecrets is null ? [] : await _dbSecrets.HistoryAsync(projectRoot, connection);
}

public enum DbNodeKind
{
    Connection,
    Schema,
    Table,
    View,
    /// <summary>"Columns" folder of a table (lazy).</summary>
    Columns,
    /// <summary>"Indexes" folder of a table (lazy).</summary>
    Indexes,
    Column,
    Index,
    /// <summary>Loading… / error / empty.</summary>
    Message,
}

/// <summary>A node of the Database tree. Children are read when it is first expanded.</summary>
public sealed partial class DbNodeViewModel : ObservableObject
{
    private DbNodeViewModel(DbNodeKind kind, string name, DbConnectionInfo? connection, MainWindowViewModel? owner)
    {
        Kind = kind;
        Name = name;
        Connection = connection;
        Owner = owner;
        if (IsExpandable) Children.Add(Message(Loc.Instance.Plain("Db_Loading")));
    }

    public DbNodeKind Kind { get; }
    public string Name { get; }
    public string? Detail { get; private init; }
    public string? Schema { get; private init; }
    public string? Table { get; private init; }
    public DbConnectionInfo? Connection { get; }

    /// <summary>The window's view model (context menus reach its commands through it).</summary>
    public MainWindowViewModel? Owner { get; }

    public ObservableCollection<DbNodeViewModel> Children { get; } = [];

    public bool IsExpandable => Kind is DbNodeKind.Connection or DbNodeKind.Schema or DbNodeKind.Table or DbNodeKind.View
        or DbNodeKind.Columns or DbNodeKind.Indexes;

    public bool IsConnection => Kind == DbNodeKind.Connection;
    public bool IsSchema => Kind == DbNodeKind.Schema;
    public bool IsTableOrView => Kind is DbNodeKind.Table or DbNodeKind.View;
    public bool IsView => Kind == DbNodeKind.View;
    public bool IsTable => Kind == DbNodeKind.Table;
    public bool IsFolder => Kind is DbNodeKind.Columns or DbNodeKind.Indexes;
    public bool IsColumn => Kind == DbNodeKind.Column;
    public bool IsIndex => Kind == DbNodeKind.Index;
    public bool IsMessage => Kind == DbNodeKind.Message;
    public bool HasName => !IsMessage;

    [ObservableProperty] private bool _isExpanded;
    [ObservableProperty] private bool _isError;

    private bool _loaded;

    /// <summary>Completes when the last load is done (tests wait on it).</summary>
    public Task Loading { get; private set; } = Task.CompletedTask;

    partial void OnIsExpandedChanged(bool value)
    {
        if (value && !_loaded && IsExpandable) Loading = LoadAsync();
    }

    /// <summary>Reads the children again (also expands the node).</summary>
    public Task ReloadAsync()
    {
        if (!IsExpandable) return Task.CompletedTask;
        _loaded = false;
        if (!IsExpanded) IsExpanded = true; // loads
        else Loading = LoadAsync();
        return Loading;
    }

    private async Task LoadAsync()
    {
        _loaded = true;
        if (Kind is DbNodeKind.Table or DbNodeKind.View)
        {
            // Two fixed folders; their content is read when opened.
            SetChildren([Folder(DbNodeKind.Columns), Folder(DbNodeKind.Indexes)]);
            return;
        }
        SetChildren([Message(Loc.Instance.Plain("Db_Loading"))]);
        try
        {
            var children = await Owner!.LoadDbChildrenAsync(this);
            SetChildren(children.Count > 0 ? children : [Message(Loc.Instance.Plain("Db_Empty"))]);
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            _loaded = false; // try again next time
            var error = Message(e.Message);
            error.IsError = true;
            SetChildren([error]);
        }
    }

    private void SetChildren(IReadOnlyList<DbNodeViewModel> children)
    {
        Children.Clear();
        foreach (var child in children) Children.Add(child);
    }

    private DbNodeViewModel Folder(DbNodeKind kind) =>
        new(kind, Loc.Instance.Plain(kind == DbNodeKind.Columns ? "Db_Columns" : "Db_Indexes"), Connection, Owner)
        {
            Schema = Schema, Table = Name,
        };

    private static DbNodeViewModel Message(string text) => new(DbNodeKind.Message, text, null, null);

    public static DbNodeViewModel ForConnection(DbConnectionInfo info, MainWindowViewModel owner) =>
        new(DbNodeKind.Connection, info.Name, info, owner) { Detail = DbConnectionInfo.EngineName(info.Engine) + " · " + info.Summary };

    public static DbNodeViewModel For(DbObject o, DbConnectionInfo info, MainWindowViewModel owner)
    {
        var kind = o.Kind switch
        {
            DbObjectKind.Schema => DbNodeKind.Schema,
            DbObjectKind.Table => DbNodeKind.Table,
            DbObjectKind.View => DbNodeKind.View,
            DbObjectKind.Column => DbNodeKind.Column,
            _ => DbNodeKind.Index,
        };
        return new DbNodeViewModel(kind, o.Name, info, owner) { Schema = o.Schema, Table = o.Table, Detail = o.Detail };
    }
}
