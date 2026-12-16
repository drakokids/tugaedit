using System.Text.RegularExpressions;

namespace TugaEdit.Core.Text;

public sealed record SearchOptions(string Pattern, bool MatchCase = false, bool WholeWord = false, bool UseRegex = false)
{
    /// <summary>The search as a regex; throws <see cref="ArgumentException"/> for an invalid one.</summary>
    public Regex ToRegex()
    {
        var pattern = UseRegex ? Pattern : Regex.Escape(Pattern);
        if (WholeWord) pattern = $@"\b(?:{pattern})\b";
        var options = RegexOptions.Multiline | RegexOptions.CultureInvariant;
        if (!MatchCase) options |= RegexOptions.IgnoreCase;
        return new Regex(pattern, options, TimeSpan.FromSeconds(2));
    }
}

/// <summary>One match: 1-based line and column, and the line's text for the results list.</summary>
public sealed record SearchMatch(string Path, int Line, int Column, int Length, string LineText);

/// <summary>Find / replace in the files of a project folder (Edit > Find in files).</summary>
public static class ProjectSearch
{
    /// <summary>Folders never searched: version control, dependencies, build output, IDE state.</summary>
    public static readonly HashSet<string> SkippedFolders = new(StringComparer.OrdinalIgnoreCase)
    {
        ".git", ".hg", ".svn", "node_modules", "bin", "obj", ".idea", ".vs", ".vscode", "dist", "build",
        ".next", ".nuxt", "__pycache__", ".venv", "venv", ".gradle", "target", ".dart_tool",
    };

    public const int MaxMatches = 5000;
    public const long MaxFileBytes = 5 * 1024 * 1024;

    /// <summary>Text files under <paramref name="root"/>, skipping <see cref="SkippedFolders"/>.</summary>
    public static IEnumerable<string> Files(string root, Func<string, bool> isText, CancellationToken cancel = default)
    {
        var pending = new Stack<string>();
        pending.Push(root);
        while (pending.Count > 0)
        {
            cancel.ThrowIfCancellationRequested();
            var dir = pending.Pop();
            string[] files, dirs;
            try
            {
                files = Directory.GetFiles(dir);
                dirs = Directory.GetDirectories(dir);
            }
            catch (Exception e) when (e is UnauthorizedAccessException or IOException)
            {
                continue;
            }
            foreach (var sub in dirs.OrderDescending(StringComparer.OrdinalIgnoreCase))
                if (!SkippedFolders.Contains(Path.GetFileName(sub))) pending.Push(sub);
            foreach (var file in files.Order(StringComparer.OrdinalIgnoreCase))
            {
                long length;
                try { length = new FileInfo(file).Length; }
                catch (IOException) { continue; }
                if (length <= MaxFileBytes && isText(file)) yield return file;
            }
        }
    }

    /// <summary>Matches in one text. Lines are split on any line ending.</summary>
    public static IEnumerable<SearchMatch> Find(string path, string text, Regex regex)
    {
        var lineStarts = new List<int> { 0 };
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] == '\r' && i + 1 < text.Length && text[i + 1] == '\n') i++;
            if (text[i] is '\n' or '\r') lineStarts.Add(i + 1);
        }

        foreach (Match match in regex.Matches(text))
        {
            if (match.Length == 0) continue;
            var lineIndex = lineStarts.BinarySearch(match.Index);
            if (lineIndex < 0) lineIndex = ~lineIndex - 1;
            var start = lineStarts[lineIndex];
            var end = lineIndex + 1 < lineStarts.Count ? lineStarts[lineIndex + 1] : text.Length;
            var lineText = text[start..end].TrimEnd('\r', '\n');
            yield return new SearchMatch(path, lineIndex + 1, match.Index - start + 1, match.Length,
                lineText.Length > 300 ? lineText[..300] : lineText);
        }
    }

    /// <summary>
    /// Searches the files. <paramref name="readText"/> returns the text to search (an open tab's unsaved
    /// text, or the file on disk). Stops after <see cref="MaxMatches"/>.
    /// </summary>
    public static List<SearchMatch> Search(string root, SearchOptions options, Func<string, bool> isText,
        Func<string, string?> readText, CancellationToken cancel = default)
    {
        var regex = options.ToRegex();
        var results = new List<SearchMatch>();
        foreach (var file in Files(root, isText, cancel))
        {
            string? text;
            try { text = readText(file); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { continue; }
            if (text is null) continue;
            try
            {
                foreach (var match in Find(file, text, regex))
                {
                    results.Add(match);
                    if (results.Count >= MaxMatches) return results;
                }
            }
            catch (RegexMatchTimeoutException) { }
        }
        return results;
    }

    /// <summary>The text with every match replaced (regex replacements support $1 groups).</summary>
    public static string Replace(string text, SearchOptions options, string replacement) =>
        options.ToRegex().Replace(text, options.UseRegex ? replacement : replacement.Replace("$", "$$"));
}
