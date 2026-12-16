using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using AvaloniaEdit;
using AvaloniaEdit.Editing;
using TugaEdit.App.ViewModels;
using TugaEdit.App.Views;
using TugaEdit.Core.Text;

namespace TugaEdit.App.Tests;

/// <summary>Phase 1: the editor footer (format of the file), the Edit menu, find in files, icons.</summary>
public sealed class EditorFeatureTests
{
    private static async Task<EditorTabViewModel> OpenAsync(MainWindowViewModel vm, string path)
    {
        await vm.OpenPathAsync(path);
        return Assert.IsType<EditorTabViewModel>(vm.ActiveTab);
    }

    [AvaloniaFact]
    public async Task Legacy_encoding_and_CRLF_are_kept_when_saving()
    {
        using var env = new TestEnvironment();
        var path = Path.Combine(env.Dir.FullName, "old.txt");
        File.WriteAllBytes(path, TextCodec.Encode("ação\r\nlinha\r\n", TextEncoding.Windows1252));
        var vm = await env.CreateViewModelAsync();

        var tab = await OpenAsync(vm, path);
        Assert.Equal("ação\r\nlinha\r\n", tab.Text);
        Assert.Equal(TextEncoding.Windows1252, tab.Encoding);
        Assert.Equal(LineEnding.CRLF, tab.LineEnding);

        tab.Document.Insert(0, "é ");
        await vm.SaveCommand.ExecuteAsync(null);
        Assert.Equal(TextCodec.Encode("é ação\r\nlinha\r\n", TextEncoding.Windows1252), File.ReadAllBytes(path));

        // Save with another encoding (UTF-8 with BOM) from the footer.
        vm.SaveWithEncoding(tab, TextEncoding.Utf8Bom);
        Assert.True(tab.IsDirty);
        await vm.SaveCommand.ExecuteAsync(null);
        var bytes = File.ReadAllBytes(path);
        Assert.Equal([0xEF, 0xBB, 0xBF], bytes[..3]);
        Assert.Equal("é ação\r\nlinha\r\n", System.Text.Encoding.UTF8.GetString(bytes[3..]));
    }

    [AvaloniaFact]
    public async Task Saving_characters_the_encoding_lacks_asks_first()
    {
        using var env = new TestEnvironment();
        var path = env.CreateFile("latin.txt", "");
        File.WriteAllBytes(path, TextCodec.Encode("café", TextEncoding.Latin1));
        var vm = await env.CreateViewModelAsync();
        var tab = await OpenAsync(vm, path);
        vm.SaveWithEncoding(tab, TextEncoding.Latin1);
        tab.Document.Insert(tab.Document.TextLength, " 5€");

        env.Dialogs.ConfirmAnswer = false;
        await vm.SaveCommand.ExecuteAsync(null);
        Assert.Single(env.Dialogs.Confirmations);
        Assert.True(tab.IsDirty);                              // not saved
        Assert.Equal(TextCodec.Encode("café", TextEncoding.Latin1), File.ReadAllBytes(path));
    }

    [AvaloniaFact]
    public async Task Reopen_with_encoding_fixes_mojibake()
    {
        using var env = new TestEnvironment();
        var path = Path.Combine(env.Dir.FullName, "utf8.txt");
        File.WriteAllText(path, "ação");
        var vm = await env.CreateViewModelAsync();
        var tab = await OpenAsync(vm, path);

        await vm.ReopenWithEncodingAsync(tab, TextEncoding.Windows1252);
        Assert.Equal("aÃ§Ã£o", tab.Text);
        Assert.False(tab.IsDirty);

        await vm.ReopenWithEncodingAsync(tab, TextEncoding.Utf8);
        Assert.Equal("ação", tab.Text);
    }

    [AvaloniaFact]
    public async Task Line_endings_and_indentation_convert_in_one_undo_step()
    {
        using var env = new TestEnvironment();
        var path = env.CreateFile("conf.yaml", "a:\n  b: 1\n  c:\n    d: 2\n");
        var vm = await env.CreateViewModelAsync();
        var tab = await OpenAsync(vm, path);

        Assert.Equal(LineEnding.LF, tab.LineEnding);
        Assert.False(tab.EffectiveUseTabs);
        Assert.Equal(2, tab.EffectiveIndentSize);           // detected from the content

        tab.ConvertLineEndings(LineEnding.CRLF);
        Assert.Equal("a:\r\n  b: 1\r\n  c:\r\n    d: 2\r\n", tab.Text);
        Assert.Equal(LineEnding.CRLF, tab.LineEnding);
        tab.Document.UndoStack.Undo();
        Assert.Equal("a:\n  b: 1\n  c:\n    d: 2\n", tab.Text);

        tab.ChangeIndentation(useTabs: false, size: 4);
        Assert.Equal("a:\n    b: 1\n    c:\n        d: 2\n", tab.Text);
        Assert.Equal(4, tab.EffectiveIndentSize);
        await vm.SaveCommand.ExecuteAsync(null);
        Assert.Equal("a:\n    b: 1\n    c:\n        d: 2\n", File.ReadAllText(path));
    }

    [AvaloniaFact]
    public async Task Read_only_files_open_locked_and_the_lock_changes_the_file()
    {
        using var env = new TestEnvironment();
        var path = env.CreateFile("locked.txt", "keep");
        File.SetAttributes(path, File.GetAttributes(path) | FileAttributes.ReadOnly);
        var vm = await env.CreateViewModelAsync();
        var tab = await OpenAsync(vm, path);

        Assert.True(tab.IsReadOnly);
        Assert.False(tab.IsEditable);
        tab.Document.Insert(0, "x");                          // (the view blocks typing; force a change)
        await vm.SaveCommand.ExecuteAsync(null);
        Assert.Equal("keep", File.ReadAllText(path));        // refused
        Assert.Contains("locked.txt", vm.StatusText);

        vm.ToggleReadOnly(tab);
        Assert.False(tab.IsReadOnly);
        Assert.False(File.GetAttributes(path).HasFlag(FileAttributes.ReadOnly));
        await vm.SaveCommand.ExecuteAsync(null);
        Assert.Equal("xkeep", File.ReadAllText(path));

        vm.ToggleReadOnly(tab);
        Assert.True(File.GetAttributes(path).HasFlag(FileAttributes.ReadOnly));
        File.SetAttributes(path, FileAttributes.Normal);    // so the temp folder can be cleaned
    }

    [AvaloniaFact]
    public async Task Edit_menu_actions_run_in_the_editor()
    {
        using var env = new TestEnvironment();
        var path = env.CreateFile("main.go", "package main\n\nfunc a() {}\n\n\nfunc b() {}\n");
        var vm = await env.CreateViewModelAsync();
        var window = new MainWindow { DataContext = vm };
        window.Show();
        var tab = await OpenAsync(vm, path);
        Dispatcher.UIThread.RunJobs();

        var view = window.GetVisualDescendants().OfType<EditorView>().Single();
        var editor = view.FindControl<TextEditor>("Editor")!;
        Assert.Same(view, tab.View);
        void Run(EditAction action) => vm.EditActionCommand.Execute(action.ToString());

        // Whole file (nothing selected): blank lines removed.
        Run(EditAction.RemoveEmptyLines);
        Assert.Equal("package main\nfunc a() {}\nfunc b() {}", tab.Text.TrimEnd('\n'));

        // Comment the caret's line with the language's "//", and back.
        editor.TextArea.ClearSelection();
        editor.TextArea.Caret.Line = 2;
        Run(EditAction.ToggleComment);
        Assert.Contains("// func a() {}", tab.Text);
        Run(EditAction.ToggleComment);
        Assert.DoesNotContain("//", tab.Text);

        Run(EditAction.DuplicateLine);
        Assert.Equal(2, tab.Text.Split('\n').Count(l => l == "func a() {}"));
        Run(EditAction.DeleteLine);
        Assert.Equal(1, tab.Text.Split('\n').Count(l => l == "func a() {}"));

        editor.TextArea.Caret.Line = 2;
        Run(EditAction.MoveLinesDown);
        Assert.StartsWith("package main\nfunc b() {}\nfunc a() {}", tab.Text);

        // Upper case of a selection.
        editor.Select(0, 7);
        Run(EditAction.UpperCase);
        Assert.StartsWith("PACKAGE main", tab.Text);
        Assert.True(tab.Document.UndoStack.CanUndo);
        Run(EditAction.Undo);
        Assert.StartsWith("package main", tab.Text);

        // Column mode: a multi-line selection becomes a rectangle.
        Run(EditAction.ToggleColumnMode);
        Assert.True(tab.IsColumnMode);
        editor.Select(0, tab.Document.GetLineByNumber(2).Offset + 4);
        Assert.IsType<RectangleSelection>(editor.TextArea.Selection);
        Run(EditAction.ToggleColumnMode);

        // Footer shows the counts and the caret.
        tab.UpdateStats();
        editor.TextArea.ClearSelection();
        editor.TextArea.Caret.Position = new TextViewPosition(2, 3);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal((2, 3), (tab.CaretLine, tab.CaretColumn));
        var footerTexts = view.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text).ToList();
        Assert.Contains(footerTexts, t => t == tab.StatsText && t!.Contains($"{tab.LineCount}"));
        Assert.Contains(footerTexts, t => t == tab.PositionText);

        window.Close();
    }

    [AvaloniaFact]
    public async Task Go_to_line_and_find_in_files_open_at_the_match()
    {
        using var env = new TestEnvironment();
        var folder = env.CreateFolder("proj");
        File.WriteAllText(Path.Combine(folder, "a.go"), "package a\n\nfunc Hello() {}\n");
        File.WriteAllBytes(Path.Combine(folder, "b.txt"), TextCodec.Encode("olá Hello\n", TextEncoding.Windows1252));
        var vm = await env.CreateViewModelAsync();
        await vm.OpenFolderAsync(folder);
        var window = new MainWindow { DataContext = vm };
        window.Show();

        vm.FindInFilesCommand.Execute(null);
        var find = Assert.IsType<FindInFilesViewModel>(env.Dialogs.FindInFiles);
        find.Pattern = "Hello";
        await find.Search();
        Assert.Equal(2, find.Results.Count);
        var inGo = find.Results.Single(r => r.RelativePath == "a.go");
        Assert.Equal("a.go:3", inGo.Location);

        await find.Open(inGo);
        Dispatcher.UIThread.RunJobs();
        var tab = Assert.IsType<EditorTabViewModel>(vm.ActiveTab);
        Assert.EndsWith("a.go", tab.FilePath);
        Assert.Equal((3, 6), (tab.CaretLine, tab.CaretColumn));

        // Replace all: the open tab changes (unsaved), the other file is rewritten in its own encoding.
        find.Replacement = "Olá";
        await find.ReplaceAll();
        Assert.Contains("func Olá() {}", tab.Text);
        Assert.True(tab.IsDirty);
        Assert.Equal(TextCodec.Encode("olá Olá\n", TextEncoding.Windows1252), File.ReadAllBytes(Path.Combine(folder, "b.txt")));

        // Go to line 1, column 3.
        env.Dialogs.TextAnswer = "1:3";
        await vm.GoToLineCommand.ExecuteAsync(null);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal((1, 3), (tab.CaretLine, tab.CaretColumn));

        Assert.Equal((12, 1), MainWindowViewModel.ParseLineColumn("12"));
        Assert.Equal((12, 4), MainWindowViewModel.ParseLineColumn(" 12:4 "));
        Assert.Null(MainWindowViewModel.ParseLineColumn("abc"));
        window.Close();
    }

    [AvaloniaFact]
    public async Task Explorer_shows_icons_per_file_type()
    {
        using var env = new TestEnvironment();
        var folder = env.CreateFolder("icons");
        File.WriteAllText(Path.Combine(folder, "main.go"), "");
        File.WriteAllText(Path.Combine(folder, "notes.zzz"), "");
        Directory.CreateDirectory(Path.Combine(folder, "src"));
        var vm = await env.CreateViewModelAsync();
        await vm.OpenFolderAsync(folder);

        var children = vm.ExplorerRoots.Single().Children;
        var go = children.Single(c => c.Name == "main.go");
        Assert.True(go.ShowBadge);
        Assert.Equal("GO", go.IconLabel);
        var plain = children.Single(c => c.Name == "notes.zzz");
        Assert.True(plain.ShowPlainIcon);
        var src = children.Single(c => c.Name == "src");
        Assert.True(src.ShowFolderIcon);
        Assert.Equal("#FF42A5F5", ((Avalonia.Media.ISolidColorBrush)src.IconBrush).Color.ToString().ToUpperInvariant());
    }
}
