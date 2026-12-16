using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using TugaEdit.App.ViewModels;
using TugaEdit.App.Views;
using TugaEdit.Core.Projects;

namespace TugaEdit.App.Tests;

/// <summary>Phase 3: activity bar (sidebar pages) and the Docs page.</summary>
public sealed class SidebarTests
{
    [Fact]
    public void Link_kind_is_guessed_and_targets_resolved()
    {
        Assert.Equal(LinkKind.Docs, ProjectLink.GuessKind("https://pkg.go.dev/net/http"));
        Assert.Equal(LinkKind.App, ProjectLink.GuessKind("http://localhost:8080/admin"));
        Assert.Equal(LinkKind.App, ProjectLink.GuessKind("https://shop.test"));
        Assert.Equal(LinkKind.Folder, ProjectLink.GuessKind("docs/api"));
        Assert.Equal(LinkKind.Folder, ProjectLink.GuessKind("/Users/me/specs"));

        Assert.Equal("http://localhost:3000/", new ProjectLink { Target = "localhost:3000" }.ResolveUrl()?.ToString());
        var root = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "proj"));
        Assert.Equal(Path.Combine(root, "docs", "api"), new ProjectLink { Target = "docs/api" }.ResolveFolder(root));
        Assert.Equal(Path.GetFullPath(Path.Combine(root, "..", "other")), new ProjectLink { Target = "../other" }.ResolveFolder(root));
    }

    [Fact]
    public void Link_editor_guesses_the_kind_until_the_user_picks_one()
    {
        var editor = new LinkEditViewModel(new ProjectLink(), ["Go"], isNew: true);
        Assert.False(editor.Validate());                        // target is required
        editor.Target = "http://localhost:8080";
        Assert.Equal(LinkKind.App, editor.Kind);
        editor.KindIndex = (int)LinkKind.Docs;                  // user choice wins
        editor.Target = "docs/";
        Assert.Equal(LinkKind.Docs, editor.Kind);
        Assert.True(editor.Validate());
    }

    private static async Task<(TestEnvironment Env, MainWindowViewModel Vm, string Folder)> OpenProjectAsync()
    {
        var env = new TestEnvironment();
        var folder = env.CreateFolder("shop");
        File.WriteAllText(Path.Combine(folder, "go.mod"), "module shop\n");
        Directory.CreateDirectory(Path.Combine(folder, "docs", "api"));
        File.WriteAllText(Path.Combine(folder, "docs", "api", "spec.md"), "# API\n");
        Directory.CreateDirectory(Path.Combine(folder, ".git"));
        var vm = await env.CreateViewModelAsync();
        await vm.OpenFolderAsync(folder);
        await vm.ActiveProject.RunConfigLoading;
        return (env, vm, folder);
    }

    private static async Task AddAsync(TestEnvironment env, MainWindowViewModel vm, string target, string title = "", string group = "")
    {
        env.Dialogs.LinkAnswer = editor =>
        {
            editor.Target = target;
            editor.Title = title;
            editor.Group = group;
            return editor.Validate();
        };
        await vm.AddLinkCommand.ExecuteAsync(null);
    }

    private static DocLinkViewModel Item(MainWindowViewModel vm, string title) =>
        vm.DocGroups.SelectMany(g => g.Links).Single(l => l.Title == title);

    [AvaloniaFact]
    public async Task Docs_links_are_saved_grouped_reordered_and_acted_on()
    {
        var (env, vm, folder) = await OpenProjectAsync();
        using var _ = env;

        Assert.False(vm.HasDocLinks);
        await AddAsync(env, vm, "https://pkg.go.dev/net/http", "net/http", "Go");
        await AddAsync(env, vm, "http://localhost:8080/admin", "Backoffice");
        await AddAsync(env, vm, "docs/api", "API specs");
        await AddAsync(env, vm, "https://go.dev/doc/effective_go", "Effective Go", "Go");

        // Saved in project.json (+ example); the run profiles are still the suggestions.
        var config = ProjectConfig.Load(folder)!;
        Assert.Equal([LinkKind.Docs, LinkKind.App, LinkKind.Folder, LinkKind.Docs], config.Links.Select(l => l.Kind));
        Assert.Contains("localhost:8080", File.ReadAllText(ProjectConfig.ExamplePathFor(folder)));
        Assert.Single(env.Dialogs.Confirmations);                 // .gitignore offered once
        Assert.Equal("Go", vm.ActiveRunProfile?.Name);

        // Grouped in order of first appearance.
        Assert.Equal(["Go", ""], vm.DocGroups.Select(g => g.Title));
        Assert.Equal(["net/http", "Effective Go"], vm.DocGroups[0].Links.Select(l => l.Title));

        // Move within the group (skips links of other groups).
        await vm.MoveLinkUpCommand.ExecuteAsync(Item(vm, "Effective Go"));
        Assert.Equal(["Effective Go", "net/http"], vm.DocGroups[0].Links.Select(l => l.Title));
        await vm.MoveLinkUpCommand.ExecuteAsync(Item(vm, "Effective Go")); // already first: nothing
        Assert.Equal("Effective Go", ProjectConfig.Load(folder)!.Links[0].Title);

        // Copy, open outside.
        await vm.CopyLinkCommand.ExecuteAsync(Item(vm, "API specs"));
        Assert.Equal(Path.Combine(folder, "docs", "api"), env.Dialogs.Clipboard);
        vm.OpenLinkCommand.Execute(Item(vm, "Backoffice"));
        vm.OpenLinkCommand.Execute(Item(vm, "API specs"));
        Assert.Equal(["http://localhost:8080/admin", Path.Combine(folder, "docs", "api")], env.Dialogs.Opened);

        // Preview: the panel shows the URL until a file is chosen.
        vm.PreviewLinkCommand.Execute(Item(vm, "Backoffice"));
        Assert.True(vm.ShowWebPreview);
        Assert.Equal(new Uri("http://localhost:8080/admin"), vm.WebPreviewUri);
        var html = env.CreateFile("shop/index.html", "<p>hi</p>");
        await vm.OpenPathAsync(html);
        vm.ActiveTab = vm.Tabs.Single();
        Assert.NotEqual(new Uri("http://localhost:8080/admin"), vm.WebPreviewUri);

        // A folder inside the project is shown in the explorer.
        vm.SidebarMode = SidebarMode.Docs;
        await vm.RevealLinkCommand.ExecuteAsync(Item(vm, "API specs"));
        Assert.True(vm.IsFolderMode);
        Assert.Equal(Path.Combine(folder, "docs", "api"), vm.SelectedNode?.FullPath);

        // Edit and remove (asks first).
        env.Dialogs.LinkAnswer = editor => { editor.Title = "Admin"; return true; };
        await vm.EditLinkCommand.ExecuteAsync(Item(vm, "Backoffice"));
        Assert.Equal("Admin", ProjectConfig.Load(folder)!.Links.Single(l => l.Kind == LinkKind.App).Title);
        env.Dialogs.ConfirmAnswer = false;
        await vm.RemoveLinkCommand.ExecuteAsync(Item(vm, "Admin"));
        Assert.Equal(4, ProjectConfig.Load(folder)!.Links.Count);
        env.Dialogs.ConfirmAnswer = true;
        await vm.RemoveLinkCommand.ExecuteAsync(Item(vm, "Admin"));
        Assert.Equal(3, ProjectConfig.Load(folder)!.Links.Count);
    }

    [AvaloniaFact]
    public async Task Sidebar_page_is_per_project_remembered_and_switched_by_the_activity_bar()
    {
        var (env, vm, folder) = await OpenProjectAsync();
        using var _ = env;
        await AddAsync(env, vm, "https://go.dev", "Go");

        var window = new MainWindow { DataContext = vm };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        Assert.True(window.FindControl<Control>("FolderPage")!.IsVisible);
        Assert.False(window.FindControl<Control>("DocsPage")!.IsVisible);

        var docsButton = window.FindControl<Button>("DocsModeButton")!;
        docsButton.Command!.Execute(docsButton.CommandParameter);   // what a click runs (the binding is real)
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(SidebarMode.Docs, vm.SidebarMode);
        Assert.False(window.FindControl<Control>("FolderPage")!.IsVisible);
        Assert.True(window.FindControl<Control>("DocsPage")!.IsVisible);
        Assert.Contains(window.FindControl<ItemsControl>("DocGroupsList")!.GetLogicalDescendants().OfType<TextBlock>(),
            t => t.Text == "https://go.dev");

        // Another project has its own page.
        var other = env.CreateFolder("other");
        await vm.OpenFolderAsync(other);
        Assert.True(vm.IsFolderMode);
        vm.SwitchProjectCommand.Execute(vm.Projects[0]);
        Assert.True(vm.IsDocsMode);
        window.Close();

        await vm.PersistProjectsAsync();
        var again = await env.RestartAsync();
        Assert.True(again.IsDocsMode);
    }
}
