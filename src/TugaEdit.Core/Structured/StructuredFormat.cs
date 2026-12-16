using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace TugaEdit.Core.Structured;

/// <summary>
/// A document format the tree editor understands. Every change is a function text → text that touches only
/// the node's own characters (and what separates it from its neighbours), so the rest of the file stays as
/// it was written. The app turns the result into one replacement in the editor (one undo step).
/// </summary>
public abstract partial class StructuredFormat
{
    public abstract string Name { get; }

    public abstract StructuredDocument Parse(string text);

    /// <summary>JSON / YAML / XML by file name; null when the tree editor doesn't handle it.</summary>
    public static StructuredFormat? For(string? path)
    {
        if (path is null) return null;
        var ext = System.IO.Path.GetExtension(path).ToLowerInvariant();
        var name = System.IO.Path.GetFileName(path).ToLowerInvariant();
        return ext switch
        {
            ".json" or ".jsonc" or ".webmanifest" or ".har" or ".geojson" => Json,
            ".yaml" or ".yml" => Yaml,
            ".xml" or ".xsd" or ".xsl" or ".xslt" or ".svg" or ".csproj" or ".fsproj" or ".vbproj" or ".props" or ".targets"
                or ".xaml" or ".axaml" or ".plist" or ".config" or ".resx" or ".nuspec" or ".xhtml" or ".rss" or ".atom" or ".wsdl" => Xml,
            _ => name is ".babelrc" or ".eslintrc" or "composer.lock" ? Json : null,
        };
    }

    public static readonly StructuredFormat Json = new JsonStructure();
    public static readonly StructuredFormat Yaml = new YamlStructure();
    public static readonly StructuredFormat Xml = new XmlStructure();

    // ---------------------------------------------------------------- what can be done

    public virtual bool CanRename(StructuredNode node) => node.Key is not null && node.KeyStart >= 0;

    public virtual bool CanSetValue(StructuredNode node) => node.Kind != StructuredKind.Alias && node.ValueStart >= 0;

    public virtual bool CanDelete(StructuredNode node) => node.Parent is not null;

    /// <summary>Kinds of node that can be added inside <paramref name="parent"/> (empty: none).</summary>
    public abstract IReadOnlyList<StructuredKind> ChildKinds(StructuredNode parent);

    /// <summary>Types a value can be changed to (empty: the type can't change).</summary>
    public virtual IReadOnlyList<StructuredKind> ValueKinds(StructuredNode node) =>
        node.Kind is StructuredKind.Alias || node.Parent is null && !node.IsScalar
            ? []
            : [StructuredKind.String, StructuredKind.Number, StructuredKind.Boolean, StructuredKind.Null, StructuredKind.Object, StructuredKind.Array];

    /// <summary>Names must be unique among siblings (object members, attributes).</summary>
    public virtual bool HasUniqueKeys(StructuredNode parent, StructuredKind childKind) => parent.Kind == StructuredKind.Object;

    public virtual bool CanMove(StructuredNode node, StructuredNode newParent)
    {
        if (node.Parent is null || !newParent.IsContainer || ChildKinds(newParent).Count == 0) return false;
        var nodePath = node.Path;
        var parentPath = newParent.Path;
        if (parentPath.Count >= nodePath.Count && parentPath.Take(nodePath.Count).SequenceEqual(nodePath)) return false; // not into itself
        return node.Parent.Kind == newParent.Kind && node.Parent.IsFlow == newParent.IsFlow;
    }

    // ---------------------------------------------------------------- changes (text → text)

    /// <summary>Sets a value; <paramref name="kind"/> is its (possibly new) type. Throws <see cref="FormatException"/> for a bad number.</summary>
    public abstract string SetValue(string text, StructuredNode node, string value, StructuredKind kind);

    public abstract string Rename(string text, StructuredNode node, string key);

    public abstract string Delete(string text, StructuredNode node);

    /// <summary>The node as text, ready to insert elsewhere, and the column its first line was at.</summary>
    protected abstract (string Raw, int Column) Extract(string text, StructuredNode node);

    /// <summary>Inserts an entry (as given by <see cref="Extract"/> or <see cref="NewEntry"/>) as child number <paramref name="index"/>.</summary>
    protected abstract string InsertRaw(string text, StructuredNode parent, int index, string raw, int rawColumn, StructuredKind kind);

    /// <summary>Text of a new, empty-ish entry.</summary>
    protected abstract string NewEntry(string text, StructuredNode parent, string? key, StructuredKind kind);

    /// <summary>Adds a new child at <paramref name="index"/> (0..Children.Count).</summary>
    public string Insert(string text, StructuredNode parent, int index, string? key, StructuredKind kind) =>
        InsertRaw(text, parent, Math.Clamp(index, 0, parent.Children.Count), NewEntry(text, parent, key, kind), 0, kind);

    /// <summary>A copy right after the node (named "…_copy" where names must be unique).</summary>
    public string Duplicate(string text, StructuredNode node)
    {
        var parent = node.Parent ?? throw new InvalidOperationException("The root can't be duplicated.");
        var (raw, column) = Extract(text, node);
        var result = InsertRaw(text, parent, node.Index + 1, raw, column, node.Kind);
        if (node.Key is not null && HasUniqueKeys(parent, node.Kind))
        {
            var copy = Parse(result).Find([.. parent.Path, node.Index + 1]);
            if (copy is not null) result = Rename(result, copy, UniqueKey(copy.Parent!, node.Key + "_copy"));
        }
        return result;
    }

    /// <summary>
    /// Moves a node to child number <paramref name="index"/> of <paramref name="newParent"/> (indexes as they are
    /// before the move). Returns the text unchanged when it would end where it is.
    /// </summary>
    public string Move(string text, StructuredNode node, StructuredNode newParent, int index)
    {
        if (!CanMove(node, newParent)) throw new InvalidOperationException("This node can't go there.");
        var oldParent = node.Parent!;
        var oldIndex = node.Index;
        if (newParent.Path.SequenceEqual(oldParent.Path))
        {
            if (index == oldIndex || index == oldIndex + 1) return text;
            if (index > oldIndex) index--;
        }

        // The new parent's path, as it will be once the node is gone.
        var parentPath = newParent.Path.ToList();
        var oldPath = oldParent.Path;
        if (parentPath.Count > oldPath.Count && parentPath.Take(oldPath.Count).SequenceEqual(oldPath) && parentPath[oldPath.Count] > oldIndex)
            parentPath[oldPath.Count]--;

        var (raw, column) = Extract(text, node);
        var removed = Delete(text, node);
        var target = Parse(removed).Find(parentPath) ?? throw new InvalidOperationException("Target not found.");
        index = Math.Clamp(index, 0, target.Children.Count);
        var result = InsertRaw(removed, target, index, raw, column, node.Kind);

        if (node.Key is not null && HasUniqueKeys(target, node.Kind))
        {
            var moved = Parse(result).Find([.. parentPath, index]);
            var isAttribute = node.Kind == StructuredKind.Attribute;
            if (moved is not null && moved.Parent!.Children.Count(c => c.Key == node.Key && (c.Kind == StructuredKind.Attribute) == isAttribute) > 1)
                result = Rename(result, moved, UniqueKey(moved.Parent, node.Key + "_2"));
        }
        return result;
    }

    /// <summary><paramref name="wanted"/>, or wanted_2, wanted_3… — whatever no sibling uses yet.</summary>
    public static string UniqueKey(StructuredNode parent, string wanted)
    {
        var used = parent.Children.Select(c => c.Key).Where(k => k is not null).ToHashSet(StringComparer.Ordinal);
        if (!used.Contains(wanted)) return wanted;
        for (var i = 2; ; i++)
            if (!used.Contains($"{wanted}_{i}")) return $"{wanted}_{i}";
    }

    // ---------------------------------------------------------------- values

    public static bool IsValidNumber(string value) => NumberRegex().IsMatch(value.Trim());

    [GeneratedRegex(@"^-?(0|[1-9][0-9]*)(\.[0-9]+)?([eE][+-]?[0-9]+)?$")]
    private static partial Regex NumberRegex();

    protected static string NumberLiteral(string value)
    {
        var trimmed = value.Trim();
        if (IsValidNumber(trimmed)) return trimmed;
        // "1,5" or "+3" typed by a person: accept what parses as a number.
        if (double.TryParse(trimmed.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var d) && double.IsFinite(d))
            return d.ToString("R", CultureInfo.InvariantCulture);
        throw new FormatException($"Not a number: {value}");
    }

    protected static string BooleanLiteral(string value) =>
        value.Trim().ToLowerInvariant() is "true" or "1" or "yes" or "sim" or "on" ? "true" : "false";

    // ---------------------------------------------------------------- text helpers

    protected static string Replace(string text, int start, int end, string with) =>
        string.Concat(text.AsSpan(0, start), with, text.AsSpan(end));

    protected static string InsertAt(string text, int at, string what) => Replace(text, at, at, what);

    protected static int LineStart(string text, int pos)
    {
        while (pos > 0 && text[pos - 1] != '\n') pos--;
        return pos;
    }

    /// <summary>Position of the line break (\r\n or \n) of the line containing <paramref name="pos"/>, or the text's end.</summary>
    protected static int LineEnd(string text, int pos)
    {
        while (pos < text.Length && text[pos] != '\n') pos++;
        return pos > 0 && text[pos - 1] == '\r' ? pos - 1 : pos;
    }

    /// <summary>After the line break of the line containing <paramref name="pos"/>.</summary>
    protected static int NextLineStart(string text, int pos)
    {
        while (pos < text.Length && text[pos] != '\n') pos++;
        return Math.Min(text.Length, pos + 1);
    }

    protected static int Column(string text, int pos) => pos - LineStart(text, pos);

    /// <summary>Only blanks between the line start and <paramref name="pos"/>.</summary>
    protected static bool FirstOnLine(string text, int pos)
    {
        for (var i = LineStart(text, pos); i < pos; i++)
            if (text[i] is not (' ' or '\t')) return false;
        return true;
    }

    /// <summary>Only blanks (or nothing) from <paramref name="pos"/> to the line end.</summary>
    protected static bool LastOnLine(string text, int pos)
    {
        for (var i = pos; i < text.Length && text[i] != '\n'; i++)
            if (text[i] is not (' ' or '\t' or '\r')) return false;
        return true;
    }

    /// <summary>The blanks the line containing <paramref name="pos"/> starts with.</summary>
    protected static string IndentOf(string text, int pos)
    {
        var start = LineStart(text, pos);
        var end = start;
        while (end < text.Length && text[end] is ' ' or '\t') end++;
        return text[start..end];
    }

    /// <summary>Moves back over blanks and line breaks.</summary>
    protected static int TrimBack(string text, int pos)
    {
        while (pos > 0 && char.IsWhiteSpace(text[pos - 1])) pos--;
        return pos;
    }

    protected static string NewLine(string text) => text.Contains("\r\n") ? "\r\n" : "\n";

    /// <summary>The indentation step of the file ("\t", or N spaces: the smallest indentation used). Default two spaces.</summary>
    protected static string IndentUnit(string text)
    {
        var smallest = int.MaxValue;
        foreach (var line in text.Split('\n'))
        {
            if (line.StartsWith('\t')) return "\t";
            var spaces = line.Length - line.TrimStart(' ').Length;
            if (spaces > 0 && spaces < line.Length && line.TrimStart(' ') is not ("" or "\r") && spaces < smallest) smallest = spaces;
        }
        return new string(' ', smallest is > 0 and <= 8 ? smallest : 2);
    }

    /// <summary>
    /// Lines after the first of <paramref name="raw"/> were indented for <paramref name="fromColumn"/>; re-indents them
    /// for a first line now at <paramref name="toIndent"/>, keeping their relative indentation, with the file's line breaks.
    /// </summary>
    protected static string Reindent(string raw, int fromColumn, string toIndent, string newLine)
    {
        var lines = raw.Replace("\r\n", "\n").Split('\n');
        var sb = new StringBuilder(lines[0]);
        for (var i = 1; i < lines.Length; i++)
        {
            var line = lines[i];
            var blanks = line.Length - line.TrimStart(' ', '\t').Length;
            sb.Append(newLine);
            if (line.Trim().Length == 0) continue;
            sb.Append(toIndent).Append(line[Math.Min(blanks, fromColumn)..]);
        }
        return sb.ToString();
    }

    // ---------------------------------------------------------------- comma lists (JSON, YAML flow)

    /// <summary>Deletes an entry of a "{a, b}" / "[a, b]" list with its comma.</summary>
    protected static string DeleteSeparated(string text, StructuredNode node)
    {
        var parent = node.Parent!;
        var siblings = parent.Children;
        var i = node.Index;
        if (siblings.Count == 1) return Replace(text, parent.ValueStart + 1, parent.ValueEnd - 1, "");
        return i < siblings.Count - 1
            ? Replace(text, node.Start, siblings[i + 1].Start, "")
            : Replace(text, siblings[i - 1].End, node.End, "");
    }

    /// <summary>Inserts an entry into a "{…}" / "[…]" list, one per line or inline like its siblings.</summary>
    protected static string InsertSeparated(string text, StructuredNode parent, int index, string raw, int rawColumn, bool multiLineWhenEmpty)
    {
        var nl = NewLine(text);
        var siblings = parent.Children;
        if (siblings.Count == 0)
        {
            if (!multiLineWhenEmpty) return Replace(text, parent.ValueStart + 1, parent.ValueEnd - 1, Reindent(raw, rawColumn, "", nl));
            var parentIndent = IndentOf(text, parent.ValueStart);
            var childIndent = parentIndent + IndentUnit(text);
            return Replace(text, parent.ValueStart + 1, parent.ValueEnd - 1,
                nl + childIndent + Reindent(raw, rawColumn, childIndent, nl) + nl + parentIndent);
        }

        var inline = LineStart(text, siblings[0].Start) == LineStart(text, parent.ValueStart);
        var indent = IndentOf(text, siblings[0].Start);
        string separator;
        if (inline)
        {
            separator = siblings.Count > 1 ? text[siblings[0].End..siblings[1].Start] : ", ";
            if (separator.Trim() != ",") separator = ", "; // a comment in between: don't copy it
        }
        else
        {
            separator = "," + nl + indent;
        }
        var entry = Reindent(raw, rawColumn, indent, nl);
        return index < siblings.Count
            ? InsertAt(text, siblings[index].Start, entry + separator)
            : InsertAt(text, siblings[^1].End, separator + entry);
    }
}
