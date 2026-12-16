using System.Collections.Concurrent;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using TugaEdit.App.Localization;
using TugaEdit.App.ViewModels;
using TugaEdit.App.Views;
using TugaEdit.Core.Lsp;

namespace TugaEdit.App.Tests;

/// <summary>Phase 7 in the app: language servers behind the editor (with <see cref="FakeLspServer"/>).</summary>
public sealed class CodeIntelligenceTests
{
    private const string Lib = "package demo\n\n// helper does it.\nfunc helper() {}\n";
    private const string Main = "package demo\n\nfunc main() {\n\thelper() // bad   \n}\n";

    private sealed class Setup : IDisposable
    {
        public TestEnvironment Env { get; } = new();
        public ConcurrentQueue<FakeLspServer> Servers { get; } = new();
        public LspManager Lsp { get; }
        public MainWindowViewModel Vm { get; private set; } = null!;
        public string Root { get; private set; } = "";
        public string MainPath => Path.Combine(Root, "main.go");
        public string LibPath => Path.Combine(Root, "lib.go");

        public Setup()
        {
            Lsp = new LspManager((_, root) =>
            {
                var (transport, server) = FakeLspServer.Create(root);
                Servers.Enqueue(server);
                return transport;
            }) { RestartDelay = TimeSpan.FromMilliseconds(10) };
            Env.Lsp = Lsp;
        }

        public async Task StartAsync()
        {
            Root = Env.CreateFolder("demo");
            File.WriteAllText(Path.Combine(Root, "go.mod"), "module demo\n");
            File.WriteAllText(LibPath, Lib);
            File.WriteAllText(MainPath, Main);
            Vm = await Env.CreateViewModelAsync();
            await Vm.OpenFolderAsync(Root);
            await Vm.OpenPathAsync(LibPath);
            await Vm.OpenPathAsync(MainPath);
        }

        public void Dispose()
        {
            Lsp.Dispose();
            Env.Dispose();
        }
    }

    private static async Task Until(Func<bool> condition, string what)
    {
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (!condition())
        {
            if (DateTime.UtcNow > deadline) Assert.Fail("Timed out waiting for " + what);
            Dispatcher.UIThread.RunJobs();
            await Task.Delay(20);
        }
        Dispatcher.UIThread.RunJobs();
    }

    private static void Caret(EditorTabViewModel tab, int line, int column)
    {
        tab.CaretLine = line;
        tab.CaretColumn = column;
        tab.SelectionLength = 0;
    }

    [AvaloniaFact]
    public async Task Problems_definition_back_references_and_hover()
    {
        using var s = new Setup();
        await s.StartAsync();
        var vm = s.Vm;
        var main = vm.ActiveEditor!;

        // One server for the folder; the warning reaches the tab, the panel and the status bar.
        await Until(() => main.Diagnostics.Count == 1 && vm.Problems.Count == 1, "problems");
        Assert.Single(s.Servers);
        Assert.Equal(s.Root, LspUri.ToPath((string)s.Servers.First().InitializeParams!["rootUri"]!)); // go.mod folder
        Assert.Equal(1, vm.WarningCount);
        Assert.True(vm.HasProblems);
        Assert.Contains("⚠ 1", vm.ProblemCountsText);
        var problem = vm.Problems[0];
        Assert.Equal(("main.go", 4, 14, "bad word"), (problem.FileName, problem.Line, problem.Column, problem.Text));
        Assert.Equal("fake bad", problem.Source);

        // Hover: the problem and the documentation.
        var hover = await vm.HoverTextAsync(main, main.Document.GetOffset(4, 15));
        Assert.StartsWith(Loc.Instance.Plain("Problems_Warning") + ": bad word", hover);
        Assert.Contains("bad word", hover);
        Assert.Contains("Doc for bad", hover);

        // F12 on "helper" → lib.go, line 4; Back returns.
        Caret(main, 4, 3);
        await vm.GoToDefinitionCommand.ExecuteAsync(null);
        Assert.Equal(s.LibPath, vm.ActiveEditor!.FilePath);
        Assert.Equal((4, 6), (vm.ActiveEditor.CaretLine, vm.ActiveEditor.CaretColumn));
        Assert.True(vm.CanNavigateBack);
        await vm.NavigateBackCommand.ExecuteAsync(null);
        Assert.Equal(s.MainPath, vm.ActiveEditor!.FilePath);
        Assert.Equal(4, vm.ActiveEditor.CaretLine);
        Assert.True(vm.CanNavigateForward);
        await vm.NavigateForwardCommand.ExecuteAsync(null);
        Assert.Equal(s.LibPath, vm.ActiveEditor!.FilePath);
        await vm.NavigateBackCommand.ExecuteAsync(null);

        // Shift+F12: both uses, listed in the bottom panel.
        await vm.FindReferencesCommand.ExecuteAsync(null);
        Assert.True(vm.ShowProblems);
        Assert.True(vm.IsReferencesPage);
        Assert.Equal(3, vm.References.Count); // the fake also counts the word in the comment
        Assert.Contains(vm.References, r => r.FileName == "lib.go" && r.Text == "func helper() {}");
        await vm.OpenProblemAsync(vm.References.First(r => r.FileName == "lib.go"));
        Assert.Equal(s.LibPath, vm.ActiveEditor!.FilePath);

        // Nothing defined there: a message, no jump.
        await vm.OpenPathAsync(s.MainPath);
        Caret(vm.ActiveEditor!, 1, 1);
        await vm.GoToDefinitionAsync();
        Assert.Equal(s.MainPath, vm.ActiveEditor!.FilePath);

        vm.ToggleProblemsCommand.Execute(null);
        Assert.True(vm.IsProblemsPage);
        vm.ToggleProblemsCommand.Execute(null);
        Assert.False(vm.ShowProblems);
    }

    [AvaloniaFact]
    public async Task Typing_quick_fixes_formatting_and_next_problem()
    {
        using var s = new Setup();
        await s.StartAsync();
        var vm = s.Vm;
        var main = vm.ActiveEditor!;
        await Until(() => main.Diagnostics.Count == 1, "first problem");

        // Typing reaches the server (shortly after) and the problems follow.
        main.Document.Insert(main.Document.TextLength, "// TODO bad\n");
        await Until(() => main.Diagnostics.Count == 3, "problems after typing");
        Assert.Equal(1, vm.InfoCount);

        // F8 walks the problems of the file, wrapping around.
        Caret(main, 1, 1);
        await vm.NextProblemCommand.ExecuteAsync(null);
        Assert.Equal((4, 14), (main.CaretLine, main.CaretColumn));
        await vm.NextProblemCommand.ExecuteAsync(null);
        Assert.Equal((6, 4), (main.CaretLine, main.CaretColumn));
        await vm.PreviousProblemCommand.ExecuteAsync(null);
        Assert.Equal((4, 14), (main.CaretLine, main.CaretColumn));

        // Ctrl+.: the fix for the word under the caret, applied as one undo step.
        Caret(main, 4, 15);
        var actions = await vm.GetCodeActionsAsync();
        Assert.Equal("★ Replace with good", actions[0].Title);
        await vm.ApplyCodeActionAsync(actions[0]);
        Assert.Contains("helper() // good   ", main.Text);
        Assert.Contains("// TODO bad", main.Text);
        main.Document.UndoStack.Undo();
        Assert.Contains("helper() // bad   ", main.Text);

        // A command fix: the server sends the edit back (workspace/applyEdit).
        Caret(main, 4, 15);
        actions = await vm.GetCodeActionsAsync();
        await vm.ApplyCodeActionAsync(actions.Single(a => a.Title == "Fix all bad words"));
        Assert.DoesNotContain("bad", main.Text);

        // One resolved lazily (the edit comes with codeAction/resolve).
        actions = await vm.GetCodeActionsAsync();
        await vm.ApplyCodeActionAsync(actions.Single(a => a.Title == "Add header comment"));
        Assert.StartsWith("// header\npackage demo", main.Text);

        // Format document: trailing spaces gone, one undo step.
        await vm.FormatDocumentCommand.ExecuteAsync(null);
        Assert.Contains("helper() // good\n", main.Text);
        Assert.Equal(Loc.Instance.Format("Code_Formatted", 1), vm.StatusText);
        await Until(() => main.Diagnostics.Count == 1, "only the TODO left");
        Assert.Equal(LspSeverity.Information, main.Diagnostics[0].Severity);

        // Saving tells the server; Go formats on save (languages.json).
        main.Document.Insert(main.Document.TextLength, "var x = 1   \n");
        await vm.SaveCommand.ExecuteAsync(null);
        Assert.EndsWith("var x = 1\n", File.ReadAllText(s.MainPath));
        await Until(() => s.Servers.First().Log.Contains("textDocument/didSave"), "didSave");
        Assert.EndsWith("var x = 1\n", s.Servers.First().Text(s.MainPath));

        // Closing the tab: its problems go away.
        await vm.CloseTabCommand.ExecuteAsync(main);
        await Until(() => vm.Problems.Count == 0, "problems cleared");
        Assert.False(vm.HasProblems);
        Assert.Contains("textDocument/didClose", s.Servers.First().Log);
    }

    [AvaloniaFact]
    public async Task Fix_in_a_file_that_is_not_open_opens_it_and_settings_turn_servers_off()
    {
        using var s = new Setup();
        await s.StartAsync();
        var vm = s.Vm;
        await vm.CloseTabCommand.ExecuteAsync(vm.Tabs.OfType<EditorTabViewModel>().Single(t => t.FilePath == s.LibPath));

        var edit = new LspWorkspaceEdit();
        edit.Changes[s.LibPath] = [new LspTextEdit(new LspRange(new(3, 5), new(3, 11)), "assist")];
        Assert.True(await vm.ApplyWorkspaceEditAsync(edit));
        var lib = vm.Tabs.OfType<EditorTabViewModel>().Single(t => t.FilePath == s.LibPath);
        Assert.Contains("func assist() {}", lib.Text);
        Assert.True(lib.IsDirty);
        Assert.Equal(s.MainPath, vm.ActiveEditor!.FilePath); // stays where the fix was asked

        // Servers in Settings; turning them off stops them and clears the problems.
        await Until(() => vm.LspServers.Count == 1 && vm.LspServers[0].StateText == Loc.Instance.Plain("Lsp_StateRunning"), "server row");
        Assert.Equal("gopls", vm.LspServers[0].Name);
        Assert.Equal("go", vm.LspServers[0].Language);
        Assert.True(vm.HasCodeServer(vm.ActiveEditor));
        await s.Env.Settings.UpdateAsync(x => x.EnableLanguageServers = false);
        await vm.SetLanguageServersEnabledAsync(false);
        await Until(() => vm.Problems.Count == 0 && vm.LspServers.Count == 0, "servers off");
        Assert.Empty(vm.ActiveEditor.Diagnostics);
        Assert.False(vm.HasCodeServer(vm.ActiveEditor));
        await vm.GoToDefinitionAsync();
        Assert.Equal(Loc.Instance.Plain("Code_NoServer"), vm.StatusText);

        await s.Env.Settings.UpdateAsync(x => x.EnableLanguageServers = true);
        await vm.SetLanguageServersEnabledAsync(true);
        await Until(() => vm.ActiveEditor.Diagnostics.Count == 1, "back on");
        Assert.Equal(2, s.Servers.Count);

        // A text file has no server: the commands just say so.
        await vm.OpenPathAsync(s.Env.CreateFile("notes.txt", "x"));
        Assert.False(vm.HasCodeServer(vm.ActiveEditor!));
        await vm.QuickFixCommand.ExecuteAsync(null);
        Assert.Equal(Loc.Instance.Plain("Code_NoServer"), vm.StatusText);
    }

    [AvaloniaFact]
    public async Task The_window_shows_the_problems_panel_and_squiggles()
    {
        using var s = new Setup();
        await s.StartAsync();
        var vm = s.Vm;
        var window = new MainWindow { DataContext = vm, Width = 1200, Height = 800 };
        window.Show();
        await Until(() => vm.Problems.Count == 1, "problems");

        var button = window.FindControl<Button>("ProblemCountsButton")!;
        Assert.True(button.IsVisible);
        button.Command!.Execute(null);
        Dispatcher.UIThread.RunJobs();
        var panel = window.FindControl<ProblemsPanel>("ProblemsView")!;
        Assert.True(panel.IsVisible);
        Assert.False(window.FindControl<ConsolePanel>("ConsoleView")!.IsVisible);
        Assert.Equal("F12", window.FindControl<MenuItem>("GoToDefinitionMenuItem")!.InputGesture!.ToString());

        // Quick fix menu: the window gets the list.
        IReadOnlyList<CodeActionItem>? offered = null;
        vm.QuickFixesReady += list => offered = list;
        Caret(vm.ActiveEditor!, 4, 14);
        await vm.QuickFixCommand.ExecuteAsync(null);
        Assert.NotNull(offered);
        Assert.Equal(3, offered!.Count);

        vm.BackToConsoleCommand.Execute(null);
        Dispatcher.UIThread.RunJobs();
        Assert.False(panel.IsVisible);
        Assert.True(window.FindControl<ConsolePanel>("ConsoleView")!.IsVisible);
        window.Close();
    }
}
