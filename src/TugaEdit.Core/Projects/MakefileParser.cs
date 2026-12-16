using System.Text.RegularExpressions;

namespace TugaEdit.Core.Projects;

/// <summary>A target of a Makefile; <see cref="Description"/> comes from a <c>## comment</c>.</summary>
public sealed record MakeTarget(string Name, string? Description, string File);

/// <summary>A group of targets in the Make menu (by file, then by prefix: build-*, test-*, …).</summary>
public sealed record MakeGroup(string Title, IReadOnlyList<MakeTarget> Targets);

/// <summary>Finds the targets of a project's Makefiles for the Make menu.</summary>
public static partial class MakefileParser
{
    /// <summary>Makefile names in the project folder, in the order make itself looks for them, plus *.mk.</summary>
    public static IReadOnlyList<string> FindMakefiles(string root)
    {
        var result = new List<string>();
        foreach (var name in new[] { "GNUmakefile", "makefile", "Makefile" })
        {
            var path = Path.Combine(root, name);
            // On case-insensitive disks "makefile" and "Makefile" are the same file.
            if (File.Exists(path) && !result.Any(r => string.Equals(r, path, StringComparison.OrdinalIgnoreCase)))
                result.Add(ActualName(root, name) ?? path);
        }
        try
        {
            result.AddRange(Directory.GetFiles(root, "*.mk").Order(StringComparer.OrdinalIgnoreCase));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return result;
    }

    private static string? ActualName(string root, string name) =>
        Directory.EnumerateFiles(root).FirstOrDefault(f => string.Equals(Path.GetFileName(f), name, StringComparison.OrdinalIgnoreCase));

    // "name another: deps ## description" at the start of a line. Not "x := y", "x ?= y", "x::= y".
    [GeneratedRegex(@"^(?<names>[^\s:#=][^:#=]*?)\s*::?(?![:=])(?<rest>.*)$")]
    private static partial Regex RuleLine();

    [GeneratedRegex(@"##\s*(?<desc>.+)$")]
    private static partial Regex DocComment();

    public static List<MakeTarget> Parse(string text, string file)
    {
        var targets = new List<MakeTarget>();
        var seen = new HashSet<string>();
        string? pendingDoc = null;

        foreach (var raw in text.Split('\n'))
        {
            var line = raw.TrimEnd('\r');
            if (line.StartsWith("##"))
            {
                pendingDoc = line.TrimStart('#').Trim();     // "## Builds the app" above a target
                continue;
            }
            if (line.Length == 0) { pendingDoc = null; continue; }
            if (char.IsWhiteSpace(line[0]) || line[0] == '#') continue;   // recipe line or plain comment

            var match = RuleLine().Match(line);
            if (!match.Success) { pendingDoc = null; continue; }

            var rest = match.Groups["rest"].Value;
            var doc = DocComment().Match(rest) is { Success: true } d ? d.Groups["desc"].Value.Trim() : pendingDoc;
            pendingDoc = null;

            foreach (var name in match.Groups["names"].Value.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                // Special (.PHONY), pattern (%.o) and computed ($(BIN)) targets can't be run by name.
                if (name.StartsWith('.') || name.Contains('%') || name.Contains('$') || name.Contains('/')) continue;
                if (seen.Add(name)) targets.Add(new MakeTarget(name, doc, file));
            }
        }
        return targets;
    }

    /// <summary>
    /// Menu groups: one per Makefile (when there are several); inside, targets sharing a prefix
    /// (up to the first '-', '_' or ':') with at least two members get their own group, e.g. "docker-*".
    /// </summary>
    public static List<MakeGroup> Group(IReadOnlyList<MakeTarget> targets, out List<MakeTarget> ungrouped)
    {
        ungrouped = [];
        var groups = new List<MakeGroup>();
        foreach (var byPrefix in targets.GroupBy(Prefix))
        {
            var list = byPrefix.ToList();
            if (byPrefix.Key is { } prefix && list.Count >= 2) groups.Add(new MakeGroup(prefix + "*", list));
            else ungrouped.AddRange(list);
        }
        return groups;
    }

    private static string? Prefix(MakeTarget target)
    {
        var name = target.Name;
        var cut = name.IndexOfAny(['-', '_', ':']);
        return cut > 0 && cut < name.Length - 1 ? name[..(cut + 1)] : null;
    }

    /// <summary>All targets of the project's Makefiles, in file order.</summary>
    public static List<MakeTarget> Scan(string root)
    {
        var all = new List<MakeTarget>();
        foreach (var file in FindMakefiles(root))
        {
            try { all.AddRange(Parse(File.ReadAllText(file), file)); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        return all;
    }
}
