using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.VisualTree;
using TugaEdit.App.Views;
using TugaEdit.App.Services;
using TugaEdit.App.ViewModels;

namespace TugaEdit.App.Tests;

public sealed class ProjectTests : IDisposable
{
    private readonly TestEnvironment _env = new();

    public void Dispose() => _env.Dispose();

    private async Task<(MainWindowViewModel vm, string web, string api)> TwoFoldersAsync()
    {
        var vm = await _env.CreateViewModelAsync();
        var web = _env.CreateFolder("web");
        var api = _env.CreateFolder("api");
        File.WriteAllText(Path.Combine(web, "index.html"), "<h1>web</h1>");
        File.WriteAllText(Path.Combine(api, "main.go"), "package main");
        return (vm, web, api);
    }

    [AvaloniaFact]
    public async Task First_folder_fills_the_empty_project_without_asking()
    {
        var (vm, web, _) = await TwoFoldersAsync();
        Assert.Single(vm.Projects);
        Assert.Null(vm.RootFolder);

        await vm.OpenFolderAsync(web);

        Assert.Single(vm.Projects);
        Assert.Equal(web, vm.RootFolder);
        Assert.Equal("web", vm.ActiveProject.Name);
        Assert.Equal(0, _env.Dialogs.FolderAsked);
    }

    [AvaloniaFact]
    public async Task New_project_keeps_each_projects_tabs_explorer_and_consoles()
    {
        var (vm, web, api) = await TwoFoldersAsync();
        await vm.OpenFolderAsync(web);
        await vm.OpenPathAsync(Path.Combine(web, "index.html"));
        var webProject = vm.ActiveProject;
        var webConsole = vm.Console;

        _env.Dialogs.FolderAnswer = OpenFolderChoice.NewProject;
        await vm.OpenFolderAsync(api);

        Assert.Equal(1, _env.Dialogs.FolderAsked);
        Assert.Equal(2, vm.Projects.Count);
        Assert.Equal(api, vm.RootFolder);
        Assert.Empty(vm.Tabs);
        Assert.NotSame(webConsole, vm.Console);
        Assert.Equal(api, vm.ExplorerRoots.Single().FullPath);

        await vm.OpenPathAsync(Path.Combine(api, "main.go"));
        Assert.Equal("main.go", vm.ActiveTab!.Title);

        // Switching back brings everything back
        vm.SwitchProjectCommand.Execute(webProject);
        Assert.Equal(web, vm.RootFolder);
        Assert.Equal("index.html", Assert.Single(vm.Tabs).Title);
        Assert.Equal("index.html", vm.ActiveTab!.Title);
        Assert.Same(webConsole, vm.Console);
        Assert.True(webProject.IsActive);
        Assert.False(vm.Projects[1].IsActive);
    }

    [AvaloniaFact]
    public async Task Opening_an_already_open_folder_just_switches_to_it()
    {
        var (vm, web, api) = await TwoFoldersAsync();
        await vm.OpenFolderAsync(web);
        await vm.OpenFolderAsync(api);

        await vm.OpenFolderAsync(web + Path.DirectorySeparatorChar);

        Assert.Equal(2, vm.Projects.Count);
        Assert.Equal(web, vm.RootFolder);
        Assert.Equal(1, _env.Dialogs.FolderAsked); // only for api
    }

    [AvaloniaFact]
    public async Task Replace_closes_the_projects_files_and_cancel_on_unsaved_keeps_it()
    {
        var (vm, web, api) = await TwoFoldersAsync();
        await vm.OpenFolderAsync(web);
        await vm.OpenPathAsync(Path.Combine(web, "index.html"));
        ((EditorTabViewModel)vm.ActiveTab!).Document.Insert(0, "changed ");

        _env.Dialogs.FolderAnswer = OpenFolderChoice.Replace;
        _env.Dialogs.Answer = SaveChoice.Cancel;
        await vm.OpenFolderAsync(api);
        Assert.Equal(web, vm.RootFolder);           // user cancelled the save prompt
        Assert.Single(vm.Tabs);

        _env.Dialogs.Answer = SaveChoice.DontSave;
        await vm.OpenFolderAsync(api);
        Assert.Single(vm.Projects);
        Assert.Equal(api, vm.RootFolder);
        Assert.Empty(vm.Tabs);
        Assert.Equal("<h1>web</h1>", File.ReadAllText(Path.Combine(web, "index.html")));
    }

    [AvaloniaFact]
    public async Task Closing_a_project_switches_to_a_neighbour_and_the_last_becomes_empty()
    {
        var (vm, web, api) = await TwoFoldersAsync();
        await vm.OpenFolderAsync(web);
        await vm.OpenFolderAsync(api);

        await vm.CloseProjectCommand.ExecuteAsync(null);
        Assert.Equal(web, Assert.Single(vm.Projects).RootFolder);
        Assert.Equal(web, vm.RootFolder);

        await vm.CloseProjectCommand.ExecuteAsync(null);
        Assert.Single(vm.Projects);
        Assert.Null(vm.RootFolder);
        Assert.Empty(vm.ExplorerRoots);
    }

    [AvaloniaFact]
    public async Task Recent_list_has_files_and_folders_and_opens_both()
    {
        var (vm, web, api) = await TwoFoldersAsync();
        await vm.OpenFolderAsync(web);
        await vm.OpenPathAsync(Path.Combine(web, "index.html"));

        Assert.Equal(new[] { "index.html", "web" }, vm.RecentFiles.Select(r => r.Name));
        Assert.Equal("web", Assert.Single(vm.RecentFolders).Name);
        Assert.True(vm.HasRecentFiles);

        await vm.OpenFolderAsync(api);                  // new project
        await vm.OpenRecentCommand.ExecuteAsync(vm.RecentFolders.Single(r => r.Name == "web"));
        Assert.Equal(web, vm.RootFolder);               // switched, no new project
        Assert.Equal(2, vm.Projects.Count);

        File.Delete(Path.Combine(web, "index.html"));
        await vm.OpenRecentCommand.ExecuteAsync(vm.RecentFiles.Single(r => r.Name == "index.html"));
        Assert.DoesNotContain(vm.RecentFiles, r => r.Name == "index.html"); // gone files leave the list
    }

    [AvaloniaFact]
    public async Task Projects_and_their_files_come_back_after_a_restart()
    {
        var (vm, web, api) = await TwoFoldersAsync();
        await vm.OpenFolderAsync(web);
        await vm.OpenPathAsync(Path.Combine(web, "index.html"));
        await vm.OpenFolderAsync(api);
        await vm.OpenPathAsync(Path.Combine(api, "main.go"));
        vm.SwitchProjectCommand.Execute(vm.Projects[0]);
        await vm.PersistProjectsAsync();

        var restarted = await _env.RestartAsync();

        Assert.Equal(new[] { "web", "api" }, restarted.Projects.Select(p => p.Name));
        Assert.Equal(web, restarted.RootFolder);
        Assert.Equal("index.html", restarted.ActiveTab!.Title);
        Assert.Equal("main.go", Assert.Single(restarted.Projects[1].Tabs).Title);
    }

    [AvaloniaFact]
    public async Task Window_follows_the_switch_and_the_switcher_lists_projects()
    {
        var (vm, web, api) = await TwoFoldersAsync();
        var window = new MainWindow { DataContext = vm };
        window.Show();

        await vm.OpenFolderAsync(web);
        await vm.OpenPathAsync(Path.Combine(web, "index.html"));
        await vm.OpenFolderAsync(api);
        await vm.OpenPathAsync(Path.Combine(api, "main.go"));

        var tabs = window.GetVisualDescendants().OfType<TabControl>().Single();
        Assert.Equal("main.go", ((TabViewModel)tabs.SelectedItem!).Title);

        // Open the switcher and click the first project
        var button = window.FindControl<Button>("ProjectsButton")!;
        button.Flyout!.ShowAt(button);
        var list = button.Flyout is Flyout { Content: Control content }
            ? content.GetLogicalDescendants().OfType<ItemsControl>().First(c => c.Name == "ProjectsList")
            : throw new InvalidOperationException();
        var webButton = list.GetVisualDescendants().OfType<Button>().First(b => b.Classes.Contains("go"));
        RealClick(webButton);
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();

        Assert.Equal(web, vm.RootFolder);
        Assert.Equal("index.html", ((TabViewModel)tabs.SelectedItem!).Title);
        Assert.Equal("index.html", vm.ActiveTab!.Title);
        Assert.Equal("index.html", Assert.Single(tabs.Items.Cast<TabViewModel>()).Title);
        Assert.False(button.Flyout.IsOpen);

        vm.SwitchProjectCommand.Execute(vm.Projects[1]);
        Assert.Equal("main.go", ((TabViewModel)tabs.SelectedItem!).Title);
        Assert.Equal("main.go", vm.ActiveTab!.Title); // the UI didn't overwrite the project's tab

        window.Close();
    }

    /// <summary>
    /// Same path as a mouse click: Button.OnClick raises Click first and only then runs the Command.
    /// (Executing the command by hand hid a bug where closing the flyout in Click lost the command.)
    /// </summary>
    private static void RealClick(Button button) =>
        typeof(Button).GetMethod("OnClick", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
            .Invoke(button, null);
}
