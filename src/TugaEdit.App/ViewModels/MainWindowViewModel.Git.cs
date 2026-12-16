using CommunityToolkit.Mvvm.Input;
using TugaEdit.App.Localization;
using TugaEdit.App.Services;
using TugaEdit.Core.Archives;
using TugaEdit.Core.Git;

namespace TugaEdit.App.ViewModels;

/// <summary>Git: the Commit page of the active project, compare-with-HEAD tabs, the history tab.</summary>
public sealed partial class MainWindowViewModel : IGitHost
{
    /// <summary>Commit page of the active project (null without a folder).</summary>
    public GitViewModel? ActiveGit =>
        RootFolder is { } root ? ActiveProject.Git ??= new GitViewModel(root, this) : null;

    private void OnGitFolderChanged()
    {
        OnPropertyChanged(nameof(ActiveGit));
        if (IsCommitMode) _ = ActiveGit?.RefreshAsync();
    }

    /// <summary>Back to the app (maybe after git in a terminal): refresh what shows git state.</summary>
    public void OnWindowActivated()
    {
        if (ActiveGit is not { } git) return;
        if (IsCommitMode || Tabs.OfType<GitHistoryTabViewModel>().Any() || Tabs.OfType<EditorTabViewModel>().Any(t => t.IsDiffMode))
            _ = RefreshGitAsync(git);
    }

    private async Task RefreshGitAsync(GitViewModel git)
    {
        await git.RefreshAsync();
        await RefreshDiffBasesAsync(git);
    }

    // ---------------------------------------------------------------- IGitHost

    IDialogService IGitHost.Dialogs => _dialogs;

    void IGitHost.SetStatus(string text) => StatusText = text;

    async Task IGitHost.OpenChangeAsync(GitViewModel git, GitFileChange change)
    {
        if (git.Client is not { } client) return;
        var path = client.FullPath(change.Path);
        var head = change.IsUntracked || git.Status?.HasCommits != true ? "" : await client.ShowFileAsync("HEAD", change.OrigPath ?? change.Path) ?? "";

        if (change.IsDeleted || !File.Exists(path))
        {
            // Nothing on disk: show what was there (left) next to nothing (right).
            OpenSnapshot(new EditorTabViewModel(path, "", isReadOnly: true) { SnapshotLabel = Loc.Instance.Plain("Diff_Deleted") },
                head, "HEAD", git: null);
            return;
        }

        await OpenPathAsync(path);
        if (FindTab(path) is not EditorTabViewModel tab) return;
        tab.DiffBaseLabel = "HEAD";
        tab.DiffBase = head;
        tab.Git = git;
        tab.IsDiffMode = true;
        ActiveTab = tab;
    }

    async Task IGitHost.OpenHistoryAsync(GitViewModel git)
    {
        var tab = Tabs.OfType<GitHistoryTabViewModel>().FirstOrDefault(t => ReferenceEquals(t.Git, git));
        if (tab is null)
        {
            tab = new GitHistoryTabViewModel(git, this);
            Tabs.Add(tab);
        }
        ActiveTab = tab;
        await tab.ReloadAsync();
    }

    async Task IGitHost.OpenCommitFileAsync(GitViewModel git, GitCommit commit, GitCommitFile file)
    {
        if (git.Client is not { } client) return;
        var after = file.Status == 'D' ? "" : await client.ShowFileAsync(commit.Hash, file.Path) ?? "";
        var before = file.Status == 'A' || commit.Parents.Count == 0
            ? ""
            : await client.ShowFileAsync(commit.Parents[0], file.OrigPath ?? file.Path) ?? "";
        var tab = new EditorTabViewModel(client.FullPath(file.Path), after, isReadOnly: true) { SnapshotLabel = commit.ShortHash };
        OpenSnapshot(tab, before, commit.Parents.Count == 0 ? "∅" : commit.ShortHash + "^", git: null);
    }

    private void OpenSnapshot(EditorTabViewModel tab, string diffBase, string label, GitViewModel? git)
    {
        tab.IsDirty = false;
        tab.DiffBaseLabel = label;
        tab.DiffBase = diffBase;
        tab.Git = git;
        tab.IsDiffMode = true;
        Tabs.Add(tab);
        ActiveTab = tab;
    }

    async Task IGitHost.RepositoryChangedAsync(GitViewModel git)
    {
        if (git.Client is not { } client) return;
        // Clean tabs follow the files (checkout, pull, reset…); edited ones are left alone.
        foreach (var tab in AllEditorTabs().Where(t => !t.IsSnapshot && !t.IsDirty && t.FilePath is { } p && IsInside(client.Root, p)).ToList())
        {
            if (!File.Exists(tab.FilePath!)) continue;
            try
            {
                var (text, _) = FileStore.ReadText(tab.FilePath!);
                if (text == tab.Text) continue;
                tab.Document.Text = text;
                tab.IsDirty = false;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // Unreadable right now: keep what is shown.
            }
        }
        await RefreshDiffBasesAsync(git);
    }

    async Task IGitHost.SaveDirtyAsync(string root)
    {
        foreach (var tab in AllEditorTabs().Where(t => t is { IsDirty: true, IsEditable: true, IsSnapshot: false, FilePath: { } p } && IsInside(root, p)).ToList())
            await SaveTabAsync(tab, tab.FilePath);
    }

    /// <summary>After a commit (or checkout…) HEAD changed: compare-with-HEAD tabs get the new HEAD text.</summary>
    private async Task RefreshDiffBasesAsync(GitViewModel git)
    {
        if (git.Client is not { } client) return;
        foreach (var tab in AllEditorTabs().Where(t => t is { IsDiffMode: true, IsSnapshot: false, FilePath: { } p } && ReferenceEquals(t.Git, git)).ToList())
        {
            var head = git.Status?.HasCommits == true ? await client.ShowFileAsync("HEAD", tab.FilePath!) ?? "" : "";
            if (head != tab.DiffBase) tab.DiffBase = head;
        }
    }

    // ---------------------------------------------------------------- diff view commands (active tab)

    [RelayCommand]
    private async Task CompareWithHead(EditorTabViewModel? tab)
    {
        tab ??= ActiveEditor;
        if (tab is not { FilePath: { } path, IsSnapshot: false }) return;
        var git = ActiveGit;
        if (git is not null && git.Client is null) await git.RefreshAsync();
        if (git?.Client is not { } client || !IsInside(client.Root, path))
        {
            StatusText = Loc.Instance.Plain("Diff_NotInRepository");
            return;
        }
        var head = git.Status?.HasCommits == true ? await client.ShowFileAsync("HEAD", path) ?? "" : "";
        tab.DiffBaseLabel = "HEAD";
        tab.DiffBase = head;
        tab.Git = git;
        tab.IsDiffMode = true;
    }

    [RelayCommand]
    private void CloseDiff(EditorTabViewModel? tab)
    {
        tab ??= ActiveEditor;
        if (tab is null) return;
        if (tab.IsSnapshot) CloseTabCommand.Execute(tab);
        else tab.IsDiffMode = false;
    }

    /// <summary>"Include block in commit": the change at the caret goes into the index (saving the file first).</summary>
    [RelayCommand]
    private async Task StageBlock(EditorTabViewModel? tab) => await ChangeBlockAsync(tab ?? ActiveEditor, stage: true);

    [RelayCommand]
    private async Task UnstageBlock(EditorTabViewModel? tab) => await ChangeBlockAsync(tab ?? ActiveEditor, stage: false);

    private async Task ChangeBlockAsync(EditorTabViewModel? tab, bool stage)
    {
        if (tab is not { Git: { } git, FilePath: { } path, IsSnapshot: false }) return;
        if (tab.IsDirty && !await SaveTabAsync(tab, path)) return; // git works on the file on disk
        if (stage) await git.StageBlockAsync(path, tab.CaretLine);
        else await git.UnstageBlockAsync(path, tab.CaretLine);
    }
}
