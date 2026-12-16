using System.Text;
using System.Text.RegularExpressions;
using YamlDotNet.Core;
using YamlDotNet.Core.Events;

namespace TugaEdit.Core.Structured;

/// <summary>
/// YAML: block style is changed line by line (indentation and comments around stay); flow style ({a: 1}, [1, 2])
/// like JSON. Only the first document of a multi-document file is shown.
/// </summary>
public sealed partial class YamlStructure : StructuredFormat
{
    public override string Name => "YAML";

    public override StructuredDocument Parse(string text)
    {
        try
        {
            var parser = new Parser(new StringReader(text));
            var reader = new Reader(parser, text);
            reader.Expect<StreamStart>();
            if (reader.Peek() is StreamEnd) return new StructuredDocument();
            reader.Expect<DocumentStart>();
            var root = reader.Peek() is DocumentEnd ? null : reader.ParseNode();
            reader.Expect<DocumentEnd>();
            var warning = reader.Peek() is DocumentStart ? "Only the first document is shown." : null;
            return new StructuredDocument { Root = root, Warning = warning };
        }
        catch (YamlException e)
        {
            return new StructuredDocument { Error = e.Message, ErrorOffset = (int)e.Start.Index };
        }
        catch (StructuredParseException e)
        {
            return new StructuredDocument { Error = e.Message, ErrorOffset = e.Offset };
        }
        catch (InvalidOperationException e)
        {
            // YamlDotNet's scanner gives up this way on some broken input (e.g. an unclosed "[").
            return new StructuredDocument { Error = e.Message };
        }
    }

    public override bool CanRename(StructuredNode node) => base.CanRename(node);

    public override IReadOnlyList<StructuredKind> ChildKinds(StructuredNode parent) =>
        parent.Kind is StructuredKind.Object or StructuredKind.Array
            ? [StructuredKind.String, StructuredKind.Number, StructuredKind.Boolean, StructuredKind.Null, StructuredKind.Object, StructuredKind.Array]
            : [];

    public override IReadOnlyList<StructuredKind> ValueKinds(StructuredNode node) =>
        node.Parent is null && node.IsContainer ? [] : base.ValueKinds(node);

    // ---------------------------------------------------------------- values

    public override string SetValue(string text, StructuredNode node, string value, StructuredKind kind)
    {
        var nl = NewLine(text);
        var inFlow = node.Parent?.IsFlow == true;
        var marker = MarkerEnd(text, node);
        var entryColumn = Column(text, node.Start);
        var literal = Literal(value, kind, node.Kind == kind ? node.Quote : '\0', inFlow, new string(' ', entryColumn) + IndentUnit(text), nl);
        var end = node.ValueEnd;
        if (node.Kind is StructuredKind.String && node.Quote == '\0' && end > node.ValueStart) end = TrimBack(text, end); // block scalars end after their last line
        if (marker >= 0 && !inFlow) return Replace(text, marker, Math.Max(marker, end), " " + literal);
        return Replace(text, node.ValueStart, end, literal);
    }

    public override string Rename(string text, StructuredNode node, string key) =>
        Replace(text, node.KeyStart, node.KeyEnd, Key(key));

    /// <summary>Position just after the ':' of a key or the '-' of a block item (-1: root or flow item without key).</summary>
    private static int MarkerEnd(string text, StructuredNode node)
    {
        if (node.KeyEnd >= 0)
        {
            var colon = text.IndexOf(':', node.KeyEnd);
            return colon < 0 ? -1 : colon + 1;
        }
        if (node.Parent is { Kind: StructuredKind.Array, IsFlow: false } && node.Start < text.Length && text[node.Start] == '-')
            return node.Start + 1;
        return -1;
    }

    private static string Literal(string value, StructuredKind kind, char quote, bool inFlow, string blockIndent, string nl) => kind switch
    {
        StructuredKind.String => StringLiteral(value, quote, inFlow, blockIndent, nl),
        StructuredKind.Number => NumberLiteral(value),
        StructuredKind.Boolean => BooleanLiteral(value),
        StructuredKind.Object => "{}",
        StructuredKind.Array => "[]",
        _ => "null",
    };

    private static string StringLiteral(string value, char quote, bool inFlow, string blockIndent, string nl)
    {
        if (value.Contains('\n') && !inFlow)
        {
            var lines = value.TrimEnd('\n').Split('\n');
            var sb = new StringBuilder(value.EndsWith('\n') ? "|" : "|-");
            foreach (var line in lines)
            {
                sb.Append(nl);
                if (line.Length > 0) sb.Append(blockIndent).Append(line.TrimEnd('\r'));
            }
            return sb.ToString();
        }
        if (quote == '\'' && !value.Any(char.IsControl)) return "'" + value.Replace("'", "''") + "'";
        if (quote == '"' || !IsPlainSafe(value, inFlow)) return DoubleQuoted(value);
        return value;
    }

    private static string Key(string key) => IsPlainSafe(key, inFlow: true) ? key : DoubleQuoted(key);

    private static string DoubleQuoted(string value)
    {
        var sb = new StringBuilder("\"");
        foreach (var c in value)
        {
            switch (c)
            {
                case '"': sb.Append("\\\""); break;
                case '\\': sb.Append("\\\\"); break;
                case '\n': sb.Append("\\n"); break;
                case '\r': sb.Append("\\r"); break;
                case '\t': sb.Append("\\t"); break;
                default:
                    if (char.IsControl(c)) sb.Append("\\x").Append(((int)c).ToString("x2"));
                    else sb.Append(c);
                    break;
            }
        }
        return sb.Append('"').ToString();
    }

    /// <summary>Can be written without quotes and still be read back as this same string.</summary>
    public static bool IsPlainSafe(string value, bool inFlow)
    {
        if (value.Length == 0 || value.Trim() != value || value.Any(char.IsControl)) return false;
        if ("-?:,[]{}#&*!|>'\"%@`".Contains(value[0])) return false;
        if (value.Contains(": ") || value.Contains(" #") || value.EndsWith(':')) return false;
        if (inFlow && value.IndexOfAny([',', '[', ']', '{', '}']) >= 0) return false;
        return Resolve(value) == StructuredKind.String && value.ToLowerInvariant() is not ("yes" or "no" or "on" or "off" or "y" or "n");
    }

    /// <summary>Type of a plain (unquoted) scalar, as the YAML 1.2 core schema reads it.</summary>
    public static StructuredKind Resolve(string plain)
    {
        if (plain is "" or "~" or "null" or "Null" or "NULL") return StructuredKind.Null;
        if (plain is "true" or "True" or "TRUE" or "false" or "False" or "FALSE") return StructuredKind.Boolean;
        return YamlNumberRegex().IsMatch(plain) ? StructuredKind.Number : StructuredKind.String;
    }

    [GeneratedRegex(@"^([-+]?(\.[0-9]+|[0-9]+(\.[0-9]*)?)([eE][-+]?[0-9]+)?|0x[0-9a-fA-F]+|0o[0-7]+|[-+]?\.(inf|Inf|INF)|\.(nan|NaN|NAN))$")]
    private static partial Regex YamlNumberRegex();

    // ---------------------------------------------------------------- structure

    /// <summary>Where a block entry really ends (block scalars' end mark is after their last line break).</summary>
    private static int EntryEnd(string text, StructuredNode node) => TrimBack(text, node.End);

    public override string Delete(string text, StructuredNode node)
    {
        var parent = node.Parent!;
        if (parent.IsFlow) return DeleteSeparated(text, node);
        var siblings = parent.Children;
        var end = EntryEnd(text, node);

        if (siblings.Count == 1)
        {
            // The collection becomes empty: written "{}" / "[]".
            var empty = parent.Kind == StructuredKind.Object ? "{}" : "[]";
            var marker = MarkerEnd(text, parent);
            if (marker < 0) return Replace(text, FirstOnLine(text, node.Start) ? LineStart(text, node.Start) : node.Start, LineEnd(text, end), empty);
            if (LineStart(text, node.Start) == LineStart(text, marker))
                return Replace(text, marker, LineEnd(text, end), " " + empty);
            var removed = Replace(text, LineStart(text, node.Start), NextLineStart(text, end), "");
            return InsertAt(removed, marker, " " + empty);
        }
        if (FirstOnLine(text, node.Start)) return Replace(text, LineStart(text, node.Start), NextLineStart(text, end), "");
        var i = node.Index;
        return i < siblings.Count - 1
            ? Replace(text, node.Start, siblings[i + 1].Start, "") // first key after "- ": the next one takes its place
            : Replace(text, node.Start, LineEnd(text, end), "");
    }

    protected override (string Raw, int Column) Extract(string text, StructuredNode node) =>
        node.Parent?.IsFlow == true
            ? (text[node.Start..node.End], Column(text, node.Start))
            : (text[node.Start..LineEnd(text, EntryEnd(text, node))], Column(text, node.Start));

    /// <summary>An empty "{}" / "[]" that is the value of a block entry (or the root): it becomes a block when something goes in.</summary>
    private static bool BecomesBlock(StructuredNode parent) =>
        parent.IsFlow && parent.Children.Count == 0 && parent.Parent?.IsFlow != true;

    protected override string InsertRaw(string text, StructuredNode parent, int index, string raw, int rawColumn, StructuredKind kind)
    {
        var nl = NewLine(text);
        if (BecomesBlock(parent))
        {
            var marker = MarkerEnd(text, parent);
            if (marker < 0) return Replace(text, parent.ValueStart, parent.ValueEnd, Reindent(raw, rawColumn, "", nl));
            var indent = new string(' ', Column(text, parent.Start)) + IndentUnit(text);
            return Replace(text, marker, parent.ValueEnd, nl + indent + Reindent(raw, rawColumn, indent, nl));
        }
        if (parent.IsFlow) return InsertSeparated(text, parent, index, raw, rawColumn, multiLineWhenEmpty: false);

        var siblings = parent.Children;
        var first = siblings[0];
        var siblingIndent = FirstOnLine(text, first.Start) ? IndentOf(text, first.Start) : new string(' ', Column(text, first.Start));
        var entry = Reindent(raw, rawColumn, siblingIndent, nl);
        if (index < siblings.Count)
        {
            var target = siblings[index];
            return FirstOnLine(text, target.Start)
                ? InsertAt(text, LineStart(text, target.Start), siblingIndent + entry + nl)
                : InsertAt(text, target.Start, entry + nl + new string(' ', Column(text, target.Start)));
        }
        return InsertAt(text, LineEnd(text, EntryEnd(text, siblings[^1])), nl + siblingIndent + entry);
    }

    protected override string NewEntry(string text, StructuredNode parent, string? key, StructuredKind kind)
    {
        var literal = kind switch
        {
            StructuredKind.String => "''",
            StructuredKind.Number => "0",
            StructuredKind.Boolean => "false",
            StructuredKind.Object => "{}",
            StructuredKind.Array => "[]",
            _ => "null",
        };
        var block = !parent.IsFlow || BecomesBlock(parent);
        return parent.Kind == StructuredKind.Object
            ? Key(key ?? "") + ": " + literal
            : (block ? "- " : "") + literal;
    }

    // ---------------------------------------------------------------- reading events

    private sealed class Reader(IParser parser, string text)
    {
        private ParsingEvent? _peeked;

        public ParsingEvent? Peek()
        {
            if (_peeked is null && parser.MoveNext()) _peeked = parser.Current;
            return _peeked;
        }

        private ParsingEvent Next()
        {
            var e = Peek() ?? throw new StructuredParseException("Unexpected end", text.Length);
            _peeked = null;
            return e;
        }

        public T Expect<T>() where T : ParsingEvent =>
            Next() is T t ? t : throw new StructuredParseException($"Unexpected YAML structure ({typeof(T).Name} expected)", 0);

        public StructuredNode ParseNode()
        {
            var e = Next();
            switch (e)
            {
                case Scalar s:
                {
                    var plain = s.Style == ScalarStyle.Plain;
                    var node = new StructuredNode
                    {
                        Kind = plain ? Resolve(s.Value) : StructuredKind.String,
                        Value = s.Value,
                        Start = (int)s.Start.Index, End = (int)s.End.Index,
                        ValueStart = (int)s.Start.Index, ValueEnd = (int)s.End.Index,
                        Quote = s.Style switch { ScalarStyle.SingleQuoted => '\'', ScalarStyle.DoubleQuoted => '"', _ => '\0' },
                    };
                    return node;
                }
                case AnchorAlias a:
                    return new StructuredNode
                    {
                        Kind = StructuredKind.Alias, Value = "*" + a.Value,
                        Start = (int)a.Start.Index, End = (int)a.End.Index, ValueStart = (int)a.Start.Index, ValueEnd = (int)a.End.Index,
                    };
                case MappingStart m:
                    return ParseCollection(StructuredKind.Object, m.Style == MappingStyle.Flow, (int)m.Start.Index);
                case SequenceStart q:
                    return ParseCollection(StructuredKind.Array, q.Style == SequenceStyle.Flow, (int)q.Start.Index);
                default:
                    throw new StructuredParseException($"Unexpected {e.GetType().Name}", (int)e.Start.Index);
            }
        }

        private StructuredNode ParseCollection(StructuredKind kind, bool flow, int start)
        {
            var node = new StructuredNode { Kind = kind, IsFlow = flow, Start = start, ValueStart = start };
            while (true)
            {
                var next = Peek() ?? throw new StructuredParseException("Unexpected end", text.Length);
                if (next is MappingEnd or SequenceEnd)
                {
                    Next();
                    if (flow)
                    {
                        // The end mark is at the '}' / ']' itself.
                        var close = text.IndexOf(kind == StructuredKind.Object ? '}' : ']', Math.Max(start, (int)next.Start.Index));
                        node.End = node.ValueEnd = close < 0 ? (int)next.End.Index : close + 1;
                    }
                    break;
                }
                StructuredNode child;
                if (kind == StructuredKind.Object)
                {
                    var key = ParseNode();
                    child = ParseNode();
                    child.Key = key.Kind == StructuredKind.Alias ? key.Value : key.Value ?? text[key.Start..key.End];
                    child.KeyStart = key.Start;
                    child.KeyEnd = key.End;
                    child.Start = key.Start;
                    if (child.Kind == StructuredKind.Null && child.ValueEnd <= child.ValueStart)
                    {
                        // "key:" with nothing after it: the value is right after the ':'.
                        var colon = text.IndexOf(':', key.End);
                        child.ValueStart = child.ValueEnd = colon < 0 ? key.End : colon + 1;
                        child.End = child.ValueEnd;
                    }
                }
                else
                {
                    child = ParseNode();
                    if (!flow)
                    {
                        // The entry starts at its "-".
                        var dash = child.ValueStart - 1;
                        while (dash >= 0 && char.IsWhiteSpace(text[dash])) dash--;
                        if (dash >= 0 && text[dash] == '-')
                        {
                            child.Start = dash;
                            if (child.Kind == StructuredKind.Null && child.ValueEnd <= child.ValueStart)
                                child.ValueStart = child.ValueEnd = child.End = dash + 1;
                        }
                    }
                }
                node.Add(child);
            }
            if (!flow && node.Children.Count > 0)
            {
                node.ValueStart = node.Children[0].Start;
                node.End = node.ValueEnd = node.Children.Max(c => c.End);
            }
            return node;
        }
    }
}
