using System.Collections.Concurrent;
using System.IO.Pipes;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using TugaEdit.Core.Lsp;

namespace TugaEdit.App.Tests;

/// <summary>
/// A small language server running in the test process (over pipes), enough to test the client and the app:
/// "bad" is a warning (fix: "good"), "TODO" an information, "func name" defines name, formatting trims trailing
/// spaces, the command "fake.fixAll" asks the client to apply an edit.
/// </summary>
public sealed class FakeLspServer : IDisposable
{
    private readonly LspConnection _connection;
    private readonly ConcurrentDictionary<string, string> _texts = new();

    public FakeLspServer(Stream input, Stream output, string root)
    {
        Root = root;
        _connection = new LspConnection(input, output);
        _connection.RequestHandler = HandleAsync;
        _connection.Notification += OnNotification;
        _connection.Start();
    }

    public string Root { get; }
    public JsonNode? InitializeParams { get; private set; }
    public ConcurrentQueue<string> Log { get; } = new();
    public int ChangeCount;
    public JsonNode? LastConfigurationAnswer { get; private set; }
    public string Text(string path) => _texts.GetValueOrDefault(LspUri.FromPath(path)) ?? "";

    /// <summary>Starts a fake server and returns the client side of the pipes.</summary>
    public static (LspTransport Transport, FakeLspServer Server) Create(string root)
    {
        var toServer = new AnonymousPipeServerStream(PipeDirection.Out);
        var serverIn = new AnonymousPipeClientStream(PipeDirection.In, toServer.ClientSafePipeHandle);
        var toClient = new AnonymousPipeServerStream(PipeDirection.Out);
        var clientIn = new AnonymousPipeClientStream(PipeDirection.In, toClient.ClientSafePipeHandle);
        var server = new FakeLspServer(serverIn, toClient, root);
        var transport = new LspTransport(clientIn, toServer, () =>
        {
            toServer.Dispose();
            server.Dispose();
        }, () => "fake stderr");
        return (transport, server);
    }

    /// <summary>Dies without saying goodbye.</summary>
    public void Crash() => _connection.Dispose();

    public void Dispose() => _connection.Dispose();

    private void OnNotification(string method, JsonNode? p)
    {
        Log.Enqueue(method);
        switch (method)
        {
            case "textDocument/didOpen":
                SetText((string)p!["textDocument"]!["uri"]!, (string)p["textDocument"]!["text"]!);
                break;
            case "textDocument/didChange":
                Interlocked.Increment(ref ChangeCount);
                SetText((string)p!["textDocument"]!["uri"]!, (string)p["contentChanges"]![0]!["text"]!);
                break;
            case "textDocument/didClose":
                _texts.TryRemove((string)p!["textDocument"]!["uri"]!, out _);
                break;
            case "initialized":
                _ = AskConfigurationAsync();
                break;
        }
    }

    private async Task AskConfigurationAsync()
    {
        try
        {
            LastConfigurationAnswer = await _connection.RequestAsync("workspace/configuration",
                new JsonObject { ["items"] = new JsonArray(new JsonObject { ["section"] = "fake" }) });
        }
        catch (LspException)
        {
        }
    }

    private void SetText(string uri, string text)
    {
        _texts[uri] = text;
        var diagnostics = new JsonArray();
        foreach (var (word, severity, message) in new[] { ("bad", 2, "bad word"), ("TODO", 3, "something to do") })
            foreach (Match m in Regex.Matches(text, $@"\b{word}\b"))
                diagnostics.Add(new JsonObject
                {
                    ["range"] = Range(text, m.Index, m.Index + m.Length), ["severity"] = severity, ["message"] = message,
                    ["source"] = "fake", ["code"] = word,
                });
        _ = _connection.NotifyAsync("textDocument/publishDiagnostics", new JsonObject { ["uri"] = uri, ["diagnostics"] = diagnostics });
    }

    private static JsonObject Range(string text, int start, int end) =>
        new LspRange(LspText.ToPosition(text, start), LspText.ToPosition(text, end)).ToJson();

    private (string Uri, string Text, string? Word) WordAt(JsonNode p)
    {
        var uri = (string)p["textDocument"]!["uri"]!;
        var text = _texts.GetValueOrDefault(uri) ?? "";
        var offset = LspText.ToOffset(text, LspPosition.From(p["position"]));
        var start = offset;
        while (start > 0 && char.IsLetterOrDigit(text[start - 1])) start--;
        var end = offset;
        while (end < text.Length && char.IsLetterOrDigit(text[end])) end++;
        return (uri, text, end > start ? text[start..end] : null);
    }

    private async Task<JsonNode?> HandleAsync(string method, JsonNode? p)
    {
        Log.Enqueue(method);
        switch (method)
        {
            case "initialize":
                InitializeParams = p?.DeepClone();
                return new JsonObject
                {
                    ["capabilities"] = new JsonObject
                    {
                        ["textDocumentSync"] = new JsonObject { ["openClose"] = true, ["change"] = 2, ["save"] = new JsonObject { ["includeText"] = true } },
                        ["definitionProvider"] = true,
                        ["referencesProvider"] = true,
                        ["hoverProvider"] = true,
                        ["documentFormattingProvider"] = true,
                        ["documentRangeFormattingProvider"] = false,
                        ["codeActionProvider"] = new JsonObject { ["resolveProvider"] = true },
                        ["executeCommandProvider"] = new JsonObject { ["commands"] = new JsonArray("fake.fixAll") },
                    },
                    ["serverInfo"] = new JsonObject { ["name"] = "fake", ["version"] = "1.0" },
                };
            case "shutdown":
                return null;
            case "textDocument/definition":
            {
                var (_, _, word) = WordAt(p!);
                if (word is null) return null;
                foreach (var (uri, text) in _texts)
                {
                    var m = Regex.Match(text, $@"func {word}\b");
                    if (m.Success)
                        return new JsonArray(new JsonObject
                        {
                            ["targetUri"] = uri,
                            ["targetRange"] = Range(text, m.Index, m.Index + m.Length),
                            ["targetSelectionRange"] = Range(text, m.Index + 5, m.Index + m.Length),
                        });
                }
                return new JsonArray();
            }
            case "textDocument/references":
            {
                var (_, _, word) = WordAt(p!);
                var result = new JsonArray();
                if (word is null) return result;
                foreach (var (uri, text) in _texts.OrderBy(t => t.Key, StringComparer.Ordinal))
                    foreach (Match m in Regex.Matches(text, $@"\b{word}\b"))
                        result.Add(new JsonObject { ["uri"] = uri, ["range"] = Range(text, m.Index, m.Index + m.Length) });
                return result;
            }
            case "textDocument/hover":
            {
                var (_, _, word) = WordAt(p!);
                return word is null ? null : new JsonObject
                {
                    ["contents"] = new JsonObject { ["kind"] = "markdown", ["value"] = $"```go\nfunc {word}()\n```\n\nDoc for **{word}**." },
                };
            }
            case "textDocument/formatting":
            {
                var uri = (string)p!["textDocument"]!["uri"]!;
                var text = _texts.GetValueOrDefault(uri) ?? "";
                var edits = new JsonArray();
                foreach (Match m in Regex.Matches(text, @"[ \t]+(?=\r?\n|$)"))
                    edits.Add(new JsonObject { ["range"] = Range(text, m.Index, m.Index + m.Length), ["newText"] = "" });
                return edits;
            }
            case "textDocument/codeAction":
            {
                var uri = (string)p!["textDocument"]!["uri"]!;
                var text = _texts.GetValueOrDefault(uri) ?? "";
                var actions = new JsonArray();
                foreach (var d in (p["context"]!["diagnostics"] as JsonArray)!.OfType<JsonNode>().Where(d => (string?)d["code"] == "bad"))
                    actions.Add(new JsonObject
                    {
                        ["title"] = "Replace with good",
                        ["kind"] = "quickfix",
                        ["isPreferred"] = true,
                        ["diagnostics"] = new JsonArray(d.DeepClone()),
                        ["edit"] = new JsonObject
                        {
                            ["changes"] = new JsonObject
                            {
                                [uri] = new JsonArray(new JsonObject { ["range"] = d["range"]!.DeepClone(), ["newText"] = "good" }),
                            },
                        },
                    });
                if (text.Contains("bad", StringComparison.Ordinal))
                    actions.Add(new JsonObject { ["title"] = "Fix all bad words", ["command"] = "fake.fixAll", ["arguments"] = new JsonArray(uri) });
                actions.Add(new JsonObject { ["title"] = "Add header comment", ["kind"] = "source", ["data"] = new JsonObject { ["uri"] = uri } });
                return actions;
            }
            case "codeAction/resolve":
            {
                var action = p!.DeepClone();
                var uri = (string)p["data"]!["uri"]!;
                action["edit"] = new JsonObject
                {
                    ["documentChanges"] = new JsonArray(new JsonObject
                    {
                        ["textDocument"] = new JsonObject { ["uri"] = uri, ["version"] = null },
                        ["edits"] = new JsonArray(new JsonObject { ["range"] = Range("", 0, 0), ["newText"] = "// header\n" }),
                    }),
                };
                return action;
            }
            case "workspace/executeCommand" when (string?)p!["command"] == "fake.fixAll":
            {
                var uri = (string)p["arguments"]![0]!;
                var text = _texts.GetValueOrDefault(uri) ?? "";
                var edits = new JsonArray();
                foreach (Match m in Regex.Matches(text, @"\bbad\b"))
                    edits.Add(new JsonObject { ["range"] = Range(text, m.Index, m.Index + m.Length), ["newText"] = "good" });
                var answer = await _connection.RequestAsync("workspace/applyEdit", new JsonObject
                {
                    ["label"] = "fix all",
                    ["edit"] = new JsonObject { ["changes"] = new JsonObject { [uri] = edits } },
                });
                return answer?["applied"]?.DeepClone();
            }
            default:
                throw new LspException("Method not found: " + method, -32601);
        }
    }
}
