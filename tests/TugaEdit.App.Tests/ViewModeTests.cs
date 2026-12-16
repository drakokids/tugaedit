using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using TugaEdit.App.ViewModels;
using TugaEdit.App.Views;
using TugaEdit.Core.Structured;

namespace TugaEdit.App.Tests;

/// <summary>Phase 6 in the app: view modes per tab and the tree editor over the same document.</summary>
public sealed class ViewModeTests
{
    private const string Json = "{\n  // shop\n  \"name\": \"shop\",\n  \"port\": 8080,\n  \"debug\": false,\n  \"tags\": [\"a\", \"b\"]\n}\n";

    private static async Task<(TestEnvironment Env, MainWindowViewModel Vm, EditorTabViewModel Tab)> OpenAsync(string name, string content)
    {
        var env = new TestEnvironment();
        var path = env.CreateFile(name, content);
        var vm = await env.CreateViewModelAsync();
        await vm.OpenPathAsync(path);
        return (env, vm, vm.ActiveEditor!);
    }

    [AvaloniaFact]
    public async Task Modes_depend_on_the_file_and_the_tree_edits_the_same_document_with_one_undo_step()
    {
        var (env, _, tab) = await OpenAsync("config.json", Json);
        using var _ = env;
        Assert.True(tab.SupportsGui);
        Assert.False(tab.SupportsPreview);
        Assert.True(tab.HasViewModes);
        Assert.True(tab.ShowsText);
        Assert.Null(tab.Tree);

        tab.SetViewModeCommand.Execute("Gui");
        Assert.True(tab.ShowsGui);
        Assert.False(tab.ShowsText);
        var tree = tab.Tree!;
        var root = Assert.Single(tree.Roots);
        Assert.True(root.IsExpanded);
        Assert.Equal(["name", "port", "debug", "tags"], root.Children.Select(c => c.KeyText));
        Assert.Equal("{4}", root.ValueText);

        // Value: only those characters change; one undo brings it back.
        Assert.True(tree.CommitValue(root.Children[1], "9090"));
        Assert.Equal(Json.Replace("8080", "9090"), tab.Text);
        Assert.True(tab.IsDirty);
        Assert.Equal("port", tree.Selected!.KeyText);
        tab.Document.UndoStack.Undo();
        Assert.Equal(Json, tab.Text);

        // A bad number is refused with a message, the text stays.
        Assert.False(tree.CommitValue(tree.Roots[0].Children[1], "lots"));
        Assert.NotNull(tree.Message);
        Assert.Equal(Json, tab.Text);

        // Rename to a name already used: refused.
        Assert.False(tree.CommitKey(tree.Roots[0].Children[1], "name"));
        Assert.True(tree.CommitKey(tree.Roots[0].Children[1], "listen"));
        Assert.Contains("\"listen\": 8080", tab.Text);

        // Booleans toggle; types change.
        tree.ToggleBooleanCommand.Execute(tree.Roots[0].Children[2]);
        Assert.Contains("\"debug\": true", tab.Text);
        tree.ChangeTypeCommand.Execute(new KindChoice(tree.Roots[0].Children[1], StructuredKind.String));
        Assert.Contains("\"listen\": \"8080\"", tab.Text);
        Assert.Contains("// shop", tab.Text); // comments stay
    }

    [AvaloniaFact]
    public async Task Tree_adds_duplicates_deletes_and_moves_nodes_and_follows_the_text()
    {
        var (env, _, tab) = await OpenAsync("config.json", Json);
        using var _ = env;
        tab.SetViewModeCommand.Execute("Gui");
        var tree = tab.Tree!;
        var root = tree.Roots[0];

        tree.AddChildCommand.Execute(new KindChoice(root, StructuredKind.Number));
        Assert.Contains("\"tags\": [\"a\", \"b\"],\n  \"new\": 0\n}", tab.Text);
        var added = tree.Selected!;
        Assert.Equal("new", added.KeyText);
        Assert.True(added.IsEditingKey); // ready to be named
        added.EditText = "timeout";
        Assert.True(added.Commit());
        Assert.Contains("\"timeout\": 0", tab.Text);

        var tags = tree.Roots[0].Children[3];
        tags.IsExpanded = true;
        tree.DuplicateCommand.Execute(tags.Children[0]);
        Assert.Contains("[\"a\", \"a\", \"b\"]", tab.Text);
        tree.DeleteCommand.Execute(tree.Roots[0].Children[3].Children[0]);
        Assert.Contains("[\"a\", \"b\"]", tab.Text);

        tree.MoveUpCommand.Execute(tree.Roots[0].Children[1]); // port above name
        Assert.Equal(["port", "name", "debug", "tags", "timeout"], tree.Roots[0].Children.Select(c => c.KeyText));
        Assert.Equal("port", tree.Selected!.KeyText);

        // Drag & drop: "timeout" before "port"; a member can't go into a list.
        var r = tree.Roots[0];
        Assert.False(tree.CanDrop(r.Children[4], r.Children[3], DropPosition.Inside));
        Assert.True(tree.MoveTo(r.Children[4], r.Children[0], DropPosition.Before));
        Assert.Equal(["timeout", "port", "name", "debug", "tags"], tree.Roots[0].Children.Select(c => c.KeyText));
        Assert.Equal("timeout", tree.Selected!.KeyText);
        Assert.Null(StructuredFormat.Json.Parse(tab.Text).Error);

        // Typing in the text: the tree reads it again (and keeps what was expanded); an error keeps the last tree.
        tab.Document.Insert(tab.Text.IndexOf("\"port\"", StringComparison.Ordinal), "\"extra\": null,\n  ");
        tree.Refresh();
        Assert.Equal("extra", tree.Roots[0].Children[1].KeyText);
        Assert.True(tree.Roots[0].Children.Single(c => c.KeyText == "tags").IsExpanded);
        tab.Document.Insert(1, "oops");
        tree.Refresh();
        Assert.NotNull(tree.Error);
        Assert.Contains("1", tree.Error); // line
        Assert.False(tree.CanEdit);
        Assert.Equal(6, tree.Roots[0].Children.Count);
        Assert.False(tree.CommitValue(tree.Roots[0].Children[0], "1"));

        // Read-only tab: the tree doesn't edit.
        tab.Document.UndoStack.Undo();
        tree.Refresh();
        tab.IsReadOnly = true;
        Assert.False(tree.CanEdit);
    }

    [AvaloniaFact]
    public async Task Yaml_and_xml_trees_open_and_show_in_text_goes_back_to_the_node()
    {
        var (env, vm, tab) = await OpenAsync("app.yaml", "# app\nname: shop\nitems:\n  - name: a\n    qty: 1\n");
        using var _ = env;
        tab.SetViewModeCommand.Execute("Gui");
        var items = tab.Tree!.Roots[0].Children[1];
        Assert.Equal("[2]".Replace("2", "1"), items.ValueText);
        items.IsExpanded = true;
        tab.Tree.MoveTo(tab.Tree.Roots[0].Children[1], tab.Tree.Roots[0].Children[0], DropPosition.Before);
        Assert.Equal("# app\nitems:\n  - name: a\n    qty: 1\nname: shop\n", tab.Text);

        tab.Tree.ShowInTextCommand.Execute(tab.Tree.Roots[0].Children[1]);
        Assert.True(tab.ShowsText);
        Assert.Equal(EditorViewMode.Text, tab.ViewMode);

        var path = env.CreateFile("shop.xml", "<shop>\n  <item id=\"1\">Pão</item>\n</shop>\n");
        await vm.OpenPathAsync(path);
        var xml = vm.ActiveEditor!;
        xml.SetViewModeCommand.Execute("Gui");
        var shop = xml.Tree!.Roots[0];
        Assert.Equal("shop", shop.KeyText);
        Assert.Equal("item", shop.Children[0].KeyText);
        shop.Children[0].IsExpanded = true;
        Assert.Equal("@id", shop.Children[0].Children[0].KeyText);
        xml.Tree.AddChildCommand.Execute(new KindChoice(shop.Children[0], StructuredKind.Attribute));
        Assert.Contains("<item id=\"1\" name=\"\">Pão</item>", xml.Text);
    }

    [AvaloniaFact]
    public async Task Preview_follows_the_tab_mode_and_preview_only_takes_the_editor_place()
    {
        var (env, vm, md) = await OpenAsync("readme.md", "# Olá\n");
        using var _ = env;
        var window = new MainWindow { DataContext = vm, Width = 1200, Height = 800 };
        window.Show();
        Dispatcher.UIThread.RunJobs();

        Assert.True(md.SupportsPreview);
        Assert.False(md.SupportsGui);
        Assert.Equal(EditorViewMode.Text, md.ViewMode); // preview was off by default in the tests
        Assert.False(vm.IsPreviewPanelVisible);

        vm.ToggleWebPreviewCommand.Execute(null);
        Assert.Equal(EditorViewMode.TextPreview, md.ViewMode);
        Assert.True(vm.HasWebPreview);
        Assert.True(vm.ShowWebPreview); // remembered for the next files

        md.SetViewModeCommand.Execute("Preview");
        Dispatcher.UIThread.RunJobs();
        Assert.True(vm.IsPreviewOnly);
        Assert.False(md.ShowsText);
        var panel = window.FindControl<DockPanel>("PreviewPanel")!;
        Assert.Equal(2, Grid.GetColumn(panel));
        Assert.True(panel.Margin.Top > 0); // under the tabs and the mode bar

        // Another file without preview: the panel goes away; a text file has no mode bar.
        var txt = env.CreateFile("notes.txt", "x");
        await vm.OpenPathAsync(txt);
        Dispatcher.UIThread.RunJobs();
        Assert.False(vm.IsPreviewPanelVisible);
        Assert.False(vm.ActiveEditor!.HasViewModes);
        Assert.Equal(4, Grid.GetColumn(panel));

        // A new markdown file starts with the preview (last choice), and the ✕ of the panel turns it off for that tab.
        var other = env.CreateFile("other.md", "# Outro\n");
        await vm.OpenPathAsync(other);
        Assert.Equal(EditorViewMode.TextPreview, vm.ActiveEditor!.ViewMode);
        vm.HideWebPreviewCommand.Execute(null);
        Assert.Equal(EditorViewMode.Text, vm.ActiveEditor.ViewMode);
        Assert.False(vm.IsPreviewPanelVisible);
        window.Close();
    }

    [AvaloniaFact]
    public async Task The_tree_renders_in_place_of_the_text()
    {
        var (env, vm, tab) = await OpenAsync("config.json", Json);
        using var _ = env;
        var window = new MainWindow { DataContext = vm, Width = 1200, Height = 800 };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        var view = window.GetVisualDescendants().OfType<EditorView>().Single();
        Assert.True(view.FindControl<Border>("ModeBar")!.IsVisible);

        tab.SetViewModeCommand.Execute("Gui");
        Dispatcher.UIThread.RunJobs();
        Assert.False(view.FindControl<Grid>("EditorsGrid")!.IsVisible);
        var treeView = view.FindControl<TreeEditorView>("TreeEditor")!;
        Assert.True(treeView.IsEffectivelyVisible);
        var items = treeView.GetVisualDescendants().OfType<TreeViewItem>().ToList();
        Assert.True(items.Count >= 5); // root + 4 members
        Assert.Contains(treeView.GetVisualDescendants().OfType<TextBlock>(), t => t.Text == "8080");

        tab.SetViewModeCommand.Execute("Text");
        Dispatcher.UIThread.RunJobs();
        Assert.True(view.FindControl<Grid>("EditorsGrid")!.IsVisible);
        window.Close();
    }
}
