using System.Text;
using System.Text.Json.Nodes;

namespace TugaEdit.Core.Lsp;

/// <summary>Zero-based line and character (UTF-16 code units, like .NET strings).</summary>
public readonly record struct LspPosition(int Line, int Character)
{
    public JsonObject ToJson() => new() { ["line"] = Line, ["character"] = Character };

    public static LspPosition From(JsonNode? node) =>
        new((int?)node?["line"] ?? 0, (int?)node?["character"] ?? 0);

    public static bool operator <(LspPosition a, LspPosition b) => a.Line < b.Line || a.Line == b.Line && a.Character < b.Character;
    public static bool operator >(LspPosition a, LspPosition b) => b < a;
    public static bool operator <=(LspPosition a, LspPosition b) => !(b < a);
    public static bool operator >=(LspPosition a, LspPosition b) => !(a < b);
}

public readonly record struct LspRange(LspPosition Start, LspPosition End)
{
    public JsonObject ToJson() => new() { ["start"] = Start.ToJson(), ["end"] = End.ToJson() };

    public static LspRange From(JsonNode? node) => new(LspPosition.From(node?["start"]), LspPosition.From(node?["end"]));

    public bool Intersects(LspRange other) => Start <= other.End && other.Start <= End;
}

/// <summary>A place in a file (definition, reference).</summary>
public sealed record LspLocation(string Path, LspRange Range);

public enum LspSeverity
{
    Error = 1,
    Warning = 2,
    Information = 3,
    Hint = 4,
}

/// <summary>An error / warning from a server. <see cref="Raw"/> is sent back when asking for quick fixes.</summary>
public sealed record LspDiagnostic(LspRange Range, LspSeverity Severity, string Message, string? Source, string? Code, JsonNode? Raw)
{
    public static LspDiagnostic From(JsonNode node)
    {
        var code = node["code"];
        return new LspDiagnostic(
            LspRange.From(node["range"]),
            (LspSeverity)Math.Clamp((int?)node["severity"] ?? 1, 1, 4),
            (string?)node["message"] ?? "",
            (string?)node["source"],
            code is null ? null : code.GetValueKind() == System.Text.Json.JsonValueKind.String ? (string?)code : code.ToJsonString(),
            node.DeepClone());
    }
}

public sealed record LspTextEdit(LspRange Range, string NewText)
{
    public static LspTextEdit From(JsonNode node) => new(LspRange.From(node["range"]), (string?)node["newText"] ?? "");
}

/// <summary>Text edits per file (paths, not URIs). File creations / renames / deletions are counted, not applied.</summary>
public sealed class LspWorkspaceEdit
{
    public Dictionary<string, List<LspTextEdit>> Changes { get; } = new(StringComparer.Ordinal);

    public int UnsupportedOperations { get; private set; }

    public bool IsEmpty => Changes.Count == 0;

    public static LspWorkspaceEdit From(JsonNode? node)
    {
        var edit = new LspWorkspaceEdit();
        if (node is null) return edit;
        if (node["documentChanges"] is JsonArray changes)
        {
            foreach (var change in changes.OfType<JsonNode>())
            {
                if (change["kind"] is not null)
                {
                    edit.UnsupportedOperations++;
                    continue;
                }
                var uri = (string?)change["textDocument"]?["uri"];
                if (uri is null) continue;
                edit.Add(LspUri.ToPath(uri), change["edits"] as JsonArray);
            }
        }
        else if (node["changes"] is JsonObject map)
        {
            foreach (var (uri, edits) in map) edit.Add(LspUri.ToPath(uri), edits as JsonArray);
        }
        return edit;
    }

    private void Add(string path, JsonArray? edits)
    {
        if (edits is null) return;
        if (!Changes.TryGetValue(path, out var list)) Changes[path] = list = [];
        list.AddRange(edits.OfType<JsonNode>().Select(LspTextEdit.From));
    }
}

/// <summary>An entry of the quick-fix menu: a code action (edit and/or command) or a bare command.</summary>
public sealed record LspCodeAction(string Title, string? Kind, bool IsPreferred, string? DisabledReason, JsonNode Raw)
{
    public LspWorkspaceEdit? Edit => Raw["edit"] is { } edit ? LspWorkspaceEdit.From(edit) : null;

    /// <summary>Command to run after the edit (or the action itself when it is a bare command).</summary>
    public JsonNode? Command => Raw["command"] switch
    {
        JsonObject command => command, // a code action's command
        JsonValue => Raw,              // a bare Command { title, command, arguments }
        _ => null,
    };

    public static LspCodeAction From(JsonNode node) => new(
        (string?)node["title"] ?? "?",
        (string?)node["kind"],
        (bool?)node["isPreferred"] ?? false,
        (string?)node["disabled"]?["reason"],
        node.DeepClone());
}

/// <summary>file:// URIs ⇄ paths.</summary>
public static class LspUri
{
    public static string FromPath(string path) => new Uri(Path.GetFullPath(path)).AbsoluteUri;

    public static string ToPath(string uri)
    {
        if (!Uri.TryCreate(uri, UriKind.Absolute, out var parsed) || !parsed.IsFile) return uri;
        var path = parsed.LocalPath;
        return OperatingSystem.IsWindows() && path.Length > 1 && path[1] == ':' ? char.ToUpperInvariant(path[0]) + path[1..] : path;
    }
}

/// <summary>Positions and edits on plain text (the app uses the editor's document, tests use these).</summary>
public static class LspText
{
    public static int ToOffset(string text, LspPosition position)
    {
        var offset = 0;
        for (var line = 0; line < position.Line; line++)
        {
            var next = text.IndexOf('\n', offset);
            if (next < 0) return text.Length;
            offset = next + 1;
        }
        var end = text.IndexOf('\n', offset);
        if (end < 0) end = text.Length;
        if (end > offset && text[end - 1] == '\r') end--;
        return Math.Min(offset + Math.Max(0, position.Character), end);
    }

    public static LspPosition ToPosition(string text, int offset)
    {
        offset = Math.Clamp(offset, 0, text.Length);
        var line = 0;
        var lineStart = 0;
        for (var i = 0; i < offset; i++)
        {
            if (text[i] != '\n') continue;
            line++;
            lineStart = i + 1;
        }
        return new LspPosition(line, offset - lineStart);
    }

    /// <summary>Applies edits (all relative to the original text) from the last to the first.</summary>
    public static string Apply(string text, IEnumerable<LspTextEdit> edits)
    {
        var ordered = edits
            .Select(e => (Start: ToOffset(text, e.Range.Start), End: ToOffset(text, e.Range.End), e.NewText))
            .OrderByDescending(e => e.Start).ThenByDescending(e => e.End)
            .ToList();
        var builder = new StringBuilder(text);
        foreach (var (start, end, newText) in ordered)
        {
            builder.Remove(start, Math.Max(0, end - start));
            builder.Insert(start, newText);
        }
        return builder.ToString();
    }

    /// <summary>Hover / documentation contents (MarkupContent, MarkedString or a list of them) as readable text.</summary>
    public static string? HoverText(JsonNode? contents)
    {
        var parts = new List<string>();
        void Add(JsonNode? node)
        {
            switch (node)
            {
                case null:
                    return;
                case JsonArray array:
                    foreach (var item in array) Add(item);
                    return;
                case JsonValue value when value.TryGetValue<string>(out var s):
                    parts.Add(s);
                    return;
                case JsonObject obj when obj["value"] is { } v:
                    parts.Add(obj["language"] is not null ? "```\n" + (string?)v + "\n```" : (string?)v ?? "");
                    return;
            }
        }
        Add(contents);
        var text = string.Join("\n\n", parts.Where(p => !string.IsNullOrWhiteSpace(p))).Trim();
        return text.Length == 0 ? null : PlainMarkdown(text);
    }

    /// <summary>Just enough Markdown removed to read well in a tooltip: fences, links, bold, inline code, escapes.</summary>
    public static string PlainMarkdown(string markdown)
    {
        var lines = markdown.Replace("\r\n", "\n").Split('\n')
            .Where(l => !l.TrimStart().StartsWith("```", StringComparison.Ordinal))
            .Select(l => System.Text.RegularExpressions.Regex.Replace(l, @"\[([^\]]+)\]\([^)]+\)", "$1"))
            .Select(l => System.Text.RegularExpressions.Regex.Replace(l, @"(?<!\\)(\*\*|__)(.+?)(?<!\\)\1", "$2"))
            .Select(l => System.Text.RegularExpressions.Regex.Replace(l, @"(?<!\\)`([^`]+)`", "$1"))
            .Select(l => System.Text.RegularExpressions.Regex.Replace(l, @"\\([\\`*_{}\[\]()#+\-.!<>])", "$1"));
        var text = string.Join('\n', lines).Trim();
        while (text.Contains("\n\n\n", StringComparison.Ordinal)) text = text.Replace("\n\n\n", "\n\n");
        return text;
    }
}
