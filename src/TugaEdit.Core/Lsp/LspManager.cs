namespace TugaEdit.Core.Lsp;

public enum LspServerState
{
    Starting,
    Running,
    /// <summary>The program isn't installed (or not where we look).</summary>
    NotInstalled,
    /// <summary>It died or failed to start; restarted a few times, then left stopped.</summary>
    Failed,
    Stopped,
}

/// <summary>A server as Settings shows it.</summary>
public sealed class LspServerStatus
{
    internal LspServerStatus(LspServerConfig config, string root, string language)
    {
        Config = config;
        Root = root;
        Language = language;
    }

    public LspServerConfig Config { get; }
    public string Root { get; }
    public string Language { get; }
    public string Name => Config.DisplayName;
    public LspServerState State { get; internal set; }

    /// <summary>Why it isn't running (error, stderr tail), or the server's name and version.</summary>
    public string? Message { get; internal set; }

    internal LspClient? Client { get; set; }
    internal Task? Starting { get; set; }
    internal int Restarts { get; set; }
    internal HashSet<string> Opened { get; } = new(StringComparer.Ordinal);
    internal DateTime FirstRestart { get; set; }
}

/// <summary>
/// The language servers of the open files: one per (server, root folder), started when the first file that
/// needs it is opened. Keeps every server told about the open documents; when one dies it is restarted
/// (at most 3 times in 3 minutes) and gets the documents again. Events come from background threads.
/// </summary>
public sealed class LspManager : IDisposable
{
    private readonly Func<LspServerConfig, string, LspTransport> _start;
    private readonly object _lock = new();
    private readonly Dictionary<string, LspServerStatus> _servers = new(StringComparer.Ordinal);
    private readonly Dictionary<string, OpenDocument> _documents = new(PathComparer);
    private readonly Dictionary<(string Server, string Path), IReadOnlyList<LspDiagnostic>> _diagnostics = new();
    private bool _disposed;

    private static readonly StringComparer PathComparer = OperatingSystem.IsLinux() ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase;

    /// <param name="start">Starts a server; default: the program as a process (tests give an in-process one).</param>
    public LspManager(Func<LspServerConfig, string, LspTransport>? start = null)
    {
        _start = start ?? LspTransport.Start;
    }

    public bool Enabled { get; set; } = true;

    /// <summary>Restart delay after a crash (shorter in tests).</summary>
    public TimeSpan RestartDelay { get; set; } = TimeSpan.FromSeconds(1);

    /// <summary>A server started, stopped or failed.</summary>
    public event Action? ServersChanged;

    /// <summary>The problems of a file changed.</summary>
    public event Action<string>? DiagnosticsChanged;

    /// <summary>A server's message (showMessage / logMessage): server name, type, text.</summary>
    public event Action<string, int, string>? ServerMessage;

    /// <summary>Applies a workspace edit asked for by a server (set by the app).</summary>
    public Func<LspWorkspaceEdit, Task<bool>>? ApplyEdit { get; set; }

    public IReadOnlyList<LspServerStatus> Servers
    {
        get
        {
            lock (_lock) return _servers.Values.ToList();
        }
    }

    private sealed class OpenDocument(string path, string languageId, IReadOnlyList<LspServerStatus> servers)
    {
        public string Path { get; } = path;
        public string LanguageId { get; } = languageId;
        public IReadOnlyList<LspServerStatus> Servers { get; } = servers;
        public int Version { get; set; } = 1;
        public string Text { get; set; } = "";
    }

    // ---------------------------------------------------------------- documents

    /// <summary>A file was opened: its servers start (if needed) and are told about it.</summary>
    public void Open(string path, string text, IReadOnlyList<LspServerConfig> configs, string language, string? projectRoot)
    {
        if (!Enabled || _disposed || configs.Count == 0) return;
        path = Path.GetFullPath(path);
        OpenDocument document;
        lock (_lock)
        {
            if (_documents.ContainsKey(path)) return;
            var servers = configs.Where(c => !string.IsNullOrWhiteSpace(c.Command))
                .Select(c => GetOrAddServer(c, c.RootFor(path, projectRoot), language)).ToList();
            if (servers.Count == 0) return;
            document = new OpenDocument(path, configs[0].LanguageIdFor(path, language), servers) { Text = text };
            _documents[path] = document;
        }
        foreach (var server in document.Servers) _ = SendOpenAsync(server, document);
    }

    public void Change(string path, string text)
    {
        path = Path.GetFullPath(path);
        OpenDocument? document;
        int version;
        lock (_lock)
        {
            if (!_documents.TryGetValue(path, out document) || document.Text == text) return;
            document.Text = text;
            version = ++document.Version;
        }
        foreach (var server in document.Servers)
            _ = WithClientAsync(server, client => client.ChangeAsync(path, version, text));
    }

    public void Saved(string path, string text)
    {
        path = Path.GetFullPath(path);
        OpenDocument? document;
        lock (_lock)
            if (!_documents.TryGetValue(path, out document)) return;
        Change(path, text);
        foreach (var server in document.Servers)
            _ = WithClientAsync(server, client => client.SaveAsync(path, text));
    }

    public void Close(string path)
    {
        path = Path.GetFullPath(path);
        OpenDocument? document;
        lock (_lock)
        {
            if (!_documents.Remove(path, out document)) return;
            foreach (var key in _diagnostics.Keys.Where(k => PathComparer.Equals(k.Path, path)).ToList()) _diagnostics.Remove(key);
        }
        DiagnosticsChanged?.Invoke(path);
        foreach (var server in document.Servers)
        {
            bool wasOpened;
            lock (_lock) wasOpened = server.Opened.Remove(path);
            if (wasOpened) _ = WithClientAsync(server, client => client.CloseAsync(path));
        }
    }

    /// <summary>Save As: the old path closes, the new one opens.</summary>
    public void Rename(string oldPath, string newPath, string text, IReadOnlyList<LspServerConfig> configs, string language, string? projectRoot)
    {
        Close(oldPath);
        Open(newPath, text, configs, language, projectRoot);
    }

    public bool IsOpen(string path)
    {
        lock (_lock) return _documents.ContainsKey(Path.GetFullPath(path));
    }

    // ---------------------------------------------------------------- diagnostics

    /// <summary>Every problem known, per file (all servers together).</summary>
    public IReadOnlyDictionary<string, IReadOnlyList<LspDiagnostic>> AllDiagnostics()
    {
        lock (_lock)
            return _diagnostics.Where(p => p.Value.Count > 0)
                .GroupBy(p => p.Key.Path, PathComparer)
                .ToDictionary(g => g.Key, g => (IReadOnlyList<LspDiagnostic>)g.SelectMany(p => p.Value).OrderBy(d => d.Range.Start.Line)
                    .ThenBy(d => d.Range.Start.Character).ToList(), PathComparer);
    }

    public IReadOnlyList<LspDiagnostic> DiagnosticsFor(string path)
    {
        path = Path.GetFullPath(path);
        lock (_lock)
            return _diagnostics.Where(p => PathComparer.Equals(p.Key.Path, path)).SelectMany(p => p.Value)
                .OrderBy(d => d.Range.Start.Line).ThenBy(d => d.Range.Start.Character).ToList();
    }

    // ---------------------------------------------------------------- requests (first server that can)

    private async Task<T?> FirstAsync<T>(string path, Func<LspClient, bool> can, Func<LspClient, Task<T>> request) where T : class
    {
        foreach (var client in await ClientsForAsync(path))
            if (can(client)) return await request(client);
        return null;
    }

    public async Task<IReadOnlyList<LspLocation>> DefinitionAsync(string path, LspPosition position, CancellationToken ct = default) =>
        await FirstAsync(path, c => c.CanGoToDefinition, c => c.DefinitionAsync(Path.GetFullPath(path), position, ct)) ?? [];

    public async Task<IReadOnlyList<LspLocation>> ReferencesAsync(string path, LspPosition position, CancellationToken ct = default) =>
        await FirstAsync(path, c => c.CanFindReferences, c => c.ReferencesAsync(Path.GetFullPath(path), position, ct)) ?? [];

    /// <summary>Hover from every server that has one (e.g. gopls and a linter), joined.</summary>
    public async Task<string?> HoverAsync(string path, LspPosition position, CancellationToken ct = default)
    {
        var parts = new List<string>();
        foreach (var client in await ClientsForAsync(path))
            if (client.CanHover && await client.HoverAsync(Path.GetFullPath(path), position, ct) is { } text)
                parts.Add(text);
        return parts.Count == 0 ? null : string.Join("\n\n", parts);
    }

    public async Task<IReadOnlyList<LspTextEdit>?> FormatAsync(string path, int tabSize, bool insertSpaces, LspRange? range = null,
        CancellationToken ct = default) =>
        await FirstAsync(path, c => range is null ? c.CanFormat : c.CanFormatRange,
            c => c.FormatAsync(Path.GetFullPath(path), tabSize, insertSpaces, range, ct));

    /// <summary>Whether a server of the file formats it on save.</summary>
    public bool FormatsOnSave(string path)
    {
        lock (_lock)
            return _documents.TryGetValue(Path.GetFullPath(path), out var document) && document.Servers.Any(s => s.Config.FormatOnSave);
    }

    /// <summary>Quick fixes and refactorings for a range, from all servers (with the server that gives each one).</summary>
    public async Task<IReadOnlyList<(LspClient Client, LspCodeAction Action)>> CodeActionsAsync(string path, LspRange range,
        CancellationToken ct = default)
    {
        var full = Path.GetFullPath(path);
        var result = new List<(LspClient, LspCodeAction)>();
        foreach (var client in await ClientsForAsync(path))
        {
            if (!client.CanCodeAction) continue;
            IReadOnlyList<LspDiagnostic> own;
            lock (_lock)
                own = _diagnostics.GetValueOrDefault((client.Config.Key + "|" + client.Root, full)) ?? [];
            var near = own.Where(d => d.Range.Intersects(range)).ToList();
            try
            {
                foreach (var action in await client.CodeActionsAsync(full, range, near, ct)) result.Add((client, action));
            }
            catch (LspException)
            {
                // one server failing doesn't hide the others' fixes
            }
        }
        return result.OrderByDescending(r => r.Item2.IsPreferred).ToList();
    }

    /// <summary>The running clients of an open file (waiting for ones still starting).</summary>
    private async Task<IReadOnlyList<LspClient>> ClientsForAsync(string path)
    {
        OpenDocument? document;
        lock (_lock)
            if (!_documents.TryGetValue(Path.GetFullPath(path), out document)) return [];
        var clients = new List<LspClient>();
        foreach (var server in document.Servers)
        {
            if (server.Starting is { } starting)
            {
                try
                {
                    await starting;
                }
                catch (Exception)
                {
                    // reported in the status
                }
            }
            if (server.Client is { IsRunning: true } client) clients.Add(client);
        }
        return clients;
    }

    // ---------------------------------------------------------------- servers

    private LspServerStatus GetOrAddServer(LspServerConfig config, string root, string language)
    {
        var key = config.Key + "|" + root;
        if (_servers.TryGetValue(key, out var existing)) return existing;
        var server = new LspServerStatus(config, root, language) { State = LspServerState.Starting };
        _servers[key] = server;
        server.Starting = StartAsync(server);
        ServersChanged?.Invoke();
        return server;
    }

    private static string KeyOf(LspServerStatus server) => server.Config.Key + "|" + server.Root;

    private async Task StartAsync(LspServerStatus server)
    {
        await Task.Yield();
        LspClient? client = null;
        try
        {
            var transport = await Task.Run(() => _start(server.Config, server.Root));
            client = new LspClient(transport, server.Config, server.Root);
            var key = KeyOf(server);
            client.Diagnostics += (path, list) =>
            {
                lock (_lock)
                {
                    if (list.Count == 0) _diagnostics.Remove((key, path));
                    else _diagnostics[(key, path)] = list;
                }
                DiagnosticsChanged?.Invoke(path);
            };
            client.Message += (type, text) => ServerMessage?.Invoke(server.Name, type, text);
            client.Exited += OnExited;
            client.ApplyEdit = edit => ApplyEdit?.Invoke(edit) ?? Task.FromResult(false);
            server.Client = client;
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
            await client.InitializeAsync(timeout.Token);
            server.State = LspServerState.Running;
            server.Message = client.ServerName is null ? null : (client.ServerName + " " + client.ServerVersion).Trim();
            ServersChanged?.Invoke();

            List<OpenDocument> documents;
            lock (_lock)
            {
                server.Opened.Clear();
                documents = _documents.Values.Where(d => d.Servers.Contains(server)).ToList();
            }
            foreach (var document in documents) await OpenOnceAsync(server, client, document);
        }
        catch (FileNotFoundException)
        {
            client?.Dispose();
            server.Client = null;
            server.State = LspServerState.NotInstalled;
            server.Message = server.Config.Command;
            ServersChanged?.Invoke();
        }
        catch (Exception e)
        {
            var errorOutput = client?.ErrorOutput;
            client?.Dispose();
            server.Client = null;
            server.State = LspServerState.Failed;
            server.Message = string.IsNullOrWhiteSpace(errorOutput) ? e.Message : e.Message + "\n" + errorOutput;
            ServersChanged?.Invoke();
        }
        finally
        {
            server.Starting = null;
        }
    }

    private Task SendOpenAsync(LspServerStatus server, OpenDocument document) =>
        WithClientAsync(server, client => OpenOnceAsync(server, client, document));

    /// <summary>didOpen, once per server start (the start itself and the file's Open may both try).</summary>
    private Task OpenOnceAsync(LspServerStatus server, LspClient client, OpenDocument document)
    {
        string text;
        int version;
        lock (_lock)
        {
            if (!_documents.ContainsKey(document.Path) || !server.Opened.Add(document.Path)) return Task.CompletedTask;
            (text, version) = (document.Text, document.Version);
        }
        return client.OpenAsync(document.Path, document.LanguageId, version, text);
    }

    private static async Task WithClientAsync(LspServerStatus server, Func<LspClient, Task> action)
    {
        if (server.Starting is { } starting)
        {
            try
            {
                await starting;
            }
            catch (Exception)
            {
                return;
            }
        }
        if (server.Client is not { IsRunning: true } client) return;
        try
        {
            await action(client);
        }
        catch (Exception e) when (e is LspException or IOException or ObjectDisposedException)
        {
            // the server died; OnExited deals with it
        }
    }

    private void OnExited(LspClient client)
    {
        LspServerStatus? server;
        lock (_lock) server = _servers.Values.FirstOrDefault(s => ReferenceEquals(s.Client, client));
        if (server is null || _disposed) return;
        var errorOutput = client.ErrorOutput;
        client.Dispose();
        server.Client = null;
        ClearDiagnostics(server);

        var now = DateTime.UtcNow;
        if (now - server.FirstRestart > TimeSpan.FromMinutes(3))
        {
            server.FirstRestart = now;
            server.Restarts = 0;
        }
        server.Restarts++;
        server.State = LspServerState.Failed;
        server.Message = string.IsNullOrWhiteSpace(errorOutput) ? "exited" : errorOutput;
        ServersChanged?.Invoke();
        if (server.Restarts > 3) return; // keeps dying: left stopped until Restart
        server.State = LspServerState.Starting;
        server.Starting = Task.Delay(RestartDelay).ContinueWith(_ => StartAsync(server)).Unwrap();
    }

    private void ClearDiagnostics(LspServerStatus server)
    {
        List<string> paths;
        lock (_lock)
        {
            var key = KeyOf(server);
            var keys = _diagnostics.Keys.Where(k => k.Server == key).ToList();
            paths = keys.Select(k => k.Path).ToList();
            foreach (var k in keys) _diagnostics.Remove(k);
        }
        foreach (var path in paths) DiagnosticsChanged?.Invoke(path);
    }

    /// <summary>Stops and starts a server again (Settings → Restart, or after installing it).</summary>
    public async Task RestartAsync(LspServerStatus server)
    {
        if (server.Starting is { } starting)
        {
            try
            {
                await starting;
            }
            catch (Exception)
            {
                // restarting anyway
            }
        }
        if (server.Client is { } client)
        {
            server.Client = null;
            await client.StopAsync();
        }
        ClearDiagnostics(server);
        server.Restarts = 0;
        server.State = LspServerState.Starting;
        server.Message = null;
        ServersChanged?.Invoke();
        server.Starting = StartAsync(server);
        await server.Starting;
    }

    public async Task RestartAllAsync()
    {
        foreach (var server in Servers) await RestartAsync(server);
    }

    /// <summary>Stops every server and forgets the documents (servers start again as files are opened).</summary>
    public async Task StopAllAsync()
    {
        List<LspServerStatus> servers;
        lock (_lock)
        {
            servers = _servers.Values.ToList();
            _servers.Clear();
            _documents.Clear();
        }
        foreach (var server in servers)
        {
            if (server.Client is { } client) await client.StopAsync();
            server.Client = null;
            server.State = LspServerState.Stopped;
        }
        // Only once the clients are stopped: a server can still publish diagnostics while shutting down.
        lock (_lock) _diagnostics.Clear();
        ServersChanged?.Invoke();
        DiagnosticsChanged?.Invoke("");
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        List<LspServerStatus> servers;
        lock (_lock) servers = _servers.Values.ToList();
        foreach (var server in servers) server.Client?.Dispose();
    }
}
