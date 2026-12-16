using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using TugaEdit.App.Localization;
using TugaEdit.Core.Git;

namespace TugaEdit.App.ViewModels;

/// <summary>
/// History of a repository as a tab: commit graph of all branches, branches / tags / stashes, the selected
/// commit's details and files, and the usual actions from context menus (destructive ones ask first).
/// </summary>
public sealed partial class GitHistoryTabViewModel : TabViewModel
{
    public const int PageSize = 300;

    private readonly IGitHost _host;
    private GitGraph _graph = new();
    private string? _signature;

    public GitHistoryTabViewModel(GitViewModel git, IGitHost host) : base(null, isPreview: false)
    {
        Git = git;
        _host = host;
        git.Refreshed += OnGitRefreshed;
    }

    public GitViewModel Git { get; }

    public override string Title => Loc.Instance.Format("Git_HistoryTitle",
        Path.GetFileName(Git.Client?.Root ?? Git.Folder) is { Length: > 0 } name ? name : Git.Folder);

    public ObservableCollection<HistoryRowViewModel> Rows { get; } = [];
    public ObservableCollection<HistoryRefViewModel> LocalBranches { get; } = [];
    public ObservableCollection<HistoryRefViewModel> RemoteBranches { get; } = [];
    public ObservableCollection<HistoryRefViewModel> Tags { get; } = [];
    public ObservableCollection<HistoryStashViewModel> Stashes { get; } = [];

    [ObservableProperty] private bool _hasMore;
    [ObservableProperty] private bool _isEmpty;

    /// <summary>Completes when the last (re)load finished (tests wait on it).</summary>
    public Task Loading { get; private set; } = Task.CompletedTask;

    private async void OnGitRefreshed(object? sender, EventArgs e)
    {
        try
        {
            // The Commit page refreshes often (every check box): reload only when commits or refs moved.
            if (await SignatureAsync() != _signature) await ReloadAsync();
        }
        catch (Exception ex) when (ex is GitException or IOException or System.ComponentModel.Win32Exception)
        {
            _host.SetStatus(ex.Message); // repository gone or git busy: the next refresh tries again
        }
    }

    private async Task<string> SignatureAsync()
    {
        if (Git.Client is not { } client) return "";
        var refs = await client.RefsAsync();
        var stashes = await client.StashesAsync();
        return Git.Status?.HeadCommit + "|" + string.Join(",", refs.Select(r => r.FullName + "=" + r.Target)) + "|" + stashes.Count;
    }

    public Task ReloadAsync() => Loading = LoadAsync();

    private async Task LoadAsync()
    {
        if (Git.Client is not { } client) return;
        try
        {
            _signature = await SignatureAsync();
            var selected = SelectedRow?.Commit.Hash;
            var commits = await client.LogAsync(PageSize);
            _graph = new GitGraph();
            Rows.Clear();
            foreach (var row in _graph.Add(commits)) Rows.Add(new HistoryRowViewModel(row, this));
            HasMore = commits.Count == PageSize;
            IsEmpty = Rows.Count == 0;

            var refs = await client.RefsAsync();
            Fill(LocalBranches, refs.Where(r => r.Kind == GitRefKind.Local));
            Fill(RemoteBranches, refs.Where(r => r.Kind == GitRefKind.Remote));
            Fill(Tags, refs.Where(r => r.Kind == GitRefKind.Tag).OrderByDescending(r => r.Name, StringComparer.OrdinalIgnoreCase));
            Stashes.Clear();
            foreach (var stash in await client.StashesAsync()) Stashes.Add(new HistoryStashViewModel(stash, this));

            SelectedRow = Rows.FirstOrDefault(r => r.Commit.Hash == selected) ?? Rows.FirstOrDefault();
        }
        catch (GitException e)
        {
            _host.SetStatus(e.Message);
        }
    }

    private void Fill(ObservableCollection<HistoryRefViewModel> target, IEnumerable<GitRef> refs)
    {
        target.Clear();
        foreach (var r in refs) target.Add(new HistoryRefViewModel(r, this));
    }

    [RelayCommand]
    private async Task LoadMore()
    {
        if (Git.Client is not { } client) return;
        var commits = await client.LogAsync(PageSize, skip: Rows.Count);
        foreach (var row in _graph.Add(commits)) Rows.Add(new HistoryRowViewModel(row, this));
        HasMore = commits.Count == PageSize;
    }

    [RelayCommand]
    private Task Refresh() => ReloadAsync();

    // ---------------------------------------------------------------- selected commit

    [ObservableProperty]
    private HistoryRowViewModel? _selectedRow;

    [ObservableProperty] private string _detailsMessage = "";
    [ObservableProperty] private string _detailsInfo = "";
    public ObservableCollection<HistoryFileViewModel> Files { get; } = [];

    async partial void OnSelectedRowChanged(HistoryRowViewModel? value)
    {
        Files.Clear();
        DetailsMessage = "";
        DetailsInfo = "";
        if (value is null || Git.Client is not { } client) return;
        try
        {
            var commit = value.Commit;
            var (message, committer, commitDate) = await client.CommitDetailsAsync(commit.Hash);
            var files = await client.CommitFilesAsync(commit.Hash);
            if (!ReferenceEquals(SelectedRow, value)) return;
            DetailsMessage = message;
            DetailsInfo = Loc.Instance.Format("Git_CommitInfo", commit.Hash, $"{commit.Author} <{commit.Email}>",
                commit.Date.LocalDateTime.ToString("g", CultureInfo.CurrentCulture))
                + (committer != commit.Author ? "\n" + Loc.Instance.Format("Git_Committer", committer,
                    commitDate.LocalDateTime.ToString("g", CultureInfo.CurrentCulture)) : "");
            foreach (var file in files) Files.Add(new HistoryFileViewModel(file, commit, this));
        }
        catch (GitException e)
        {
            _host.SetStatus(e.Message);
        }
    }

    [RelayCommand]
    private Task OpenFile(HistoryFileViewModel? file) =>
        file is null ? Task.CompletedTask : _host.OpenCommitFileAsync(Git, file.Commit, file.File);

    // ---------------------------------------------------------------- commit actions

    private async Task Run(string text, Func<GitClient, Task> action)
    {
        await Git.RunAsync(text, action, filesMayChange: true);
        await ReloadAsync(); // commits and refs moved: show them now
    }

    private Task<bool> ConfirmAsync(string titleKey, string message, string confirmKey) =>
        _host.Dialogs.ConfirmAsync(Loc.Instance.Plain(titleKey), message, Loc.Instance.Plain(confirmKey));

    [RelayCommand]
    private async Task CheckoutCommit(HistoryRowViewModel? row)
    {
        if (row is null) return;
        // A commit that is a branch tip: switch to the branch instead of a detached HEAD.
        var branch = row.Badges.FirstOrDefault(b => b.Kind == RefBadgeKind.Local)?.Text;
        if (branch is not null)
        {
            await Run(Loc.Instance.Format("Git_Switching", branch), c => c.CheckoutAsync(branch));
            return;
        }
        if (!await ConfirmAsync("Git_Checkout", Loc.Instance.Format("Git_DetachedQuestion", row.ShortHash), "Git_Checkout")) return;
        await Run(Loc.Instance.Format("Git_Switching", row.ShortHash), c => c.CheckoutAsync(row.Commit.Hash));
    }

    [RelayCommand]
    private Task NewBranchAt(HistoryRowViewModel? row) => row is null ? Task.CompletedTask : Git.NewBranch(row.Commit.Hash);

    [RelayCommand]
    private async Task NewTagAt(HistoryRowViewModel? row)
    {
        if (row is null) return;
        var name = await _host.Dialogs.AskTextAsync(Loc.Instance.Plain("Git_NewTag"), Loc.Instance.Plain("Git_TagName"));
        if (string.IsNullOrWhiteSpace(name)) return;
        await Run(Loc.Instance.Plain("Git_NewTag"), c => c.CreateTagAsync(name.Trim(), row.Commit.Hash));
    }

    [RelayCommand]
    private Task CherryPick(HistoryRowViewModel? row) =>
        row is null ? Task.CompletedTask : Run(Loc.Instance.Format("Git_CherryPicking", row.ShortHash), c => c.CherryPickAsync(row.Commit.Hash));

    [RelayCommand]
    private async Task Revert(HistoryRowViewModel? row)
    {
        if (row is null) return;
        if (!await ConfirmAsync("Git_Revert", Loc.Instance.Format("Git_RevertQuestion", row.ShortHash, row.Subject), "Git_Revert")) return;
        await Run(Loc.Instance.Format("Git_Reverting", row.ShortHash), c => c.RevertAsync(row.Commit.Hash));
    }

    [RelayCommand]
    private Task MergeCommit(HistoryRowViewModel? row) => row is null ? Task.CompletedTask : MergeAsync(row.Target, row.TargetName);

    [RelayCommand]
    private Task RebaseOnCommit(HistoryRowViewModel? row) => row is null ? Task.CompletedTask : RebaseAsync(row.Target, row.TargetName);

    [RelayCommand]
    private Task ResetSoft(HistoryRowViewModel? row) => ResetAsync(row, ResetMode.Soft);

    [RelayCommand]
    private Task ResetMixed(HistoryRowViewModel? row) => ResetAsync(row, ResetMode.Mixed);

    [RelayCommand]
    private Task ResetHard(HistoryRowViewModel? row) => ResetAsync(row, ResetMode.Hard);

    private async Task ResetAsync(HistoryRowViewModel? row, ResetMode mode)
    {
        if (row is null) return;
        var key = mode switch { ResetMode.Soft => "Git_ResetSoftQuestion", ResetMode.Hard => "Git_ResetHardQuestion", _ => "Git_ResetMixedQuestion" };
        if (!await ConfirmAsync("Git_Reset", Loc.Instance.Format(key, Git.BranchText, row.ShortHash), "Git_Reset")) return;
        await Run(Loc.Instance.Plain("Git_Reset"), c => c.ResetAsync(mode, row.Commit.Hash));
    }

    [RelayCommand]
    private async Task CopyHash(HistoryRowViewModel? row)
    {
        if (row is null) return;
        await _host.Dialogs.SetClipboardTextAsync(row.Commit.Hash);
        _host.SetStatus(Loc.Instance.Format("Docs_Copied", row.Commit.Hash));
    }

    private async Task MergeAsync(string target, string name)
    {
        if (!await ConfirmAsync("Git_Merge", Loc.Instance.Format("Git_MergeQuestion", name, Git.BranchText), "Git_Merge")) return;
        await Run(Loc.Instance.Format("Git_Merging", name), c => c.MergeAsync(target));
    }

    private async Task RebaseAsync(string target, string name)
    {
        if (!await ConfirmAsync("Git_Rebase", Loc.Instance.Format("Git_RebaseQuestion", Git.BranchText, name), "Git_Rebase")) return;
        await Run(Loc.Instance.Format("Git_Rebasing", name), c => c.RebaseAsync(target));
    }

    // ---------------------------------------------------------------- branch / tag actions

    [RelayCommand]
    private Task SwitchToRef(HistoryRefViewModel? item) => item?.Ref switch
    {
        null => Task.CompletedTask,
        { Kind: GitRefKind.Local, IsHead: true } => Task.CompletedTask,
        { Kind: GitRefKind.Local } r => Run(Loc.Instance.Format("Git_Switching", r.Name), c => c.CheckoutAsync(r.Name)),
        { Kind: GitRefKind.Remote } r when LocalBranches.Any(l => l.Ref.Upstream == r.Name) is var tracked =>
            tracked
                ? Run(Loc.Instance.Format("Git_Switching", r.Name), c => c.CheckoutAsync(LocalBranches.First(l => l.Ref.Upstream == r.Name).Ref.Name))
                : Run(Loc.Instance.Format("Git_Switching", r.Name), c => c.CheckoutRemoteAsync(r.Name)),
        var r => Run(Loc.Instance.Format("Git_Switching", r.Name), c => c.CheckoutAsync(r.Name)),
    };

    [RelayCommand]
    private Task MergeRef(HistoryRefViewModel? item) => item is null ? Task.CompletedTask : MergeAsync(item.Ref.Name, item.Ref.Name);

    [RelayCommand]
    private Task RebaseOnRef(HistoryRefViewModel? item) => item is null ? Task.CompletedTask : RebaseAsync(item.Ref.Name, item.Ref.Name);

    [RelayCommand]
    private async Task DeleteRef(HistoryRefViewModel? item)
    {
        if (item is null) return;
        var r = item.Ref;
        var question = r.Kind switch
        {
            GitRefKind.Remote => "Git_DeleteRemoteQuestion",
            GitRefKind.Tag => "Git_DeleteTagQuestion",
            _ => "Git_DeleteBranchQuestion",
        };
        if (!await ConfirmAsync("Git_Delete", Loc.Instance.Format(question, r.Name), "Git_Delete")) return;
        switch (r.Kind)
        {
            case GitRefKind.Tag:
                await Run(Loc.Instance.Plain("Git_Delete"), c => c.DeleteTagAsync(r.Name));
                break;
            case GitRefKind.Remote:
                await Run(Loc.Instance.Plain("Git_Delete"), c => c.DeleteRemoteBranchAsync(r.Name));
                break;
            default:
                // Not merged: git refuses; ask again before forcing (its commits may be lost).
                if (Git.Client is not { } client) return;
                try
                {
                    await client.DeleteBranchAsync(r.Name, force: false);
                    await Git.RefreshAsync();
                    await ReloadAsync();
                }
                catch (GitException e)
                {
                    if (await ConfirmAsync("Git_Delete", e.Message + "\n\n" + Loc.Instance.Format("Git_ForceDeleteQuestion", r.Name), "Git_ForceDelete"))
                        await Run(Loc.Instance.Plain("Git_Delete"), c => c.DeleteBranchAsync(r.Name, force: true));
                }
                break;
        }
    }

    // ---------------------------------------------------------------- stashes

    [RelayCommand]
    private Task ApplyStash(HistoryStashViewModel? item) =>
        item is null ? Task.CompletedTask : Run(Loc.Instance.Plain("Git_StashApplying"), c => c.StashApplyAsync(item.Stash));

    [RelayCommand]
    private Task PopStash(HistoryStashViewModel? item) =>
        item is null ? Task.CompletedTask : Run(Loc.Instance.Plain("Git_StashPopping"), c => c.StashPopAsync(item.Stash));

    [RelayCommand]
    private async Task DropStash(HistoryStashViewModel? item)
    {
        if (item is null) return;
        if (!await ConfirmAsync("Git_Delete", Loc.Instance.Format("Git_DropStashQuestion", item.Stash.Message), "Git_Delete")) return;
        await Run(Loc.Instance.Plain("Git_Delete"), c => c.StashDropAsync(item.Stash));
    }

    public override void Dispose()
    {
        Git.Refreshed -= OnGitRefreshed;
        base.Dispose();
    }
}

public enum RefBadgeKind
{
    Head,
    Local,
    Remote,
    Tag,
}

public sealed record RefBadge(string Text, RefBadgeKind Kind)
{
    public Avalonia.Media.IBrush Background => Kind switch
    {
        RefBadgeKind.Head or RefBadgeKind.Local => Avalonia.Media.Brushes.SeaGreen,
        RefBadgeKind.Remote => Avalonia.Media.Brushes.SteelBlue,
        _ => Avalonia.Media.Brushes.DarkGoldenrod,
    };

    public bool IsCurrent { get; init; }
}

/// <summary>One commit row (with its graph cell).</summary>
public sealed class HistoryRowViewModel(GraphRow row, GitHistoryTabViewModel owner)
{
    public GraphRow Row { get; } = row;
    public GitCommit Commit => Row.Commit;
    public GitHistoryTabViewModel Owner { get; } = owner;

    public string Subject => Commit.Subject;
    public string ShortHash => Commit.ShortHash;
    public string Author => Commit.Author;
    public string DateText => Commit.Date.LocalDateTime.ToString("g", CultureInfo.CurrentCulture);

    /// <summary>Branch/tag labels: "HEAD -> main" is shown as the current branch.</summary>
    public IReadOnlyList<RefBadge> Badges { get; } = row.Commit.Refs.Select(Parse).Where(b => b is not null).Cast<RefBadge>().ToList();

    public bool HasBadges => Badges.Count > 0;

    /// <summary>What merge/rebase use: the first local branch on this commit, else the hash.</summary>
    public string Target => Badges.FirstOrDefault(b => b.Kind == RefBadgeKind.Local)?.Text ?? Commit.Hash;
    public string TargetName => Badges.FirstOrDefault(b => b.Kind == RefBadgeKind.Local)?.Text ?? ShortHash;

    private static RefBadge? Parse(string decoration)
    {
        if (decoration.StartsWith("HEAD -> ")) return new RefBadge(decoration[8..], RefBadgeKind.Local) { IsCurrent = true };
        if (decoration == "HEAD") return new RefBadge("HEAD", RefBadgeKind.Head) { IsCurrent = true };
        if (decoration.StartsWith("tag: ")) return new RefBadge(decoration[5..], RefBadgeKind.Tag);
        if (decoration.EndsWith("/HEAD")) return null; // origin/HEAD: noise
        return decoration.Contains('/') ? new RefBadge(decoration, RefBadgeKind.Remote) : new RefBadge(decoration, RefBadgeKind.Local);
    }
}

public sealed class HistoryRefViewModel(GitRef r, GitHistoryTabViewModel owner)
{
    public GitRef Ref { get; } = r;
    public GitHistoryTabViewModel Owner { get; } = owner;
    public string Name => Ref.Name;
    public bool IsHead => Ref.IsHead;
    public bool IsLocal => Ref.Kind == GitRefKind.Local;
    public bool CanSwitch => Ref.Kind != GitRefKind.Tag && !Ref.IsHead;
    public string? Tooltip => Ref.Upstream is { } upstream ? $"{Ref.Name} → {upstream}" : Ref.FullName;
}

public sealed class HistoryStashViewModel(GitStash stash, GitHistoryTabViewModel owner)
{
    public GitStash Stash { get; } = stash;
    public GitHistoryTabViewModel Owner { get; } = owner;
    public string Text => $"{Stash.Ref}: {Stash.Message}";
}

public sealed class HistoryFileViewModel(GitCommitFile file, GitCommit commit, GitHistoryTabViewModel owner)
{
    public GitCommitFile File { get; } = file;
    public GitCommit Commit { get; } = commit;
    public GitHistoryTabViewModel Owner { get; } = owner;
    public string Letter => File.Status.ToString();
    public string Path => File.OrigPath is { } orig ? $"{orig} → {File.Path}" : File.Path;
}
