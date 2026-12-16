using System.Collections.ObjectModel;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using TugaEdit.App.Localization;
using TugaEdit.App.Services;
using TugaEdit.Core.Git;

namespace TugaEdit.App.ViewModels;

/// <summary>What the Commit page needs from the window (dialogs, opening tabs, the status bar).</summary>
public interface IGitHost
{
    IDialogService Dialogs { get; }
    void SetStatus(string text);

    /// <summary>Opens a changed file side by side with HEAD.</summary>
    Task OpenChangeAsync(GitViewModel git, GitFileChange change);

    Task OpenHistoryAsync(GitViewModel git);

    /// <summary>Opens a file as a commit left it, side by side with the version before.</summary>
    Task OpenCommitFileAsync(GitViewModel git, GitCommit commit, GitCommitFile file);

    /// <summary>Files on disk may have changed (checkout, pull, reset…): reload clean tabs, refresh diffs.</summary>
    Task RepositoryChangedAsync(GitViewModel git);

    /// <summary>Saves the editor tabs of files under <paramref name="root"/> that have unsaved changes.</summary>
    Task SaveDirtyAsync(string root);
}

/// <summary>
/// The Commit page of one project: branch, changes (checked = in the next commit), message and the
/// common actions. Everything runs the installed git; git's errors are shown as git wrote them.
/// </summary>
public sealed partial class GitViewModel : ViewModelBase
{
    private readonly IGitHost _host;

    public GitViewModel(string folder, IGitHost host)
    {
        Folder = folder;
        _host = host;
    }

    /// <summary>The project folder (the repository may start higher up).</summary>
    public string Folder { get; }

    public GitClient? Client { get; private set; }

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(ShowNoGit), nameof(ShowNoRepository), nameof(ShowRepository))]
    private bool _isLoaded;

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(ShowNoGit), nameof(ShowNoRepository), nameof(ShowRepository))]
    private bool _isGitInstalled = true;

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(ShowNoRepository), nameof(ShowRepository))]
    private bool _isRepository;

    public bool ShowNoGit => IsLoaded && !IsGitInstalled;
    public bool ShowNoRepository => IsLoaded && IsGitInstalled && !IsRepository;
    public bool ShowRepository => IsLoaded && IsRepository;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(BranchText), nameof(SyncText), nameof(HasOperation), nameof(OperationText), nameof(HasChanges), nameof(ChangesTitle))]
    private GitStatus? _status;

    public string BranchText => Status switch
    {
        null => "",
        { Branch: { } branch } => branch,
        { HeadCommit: { } head } => Loc.Instance.Format("Git_Detached", head[..Math.Min(7, head.Length)]),
        _ => "",
    };

    /// <summary>"↑2 ↓1" against the upstream; "no upstream" for a branch never pushed.</summary>
    public string SyncText => Status switch
    {
        null or { Branch: null } => "",
        { Upstream: null } => Loc.Instance.Plain("Git_NoUpstream"),
        var s => $"↑{s.Ahead} ↓{s.Behind}",
    };

    public bool HasOperation => Status is { Operation: not GitOperation.None };

    public string OperationText => Status?.Operation switch
    {
        GitOperation.Merge => Loc.Instance.Plain("Git_OpMerge"),
        GitOperation.Rebase => Loc.Instance.Plain("Git_OpRebase"),
        GitOperation.CherryPick => Loc.Instance.Plain("Git_OpCherryPick"),
        GitOperation.Revert => Loc.Instance.Plain("Git_OpRevert"),
        _ => "",
    };

    public ObservableCollection<GitChangeItem> Changes { get; } = [];

    public bool HasChanges => Changes.Count > 0;

    public string ChangesTitle => Loc.Instance.Format("Git_Changes", Changes.Count);

    /// <summary>Check box above the list: all / some / none of the changes go into the commit.</summary>
    public bool? AllIncluded
    {
        get
        {
            if (Changes.Count == 0) return false;
            if (Changes.All(c => c.Change.Stage == StageState.All)) return true;
            return Changes.All(c => c.Change.Stage == StageState.None) ? false : null;
        }
        set => _ = SetIncludedAsync(Changes.ToList(), value ?? true);
    }

    public ObservableCollection<string> LocalBranches { get; } = [];

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CommitCommand))]
    private string _commitMessage = "";

    [ObservableProperty]
    private bool _amend;

    async partial void OnAmendChanged(bool value)
    {
        // Amending starts from the last message (it is usually what you want to keep or fix).
        if (!value || !string.IsNullOrWhiteSpace(CommitMessage) || Client is null || Status?.HasCommits != true) return;
        try
        {
            CommitMessage = await Client.LastCommitMessageAsync();
        }
        catch (GitException e)
        {
            _host.SetStatus(e.Message);
        }
    }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CommitCommand), nameof(FetchCommand), nameof(PullCommand), nameof(PushCommand))]
    private bool _isBusy;

    // ---------------------------------------------------------------- refresh

    private Task? _refreshing;
    private bool _refreshAgain;

    /// <summary>Reloads status and branches (coalesces calls that arrive while one is running).</summary>
    public Task RefreshAsync()
    {
        if (_refreshing is { IsCompleted: false })
        {
            _refreshAgain = true;
            return _refreshing;
        }
        return _refreshing = RefreshLoopAsync();
    }

    private async Task RefreshLoopAsync()
    {
        do
        {
            _refreshAgain = false;
            await LoadAsync();
        } while (_refreshAgain);
    }

    private async Task LoadAsync()
    {
        try
        {
            if (Client is null)
            {
                if (!await GitClient.IsAvailableAsync())
                {
                    IsGitInstalled = false;
                    return;
                }
                IsGitInstalled = true;
                Client = await GitClient.OpenAsync(Folder);
                IsRepository = Client is not null;
                if (Client is null) return;
            }

            var status = await Client.StatusAsync();
            var branches = (await Client.RefsAsync()).Where(r => r.Kind == GitRefKind.Local).Select(r => r.Name).ToList();
            Status = status;
            SyncChanges(status.Changes);
            if (!LocalBranches.SequenceEqual(branches))
            {
                LocalBranches.Clear();
                foreach (var b in branches) LocalBranches.Add(b);
            }
            Refreshed?.Invoke(this, EventArgs.Empty);
        }
        catch (GitException e)
        {
            // e.g. the folder stopped being a repository (.git removed).
            _host.SetStatus(e.Message);
            Client = null;
            IsRepository = false;
            Status = null;
            Changes.Clear();
        }
        finally
        {
            IsLoaded = true;
            OnPropertyChanged(nameof(AllIncluded));
            OnPropertyChanged(nameof(HasChanges));
            OnPropertyChanged(nameof(ChangesTitle));
            CommitCommand.NotifyCanExecuteChanged();
        }
    }

    /// <summary>Status, branches or commits may have changed (the history tab listens).</summary>
    public event EventHandler? Refreshed;

    /// <summary>Updates the list in place (keeps the scroll position and selection).</summary>
    private void SyncChanges(IReadOnlyList<GitFileChange> changes)
    {
        for (var i = Changes.Count - 1; i >= 0; i--)
            if (!changes.Any(c => c.Path == Changes[i].Change.Path)) Changes.RemoveAt(i);
        for (var i = 0; i < changes.Count; i++)
        {
            var existing = Changes.FirstOrDefault(c => c.Change.Path == changes[i].Path);
            if (existing is null) Changes.Insert(Math.Min(i, Changes.Count), new GitChangeItem(changes[i], this));
            else
            {
                existing.Update(changes[i]);
                var at = Changes.IndexOf(existing);
                if (at != i && i < Changes.Count) Changes.Move(at, i);
            }
        }
    }

    // ---------------------------------------------------------------- running actions

    /// <summary>Runs a git action: busy indicator, errors in a dialog (as git wrote them), refresh after.</summary>
    public async Task<bool> RunAsync(string busyText, Func<GitClient, Task> action, bool filesMayChange = false)
    {
        if (Client is not { } client) return false;
        IsBusy = true;
        _host.SetStatus(busyText);
        var ok = false;
        try
        {
            await action(client);
            ok = true;
        }
        catch (GitException e)
        {
            _host.SetStatus(Loc.Instance.Plain("Git_Failed"));
            await _host.Dialogs.ShowMessageAsync(Loc.Instance.Plain("Git_ErrorTitle"), e.Message);
        }
        finally
        {
            IsBusy = false;
        }
        await RefreshAsync();
        if (filesMayChange) await _host.RepositoryChangedAsync(this);
        if (ok) _host.SetStatus(Loc.Instance.Format("Git_Done", busyText.TrimEnd('…', '.')));
        return ok;
    }

    internal async Task SetIncludedAsync(IReadOnlyList<GitChangeItem> items, bool include)
    {
        if (Client is not { } client || items.Count == 0) return;
        try
        {
            if (include) await client.StageAsync(items.Select(i => i.Change.Path));
            else await client.UnstageAsync(items.Where(i => i.Change.HasStaged).Select(i => i.Change.Path), Status?.HasCommits ?? false);
        }
        catch (GitException e)
        {
            await _host.Dialogs.ShowMessageAsync(Loc.Instance.Plain("Git_ErrorTitle"), e.Message);
        }
        await RefreshAsync();
    }

    // ---------------------------------------------------------------- commands

    [RelayCommand]
    private Task Refresh() => RefreshAsync();

    [RelayCommand]
    private async Task Init()
    {
        try
        {
            await GitClient.InitAsync(Folder);
        }
        catch (GitException e)
        {
            await _host.Dialogs.ShowMessageAsync(Loc.Instance.Plain("Git_ErrorTitle"), e.Message);
            return;
        }
        Client = null;
        await RefreshAsync();
    }

    private bool CanCommit => !IsBusy && !string.IsNullOrWhiteSpace(CommitMessage)
                              && (Amend || Changes.Any(c => c.Change.HasStaged) || HasOperation);

    [RelayCommand(CanExecute = nameof(CanCommit))]
    private async Task Commit()
    {
        await _host.SaveDirtyAsync(Folder);
        var message = CommitMessage.Trim();
        var amend = Amend;
        if (await RunAsync(Loc.Instance.Plain("Git_Committing"), c => c.CommitAsync(message, amend), filesMayChange: true))
        {
            CommitMessage = "";
            Amend = false;
        }
    }

    private bool NotBusy => !IsBusy;

    [RelayCommand(CanExecute = nameof(NotBusy))]
    private Task Fetch() => RunAsync(Loc.Instance.Plain("Git_Fetching"), c => c.FetchAsync());

    [RelayCommand(CanExecute = nameof(NotBusy))]
    private async Task Pull()
    {
        await _host.SaveDirtyAsync(Folder);
        await RunAsync(Loc.Instance.Plain("Git_Pulling"), c => c.PullAsync(), filesMayChange: true);
    }

    [RelayCommand(CanExecute = nameof(NotBusy))]
    private Task Push() => Status is { } status
        ? RunAsync(Loc.Instance.Plain("Git_Pushing"), c => c.PushAsync(status))
        : Task.CompletedTask;

    [RelayCommand]
    private Task SwitchBranch(string? branch) =>
        branch is null || branch == Status?.Branch
            ? Task.CompletedTask
            : RunAsync(Loc.Instance.Format("Git_Switching", branch), c => c.CheckoutAsync(branch), filesMayChange: true);

    [RelayCommand]
    public async Task NewBranch(string? startPoint)
    {
        var name = await _host.Dialogs.AskTextAsync(Loc.Instance.Plain("Git_NewBranch"), Loc.Instance.Plain("Git_BranchName"));
        if (string.IsNullOrWhiteSpace(name)) return;
        name = name.Trim().Replace(' ', '-');
        await RunAsync(Loc.Instance.Format("Git_Switching", name), c => c.CreateBranchAsync(name, startPoint, checkout: true), filesMayChange: true);
    }

    [RelayCommand]
    private async Task Stash()
    {
        var message = await _host.Dialogs.AskTextAsync(Loc.Instance.Plain("Git_Stash"), Loc.Instance.Plain("Git_StashMessage"));
        if (message is null) return; // cancelled ("" = no message)
        await _host.SaveDirtyAsync(Folder);
        await RunAsync(Loc.Instance.Plain("Git_Stashing"), c => c.StashPushAsync(message), filesMayChange: true);
    }

    [RelayCommand]
    private Task StashPop() => RunAsync(Loc.Instance.Plain("Git_StashPopping"), c => c.StashPopAsync(), filesMayChange: true);

    [RelayCommand]
    private async Task Abort()
    {
        if (Status is not { Operation: not GitOperation.None and var operation }) return;
        if (!await _host.Dialogs.ConfirmAsync(Loc.Instance.Plain("Git_Abort"), Loc.Instance.Format("Git_AbortQuestion", OperationText),
                Loc.Instance.Plain("Git_Abort"))) return;
        await RunAsync(Loc.Instance.Plain("Git_Abort"), c => c.AbortAsync(operation), filesMayChange: true);
    }

    [RelayCommand]
    private Task Continue() =>
        Status is { Operation: not GitOperation.None and var operation }
            ? RunAsync(Loc.Instance.Plain("Git_Continue"), c => c.ContinueAsync(operation), filesMayChange: true)
            : Task.CompletedTask;

    [RelayCommand]
    private Task OpenHistory() => _host.OpenHistoryAsync(this);

    [RelayCommand]
    private Task OpenChange(GitChangeItem? item) => item is null ? Task.CompletedTask : _host.OpenChangeAsync(this, item.Change);

    [RelayCommand]
    private Task Include(GitChangeItem? item) => item is null ? Task.CompletedTask : SetIncludedAsync([item], true);

    [RelayCommand]
    private Task Exclude(GitChangeItem? item) => item is null ? Task.CompletedTask : SetIncludedAsync([item], false);

    [RelayCommand]
    private async Task Discard(GitChangeItem? item)
    {
        if (item is null) return;
        var question = item.Change.IsUntracked ? "Git_DiscardUntrackedQuestion" : "Git_DiscardQuestion";
        if (!await _host.Dialogs.ConfirmAsync(Loc.Instance.Plain("Git_Discard"), Loc.Instance.Format(question, item.Change.Path),
                Loc.Instance.Plain("Git_Discard"))) return;
        var change = item.Change;
        await RunAsync(Loc.Instance.Plain("Git_Discard"), async c =>
        {
            if (change.HasStaged) await c.UnstageAsync([change.Path], Status?.HasCommits ?? false);
            // A new file that was only staged is untracked once unstaged: discarding deletes it.
            await c.DiscardAsync([change with { Index = '.', IsUntracked = change.IsUntracked || change.Index == 'A' }]);
        }, filesMayChange: true);
    }

    // ---------------------------------------------------------------- blocks (from the diff view)

    /// <summary>Puts the block around <paramref name="line"/> (working-tree line, 1-based) into the next commit.</summary>
    public Task<bool> StageBlockAsync(string path, int line) => ChangeBlockAsync(path, line, stage: true);

    /// <summary>Takes the block around <paramref name="line"/> out of the next commit.</summary>
    public Task<bool> UnstageBlockAsync(string path, int line) => ChangeBlockAsync(path, line, stage: false);

    private async Task<bool> ChangeBlockAsync(string path, int line, bool stage)
    {
        if (Client is not { } client) return false;
        try
        {
            var unstaged = await client.HunksAsync(path, cached: false);
            GitHunk? hunk;
            if (stage)
            {
                hunk = Closest(unstaged.Select(h => (h, h.NewStart, h.NewCount)), line);
            }
            else
            {
                // Staged blocks are numbered like the index; shift them by the unstaged blocks above them.
                var staged = await client.HunksAsync(path, cached: true);
                hunk = Closest(staged.Select(h => (h, ToWorkTree(unstaged, h.NewStart), h.NewCount)), line);
            }
            if (hunk is null)
            {
                _host.SetStatus(Loc.Instance.Plain(stage ? "Diff_NothingToInclude" : "Diff_NothingToExclude"));
                return false;
            }
            await client.ApplyToIndexAsync(hunk, reverse: !stage);
            _host.SetStatus(Loc.Instance.Plain(stage ? "Diff_Included" : "Diff_Excluded"));
            await RefreshAsync();
            return true;
        }
        catch (GitException e)
        {
            await _host.Dialogs.ShowMessageAsync(Loc.Instance.Plain("Git_ErrorTitle"), e.Message);
            return false;
        }
    }

    private static int ToWorkTree(IReadOnlyList<GitHunk> unstaged, int indexLine) =>
        indexLine + unstaged.Where(u => u.OldStart + u.OldCount <= indexLine).Sum(u => u.NewCount - u.OldCount);

    /// <summary>The block containing the line, else the nearest one.</summary>
    private static GitHunk? Closest(IEnumerable<(GitHunk Hunk, int Start, int Count)> hunks, int line) =>
        hunks.OrderBy(h => line >= h.Start && line < h.Start + Math.Max(h.Count, 1) ? 0
                : Math.Min(Math.Abs(line - h.Start), Math.Abs(line - (h.Start + h.Count))))
            .Select(h => h.Hunk)
            .FirstOrDefault();
}

/// <summary>One changed file in the Commit page. The check box is "goes into the next commit".</summary>
public sealed partial class GitChangeItem : ObservableObject
{
    public GitChangeItem(GitFileChange change, GitViewModel owner)
    {
        Change = change;
        Owner = owner;
    }

    public GitViewModel Owner { get; }

    public GitFileChange Change { get; private set; }

    internal void Update(GitFileChange change)
    {
        if (change == Change) return;
        Change = change;
        OnPropertyChanged(string.Empty); // everything derived from it
    }

    public string FileName => System.IO.Path.GetFileName(Change.Path);

    public string Directory => System.IO.Path.GetDirectoryName(Change.Path)?.Replace('\\', '/') ?? "";

    public string Tooltip => Change.OrigPath is { } orig ? $"{orig} → {Change.Path}" : Change.Path;

    public string Letter => Change.Letter.ToString();

    public IBrush LetterBrush => Change.Letter switch
    {
        'A' or 'U' => Brushes.MediumSeaGreen,
        'D' => Brushes.IndianRed,
        'R' => Brushes.SteelBlue,
        'C' => Brushes.OrangeRed,
        _ => Brushes.Goldenrod,
    };

    public bool IsConflict => Change.IsConflict;

    /// <summary>true = whole file in the next commit, null = part of it, false = none.</summary>
    public bool? IsIncluded
    {
        get => Change.Stage switch { StageState.All => true, StageState.Partial => null, _ => false };
        // A two-state check box clicked while showing "part" sends null: include it all.
        set => _ = ApplyAsync(value ?? true);
    }

    private async Task ApplyAsync(bool include)
    {
        await Owner.SetIncludedAsync([this], include);
        OnPropertyChanged(nameof(IsIncluded)); // show the real state even if git refused
    }
}
