using TugaEdit.Core.Git;
using TugaEdit.Core.Text;

namespace TugaEdit.App.Tests;

/// <summary>Phase 4 core: line diff, git client (real repositories), history graph.</summary>
public sealed class GitCoreTests
{
    [Fact]
    public void Line_diff_finds_inserted_deleted_and_changed_lines()
    {
        Assert.Empty(LineDiff.Compute("a\nb\n", "a\nb\n"));
        Assert.Equal([new DiffBlock(1, 0, 1, 1)], LineDiff.Compute("a\nc\n", "a\nb\nc\n"));   // insert b
        Assert.Equal([new DiffBlock(1, 1, 1, 0)], LineDiff.Compute("a\nb\nc\n", "a\nc\n"));   // delete b
        Assert.Equal([new DiffBlock(1, 1, 1, 1)], LineDiff.Compute("a\nb\nc\n", "a\nB\nc\n")); // change b

        var blocks = LineDiff.Compute("1\n2\n3\n4\n5\n6\n", "0\n1\n2\nx\n4\n6\n7\n");
        Assert.Equal([new DiffBlock(0, 0, 0, 1), new DiffBlock(2, 1, 3, 1), new DiffBlock(4, 1, 5, 0), new DiffBlock(6, 0, 6, 1)], blocks);

        // Random edits: applying the blocks to the old lines gives the new lines.
        var random = new Random(7);
        for (var round = 0; round < 50; round++)
        {
            var a = Enumerable.Range(0, random.Next(0, 40)).Select(_ => random.Next(0, 6).ToString()).ToArray();
            var b = Enumerable.Range(0, random.Next(0, 40)).Select(_ => random.Next(0, 6).ToString()).ToArray();
            var result = new List<string>();
            var pos = 0;
            foreach (var block in LineDiff.Compute(a, b))
            {
                result.AddRange(a[pos..block.OldStart]);
                result.AddRange(b[block.NewStart..(block.NewStart + block.NewCount)]);
                pos = block.OldStart + block.OldCount;
            }
            result.AddRange(a[pos..]);
            Assert.Equal(b, result);
        }
    }

    [Fact]
    public async Task Status_shows_staged_unstaged_untracked_renamed_and_the_branch()
    {
        using var repo = new GitRepo();
        var client = (await GitClient.OpenAsync(repo.Root))!;
        Assert.Equal(Path.GetFullPath(repo.Root), Path.GetFullPath(client.Root));

        var empty = await client.StatusAsync();
        Assert.Equal("main", empty.Branch);
        Assert.False(empty.HasCommits);
        Assert.Empty(await client.LogAsync(10));

        repo.Commit("first", ("a.txt", "a\n"), ("b.txt", "b\n"), ("c.txt", "c\n"));
        repo.File("a.txt", "a2\n");                       // modified, not staged
        repo.File("new dir/n.txt", "n\n");                // untracked (with a space)
        repo.Git("mv", "b.txt", "b2.txt");                // renamed, staged
        repo.File("c.txt", "c2\n");
        repo.Git("add", "c.txt");
        repo.File("c.txt", "c3\n");                       // partially staged

        var status = await client.StatusAsync();
        Assert.Equal("main", status.Branch);
        Assert.True(status.HasCommits);
        Assert.Equal(GitOperation.None, status.Operation);
        var byPath = status.Changes.ToDictionary(c => c.Path);
        Assert.Equal((StageState.None, 'M'), (byPath["a.txt"].Stage, byPath["a.txt"].Letter));
        Assert.Equal((StageState.All, 'R', "b.txt"), (byPath["b2.txt"].Stage, byPath["b2.txt"].Letter, byPath["b2.txt"].OrigPath));
        Assert.Equal(StageState.Partial, byPath["c.txt"].Stage);
        Assert.True(byPath["new dir/n.txt"].IsUntracked);
        Assert.Equal('U', byPath["new dir/n.txt"].Letter);

        // Stage / unstage / discard.
        await client.StageAsync([Path.Combine(repo.Root, "a.txt"), "new dir/n.txt"]);
        status = await client.StatusAsync();
        Assert.All(status.Changes.Where(c => c.Path is "a.txt" or "new dir/n.txt"), c => Assert.Equal(StageState.All, c.Stage));
        await client.UnstageAsync(["a.txt"], hasCommits: true);
        Assert.Equal(StageState.None, (await client.StatusAsync()).Changes.Single(c => c.Path == "a.txt").Stage);
        await client.DiscardAsync([(await client.StatusAsync()).Changes.Single(c => c.Path == "a.txt")]);
        Assert.Equal("a\n", File.ReadAllText(Path.Combine(repo.Root, "a.txt")));

        Assert.Equal("c\n", await client.ShowFileAsync("HEAD", "c.txt"));
        Assert.Equal("c2\n", await client.ShowFileAsync("", "c.txt"));          // index
        Assert.Null(await client.ShowFileAsync("HEAD", "nope.txt"));
    }

    [Fact]
    public async Task Single_hunks_go_in_and_out_of_the_index_and_commits_are_made()
    {
        using var repo = new GitRepo();
        var lines = Enumerable.Range(1, 30).Select(i => $"line {i}").ToList();
        repo.Commit("base", ("f.txt", string.Join("\n", lines) + "\n"));
        lines[1] = "line 2 changed";
        lines[25] = "line 26 changed";
        repo.File("f.txt", string.Join("\n", lines) + "\n");
        var client = (await GitClient.OpenAsync(repo.Root))!;

        var hunks = await client.HunksAsync("f.txt", cached: false);
        Assert.Equal(2, hunks.Count);
        Assert.Contains("+line 26 changed", hunks[1].Lines);

        await client.ApplyToIndexAsync(hunks[1], reverse: false);         // only the second change
        Assert.Equal(StageState.Partial, (await client.StatusAsync()).Changes.Single().Stage);
        var staged = await client.HunksAsync("f.txt", cached: true);
        Assert.Contains("+line 26 changed", Assert.Single(staged).Lines);

        await client.CommitAsync("second change\n\nbody", amend: false);
        Assert.Equal("second change\n\nbody", await client.LastCommitMessageAsync());
        Assert.Contains("line 2 changed", File.ReadAllText(Path.Combine(repo.Root, "f.txt"))); // first change still in the file
        Assert.Contains("+line 2 changed", Assert.Single(await client.HunksAsync("f.txt", cached: false)).Lines);

        // Take a staged block back out.
        await client.StageAsync(["f.txt"]);
        await client.ApplyToIndexAsync(Assert.Single(await client.HunksAsync("f.txt", cached: true)), reverse: true);
        Assert.Equal(StageState.None, (await client.StatusAsync()).Changes.Single().Stage);

        await client.StageAsync(["f.txt"]);
        await client.CommitAsync("amended", amend: true);
        var log = await client.LogAsync(10);
        Assert.Equal(["amended", "base"], log.Select(c => c.Subject));
        Assert.Equal(["f.txt"], (await client.CommitFilesAsync(log[0].Hash)).Select(f => f.Path));
        Assert.Equal('A', (await client.CommitFilesAsync(log[1].Hash)).Single().Status);

        var error = await Assert.ThrowsAsync<GitException>(() => client.CommitAsync("nothing", amend: false));
        Assert.False(string.IsNullOrWhiteSpace(error.Message));            // git's own words
    }

    [Fact]
    public async Task Branches_merges_tags_stashes_and_resets()
    {
        using var repo = new GitRepo();
        var first = repo.Commit("first", ("a.txt", "a\n"));
        var client = (await GitClient.OpenAsync(repo.Root))!;

        await client.CreateBranchAsync("feature", null, checkout: true);
        repo.Commit("on feature", ("f.txt", "f\n"));
        await client.CheckoutAsync("main");
        repo.Commit("on main", ("m.txt", "m\n"));
        await client.MergeAsync("feature");
        await client.CreateTagAsync("v1.0", "HEAD");

        var refs = await client.RefsAsync();
        Assert.Contains(refs, r => r is { Name: "main", Kind: GitRefKind.Local, IsHead: true });
        Assert.Contains(refs, r => r is { Name: "feature", Kind: GitRefKind.Local, IsHead: false });
        Assert.Contains(refs, r => r is { Name: "v1.0", Kind: GitRefKind.Tag });

        var log = await client.LogAsync(50);
        Assert.True(log[0].IsMerge);
        Assert.Equal(["f.txt"], (await client.CommitFilesAsync(log[0].Hash)).Select(f => f.Path)); // what the merge brought in
        Assert.Contains(log[0].Refs, r => r.Contains("HEAD -> main"));
        Assert.Contains("tag: v1.0", log[0].Refs);

        // Graph: the merge has two lines going down; the branches meet again at "first".
        var rows = GitGraph.Build(log);
        Assert.Equal(2, rows[0].Segments.Count(s => s.Kind == GraphSegmentKind.NodeToBottom));
        Assert.Equal(2, rows.Max(r => r.Width));
        var feature = rows.Single(r => r.Commit.Subject == "on feature");
        Assert.Equal(1, feature.Lane);                                       // its own lane…
        Assert.Contains(new GraphSegment(GraphSegmentKind.NodeToBottom, 1, 0, rows[0].Color), feature.Segments); // …back into main
        var root = rows.Single(r => r.Commit.Hash == first);
        Assert.Equal((0, 1), (root.Lane, root.Width));
        Assert.DoesNotContain(root.Segments, s => s.Kind == GraphSegmentKind.NodeToBottom);

        // Stash and pop.
        repo.File("a.txt", "dirty\n");
        await client.StashPushAsync("wip");
        Assert.Empty((await client.StatusAsync()).Changes);
        var stash = Assert.Single(await client.StashesAsync());
        Assert.Contains("wip", stash.Message);
        Assert.Equal(0, stash.Index);
        await client.StashPopAsync(stash);
        Assert.Equal("dirty\n", File.ReadAllText(Path.Combine(repo.Root, "a.txt")));

        // Hard reset to the first commit; deleting a merged branch.
        await client.ResetAsync(ResetMode.Hard, first);
        Assert.Equal(first, (await client.StatusAsync()).HeadCommit);
        Assert.False(File.Exists(Path.Combine(repo.Root, "m.txt")));
        await Assert.ThrowsAsync<GitException>(() => client.DeleteBranchAsync("feature", force: false)); // not merged any more
        await client.DeleteBranchAsync("feature", force: true);
        Assert.DoesNotContain(await client.RefsAsync(), r => r.Name == "feature");
    }

    [Fact]
    public async Task A_merge_conflict_is_reported_and_can_be_aborted()
    {
        using var repo = new GitRepo();
        repo.Commit("base", ("a.txt", "base\n"));
        repo.Git("checkout", "-q", "-b", "other");
        repo.Commit("other", ("a.txt", "other\n"));
        repo.Git("checkout", "-q", "main");
        repo.Commit("main", ("a.txt", "main\n"));
        var client = (await GitClient.OpenAsync(repo.Root))!;

        await Assert.ThrowsAsync<GitException>(() => client.MergeAsync("other"));
        var status = await client.StatusAsync();
        Assert.Equal(GitOperation.Merge, status.Operation);
        var conflict = Assert.Single(status.Changes);
        Assert.True(conflict.IsConflict);
        Assert.Equal('C', conflict.Letter);

        await client.AbortAsync(GitOperation.Merge);
        status = await client.StatusAsync();
        Assert.Equal(GitOperation.None, status.Operation);
        Assert.Empty(status.Changes);
    }

    [Fact]
    public async Task Push_and_pull_with_a_local_remote()
    {
        using var remote = new GitRepo();
        remote.Commit("init", ("r.txt", "r\n"));
        remote.Git("config", "receive.denyCurrentBranch", "updateInstead");
        var cloneDir = Path.Combine(Directory.CreateTempSubdirectory("tugaedit-clone").FullName, "c");
        remote.Git("clone", "-q", remote.Root, cloneDir);
        using var clone = new GitRepo(cloneDir);
        var client = (await GitClient.OpenAsync(cloneDir))!;

        clone.Commit("from clone", ("c.txt", "c\n"));
        var status = await client.StatusAsync();
        Assert.Equal(("origin/main", 1, 0), (status.Upstream, status.Ahead, status.Behind));
        await client.PushAsync(status);
        Assert.True(File.Exists(Path.Combine(remote.Root, "c.txt")));

        // A new branch is pushed with an upstream.
        await client.CreateBranchAsync("topic", null, checkout: true);
        await client.PushAsync(await client.StatusAsync());
        Assert.Equal("origin/topic", (await client.StatusAsync()).Upstream);

        await client.CheckoutAsync("main");
        remote.Commit("from remote", ("r2.txt", "r2\n"));
        await client.FetchAsync();
        Assert.Equal(1, (await client.StatusAsync()).Behind);
        await client.PullAsync();
        Assert.True(File.Exists(Path.Combine(cloneDir, "r2.txt")));
    }
}
