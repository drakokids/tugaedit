using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using Avalonia.VisualTree;
using TugaEdit.App.ViewModels;
using TugaEdit.App.Views;
using TugaEdit.Core.Git;

namespace TugaEdit.App.Tests;

/// <summary>Phase 4 in the app: Commit page, compare with HEAD, blocks, history tab.</summary>
public sealed class GitAppTests
{
    private static async Task PollAsync(Func<bool> condition)
    {
        for (var i = 0; i < 100 && !condition(); i++)
        {
            await Task.Delay(50);
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        }
    }

    private static async Task<(TestEnvironment Env, GitRepo Repo, MainWindowViewModel Vm, GitViewModel Git)> OpenRepoAsync(
        Action<GitRepo>? setup = null)
    {
        var env = new TestEnvironment();
        var repo = new GitRepo(env.CreateFolder("repo"));
        repo.Commit("first", ("main.go", "package main\n\nfunc main() {\n}\n"), ("README.md", "# Repo\n"));
        setup?.Invoke(repo);
        var vm = await env.CreateViewModelAsync();
        await vm.OpenFolderAsync(repo.Root);
        vm.SidebarMode = SidebarMode.Commit;
        var git = vm.ActiveGit!;
        await git.RefreshAsync();
        return (env, repo, vm, git);
    }

    [AvaloniaFact]
    public async Task Changes_are_listed_included_with_the_check_box_and_committed()
    {
        var (env, repo, vm, git) = await OpenRepoAsync();
        using var _ = env;

        Assert.True(git.ShowRepository);
        Assert.Equal("main", git.BranchText);
        Assert.False(git.HasChanges);
        Assert.False(git.CommitCommand.CanExecute(null));

        repo.File("main.go", "package main\n\nfunc main() {\n\tprintln(1)\n}\n");
        repo.File("new.txt", "new\n");
        await git.RefreshAsync();
        Assert.Equal(["main.go", "new.txt"], git.Changes.Select(c => c.Change.Path));
        Assert.Equal(false, git.AllIncluded);

        git.Changes[0].IsIncluded = true;                  // check box
        await git.RefreshAsync();
        Assert.Equal(true, git.Changes[0].IsIncluded);
        Assert.Null(git.AllIncluded);                      // some

        git.CommitMessage = "print one";
        Assert.True(git.CommitCommand.CanExecute(null));
        await git.CommitCommand.ExecuteAsync(null);
        Assert.Equal("", git.CommitMessage);
        Assert.Equal(["new.txt"], git.Changes.Select(c => c.Change.Path)); // the unchecked file stays out
        Assert.Contains("print one", repo.Git("log", "-1", "--format=%s"));

        // Amend starts from the last message.
        git.Amend = true;
        await PollAsync(() => git.CommitMessage == "print one"); // git is slower on Windows than a fixed delay
        Assert.Equal("print one", git.CommitMessage);

        // An error is shown as git wrote it.
        await git.PushCommand.ExecuteAsync(null);
        Assert.Contains(env.Dialogs.Messages, m => m.Contains("remote", StringComparison.OrdinalIgnoreCase));
    }

    [AvaloniaFact]
    public async Task A_folder_that_is_not_a_repository_can_be_initialised()
    {
        var env = new TestEnvironment();
        using var _ = env;
        using var seed = new GitRepo(env.CreateFolder("seed")); // isolates git's config for this process
        var folder = env.CreateFolder("plain");
        var vm = await env.CreateViewModelAsync();
        await vm.OpenFolderAsync(folder);
        vm.SidebarMode = SidebarMode.Commit;
        var git = vm.ActiveGit!;
        await git.RefreshAsync();
        if (!git.IsRepository) // the temp folder might live inside some repository on odd machines
        {
            Assert.True(git.ShowNoRepository);
            await git.InitCommand.ExecuteAsync(null);
        }
        Assert.True(git.ShowRepository);
        Assert.True(Directory.Exists(Path.Combine(folder, ".git")) || git.Client!.Root != folder);
    }

    [AvaloniaFact]
    public async Task A_change_opens_side_by_side_with_HEAD_and_single_blocks_go_into_the_commit()
    {
        var lines = Enumerable.Range(1, 30).Select(i => $"line {i}").ToList();
        var (env, repo, vm, git) = await OpenRepoAsync(r => r.Commit("lines", ("f.txt", string.Join("\n", lines) + "\n")));
        using var _ = env;

        lines[1] = "line 2 changed";
        lines[25] = "line 26 changed";
        repo.File("f.txt", string.Join("\n", lines) + "\n");
        await git.RefreshAsync();

        await git.OpenChangeCommand.ExecuteAsync(git.Changes.Single());
        var tab = Assert.IsType<EditorTabViewModel>(vm.ActiveTab);
        Assert.True(tab.IsDiffMode);
        Assert.Equal("HEAD", tab.DiffBaseLabel);
        Assert.Contains("line 2\n", tab.DiffBase);
        Assert.Equal([1, 25], tab.DiffBlocks.Select(b => b.NewStart));
        Assert.Equal(26, tab.NextChange(2, forward: true));
        Assert.Equal(2, tab.MapToBase(2));

        // Editing updates the colors (after a short pause).
        tab.Document.Insert(0, "new first line\n");
        tab.RecomputeDiff();
        Assert.Equal(3, tab.DiffBlocks.Count);
        Assert.Equal(3, tab.MapToBase(4));                 // line 4 now is old line 3

        // Include only the block at the caret (the file is saved first).
        tab.CaretLine = 27;
        await vm.StageBlockCommand.ExecuteAsync(tab);
        Assert.False(tab.IsDirty);
        var staged = repo.Git("diff", "--cached");
        Assert.Contains("+line 26 changed", staged);
        Assert.DoesNotContain("line 2 changed", staged);
        Assert.Equal(StageState.Partial, git.Changes.Single().Change.Stage);

        // …and take it out again.
        await vm.UnstageBlockCommand.ExecuteAsync(tab);
        Assert.Equal("", repo.Git("diff", "--cached"));

        // After a commit the left side is the new HEAD.
        git.Changes.Single().IsIncluded = true;
        await git.RefreshAsync();
        git.CommitMessage = "all";
        await git.CommitCommand.ExecuteAsync(null);
        Assert.Contains("line 26 changed", tab.DiffBase);
        Assert.Empty(tab.DiffBlocks);

        vm.CloseDiffCommand.Execute(tab);
        Assert.False(tab.IsDiffMode);
    }

    [AvaloniaFact]
    public async Task History_shows_the_graph_and_its_actions_ask_before_destroying()
    {
        var (env, repo, vm, git) = await OpenRepoAsync(r =>
        {
            r.Git("checkout", "-q", "-b", "feature");
            r.Commit("feature work", ("f.txt", "f\n"));
            r.Git("checkout", "-q", "main");
            r.Commit("main work", ("README.md", "# Repo v2\n"));
        });
        using var _ = env;

        await git.OpenHistoryCommand.ExecuteAsync(null);
        var history = Assert.IsType<GitHistoryTabViewModel>(vm.ActiveTab);
        await history.Loading;
        Assert.Equal(3, history.Rows.Count);
        Assert.Equal(2, history.Rows.Max(r => r.Row.Width));             // two lanes
        var mainRow = history.Rows.Single(r => r.Subject == "main work");
        Assert.Contains(mainRow.Badges, b => b is { Text: "main", IsCurrent: true });
        Assert.Equal(["feature", "main"], history.LocalBranches.Select(b => b.Name).Order());
        Assert.Equal(history.Rows[0], history.SelectedRow);
        history.SelectedRow = mainRow;
        await PollAsync(() => history.DetailsMessage.Contains("main work", StringComparison.Ordinal) && history.Files.Count > 0);
        Assert.Contains("main work", history.DetailsMessage);
        Assert.Equal("README.md", Assert.Single(history.Files).File.Path);

        // A file of a commit opens as it was, next to the version before (read-only, not saved, not remembered).
        await history.OpenFileCommand.ExecuteAsync(history.Files.Single());
        var snapshot = Assert.IsType<EditorTabViewModel>(vm.ActiveTab);
        Assert.True(snapshot is { IsSnapshot: true, IsDiffMode: true, IsReadOnly: true, CanStageBlocks: false });
        Assert.Equal("# Repo v2\n", snapshot.Text);
        Assert.Equal("# Repo\n", snapshot.DiffBase);
        Assert.Contains("@", snapshot.Title);
        vm.CloseDiffCommand.Execute(snapshot);                           // closes the snapshot tab
        Assert.DoesNotContain(snapshot, vm.Tabs);

        // Merge the feature branch (confirmed).
        var featureRow = history.Rows.Single(r => r.Subject == "feature work");
        await history.MergeCommitCommand.ExecuteAsync(featureRow);
        await history.Loading;
        Assert.True(File.Exists(Path.Combine(repo.Root, "f.txt")));
        Assert.True(history.Rows[0].Commit.IsMerge);

        // Reset hard asks; "no" changes nothing, "yes" moves the branch and open files follow.
        await vm.OpenPathAsync(Path.Combine(repo.Root, "README.md"));
        var readme = Assert.IsType<EditorTabViewModel>(vm.ActiveTab);
        Assert.Equal("# Repo v2\n", readme.Text);
        var firstRow = history.Rows.Single(r => r.Subject == "first");
        env.Dialogs.ConfirmAnswer = false;
        await history.ResetHardCommand.ExecuteAsync(firstRow);
        Assert.True(File.Exists(Path.Combine(repo.Root, "f.txt")));
        env.Dialogs.ConfirmAnswer = true;
        await history.ResetHardCommand.ExecuteAsync(firstRow);
        Assert.False(File.Exists(Path.Combine(repo.Root, "f.txt")));
        Assert.Equal("# Repo\n", readme.Text);                         // clean tab reloaded from disk
        Assert.False(readme.IsDirty);

        // Delete the (now unmerged) branch: git refuses, then asks to force.
        var feature = history.LocalBranches.Single(b => b.Name == "feature");
        var asked = env.Dialogs.Confirmations.Count;
        await history.DeleteRefCommand.ExecuteAsync(feature);
        Assert.Equal(asked + 2, env.Dialogs.Confirmations.Count);
        await history.Loading;
        Assert.DoesNotContain(history.LocalBranches, b => b.Name == "feature");
    }

    [AvaloniaFact]
    public async Task The_commit_page_and_history_render_in_the_window()
    {
        var (env, repo, vm, git) = await OpenRepoAsync(r => r.Commit("second", ("x.txt", "x\n")));
        using var _ = env;
        repo.File("x.txt", "changed\n");
        await git.RefreshAsync();

        var window = new MainWindow { DataContext = vm };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        var page = window.FindControl<GitPanel>("GitPage")!;
        Assert.True(page.IsEffectivelyVisible);
        Assert.Equal("main", page.FindControl<TextBlock>("BranchText")!.Text);
        Assert.Contains(page.FindControl<ItemsControl>("ChangesList")!.GetLogicalDescendants().OfType<TextBlock>(), t => t.Text == "x.txt");

        await git.OpenHistoryCommand.ExecuteAsync(null);
        await ((GitHistoryTabViewModel)vm.ActiveTab!).Loading;
        Dispatcher.UIThread.RunJobs();
        var view = window.GetVisualDescendants().OfType<GitHistoryView>().Single();
        Assert.Equal(2, view.GetVisualDescendants().OfType<GitGraphCell>().Count());

        // The compare view shows both sides.
        await git.OpenChangeCommand.ExecuteAsync(git.Changes.Single());
        Dispatcher.UIThread.RunJobs();
        var editor = window.GetVisualDescendants().OfType<EditorView>().Single();
        var baseEditor = editor.FindControl<AvaloniaEdit.TextEditor>("BaseEditor")!;
        Assert.True(baseEditor.IsVisible);
        Assert.Equal("x\n", baseEditor.Document.Text);
        Assert.True(editor.FindControl<Border>("DiffBar")!.IsVisible);
        window.Close();
    }
}
