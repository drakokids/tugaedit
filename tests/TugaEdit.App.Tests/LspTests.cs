using System.Collections.Concurrent;
using System.Text.Json.Nodes;
using TugaEdit.Core.Lsp;

namespace TugaEdit.App.Tests;

/// <summary>Phase 7, Core: the LSP client and the server manager, against <see cref="FakeLspServer"/>.</summary>
public sealed class LspTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("tugaedit-lsp-").FullName;

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch (IOException) { }
    }

    private static async Task Until(Func<bool> condition, string what, int seconds = 10)
    {
        var deadline = DateTime.UtcNow.AddSeconds(seconds);
        while (!condition())
        {
            if (DateTime.UtcNow > deadline) Assert.Fail("Timed out waiting for " + what);
            await Task.Delay(20);
        }
    }

    private string File(string name, string text)
    {
        var path = Path.Combine(_root, name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        System.IO.File.WriteAllText(path, text);
        return path;
    }

    [Fact]
    public void Positions_edits_uris_and_hover_text()
    {
        const string text = "ab\r\ncdé\nlast";
        Assert.Equal(4, LspText.ToOffset(text, new LspPosition(1, 0)));
        Assert.Equal(7, LspText.ToOffset(text, new LspPosition(1, 3)));
        Assert.Equal(7, LspText.ToOffset(text, new LspPosition(1, 99))); // clamped to the line
        Assert.Equal(text.Length, LspText.ToOffset(text, new LspPosition(9, 0)));
        Assert.Equal(new LspPosition(2, 2), LspText.ToPosition(text, 10));

        var edits = new[]
        {
            new LspTextEdit(new LspRange(new(0, 0), new(0, 2)), "AB"),
            new LspTextEdit(new LspRange(new(2, 0), new(2, 0)), ">"),
        };
        Assert.Equal("AB\r\ncdé\n>last", LspText.Apply(text, edits));

        var path = Path.Combine(_root, "a b", "ção.go");
        Assert.Equal(Path.GetFullPath(path), LspUri.ToPath(LspUri.FromPath(path)));
        Assert.StartsWith("file:///", LspUri.FromPath(path));
        Assert.Contains("%20", LspUri.FromPath(path));

        var hover = LspText.HoverText(JsonNode.Parse("""{"kind":"markdown","value":"```go\nfunc A()\n```\n\nSee [docs](http://x) \\*now\\* **bold** `code`"}"""));
        Assert.Equal("func A()\n\nSee docs *now* bold code", hover);
        Assert.Equal("x\n\nfunc B()", LspText.HoverText(JsonNode.Parse("""["x", {"language":"go","value":"func B()"}]""")));
        Assert.Null(LspText.HoverText(JsonNode.Parse("\"\"")));

        var edit = LspWorkspaceEdit.From(JsonNode.Parse($$$"""
            {"documentChanges":[{"textDocument":{"uri":"{{{LspUri.FromPath(path)}}}","version":1},"edits":[{"range":{"start":{"line":0,"character":0},"end":{"line":0,"character":1}},"newText":"x"}]},
             {"kind":"create","uri":"file:///tmp/new.go"}]}
            """));
        Assert.Equal(1, edit.UnsupportedOperations);
        Assert.Equal("x", Assert.Single(edit.Changes[Path.GetFullPath(path)]).NewText);
    }

    [Fact]
    public void Config_finds_the_root_and_the_language_id()
    {
        var file = File("svc/api/main.go", "package main");
        File("svc/go.mod", "module svc");
        var go = new LspServerConfig { Command = "gopls", RootMarkers = ["go.mod"] };
        Assert.Equal(Path.Combine(_root, "svc"), go.RootFor(file, _root));
        Assert.Equal(_root, new LspServerConfig { Command = "x" }.RootFor(file, _root));
        Assert.Equal(Path.GetDirectoryName(file), new LspServerConfig { Command = "x" }.RootFor(file, null));

        var ts = new LspServerConfig { Command = "typescript-language-server", LanguageIds = new() { [".vue"] = "vue" } };
        Assert.Equal("typescriptreact", ts.LanguageIdFor("a/App.tsx", "javascript"));
        Assert.Equal("javascript", ts.LanguageIdFor("a/app.mjs", "javascript"));
        Assert.Equal("vue", ts.LanguageIdFor("a/App.vue", "html"));
        Assert.Equal("go", go.LanguageIdFor("x.go", "go"));
        Assert.Null(CommandLocator.Find("tugaedit-no-such-server-42"));
    }

    [Fact]
    public async Task Client_talks_to_a_server()
    {
        var (transport, server) = FakeLspServer.Create(_root);
        var config = new LspServerConfig { Command = "fake", Settings = JsonNode.Parse("""{"fake":{"strict":true}}""") };
        using var client = new LspClient(transport, config, _root);
        var diagnostics = new ConcurrentDictionary<string, IReadOnlyList<LspDiagnostic>>();
        client.Diagnostics += (path, list) => diagnostics[path] = list;
        await client.InitializeAsync();
        Assert.Equal("fake", client.ServerName);
        Assert.Equal(LspUri.FromPath(_root), (string?)server.InitializeParams!["rootUri"]);
        Assert.True(client.CanGoToDefinition && client.CanHover && client.CanFormat && !client.CanFormatRange);
        await Until(() => server.LastConfigurationAnswer is not null, "workspace/configuration");
        Assert.Equal("""[{"strict":true}]""", server.LastConfigurationAnswer!.ToJsonString());

        var main = Path.Combine(_root, "main.go");
        var lib = Path.Combine(_root, "lib.go");
        await client.OpenAsync(lib, "go", 1, "package x\n\nfunc helper() {}\n");
        await client.OpenAsync(main, "go", 1, "package x\n\nfunc main() {\n\thelper() // bad   \n}\n");
        await Until(() => diagnostics.ContainsKey(main), "diagnostics");
        var warning = Assert.Single(diagnostics[main]);
        Assert.Equal(LspSeverity.Warning, warning.Severity);
        Assert.Equal(new LspRange(new(3, 13), new(3, 16)), warning.Range);
        Assert.Equal("fake", warning.Source);

        var definition = Assert.Single(await client.DefinitionAsync(main, new LspPosition(3, 3)));
        Assert.Equal(lib, definition.Path);
        Assert.Equal(new LspPosition(2, 5), definition.Range.Start);

        var references = await client.ReferencesAsync(main, new LspPosition(3, 3));
        Assert.Equal(2, references.Count);
        Assert.Equal("func helper()\n\nDoc for helper.", await client.HoverAsync(main, new LspPosition(3, 3)));
        Assert.Null(await client.HoverAsync(main, new LspPosition(1, 0)));

        var format = await client.FormatAsync(main, 4, false);
        Assert.Equal("package x\n\nfunc main() {\n\thelper() // bad\n}\n",
            LspText.Apply("package x\n\nfunc main() {\n\thelper() // bad   \n}\n", format));

        // Quick fixes: an edit, a command that sends an edit back, and one resolved lazily.
        var actions = await client.CodeActionsAsync(main, warning.Range, [warning]);
        Assert.Equal(["Replace with good", "Fix all bad words", "Add header comment"], actions.Select(a => a.Title));
        Assert.True(actions[0].IsPreferred);
        Assert.Equal("good", actions[0].Edit!.Changes[main].Single().NewText);
        Assert.Null(actions[0].Command);
        Assert.NotNull(actions[1].Command);

        LspWorkspaceEdit? applied = null;
        client.ApplyEdit = e => { applied = e; return Task.FromResult(true); };
        Assert.Equal(true, (bool?)await client.ExecuteCommandAsync(actions[1].Command!));
        Assert.Equal("good", applied!.Changes[main].Single().NewText);

        Assert.Null(actions[2].Edit);
        var resolved = await client.ResolveAsync(actions[2]);
        Assert.Equal("// header\n", resolved.Edit!.Changes[main].Single().NewText);

        await client.ChangeAsync(main, 2, "package x\n");
        await Until(() => diagnostics[main].Count == 0, "diagnostics cleared");
        await client.SaveAsync(main, "package x\n");
        await client.CloseAsync(main);
        await Until(() => server.Log.Contains("textDocument/didClose"), "didClose");
        await client.StopAsync();
        Assert.Contains("shutdown", server.Log);
        Assert.False(client.IsRunning);
        await Assert.ThrowsAsync<LspException>(() => client.DefinitionAsync(main, default));
    }

    [Fact]
    public async Task Manager_shares_a_server_per_root_restarts_it_and_reports_missing_ones()
    {
        var servers = new ConcurrentQueue<FakeLspServer>();
        using var manager = new LspManager((config, root) =>
        {
            if (config.Command == "missing") throw new FileNotFoundException(config.Command);
            var (transport, server) = FakeLspServer.Create(root);
            servers.Enqueue(server);
            return transport;
        }) { RestartDelay = TimeSpan.FromMilliseconds(10) };
        var changed = 0;
        manager.DiagnosticsChanged += _ => Interlocked.Increment(ref changed);

        var config = new LspServerConfig { Name = "Fake", Command = "fake" };
        var a = File("a.go", "package a // TODO\n");
        var b = File("b.go", "package a // bad\n");
        manager.Open(a, "package a // TODO\n", [config], "go", _root);
        manager.Open(b, "package a // bad\n", [config], "go", _root);
        manager.Open(a, "ignored: already open", [config], "go", _root);
        await Until(() => manager.AllDiagnostics().Count == 2, "diagnostics of both files");
        Assert.Single(servers);
        var status = Assert.Single(manager.Servers);
        Assert.Equal(LspServerState.Running, status.State);
        Assert.Equal("fake 1.0", status.Message);
        Assert.Equal("Fake", status.Name);
        Assert.Equal(LspSeverity.Information, manager.DiagnosticsFor(a).Single().Severity);

        // Edits reach the server; requests go to it.
        manager.Change(b, "package a // bad bad\n");
        await Until(() => manager.DiagnosticsFor(b).Count == 2, "two warnings");
        Assert.Equal(2, (await manager.ReferencesAsync(b, new LspPosition(0, 14))).Count);
        Assert.Contains("Doc for", await manager.HoverAsync(b, new LspPosition(0, 0)));
        var fixes = await manager.CodeActionsAsync(b, new LspRange(new(0, 14), new(0, 14)));
        Assert.Equal("Replace with good", fixes[0].Action.Title);

        // It dies: restarted, and told again about the open files.
        servers.First().Crash();
        await Until(() => servers.Count == 2 && manager.Servers[0].State == LspServerState.Running, "restart");
        await Until(() => servers.Last().Text(b) == "package a // bad bad\n", "documents reopened");
        await Until(() => manager.DiagnosticsFor(b).Count == 2, "diagnostics again");

        manager.Close(b);
        Assert.Empty(manager.DiagnosticsFor(b));
        Assert.False(manager.IsOpen(b));

        // Not installed: reported, no restarts.
        var other = File("c.py", "x = 1\n");
        manager.Open(other, "x = 1\n", [new LspServerConfig { Command = "missing" }], "python", _root);
        await Until(() => manager.Servers.Any(s => s.State == LspServerState.NotInstalled), "not installed");
        Assert.Empty(await manager.DefinitionAsync(other, default));

        await manager.RestartAsync(manager.Servers.Single(s => s.Config.Command == "fake"));
        Assert.Equal(3, servers.Count);
        await Until(() => servers.Last().Text(a) == "package a // TODO\n", "reopened after restart");

        await manager.StopAllAsync();
        Assert.Empty(manager.Servers);
        Assert.Empty(manager.AllDiagnostics());
    }

    /// <summary>With a real gopls (TUGAEDIT_TEST_GOPLS=1 and gopls installed).</summary>
    [Fact]
    public async Task Real_gopls_finds_a_definition_and_an_error()
    {
        if (Environment.GetEnvironmentVariable("TUGAEDIT_TEST_GOPLS") != "1" || CommandLocator.Find("gopls") is null) return;
        File("go.mod", "module example.com/demo\n\ngo 1.21\n");
        var lib = File("lib.go", "package main\n\n// Greet says hello.\nfunc Greet() string { return \"olá\" }\n");
        const string source = "package main\n\nfunc main() {\n\t_ = Greet()\n\tvar unused int\n}\n";
        var main = File("main.go", source);

        using var manager = new LspManager();
        var config = new LspServerConfig { Command = "gopls", RootMarkers = ["go.mod"] };
        manager.Open(main, source, [config], "go", _root);
        await Until(() => manager.DiagnosticsFor(main).Count > 0, "gopls diagnostics", 60);
        Assert.Contains(manager.DiagnosticsFor(main), d => d.Message.Contains("unused", StringComparison.Ordinal));

        var definition = Assert.Single(await manager.DefinitionAsync(main, new LspPosition(3, 6)));
        Assert.Equal(lib, definition.Path);
        Assert.Equal(3, definition.Range.Start.Line);
        Assert.Contains("Greet says hello", await manager.HoverAsync(main, new LspPosition(3, 6)));
        await manager.StopAllAsync();
    }
}
