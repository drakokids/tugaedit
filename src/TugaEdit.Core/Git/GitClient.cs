using System.Diagnostics;
using System.Globalization;
using System.Text;

namespace TugaEdit.Core.Git;

/// <summary>
/// Runs the installed <c>git</c> (so hooks, credentials and the user's config all apply) and parses its
/// machine-readable output. Never prompts: no terminal prompts, no editors (merges and reverts keep git's
/// default message), and SSH runs in batch mode unless the user set their own ssh command.
/// </summary>
public sealed class GitClient
{
    /// <summary>Path or name of the git executable.</summary>
    public static string Executable { get; set; } = "git";

    public GitClient(string root) => Root = root;

    /// <summary>Top folder of the working tree.</summary>
    public string Root { get; }

    // ---------------------------------------------------------------- running

    public static async Task<bool> IsAvailableAsync()
    {
        try
        {
            return (await RunInAsync(Path.GetTempPath(), ["--version"], null, default)).ExitCode == 0;
        }
        catch (GitException)
        {
            return false;
        }
    }

    /// <summary>The repository containing <paramref name="folder"/>, or null when it is not in one.</summary>
    public static async Task<GitClient?> OpenAsync(string folder)
    {
        try
        {
            // --show-prefix instead of --show-toplevel: git resolves symlinks (/var → /private/var on macOS)
            // and the app's paths must keep the form the user opened.
            var result = await RunInAsync(folder, ["rev-parse", "--is-bare-repository", "--show-prefix"], null, default);
            if (result.ExitCode != 0) return null;
            var lines = result.Output.Split('\n', StringSplitOptions.TrimEntries);
            if (lines[0] == "true") return null; // bare repository: no working tree
            var prefix = lines.Length > 1 ? lines[1] : "";
            var root = new DirectoryInfo(Path.GetFullPath(folder));
            foreach (var _ in prefix.Split('/', StringSplitOptions.RemoveEmptyEntries)) root = root.Parent ?? root;
            return new GitClient(root.FullName.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) is { Length: > 0 } r ? r : root.FullName);
        }
        catch (GitException)
        {
            return null;
        }
    }

    public static async Task InitAsync(string folder)
    {
        var result = await RunInAsync(folder, ["init"], null, default);
        if (result.ExitCode != 0) throw new GitException(result.Error.Trim(), "git init");
    }

    public Task<GitResult> RunAsync(IReadOnlyList<string> args, string? input = null, CancellationToken cancel = default) =>
        RunInAsync(Root, args, input, cancel);

    /// <summary>Runs git; throws <see cref="GitException"/> with git's own message when it fails.</summary>
    public async Task<string> RunOrThrowAsync(IReadOnlyList<string> args, string? input = null, CancellationToken cancel = default)
    {
        var result = await RunAsync(args, input, cancel);
        if (result.ExitCode != 0)
        {
            var message = (result.Error.Trim().Length > 0 ? result.Error : result.Output).Trim();
            throw new GitException(message.Length > 0 ? message : $"git exited with {result.ExitCode}", "git " + string.Join(' ', args));
        }
        return result.Output;
    }

    public Task<string> RunOrThrowAsync(params string[] args) => RunOrThrowAsync((IReadOnlyList<string>)args);

    /// <summary>
    /// For fetch/pull/push: ssh must not wait for a passphrase or host-key answer on a terminal nobody sees,
    /// so it runs in batch mode (keys and ssh-agent still work) unless the user chose their own ssh command.
    /// </summary>
    private async Task<IReadOnlyDictionary<string, string>?> NetworkEnvironmentAsync()
    {
        if (Environment.GetEnvironmentVariable("GIT_SSH_COMMAND") is not null || Environment.GetEnvironmentVariable("GIT_SSH") is not null)
            return null;
        var configured = await RunAsync(["config", "--get", "core.sshCommand"]);
        return configured.ExitCode == 0 && configured.Output.Trim().Length > 0
            ? null
            : new Dictionary<string, string> { ["GIT_SSH_COMMAND"] = "ssh -o BatchMode=yes" };
    }

    private async Task<string> RunNetworkAsync(IReadOnlyList<string> args, CancellationToken cancel)
    {
        var result = await RunInAsync(Root, args, null, cancel, await NetworkEnvironmentAsync());
        if (result.ExitCode != 0)
            throw new GitException((result.Error.Trim().Length > 0 ? result.Error : result.Output).Trim(), "git " + string.Join(' ', args));
        return result.Output;
    }

    private static async Task<GitResult> RunInAsync(string folder, IReadOnlyList<string> args, string? input, CancellationToken cancel,
        IReadOnlyDictionary<string, string>? environment = null)
    {
        var psi = new ProcessStartInfo(Executable)
        {
            WorkingDirectory = folder,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var arg in args) psi.ArgumentList.Add(arg);
        psi.Environment["GIT_TERMINAL_PROMPT"] = "0";
        psi.Environment["GIT_EDITOR"] = "true";       // merge/revert/rebase --continue keep the default message
        psi.Environment["GIT_SEQUENCE_EDITOR"] = "true";
        psi.Environment["GIT_OPTIONAL_LOCKS"] = "0";  // status from the app doesn't fight with the user's git
        foreach (var (key, value) in environment ?? new Dictionary<string, string>()) psi.Environment[key] = value;

        using var process = new Process { StartInfo = psi };
        try
        {
            process.Start();
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or DirectoryNotFoundException or FileNotFoundException)
        {
            // git missing, or the folder was deleted/moved: report it like any git failure.
            throw new GitException(Directory.Exists(folder) ? e.Message : $"Folder not found: {folder}", "git " + string.Join(' ', args));
        }
        var output = process.StandardOutput.ReadToEndAsync(cancel);
        var error = process.StandardError.ReadToEndAsync(cancel);
        if (input is not null) await process.StandardInput.WriteAsync(input.AsMemory(), cancel);
        process.StandardInput.Close();
        try
        {
            await process.WaitForExitAsync(cancel);
        }
        catch (OperationCanceledException)
        {
            try { process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
            throw;
        }
        return new GitResult(process.ExitCode, await output, await error);
    }

    // ---------------------------------------------------------------- status

    public async Task<GitStatus> StatusAsync(CancellationToken cancel = default)
    {
        var output = await RunOrThrowAsync(["status", "--porcelain=v2", "--branch", "-z", "--untracked-files=all"], null, cancel);
        var status = ParseStatus(output);
        return status with { Operation = await OperationAsync() };
    }

    internal static GitStatus ParseStatus(string output)
    {
        string? branch = null, head = null, upstream = null;
        int ahead = 0, behind = 0;
        var changes = new List<GitFileChange>();
        var fields = output.Split('\0');
        for (var i = 0; i < fields.Length; i++)
        {
            var line = fields[i];
            if (line.Length == 0) continue;
            switch (line[0])
            {
                case '#':
                    var parts = line.Split(' ', 3);
                    if (parts.Length < 3) break;
                    switch (parts[1])
                    {
                        case "branch.oid": head = parts[2] == "(initial)" ? null : parts[2]; break;
                        case "branch.head": branch = parts[2] == "(detached)" ? null : parts[2]; break;
                        case "branch.upstream": upstream = parts[2]; break;
                        case "branch.ab":
                            var ab = parts[2].Split(' ');
                            ahead = int.Parse(ab[0].TrimStart('+'), CultureInfo.InvariantCulture);
                            behind = int.Parse(ab[1].TrimStart('-'), CultureInfo.InvariantCulture);
                            break;
                    }
                    break;
                case '1': // 1 XY sub mH mI mW hH hI path
                {
                    var p = line.Split(' ', 9);
                    changes.Add(new GitFileChange(p[8], null, p[1][0], p[1][1], false, false));
                    break;
                }
                case '2': // 2 XY sub mH mI mW hH hI Xscore path \0 origPath
                {
                    var p = line.Split(' ', 10);
                    var orig = i + 1 < fields.Length ? fields[++i] : null;
                    changes.Add(new GitFileChange(p[9], orig, p[1][0], p[1][1], false, false));
                    break;
                }
                case 'u': // u XY sub m1 m2 m3 mW h1 h2 h3 path
                {
                    var p = line.Split(' ', 11);
                    changes.Add(new GitFileChange(p[10], null, p[1][0], p[1][1], false, true));
                    break;
                }
                case '?':
                    changes.Add(new GitFileChange(line[2..], null, '.', '?', true, false));
                    break;
            }
        }
        changes.Sort((a, b) => string.CompareOrdinal(a.Path, b.Path));
        return new GitStatus(branch, head, upstream, ahead, behind, GitOperation.None, changes);
    }

    private string? _gitDir;

    /// <summary>The .git folder (absolute; a file in worktrees and submodules points elsewhere).</summary>
    public async Task<string> GitDirAsync() =>
        _gitDir ??= Path.GetFullPath((await RunOrThrowAsync("rev-parse", "--absolute-git-dir")).Trim());

    private async Task<GitOperation> OperationAsync()
    {
        var dir = await GitDirAsync();
        bool Has(string name) => File.Exists(Path.Combine(dir, name)) || Directory.Exists(Path.Combine(dir, name));
        if (Has("rebase-merge") || Has("rebase-apply")) return GitOperation.Rebase;
        if (Has("MERGE_HEAD")) return GitOperation.Merge;
        if (Has("CHERRY_PICK_HEAD")) return GitOperation.CherryPick;
        if (Has("REVERT_HEAD")) return GitOperation.Revert;
        return GitOperation.None;
    }

    // ---------------------------------------------------------------- files, index, hunks

    /// <summary>A file's text at a revision ("HEAD", a hash, or "" for the index); null when it isn't there.</summary>
    public async Task<string?> ShowFileAsync(string revision, string path)
    {
        var result = await RunAsync(["show", $"{revision}:{ToGitPath(path)}"]);
        return result.ExitCode == 0 ? result.Output : null;
    }

    /// <summary>Path relative to the repository, with forward slashes (what git expects after "rev:").</summary>
    public string ToGitPath(string path) =>
        (Path.IsPathRooted(path) ? Path.GetRelativePath(Root, path) : path).Replace('\\', '/');

    public string FullPath(string gitPath) => Path.GetFullPath(Path.Combine(Root, gitPath));

    public Task StageAsync(IEnumerable<string> paths) =>
        RunOrThrowAsync(["add", "-A", "--", .. paths.Select(ToGitPath)]);

    public async Task UnstageAsync(IEnumerable<string> paths, bool hasCommits)
    {
        var list = paths.Select(ToGitPath).ToList();
        if (hasCommits) await RunOrThrowAsync(["reset", "-q", "HEAD", "--", .. list]);
        else await RunOrThrowAsync(["rm", "--cached", "-r", "-q", "--", .. list]);
    }

    /// <summary>Throws away working-tree changes (tracked files back to the index; untracked files deleted).</summary>
    public async Task DiscardAsync(IReadOnlyList<GitFileChange> changes)
    {
        var tracked = changes.Where(c => !c.IsUntracked).Select(c => c.Path).ToList();
        var untracked = changes.Where(c => c.IsUntracked).Select(c => c.Path).ToList();
        if (tracked.Count > 0) await RunOrThrowAsync(["checkout", "--", .. tracked]);
        if (untracked.Count > 0) await RunOrThrowAsync(["clean", "-f", "-q", "--", .. untracked]);
    }

    /// <summary>Blocks of <c>git diff</c> for a file: working tree vs index, or (cached) index vs HEAD.</summary>
    public async Task<IReadOnlyList<GitHunk>> HunksAsync(string path, bool cached)
    {
        List<string> args = ["diff", "--no-color", "--no-ext-diff", "-U3"];
        if (cached) args.Add("--cached");
        args.AddRange(["--", ToGitPath(path)]);
        return ParseHunks(await RunOrThrowAsync(args));
    }

    internal static IReadOnlyList<GitHunk> ParseHunks(string diff)
    {
        var hunks = new List<GitHunk>();
        var header = new StringBuilder();
        List<string>? lines = null;
        string? hunkHeader = null;
        int os = 0, oc = 0, ns = 0, nc = 0;
        var fileHeader = "";

        void Flush()
        {
            if (hunkHeader is not null && lines is not null)
                hunks.Add(new GitHunk(fileHeader, hunkHeader, lines, os, oc, ns, nc));
            hunkHeader = null;
            lines = null;
        }

        var all = diff.Replace("\r\n", "\n").Split('\n');
        for (var i = 0; i < all.Length; i++)
        {
            var line = all[i];
            if (line.StartsWith("diff --git "))
            {
                Flush();
                header.Clear();
                header.Append(line).Append('\n');
                fileHeader = "";
                continue;
            }
            if (line.StartsWith("@@"))
            {
                Flush();
                if (fileHeader.Length == 0) fileHeader = header.ToString();
                var m = System.Text.RegularExpressions.Regex.Match(line, @"^@@ -(\d+)(?:,(\d+))? \+(\d+)(?:,(\d+))? @@");
                os = int.Parse(m.Groups[1].Value);
                oc = m.Groups[2].Success ? int.Parse(m.Groups[2].Value) : 1;
                ns = int.Parse(m.Groups[3].Value);
                nc = m.Groups[4].Success ? int.Parse(m.Groups[4].Value) : 1;
                hunkHeader = line;
                lines = [];
                continue;
            }
            if (lines is not null)
            {
                if (line.Length > 0 && line[0] is ' ' or '+' or '-' or '\\') lines.Add(line);
                else if (line.Length == 0 && i < all.Length - 1) lines.Add(" "); // empty context line some tools strip
                continue;
            }
            header.Append(line).Append('\n');
        }
        Flush();
        return hunks;
    }

    /// <summary>Puts one block into the index (or takes it out with <paramref name="reverse"/>).</summary>
    public Task ApplyToIndexAsync(GitHunk hunk, bool reverse) =>
        RunOrThrowAsync(reverse
            ? ["apply", "--cached", "--reverse", "--whitespace=nowarn", "-"]
            : ["apply", "--cached", "--whitespace=nowarn", "-"], hunk.ToPatch());

    // ---------------------------------------------------------------- commit

    public Task CommitAsync(string message, bool amend) =>
        RunOrThrowAsync(amend ? ["commit", "--amend", "-F", "-"] : ["commit", "-F", "-"], message);

    public async Task<string> LastCommitMessageAsync() =>
        (await RunOrThrowAsync("log", "-1", "--format=%B")).TrimEnd();

    // ---------------------------------------------------------------- history

    private const char Field = '\u001f';

    /// <summary>Commits of all branches, remotes and tags (newest first, parents after children).</summary>
    public async Task<IReadOnlyList<GitCommit>> LogAsync(int max, int skip = 0)
    {
        var result = await RunAsync(["log", "--date-order", "-z", $"--max-count={max}", $"--skip={skip}",
            "--format=%H%x1f%P%x1f%an%x1f%ae%x1f%at%x1f%D%x1f%s", "--branches", "--remotes", "--tags", "HEAD"]);
        if (result.ExitCode != 0)
        {
            // No commits yet: nothing to show (not an error).
            if (result.Error.Contains("does not have any commits") || result.Error.Contains("unknown revision")
                || result.Error.Contains("bad default revision")) return [];
            throw new GitException(result.Error.Trim(), "git log");
        }
        return ParseLog(result.Output);
    }

    internal static IReadOnlyList<GitCommit> ParseLog(string output)
    {
        var commits = new List<GitCommit>();
        foreach (var record in output.Split('\0'))
        {
            var r = record.TrimStart('\n');
            if (r.Length == 0) continue;
            var f = r.Split(Field);
            if (f.Length < 7) continue;
            commits.Add(new GitCommit(
                f[0],
                f[1].Split(' ', StringSplitOptions.RemoveEmptyEntries),
                f[2],
                f[3],
                DateTimeOffset.FromUnixTimeSeconds(long.Parse(f[4], CultureInfo.InvariantCulture)),
                f[5].Split(", ", StringSplitOptions.RemoveEmptyEntries),
                f[6]));
        }
        return commits;
    }

    /// <summary>Full message, author and committer of one commit.</summary>
    public async Task<(string Message, string Committer, DateTimeOffset CommitDate)> CommitDetailsAsync(string hash)
    {
        var output = await RunOrThrowAsync("show", "-s", "--format=%cn%x1f%ct%x1f%B", hash);
        var f = output.Split(Field, 3);
        return (f[2].TrimEnd(), f[0], DateTimeOffset.FromUnixTimeSeconds(long.Parse(f[1], CultureInfo.InvariantCulture)));
    }

    /// <summary>Files a commit changed, compared with its first parent (everything for the first commit).</summary>
    public async Task<IReadOnlyList<GitCommitFile>> CommitFilesAsync(string hash)
    {
        // Against the first parent only (for a merge: what the merge brought in); the first commit: everything.
        var vsParent = await RunAsync(["diff", "--no-color", "--no-ext-diff", "-z", "-M", "--name-status", hash + "^1", hash]);
        var output = vsParent.ExitCode == 0
            ? vsParent.Output
            : await RunOrThrowAsync("diff-tree", "--no-commit-id", "-r", "-z", "-M", "--name-status", "--root", hash);
        var fields = output.Split('\0');
        var files = new List<GitCommitFile>();
        for (var i = 0; i < fields.Length; i++)
        {
            var status = fields[i];
            if (status.Length == 0 || !char.IsLetter(status[0])) continue;
            if (status[0] is 'R' or 'C' && i + 2 < fields.Length)
            {
                files.Add(new GitCommitFile(fields[i + 2], fields[i + 1], status[0]));
                i += 2;
            }
            else if (i + 1 < fields.Length)
            {
                files.Add(new GitCommitFile(fields[i + 1], null, status[0]));
                i += 1;
            }
        }
        return files;
    }

    public async Task<IReadOnlyList<GitRef>> RefsAsync()
    {
        var output = await RunOrThrowAsync("for-each-ref",
            "--format=%(refname)%1f%(objectname)%1f%(*objectname)%1f%(upstream:short)%1f%(HEAD)",
            "refs/heads", "refs/remotes", "refs/tags");
        var refs = new List<GitRef>();
        foreach (var line in output.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var f = line.Split(Field);
            if (f.Length < 5) continue;
            var full = f[0];
            var target = f[2].Length > 0 ? f[2] : f[1]; // annotated tag: the commit it points to
            var upstream = f[3].Length > 0 ? f[3] : null;
            if (full.StartsWith("refs/heads/"))
                refs.Add(new GitRef(full, full["refs/heads/".Length..], GitRefKind.Local, target, upstream, f[4] == "*"));
            else if (full.StartsWith("refs/remotes/") && !full.EndsWith("/HEAD"))
                refs.Add(new GitRef(full, full["refs/remotes/".Length..], GitRefKind.Remote, target, null, false));
            else if (full.StartsWith("refs/tags/"))
                refs.Add(new GitRef(full, full["refs/tags/".Length..], GitRefKind.Tag, target, null, false));
        }
        return refs;
    }

    public async Task<IReadOnlyList<GitStash>> StashesAsync()
    {
        var output = await RunOrThrowAsync("stash", "list", "-z", "--format=%gd%x1f%s");
        return output.Split('\0', StringSplitOptions.RemoveEmptyEntries)
            .Select(r => r.TrimStart('\n').Split(Field))
            .Where(f => f.Length >= 2)
            .Select(f => new GitStash(f[0], f[1]))
            .ToList();
    }

    public async Task<IReadOnlyList<string>> RemotesAsync() =>
        (await RunOrThrowAsync("remote")).Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    // ---------------------------------------------------------------- actions

    public Task FetchAsync(CancellationToken cancel = default) => RunNetworkAsync(["fetch", "--all", "--prune"], cancel);

    public Task PullAsync(CancellationToken cancel = default) => RunNetworkAsync(["pull"], cancel);

    /// <summary>Pushes the current branch; the first push of a new branch sets its upstream.</summary>
    public async Task PushAsync(GitStatus status, CancellationToken cancel = default)
    {
        if (status.Upstream is null && status.Branch is { } branch)
        {
            var remotes = await RemotesAsync();
            var remote = remotes.Contains("origin") ? "origin" : remotes.FirstOrDefault()
                         ?? throw new GitException("No remote configured (git remote add origin <url>).", "git push");
            await RunNetworkAsync(["push", "-u", remote, branch], cancel);
        }
        else
        {
            await RunNetworkAsync(["push"], cancel);
        }
    }

    public Task CheckoutAsync(string target) => RunOrThrowAsync("checkout", target);

    /// <summary>Switches to a remote branch by creating the local one that tracks it (origin/feature → feature).</summary>
    public Task CheckoutRemoteAsync(string remoteBranch)
    {
        var local = remoteBranch[(remoteBranch.IndexOf('/') + 1)..];
        return RunOrThrowAsync("checkout", "-b", local, "--track", remoteBranch);
    }

    public Task CreateBranchAsync(string name, string? startPoint, bool checkout) =>
        checkout
            ? RunOrThrowAsync(["checkout", "-b", name, .. startPoint is null ? Array.Empty<string>() : [startPoint]])
            : RunOrThrowAsync(["branch", name, .. startPoint is null ? Array.Empty<string>() : [startPoint]]);

    public Task DeleteBranchAsync(string name, bool force) => RunOrThrowAsync("branch", force ? "-D" : "-d", name);

    public Task DeleteRemoteBranchAsync(string remoteBranch)
    {
        var slash = remoteBranch.IndexOf('/');
        return RunNetworkAsync(["push", remoteBranch[..slash], "--delete", remoteBranch[(slash + 1)..]], default);
    }

    public Task MergeAsync(string target) => RunOrThrowAsync("merge", "--no-edit", target);
    public Task RebaseAsync(string onto) => RunOrThrowAsync("rebase", onto);
    public Task CherryPickAsync(string hash) => RunOrThrowAsync("cherry-pick", hash);
    public Task RevertAsync(string hash) => RunOrThrowAsync("revert", "--no-edit", hash);
    public Task CreateTagAsync(string name, string target) => RunOrThrowAsync("tag", name, target);
    public Task DeleteTagAsync(string name) => RunOrThrowAsync("tag", "-d", name);

    public Task ResetAsync(ResetMode mode, string target) =>
        RunOrThrowAsync("reset", mode switch { ResetMode.Soft => "--soft", ResetMode.Hard => "--hard", _ => "--mixed" }, target);

    public Task StashPushAsync(string? message) =>
        RunOrThrowAsync(string.IsNullOrWhiteSpace(message) ? ["stash", "push", "-u"] : ["stash", "push", "-u", "-m", message]);

    public Task StashPopAsync(GitStash? stash = null) => RunOrThrowAsync(stash is null ? ["stash", "pop"] : ["stash", "pop", stash.Ref]);
    public Task StashApplyAsync(GitStash stash) => RunOrThrowAsync("stash", "apply", stash.Ref);
    public Task StashDropAsync(GitStash stash) => RunOrThrowAsync("stash", "drop", stash.Ref);

    public Task AbortAsync(GitOperation operation) => operation switch
    {
        GitOperation.Merge => RunOrThrowAsync("merge", "--abort"),
        GitOperation.Rebase => RunOrThrowAsync("rebase", "--abort"),
        GitOperation.CherryPick => RunOrThrowAsync("cherry-pick", "--abort"),
        GitOperation.Revert => RunOrThrowAsync("revert", "--abort"),
        _ => Task.CompletedTask,
    };

    /// <summary>Continues after the conflicts were resolved and staged (a merge just commits).</summary>
    public Task ContinueAsync(GitOperation operation) => operation switch
    {
        GitOperation.Merge => RunOrThrowAsync("commit", "--no-edit"),
        GitOperation.Rebase => RunOrThrowAsync("rebase", "--continue"),
        GitOperation.CherryPick => RunOrThrowAsync("cherry-pick", "--continue"),
        GitOperation.Revert => RunOrThrowAsync("revert", "--continue"),
        _ => Task.CompletedTask,
    };
}

public sealed record GitResult(int ExitCode, string Output, string Error);
