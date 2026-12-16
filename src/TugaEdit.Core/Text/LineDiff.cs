namespace TugaEdit.Core.Text;

/// <summary>
/// A changed region: lines [OldStart, OldStart+OldCount) of the old text became
/// [NewStart, NewStart+NewCount) of the new one (0-based). A count of 0 is a pure insert/delete.
/// </summary>
public readonly record struct DiffBlock(int OldStart, int OldCount, int NewStart, int NewCount)
{
    public bool IsInsert => OldCount == 0;
    public bool IsDelete => NewCount == 0;
}

/// <summary>Line diff (Myers' O(ND) algorithm), used by the side-by-side compare view.</summary>
public static class LineDiff
{
    /// <summary>Above this many differences the whole range is reported as one change (keeps huge diffs fast).</summary>
    public const int MaxEditDistance = 4000;

    public static string[] SplitLines(string text)
    {
        if (text.Length == 0) return [];
        var lines = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        return text.EndsWith('\n') || text.EndsWith('\r') ? lines[..^1] : lines;
    }

    public static IReadOnlyList<DiffBlock> Compute(string oldText, string newText) =>
        Compute(SplitLines(oldText), SplitLines(newText));

    public static IReadOnlyList<DiffBlock> Compute(IReadOnlyList<string> a, IReadOnlyList<string> b)
    {
        // Common prefix and suffix first: most edits are small and local.
        var start = 0;
        while (start < a.Count && start < b.Count && a[start] == b[start]) start++;
        var endA = a.Count;
        var endB = b.Count;
        while (endA > start && endB > start && a[endA - 1] == b[endB - 1]) { endA--; endB--; }
        if (start == endA && start == endB) return [];
        if (start == endA || start == endB) return [new DiffBlock(start, endA - start, start, endB - start)];

        // Lines as numbers: compare ints, not strings.
        var ids = new Dictionary<string, int>();
        int Id(string s) => ids.TryGetValue(s, out var id) ? id : ids[s] = ids.Count;
        var x = new int[endA - start];
        var y = new int[endB - start];
        for (var i = 0; i < x.Length; i++) x[i] = Id(a[start + i]);
        for (var i = 0; i < y.Length; i++) y[i] = Id(b[start + i]);

        var matches = Myers(x, y);
        if (matches is null) return [new DiffBlock(start, x.Length, start, y.Length)];

        var blocks = new List<DiffBlock>();
        int ai = 0, bi = 0;
        foreach (var (ma, mb) in matches.Append((x.Length, y.Length)))
        {
            if (ma > ai || mb > bi) blocks.Add(new DiffBlock(start + ai, ma - ai, start + bi, mb - bi));
            ai = ma + 1;
            bi = mb + 1;
        }
        return blocks;
    }

    /// <summary>Pairs of equal positions (in order), or null when the edit distance is too large.</summary>
    private static List<(int A, int B)>? Myers(int[] a, int[] b)
    {
        int n = a.Length, m = b.Length, max = n + m;
        var offset = max + 1;
        var v = new int[2 * max + 3];
        var trace = new List<int[]>();
        var limit = Math.Min(max, MaxEditDistance);

        for (var d = 0; d <= limit; d++)
        {
            trace.Add((int[])v.Clone());
            for (var k = -d; k <= d; k += 2)
            {
                var xPos = k == -d || (k != d && v[offset + k - 1] < v[offset + k + 1])
                    ? v[offset + k + 1]
                    : v[offset + k - 1] + 1;
                var yPos = xPos - k;
                while (xPos < n && yPos < m && a[xPos] == b[yPos]) { xPos++; yPos++; }
                v[offset + k] = xPos;
                if (xPos >= n && yPos >= m) return Backtrack(trace, a.Length, b.Length, offset, d);
            }
        }
        return null;
    }

    private static List<(int, int)> Backtrack(List<int[]> trace, int n, int m, int offset, int dEnd)
    {
        var result = new List<(int, int)>();
        int x = n, y = m;
        for (var d = dEnd; d > 0; d--)
        {
            var v = trace[d];
            var k = x - y;
            var prevK = k == -d || (k != d && v[offset + k - 1] < v[offset + k + 1]) ? k + 1 : k - 1;
            var prevX = v[offset + prevK];
            var prevY = prevX - prevK;
            while (x > prevX && y > prevY) result.Add((--x, --y));
            x = prevX;
            y = prevY;
        }
        while (x > 0 && y > 0) result.Add((--x, --y));
        result.Reverse();
        return result;
    }
}
