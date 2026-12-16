namespace TugaEdit.Core.Git;

/// <summary>How much of a file's change is in the index (= will go into the next commit).</summary>
public enum StageState
{
    None,
    Partial,
    All,
}

/// <summary>One entry of <c>git status</c>.</summary>
/// <param name="Index">X of porcelain status ('.' = unchanged in the index).</param>
/// <param name="WorkTree">Y of porcelain status ('.' = unchanged in the working tree).</param>
public sealed record GitFileChange(string Path, string? OrigPath, char Index, char WorkTree, bool IsUntracked, bool IsConflict)
{
    public bool HasStaged => !IsUntracked && !IsConflict && Index != '.';
    public bool HasUnstaged => IsUntracked || IsConflict || WorkTree != '.';

    public StageState Stage => IsConflict ? StageState.None
        : HasStaged && HasUnstaged ? StageState.Partial
        : HasStaged ? StageState.All
        : StageState.None;

    /// <summary>A single letter as in most git tools: M, A, D, R, C (conflict), U (untracked).</summary>
    public char Letter => IsConflict ? 'C'
        : IsUntracked ? 'U'
        : Index is 'A' or 'R' ? Index                                   // new / renamed, even if edited again
        : (WorkTree != '.' ? WorkTree : Index) is 'D' ? 'D'
        : 'M';

    /// <summary>Deleted from the working tree (there is nothing on disk to open).</summary>
    public bool IsDeleted => WorkTree == 'D' || (WorkTree == '.' && Index == 'D');
}

/// <summary>A merge, rebase, cherry-pick or revert that stopped (usually on conflicts).</summary>
public enum GitOperation
{
    None,
    Merge,
    Rebase,
    CherryPick,
    Revert,
}

public sealed record GitStatus(
    string? Branch,               // null when detached
    string? HeadCommit,           // null before the first commit
    string? Upstream,
    int Ahead,
    int Behind,
    GitOperation Operation,
    IReadOnlyList<GitFileChange> Changes)
{
    public bool IsDetached => Branch is null && HeadCommit is not null;
    public bool HasCommits => HeadCommit is not null;
}

public sealed record GitCommit(
    string Hash,
    IReadOnlyList<string> Parents,
    string Author,
    string Email,
    DateTimeOffset Date,
    IReadOnlyList<string> Refs,   // decorations: "HEAD -> main", "origin/main", "tag: v1.0"
    string Subject)
{
    public string ShortHash => Hash.Length > 7 ? Hash[..7] : Hash;
    public bool IsMerge => Parents.Count > 1;
}

public enum GitRefKind
{
    Local,
    Remote,
    Tag,
}

public sealed record GitRef(string FullName, string Name, GitRefKind Kind, string Target, string? Upstream, bool IsHead);

public sealed record GitStash(string Ref, string Message)
{
    public int Index => int.TryParse(Ref.AsSpan(7, Ref.Length - 8), out var i) ? i : 0; // stash@{3}
}

/// <summary>A file changed by a commit (compared with its first parent).</summary>
public sealed record GitCommitFile(string Path, string? OrigPath, char Status);

/// <summary>One "@@" block of a unified diff, with the file header it needs to be applied alone.</summary>
public sealed record GitHunk(string FileHeader, string Header, IReadOnlyList<string> Lines,
    int OldStart, int OldCount, int NewStart, int NewCount)
{
    /// <summary>A patch with only this block (for <c>git apply --cached</c>).</summary>
    public string ToPatch() => FileHeader + Header + "\n" + string.Join("\n", Lines) + "\n";
}

public enum ResetMode
{
    Soft,
    Mixed,
    Hard,
}

/// <summary>git failed: <see cref="Exception.Message"/> is what git printed.</summary>
public sealed class GitException(string message, string command) : Exception(message)
{
    public string Command { get; } = command;
}
