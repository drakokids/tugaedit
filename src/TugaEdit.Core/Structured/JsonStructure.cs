using System.Globalization;
using System.Text;

namespace TugaEdit.Core.Structured;

/// <summary>
/// JSON (also with // and /* */ comments and trailing commas, as in settings files). Parsed by hand to know the
/// position of every key and value.
/// </summary>
public sealed class JsonStructure : StructuredFormat
{
    public override string Name => "JSON";

    public override StructuredDocument Parse(string text)
    {
        try
        {
            var parser = new Parser(text);
            parser.SkipBlank();
            var root = parser.ParseValue();
            parser.SkipBlank();
            if (parser.Pos < text.Length) throw new StructuredParseException("Unexpected text after the end", parser.Pos);
            return new StructuredDocument { Root = root };
        }
        catch (StructuredParseException e)
        {
            return new StructuredDocument { Error = e.Message, ErrorOffset = e.Offset };
        }
    }

    public override IReadOnlyList<StructuredKind> ChildKinds(StructuredNode parent) =>
        parent.Kind is StructuredKind.Object or StructuredKind.Array
            ? [StructuredKind.String, StructuredKind.Number, StructuredKind.Boolean, StructuredKind.Null, StructuredKind.Object, StructuredKind.Array]
            : [];

    public override string SetValue(string text, StructuredNode node, string value, StructuredKind kind) =>
        Replace(text, node.ValueStart, node.ValueEnd, Literal(value, kind));

    public override string Rename(string text, StructuredNode node, string key) =>
        Replace(text, node.KeyStart, node.KeyEnd, Encode(key));

    public override string Delete(string text, StructuredNode node) => DeleteSeparated(text, node);

    protected override (string Raw, int Column) Extract(string text, StructuredNode node) =>
        (text[node.Start..node.End], Column(text, node.Start));

    protected override string InsertRaw(string text, StructuredNode parent, int index, string raw, int rawColumn, StructuredKind kind) =>
        InsertSeparated(text, parent, index, raw, rawColumn, multiLineWhenEmpty: true);

    protected override string NewEntry(string text, StructuredNode parent, string? key, StructuredKind kind)
    {
        var literal = kind switch
        {
            StructuredKind.String => "\"\"",
            StructuredKind.Number => "0",
            StructuredKind.Boolean => "false",
            StructuredKind.Object => "{}",
            StructuredKind.Array => "[]",
            _ => "null",
        };
        if (parent.Kind != StructuredKind.Object) return literal;
        // Same spacing around ':' as the file already uses.
        var colon = ": ";
        var sample = Parse(text).All().FirstOrDefault(n => n.KeyEnd >= 0 && n.ValueStart > n.KeyEnd);
        if (sample is not null && text[sample.KeyEnd..sample.ValueStart] is var between && between.Trim() == ":" && !between.Contains('\n'))
            colon = between;
        return Encode(key ?? "") + colon + literal;
    }

    public static string Literal(string value, StructuredKind kind) => kind switch
    {
        StructuredKind.String => Encode(value),
        StructuredKind.Number => NumberLiteral(value),
        StructuredKind.Boolean => BooleanLiteral(value),
        StructuredKind.Object => "{}",
        StructuredKind.Array => "[]",
        _ => "null",
    };

    /// <summary>A JSON string literal (quotes included), non-ASCII kept as is.</summary>
    public static string Encode(string value)
    {
        var sb = new StringBuilder(value.Length + 2).Append('"');
        foreach (var c in value)
        {
            switch (c)
            {
                case '"': sb.Append("\\\""); break;
                case '\\': sb.Append("\\\\"); break;
                case '\n': sb.Append("\\n"); break;
                case '\r': sb.Append("\\r"); break;
                case '\t': sb.Append("\\t"); break;
                case '\b': sb.Append("\\b"); break;
                case '\f': sb.Append("\\f"); break;
                default:
                    if (c < 0x20) sb.Append("\\u").Append(((int)c).ToString("x4"));
                    else sb.Append(c);
                    break;
            }
        }
        return sb.Append('"').ToString();
    }

    private sealed class Parser(string text)
    {
        public int Pos;

        private StructuredParseException Error(string message) => new(message, Math.Min(Pos, text.Length));

        /// <summary>Blanks and comments.</summary>
        public void SkipBlank()
        {
            while (Pos < text.Length)
            {
                var c = text[Pos];
                if (char.IsWhiteSpace(c) || c == '﻿') Pos++;
                else if (c == '/' && Pos + 1 < text.Length && text[Pos + 1] == '/')
                    while (Pos < text.Length && text[Pos] != '\n') Pos++;
                else if (c == '/' && Pos + 1 < text.Length && text[Pos + 1] == '*')
                {
                    var end = text.IndexOf("*/", Pos + 2, StringComparison.Ordinal);
                    if (end < 0) throw Error("Comment not closed");
                    Pos = end + 2;
                }
                else break;
            }
        }

        public StructuredNode ParseValue()
        {
            if (Pos >= text.Length) throw Error("Value expected");
            var start = Pos;
            switch (text[Pos])
            {
                case '{': return ParseContainer(StructuredKind.Object, '}');
                case '[': return ParseContainer(StructuredKind.Array, ']');
                case '"':
                {
                    var value = ParseString();
                    return Scalar(StructuredKind.String, value, start);
                }
                case 't' when Matches("true"): return Scalar(StructuredKind.Boolean, "true", start);
                case 'f' when Matches("false"): return Scalar(StructuredKind.Boolean, "false", start);
                case 'n' when Matches("null"): return Scalar(StructuredKind.Null, "null", start);
                default:
                {
                    while (Pos < text.Length && (char.IsAsciiLetterOrDigit(text[Pos]) || text[Pos] is '-' or '+' or '.')) Pos++;
                    var number = text[start..Pos];
                    if (!IsValidNumber(number)) { Pos = start; throw Error(number.Length == 0 ? $"Unexpected '{text[Pos]}'" : $"Not a value: {number}"); }
                    return Scalar(StructuredKind.Number, number, start);
                }
            }
        }

        private bool Matches(string word)
        {
            if (string.CompareOrdinal(text, Pos, word, 0, word.Length) != 0) return false;
            var after = Pos + word.Length;
            if (after < text.Length && char.IsAsciiLetterOrDigit(text[after])) return false;
            Pos = after;
            return true;
        }

        private StructuredNode Scalar(StructuredKind kind, string value, int start) => new()
        {
            Kind = kind, Value = value, Start = start, End = Pos, ValueStart = start, ValueEnd = Pos,
        };

        private StructuredNode ParseContainer(StructuredKind kind, char close)
        {
            var node = new StructuredNode { Kind = kind, Start = Pos, ValueStart = Pos };
            Pos++;
            SkipBlank();
            while (true)
            {
                if (Pos >= text.Length) throw Error($"'{close}' expected");
                if (text[Pos] == close) break;
                StructuredNode child;
                if (kind == StructuredKind.Object)
                {
                    if (text[Pos] != '"') throw Error("Name in quotes expected");
                    var keyStart = Pos;
                    var key = ParseString();
                    var keyEnd = Pos;
                    SkipBlank();
                    if (Pos >= text.Length || text[Pos] != ':') throw Error("':' expected");
                    Pos++;
                    SkipBlank();
                    child = ParseValue();
                    child.Key = key;
                    child.KeyStart = keyStart;
                    child.KeyEnd = keyEnd;
                    child.Start = keyStart;
                }
                else
                {
                    child = ParseValue();
                }
                node.Add(child);
                SkipBlank();
                if (Pos < text.Length && text[Pos] == ',')
                {
                    Pos++;
                    SkipBlank();
                    continue;
                }
                if (Pos >= text.Length || text[Pos] != close) throw Error($"',' or '{close}' expected");
            }
            Pos++;
            node.End = node.ValueEnd = Pos;
            return node;
        }

        private string ParseString()
        {
            var sb = new StringBuilder();
            Pos++; // opening quote
            while (true)
            {
                if (Pos >= text.Length || text[Pos] == '\n') throw Error("String not closed");
                var c = text[Pos++];
                if (c == '"') return sb.ToString();
                if (c != '\\') { sb.Append(c); continue; }
                if (Pos >= text.Length) throw Error("String not closed");
                var e = text[Pos++];
                switch (e)
                {
                    case 'n': sb.Append('\n'); break;
                    case 't': sb.Append('\t'); break;
                    case 'r': sb.Append('\r'); break;
                    case 'b': sb.Append('\b'); break;
                    case 'f': sb.Append('\f'); break;
                    case 'u':
                        if (Pos + 4 > text.Length || !int.TryParse(text.AsSpan(Pos, 4), NumberStyles.HexNumber, null, out var code))
                            throw Error("Bad \\u escape");
                        sb.Append((char)code);
                        Pos += 4;
                        break;
                    default: sb.Append(e); break; // \" \\ \/
                }
            }
        }
    }
}
