using System.Globalization;

namespace TugaEdit.Core.Text;

/// <summary>
/// Edit-menu operations on a block of lines (without their line endings). Pure functions: the editor
/// takes the selected lines (or the whole file), applies one and puts the result back as one undo step.
/// </summary>
public static class TextOperations
{
    public static bool IsBlank(string line) => string.IsNullOrWhiteSpace(line);

    public static List<string> RemoveEmptyLines(IEnumerable<string> lines) => lines.Where(l => !IsBlank(l)).ToList();

    public static List<string> TrimTrailingWhitespace(IEnumerable<string> lines) => lines.Select(l => l.TrimEnd()).ToList();

    /// <summary>Alphabetical, ignoring case and following the user's culture (accents sort naturally).</summary>
    public static List<string> SortLines(IEnumerable<string> lines, bool descending = false)
    {
        var comparer = StringComparer.Create(CultureInfo.CurrentCulture, ignoreCase: true);
        var sorted = lines.OrderBy(l => l, comparer).ThenBy(l => l, StringComparer.Ordinal); // stable for case variants
        return (descending ? sorted.Reverse() : sorted).ToList();
    }

    /// <summary>Keeps the first occurrence of each line.</summary>
    public static List<string> RemoveDuplicateLines(IEnumerable<string> lines)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        return lines.Where(seen.Add).ToList();
    }

    /// <summary>One line: the first keeps its indentation, the others are trimmed, joined by a space.</summary>
    public static string JoinLines(IReadOnlyList<string> lines)
    {
        if (lines.Count == 0) return "";
        var parts = new List<string> { lines[0].TrimEnd() };
        parts.AddRange(lines.Skip(1).Select(l => l.Trim()).Where(l => l.Length > 0));
        return string.Join(" ", parts);
    }

    public static string ToUpper(string text) => text.ToUpper(CultureInfo.CurrentCulture);
    public static string ToLower(string text) => text.ToLower(CultureInfo.CurrentCulture);

    /// <summary>"hello WORLD" → "Hello World".</summary>
    public static string ToTitleCase(string text) =>
        CultureInfo.CurrentCulture.TextInfo.ToTitleCase(text.ToLower(CultureInfo.CurrentCulture));

    // ---- indentation

    private static int LeadingWhitespace(string line)
    {
        var i = 0;
        while (i < line.Length && line[i] is ' ' or '\t') i++;
        return i;
    }

    /// <summary>Adds one indent unit to every non-blank line.</summary>
    public static List<string> Indent(IEnumerable<string> lines, string unit) =>
        lines.Select(l => IsBlank(l) ? l : unit + l).ToList();

    /// <summary>Removes one indent unit (a tab, or up to <paramref name="size"/> spaces) from every line.</summary>
    public static List<string> Outdent(IEnumerable<string> lines, int size) =>
        lines.Select(l =>
        {
            if (l.StartsWith('\t')) return l[1..];
            var n = 0;
            while (n < size && n < l.Length && l[n] == ' ') n++;
            return l[n..];
        }).ToList();

    // ---- comments

    /// <summary>
    /// Comments the lines out, or back in when they are all commented already. Uses the line comment
    /// ("//", "#", "--") when the language has one, otherwise wraps the block ("&lt;!-- … --&gt;", "/* … */").
    /// </summary>
    public static List<string> ToggleComment(IReadOnlyList<string> lines, string? lineComment, (string Open, string Close)? blockComment)
    {
        var result = lines.ToList();
        var content = result.Select((l, i) => (Line: l, Index: i)).Where(x => !IsBlank(x.Line)).ToList();
        if (content.Count == 0) return result;

        if (!string.IsNullOrEmpty(lineComment))
        {
            var allCommented = content.All(x => x.Line.AsSpan(LeadingWhitespace(x.Line)).StartsWith(lineComment));
            if (allCommented)
            {
                foreach (var (line, i) in content)
                {
                    var at = LeadingWhitespace(line);
                    var after = at + lineComment.Length;
                    if (after < line.Length && line[after] == ' ') after++;
                    result[i] = line[..at] + line[after..];
                }
            }
            else
            {
                var column = content.Min(x => LeadingWhitespace(x.Line)); // aligned at the outermost indent
                foreach (var (line, i) in content)
                    result[i] = line[..column] + lineComment + " " + line[column..];
            }
            return result;
        }

        if (blockComment is { } block)
        {
            var (first, firstIndex) = content[0];
            var (last, lastIndex) = content[^1];
            var firstAt = LeadingWhitespace(first);
            var trimmedLast = last.TrimEnd();
            if (first.AsSpan(firstAt).StartsWith(block.Open) && trimmedLast.EndsWith(block.Close))
            {
                // Unwrap (also removes the padding space we add when wrapping).
                var lastText = trimmedLast[..^block.Close.Length];
                if (lastText.EndsWith(' ')) lastText = lastText[..^1];
                result[lastIndex] = lastText;
                var line = result[firstIndex];
                var after = firstAt + block.Open.Length;
                if (after < line.Length && line[after] == ' ') after++;
                result[firstIndex] = line[..firstAt] + line[after..];
            }
            else
            {
                result[firstIndex] = first[..firstAt] + block.Open + " " + first[firstAt..];
                result[lastIndex] = result[lastIndex].TrimEnd() + " " + block.Close;
            }
        }
        return result;
    }

    // ---- statistics (editor footer)

    /// <summary>Lines, characters (without line endings) and blank lines of a text.</summary>
    public static (int Lines, int Characters, int EmptyLines) Count(string text)
    {
        int lines = 1, chars = 0, empty = 0;
        var blank = true;
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (c is '\n' or '\r')
            {
                if (c == '\r' && i + 1 < text.Length && text[i + 1] == '\n') i++;
                if (blank) empty++;
                lines++;
                blank = true;
                continue;
            }
            chars++;
            if (!char.IsWhiteSpace(c)) blank = false;
        }
        if (blank) empty++;
        return (lines, chars, empty);
    }
}
