using System.Text.Json.Nodes;

namespace TugaEdit.Core.Lsp;

/// <summary>
/// One running language server: initialize, document sync (whole text on each change, which every server
/// accepts), and the requests the editor uses. Methods the server doesn't offer return empty results.
/// </summary>
public sealed class LspClient : IDisposable
{
    private readonly LspConnection _connection;
    private readonly LspTransport _transport;
    private readonly LspServerConfig _config;
    private JsonNode? _capabilities;
    private bool _stopping;

    public LspClient(LspTransport transport, LspServerConfig config, string root)
    {
        _transport = transport;
        _config = config;
        Root = root;
        _connection = new LspConnection(transport.Input, transport.Output);
        _connection.Notification += OnNotification;
        _connection.RequestHandler = OnRequestAsync;
        _connection.Closed += _ => { if (!_stopping) Exited?.Invoke(this); };
    }

    public string Root { get; }

    public LspServerConfig Config => _config;

    public string? ServerName { get; private set; }

    public string? ServerVersion { get; private set; }

    /// <summary>Diagnostics for one file (path, list) — replaces what that server said before about it.</summary>
    public event Action<string, IReadOnlyList<LspDiagnostic>>? Diagnostics;

    /// <summary>window/showMessage and window/logMessage (type 1 error … 4 log, text).</summary>
    public event Action<int, string>? Message;

    /// <summary>The server died (not stopped by us).</summary>
    public event Action<LspClient>? Exited;

    /// <summary>workspace/applyEdit from the server (e.g. after a quick-fix command): true when applied.</summary>
    public Func<LspWorkspaceEdit, Task<bool>>? ApplyEdit { get; set; }

    public string ErrorOutput => _transport.ErrorOutput;

    public bool IsRunning => !_connection.IsClosed;

    // ---------------------------------------------------------------- lifetime

    public async Task InitializeAsync(CancellationToken ct = default)
    {
        _connection.Start();
        var rootUri = LspUri.FromPath(Root);
        var codeActionKinds = new JsonArray("", "quickfix", "refactor", "refactor.extract", "refactor.inline", "refactor.rewrite",
            "source", "source.organizeImports", "source.fixAll");
        var parameters = new JsonObject
        {
            ["processId"] = Environment.ProcessId,
            ["clientInfo"] = new JsonObject { ["name"] = "Tuga Edit" },
            ["rootUri"] = rootUri,
            ["rootPath"] = Root,
            ["workspaceFolders"] = new JsonArray(new JsonObject { ["uri"] = rootUri, ["name"] = Path.GetFileName(Root) }),
            ["initializationOptions"] = _config.InitializationOptions?.DeepClone(),
            ["capabilities"] = new JsonObject
            {
                ["general"] = new JsonObject { ["positionEncodings"] = new JsonArray("utf-16") },
                ["window"] = new JsonObject { ["workDoneProgress"] = true },
                ["workspace"] = new JsonObject
                {
                    ["configuration"] = true,
                    ["workspaceFolders"] = true,
                    ["applyEdit"] = true,
                    ["workspaceEdit"] = new JsonObject { ["documentChanges"] = true },
                    ["didChangeConfiguration"] = new JsonObject { ["dynamicRegistration"] = false },
                },
                ["textDocument"] = new JsonObject
                {
                    ["synchronization"] = new JsonObject { ["didSave"] = true, ["dynamicRegistration"] = false },
                    ["hover"] = new JsonObject { ["contentFormat"] = new JsonArray("markdown", "plaintext") },
                    ["definition"] = new JsonObject { ["linkSupport"] = true },
                    ["references"] = new JsonObject(),
                    ["formatting"] = new JsonObject(),
                    ["rangeFormatting"] = new JsonObject(),
                    ["publishDiagnostics"] = new JsonObject { ["relatedInformation"] = false },
                    ["codeAction"] = new JsonObject
                    {
                        ["codeActionLiteralSupport"] = new JsonObject
                        {
                            ["codeActionKind"] = new JsonObject { ["valueSet"] = codeActionKinds },
                        },
                        ["isPreferredSupport"] = true,
                        ["disabledSupport"] = true,
                        ["dataSupport"] = true,
                        ["resolveSupport"] = new JsonObject { ["properties"] = new JsonArray("edit") },
                    },
                },
            },
        };
        var result = await _connection.RequestAsync("initialize", parameters, ct);
        _capabilities = result?["capabilities"];
        ServerName = (string?)result?["serverInfo"]?["name"];
        ServerVersion = (string?)result?["serverInfo"]?["version"];
        await _connection.NotifyAsync("initialized", new JsonObject());
        if (_config.Settings is not null)
            await _connection.NotifyAsync("workspace/didChangeConfiguration", new JsonObject { ["settings"] = _config.Settings.DeepClone() });
    }

    /// <summary>shutdown + exit, then the process is killed if it is still there.</summary>
    public async Task StopAsync()
    {
        _stopping = true;
        if (IsRunning)
        {
            try
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                await _connection.RequestAsync("shutdown", null, timeout.Token);
                await _connection.NotifyAsync("exit", null);
            }
            catch (Exception e) when (e is LspException or OperationCanceledException or IOException)
            {
                // it goes anyway
            }
        }
        Dispose();
    }

    public void Dispose()
    {
        _stopping = true;
        _connection.Dispose();
        _transport.Dispose();
    }

    // ---------------------------------------------------------------- capabilities

    private bool Has(string capability) => _capabilities?[capability] switch
    {
        null => false,
        JsonValue v when v.TryGetValue<bool>(out var b) => b,
        _ => true, // an options object
    };

    public bool CanGoToDefinition => Has("definitionProvider");
    public bool CanFindReferences => Has("referencesProvider");
    public bool CanHover => Has("hoverProvider");
    public bool CanFormat => Has("documentFormattingProvider");
    public bool CanFormatRange => Has("documentRangeFormattingProvider");
    public bool CanCodeAction => Has("codeActionProvider");
    private bool CanResolveCodeAction => _capabilities?["codeActionProvider"]?["resolveProvider"] is JsonValue v && v.TryGetValue<bool>(out var b) && b;

    /// <summary>0 none, 1 full, 2 incremental (we always send the whole text, which both accept).</summary>
    private int SyncKind => _capabilities?["textDocumentSync"] switch
    {
        JsonValue v when v.TryGetValue<int>(out var kind) => kind,
        JsonObject o => (int?)o["change"] ?? 0,
        _ => 1,
    };

    private bool WantsSaveText => _capabilities?["textDocumentSync"]?["save"]?["includeText"] is JsonValue v && v.TryGetValue<bool>(out var b) && b;

    // ---------------------------------------------------------------- documents

    public Task OpenAsync(string path, string languageId, int version, string text) =>
        _connection.NotifyAsync("textDocument/didOpen", new JsonObject
        {
            ["textDocument"] = new JsonObject
            {
                ["uri"] = LspUri.FromPath(path), ["languageId"] = languageId, ["version"] = version, ["text"] = text,
            },
        });

    public Task ChangeAsync(string path, int version, string text) => SyncKind == 0 ? Task.CompletedTask :
        _connection.NotifyAsync("textDocument/didChange", new JsonObject
        {
            ["textDocument"] = new JsonObject { ["uri"] = LspUri.FromPath(path), ["version"] = version },
            ["contentChanges"] = new JsonArray(new JsonObject { ["text"] = text }),
        });

    public Task SaveAsync(string path, string text)
    {
        var parameters = new JsonObject { ["textDocument"] = new JsonObject { ["uri"] = LspUri.FromPath(path) } };
        if (WantsSaveText) parameters["text"] = text;
        return _connection.NotifyAsync("textDocument/didSave", parameters);
    }

    public Task CloseAsync(string path) =>
        _connection.NotifyAsync("textDocument/didClose", new JsonObject
        {
            ["textDocument"] = new JsonObject { ["uri"] = LspUri.FromPath(path) },
        });

    // ---------------------------------------------------------------- requests

    private static JsonObject At(string path, LspPosition position) => new()
    {
        ["textDocument"] = new JsonObject { ["uri"] = LspUri.FromPath(path) },
        ["position"] = position.ToJson(),
    };

    public async Task<IReadOnlyList<LspLocation>> DefinitionAsync(string path, LspPosition position, CancellationToken ct = default)
    {
        if (!CanGoToDefinition) return [];
        return Locations(await _connection.RequestAsync("textDocument/definition", At(path, position), ct));
    }

    public async Task<IReadOnlyList<LspLocation>> ReferencesAsync(string path, LspPosition position, CancellationToken ct = default)
    {
        if (!CanFindReferences) return [];
        var parameters = At(path, position);
        parameters["context"] = new JsonObject { ["includeDeclaration"] = true };
        return Locations(await _connection.RequestAsync("textDocument/references", parameters, ct));
    }

    /// <summary>Location | Location[] | LocationLink[] | null.</summary>
    internal static IReadOnlyList<LspLocation> Locations(JsonNode? result)
    {
        IEnumerable<JsonNode> items = result switch
        {
            JsonArray array => array.OfType<JsonNode>(),
            JsonObject single => [single],
            _ => [],
        };
        return items.Select(item => item["targetUri"] is { } target
                ? new LspLocation(LspUri.ToPath((string)target!), LspRange.From(item["targetSelectionRange"] ?? item["targetRange"]))
                : new LspLocation(LspUri.ToPath((string?)item["uri"] ?? ""), LspRange.From(item["range"])))
            .Where(l => l.Path.Length > 0)
            .ToList();
    }

    public async Task<string?> HoverAsync(string path, LspPosition position, CancellationToken ct = default)
    {
        if (!CanHover) return null;
        var result = await _connection.RequestAsync("textDocument/hover", At(path, position), ct);
        return LspText.HoverText(result?["contents"]);
    }

    public async Task<IReadOnlyList<LspTextEdit>> FormatAsync(string path, int tabSize, bool insertSpaces, LspRange? range = null, CancellationToken ct = default)
    {
        if (range is null ? !CanFormat : !CanFormatRange) return [];
        var parameters = new JsonObject
        {
            ["textDocument"] = new JsonObject { ["uri"] = LspUri.FromPath(path) },
            ["options"] = new JsonObject { ["tabSize"] = tabSize, ["insertSpaces"] = insertSpaces },
        };
        if (range is { } r) parameters["range"] = r.ToJson();
        var result = await _connection.RequestAsync(range is null ? "textDocument/formatting" : "textDocument/rangeFormatting", parameters, ct);
        return result is JsonArray edits ? edits.OfType<JsonNode>().Select(LspTextEdit.From).ToList() : [];
    }

    public async Task<IReadOnlyList<LspCodeAction>> CodeActionsAsync(string path, LspRange range, IEnumerable<LspDiagnostic> diagnostics,
        CancellationToken ct = default)
    {
        if (!CanCodeAction) return [];
        var parameters = new JsonObject
        {
            ["textDocument"] = new JsonObject { ["uri"] = LspUri.FromPath(path) },
            ["range"] = range.ToJson(),
            ["context"] = new JsonObject
            {
                ["diagnostics"] = new JsonArray(diagnostics.Select(d => d.Raw?.DeepClone()).OfType<JsonNode>().ToArray()),
                ["triggerKind"] = 1,
            },
        };
        var result = await _connection.RequestAsync("textDocument/codeAction", parameters, ct);
        return result is JsonArray actions ? actions.OfType<JsonNode>().Select(LspCodeAction.From).ToList() : [];
    }

    /// <summary>Fills in a code action's edit when the server sends it lazily.</summary>
    public async Task<LspCodeAction> ResolveAsync(LspCodeAction action, CancellationToken ct = default)
    {
        if (action.Raw["edit"] is not null || action.Raw["data"] is null || !CanResolveCodeAction) return action;
        var resolved = await _connection.RequestAsync("codeAction/resolve", action.Raw.DeepClone(), ct);
        return resolved is null ? action : LspCodeAction.From(resolved);
    }

    public Task<JsonNode?> ExecuteCommandAsync(JsonNode command, CancellationToken ct = default) =>
        _connection.RequestAsync("workspace/executeCommand", new JsonObject
        {
            ["command"] = command["command"]?.DeepClone(),
            ["arguments"] = command["arguments"]?.DeepClone() ?? new JsonArray(),
        }, ct);

    // ---------------------------------------------------------------- from the server

    private void OnNotification(string method, JsonNode? parameters)
    {
        switch (method)
        {
            case "textDocument/publishDiagnostics":
                PublishDiagnostics(parameters);
                break;
            case "window/showMessage" or "window/logMessage":
                Message?.Invoke((int?)parameters?["type"] ?? 4, (string?)parameters?["message"] ?? "");
                break;
        }
    }

    private void PublishDiagnostics(JsonNode? parameters)
    {
        if (parameters?["uri"] is not JsonValue uri || !uri.TryGetValue<string>(out var text)) return;
        List<LspDiagnostic> list = parameters["diagnostics"] is JsonArray array
            ? array.OfType<JsonNode>().Select(LspDiagnostic.From).ToList()
            : [];
        Diagnostics?.Invoke(LspUri.ToPath(text), list);
    }

    private async Task<JsonNode?> OnRequestAsync(string method, JsonNode? parameters)
    {
        switch (method)
        {
            case "workspace/configuration":
                var items = parameters?["items"] as JsonArray ?? [];
                return new JsonArray(items.Select(item => ConfigurationFor((string?)item?["section"])).ToArray());
            case "workspace/workspaceFolders":
                return new JsonArray(new JsonObject { ["uri"] = LspUri.FromPath(Root), ["name"] = Path.GetFileName(Root) });
            case "workspace/applyEdit":
                var edit = LspWorkspaceEdit.From(parameters?["edit"]);
                var applied = ApplyEdit is not null && await ApplyEdit(edit);
                return new JsonObject { ["applied"] = applied };
            case "window/workDoneProgress/create" or "client/registerCapability" or "client/unregisterCapability"
                or "window/showMessageRequest" or "workspace/semanticTokens/refresh" or "workspace/inlayHint/refresh"
                or "workspace/codeLens/refresh" or "workspace/diagnostic/refresh":
                if (method == "window/showMessageRequest") Message?.Invoke((int?)parameters?["type"] ?? 3, (string?)parameters?["message"] ?? "");
                return null;
            default:
                throw new LspException("Method not found: " + method, -32601);
        }
    }

    /// <summary>The settings for a section ("gopls", "python.analysis"): that part of the settings, else all of it.</summary>
    private JsonNode? ConfigurationFor(string? section)
    {
        var settings = _config.Settings;
        if (settings is null) return null;
        if (string.IsNullOrEmpty(section)) return settings.DeepClone();
        JsonNode? node = settings;
        foreach (var part in section.Split('.'))
        {
            node = node is JsonObject obj ? obj[part] : null;
            if (node is null) break;
        }
        return node?.DeepClone() ?? (settings is JsonObject root && root.ContainsKey(section.Split('.')[0]) ? null : settings.DeepClone());
    }
}
