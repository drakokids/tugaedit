namespace TugaEdit.Core.Git;

/// <summary>Where a line of the graph starts and ends within a row (lanes are columns).</summary>
public enum GraphSegmentKind
{
    /// <summary>From the top of the row (lane From) to the bottom (lane To): a branch passing by.</summary>
    Through,
    /// <summary>From the top (lane From) into the commit's dot (lane To).</summary>
    TopToNode,
    /// <summary>From the commit's dot (lane From) down to a parent's lane (lane To).</summary>
    NodeToBottom,
}

public readonly record struct GraphSegment(GraphSegmentKind Kind, int From, int To, int Color);

/// <summary>One row of the history graph: the commit's dot and the lines around it.</summary>
public sealed record GraphRow(GitCommit Commit, int Lane, int Color, IReadOnlyList<GraphSegment> Segments, int Width);

/// <summary>
/// Lays out commits (newest first, parents after children — <c>git log --date-order</c>) in lanes, as
/// gitk / git log --graph do: each lane waits for a commit; a commit takes its lane over to its first
/// parent and opens lanes for the other parents (merges).
/// </summary>
public sealed class GitGraph
{
    private readonly List<string?> _lanes = [];
    private readonly List<int> _colors = [];
    private int _nextColor;

    /// <summary>Lays out the next page of commits (continues the lanes of the previous ones).</summary>
    public IReadOnlyList<GraphRow> Add(IEnumerable<GitCommit> commits) => commits.Select(Add).ToList();

    public static IReadOnlyList<GraphRow> Build(IEnumerable<GitCommit> commits) => new GitGraph().Add(commits);

    private GraphRow Add(GitCommit commit)
    {
        var lane = _lanes.IndexOf(commit.Hash);
        var cameFromAbove = lane >= 0;
        if (lane < 0)
        {
            lane = FreeLane();
            _lanes[lane] = commit.Hash;
            _colors[lane] = _nextColor++;
        }
        var color = _colors[lane];

        var before = _lanes.ToList();
        var beforeColors = _colors.ToList();

        // Other lanes waiting for this commit end here (branches merging into it from above).
        for (var i = 0; i < _lanes.Count; i++)
            if (i != lane && _lanes[i] == commit.Hash) _lanes[i] = null;

        if (commit.Parents.Count == 0)
        {
            _lanes[lane] = null;
        }
        else
        {
            _lanes[lane] = commit.Parents[0];
            if (_lanes.IndexOf(commit.Parents[0]) is var existing && existing != lane && existing >= 0)
                _lanes[lane] = null; // first parent already has a lane: join it
            foreach (var parent in commit.Parents.Skip(1))
            {
                if (_lanes.Contains(parent)) continue;
                var free = FreeLane(exclude: lane);
                _lanes[free] = parent;
                _colors[free] = _nextColor++;
            }
        }

        var segments = new List<GraphSegment>();
        for (var i = 0; i < before.Count; i++)
        {
            if (before[i] is not { } hash) continue;
            if (hash == commit.Hash)
            {
                if (i != lane || cameFromAbove) segments.Add(new GraphSegment(GraphSegmentKind.TopToNode, i, lane, beforeColors[i]));
            }
            else if (_lanes.IndexOf(hash) is var to and >= 0)
            {
                segments.Add(new GraphSegment(GraphSegmentKind.Through, i, to, beforeColors[i]));
            }
        }
        foreach (var parent in commit.Parents.Distinct())
            if (_lanes.IndexOf(parent) is var to and >= 0)
                segments.Add(new GraphSegment(GraphSegmentKind.NodeToBottom, lane, to, _colors[to]));

        while (_lanes.Count > 0 && _lanes[^1] is null)
        {
            _lanes.RemoveAt(_lanes.Count - 1);
            _colors.RemoveAt(_colors.Count - 1);
        }

        var width = Math.Max(before.Count, Math.Max(_lanes.Count, lane + 1));
        return new GraphRow(commit, lane, color, segments, width);
    }

    private int FreeLane(int exclude = -1)
    {
        for (var i = 0; i < _lanes.Count; i++)
            if (i != exclude && _lanes[i] is null) return i;
        _lanes.Add(null);
        _colors.Add(0);
        return _lanes.Count - 1;
    }
}
