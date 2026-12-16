using System.Net;

namespace TugaEdit.Core.Structured;

/// <summary>
/// XML: elements (with their attributes first, then child elements and text). An element with only text
/// inside shows that text as its value. Comments, the declaration and the doctype are kept but not shown.
/// </summary>
public sealed class XmlStructure : StructuredFormat
{
    public override string Name => "XML";

    public override StructuredDocument Parse(string text)
    {
        try
        {
            var parser = new Parser(text);
            parser.SkipMisc();
            if (parser.Pos >= text.Length) return new StructuredDocument();
            var root = parser.ParseElement();
            parser.SkipMisc();
            if (parser.Pos < text.Length) throw new StructuredParseException("Only one root element is allowed", parser.Pos);
            return new StructuredDocument { Root = root };
        }
        catch (StructuredParseException e)
        {
            return new StructuredDocument { Error = e.Message, ErrorOffset = e.Offset };
        }
    }

    public override IReadOnlyList<StructuredKind> ChildKinds(StructuredNode parent) =>
        parent.Kind == StructuredKind.Element ? [StructuredKind.Element, StructuredKind.Attribute] : [];

    public override IReadOnlyList<StructuredKind> ValueKinds(StructuredNode node) => [];

    public override bool CanSetValue(StructuredNode node) => node.Kind switch
    {
        StructuredKind.Attribute or StructuredKind.Text => true,
        // Only text (or nothing) inside: the value is that text.
        StructuredKind.Element => node.Children.All(c => c.Kind == StructuredKind.Attribute),
        _ => false,
    };

    public override bool HasUniqueKeys(StructuredNode parent, StructuredKind childKind) => childKind == StructuredKind.Attribute;

    public override bool CanMove(StructuredNode node, StructuredNode newParent) =>
        base.CanMove(node, newParent) && node.Kind != StructuredKind.Text;

    private static List<StructuredNode> Attributes(StructuredNode element) =>
        element.Children.Where(c => c.Kind == StructuredKind.Attribute).ToList();

    private static List<StructuredNode> Content(StructuredNode element) =>
        element.Children.Where(c => c.Kind != StructuredKind.Attribute).ToList();

    // ---------------------------------------------------------------- values

    public override string SetValue(string text, StructuredNode node, string value, StructuredKind kind)
    {
        switch (node.Kind)
        {
            case StructuredKind.Attribute:
                return Replace(text, node.ValueStart, node.ValueEnd, EscapeAttribute(value, text[node.ValueStart - 1]));
            case StructuredKind.Text:
                return Replace(text, node.ValueStart, node.ValueEnd, EscapeText(value));
            case StructuredKind.Element when node.SelfClosing:
            {
                // <a/> or <a x="1" /> → <a>value</a>
                var slash = TrimBack(text, node.End - 2);
                return Replace(text, slash, node.End, ">" + EscapeText(value) + "</" + node.Key + ">");
            }
            case StructuredKind.Element:
                return node.ValueStart >= 0
                    ? Replace(text, node.ValueStart, node.ValueEnd, EscapeText(value))
                    : Replace(text, node.InnerStart, node.InnerEnd, EscapeText(value));
            default:
                throw new InvalidOperationException("This node has no value.");
        }
    }

    public override string Rename(string text, StructuredNode node, string key)
    {
        if (!IsName(key)) throw new FormatException($"Not a valid XML name: {key}");
        if (node.Kind == StructuredKind.Element && node.CloseKeyStart >= 0)
            text = Replace(text, node.CloseKeyStart, node.CloseKeyEnd, key); // the later one first
        return Replace(text, node.KeyStart, node.KeyEnd, key);
    }

    public static bool IsName(string name) =>
        name.Length > 0 && (char.IsLetter(name[0]) || name[0] is '_' or ':')
        && name.All(c => char.IsLetterOrDigit(c) || c is '_' or ':' or '-' or '.');

    // ---------------------------------------------------------------- structure

    public override string Delete(string text, StructuredNode node)
    {
        if (node.Kind == StructuredKind.Attribute)
            return Replace(text, TrimBack(text, node.Start), node.End, ""); // with the blank before it
        if (FirstOnLine(text, node.Start) && LastOnLine(text, node.End))
            return Replace(text, LineStart(text, node.Start), NextLineStart(text, node.End), "");
        return Replace(text, node.Start, node.End, "");
    }

    protected override (string Raw, int Column) Extract(string text, StructuredNode node) =>
        (text[node.Start..node.End], Column(text, node.Start));

    protected override string InsertRaw(string text, StructuredNode parent, int index, string raw, int rawColumn, StructuredKind kind)
    {
        var nl = NewLine(text);
        var attributes = Attributes(parent);
        if (kind == StructuredKind.Attribute)
        {
            var at = Math.Clamp(index, 0, attributes.Count);
            return at < attributes.Count
                ? InsertAt(text, attributes[at].Start, raw + " ")
                : InsertAt(text, attributes.Count > 0 ? attributes[^1].End : parent.KeyEnd, " " + raw);
        }

        var content = Content(parent);
        var contentIndex = Math.Clamp(index - attributes.Count, 0, content.Count);
        var parentIndent = IndentOf(text, parent.Start);
        var childIndent = content.Count > 0 && FirstOnLine(text, content[0].Start)
            ? IndentOf(text, content[0].Start)
            : parentIndent + IndentUnit(text);
        var entry = Reindent(raw, rawColumn, childIndent, nl);

        if (parent.SelfClosing)
        {
            var slash = TrimBack(text, parent.End - 2);
            return Replace(text, slash, parent.End, ">" + nl + childIndent + entry + nl + parentIndent + "</" + parent.Key + ">");
        }
        if (content.Count == 0)
        {
            var inner = text[parent.InnerStart..parent.InnerEnd];
            return inner.Trim().Length == 0
                ? Replace(text, parent.InnerStart, parent.InnerEnd, nl + childIndent + entry + nl + parentIndent)
                : InsertAt(text, parent.InnerEnd, entry); // text inside: mixed content, kept inline
        }
        if (contentIndex < content.Count)
        {
            var target = content[contentIndex];
            return FirstOnLine(text, target.Start)
                ? InsertAt(text, LineStart(text, target.Start), childIndent + entry + nl)
                : InsertAt(text, target.Start, entry);
        }
        var last = content[^1];
        return LastOnLine(text, last.End) || FirstOnLine(text, last.Start)
            ? InsertAt(text, last.End, nl + childIndent + entry)
            : InsertAt(text, last.End, entry);
    }

    protected override string NewEntry(string text, StructuredNode parent, string? key, StructuredKind kind) => kind switch
    {
        StructuredKind.Attribute => (key ?? "name") + "=\"\"",
        _ => "<" + (key ?? "item") + " />",
    };

    // ---------------------------------------------------------------- escaping

    public static string EscapeText(string value) =>
        value.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;");

    private static string EscapeAttribute(string value, char quote) =>
        EscapeText(value).Replace(quote == '\'' ? "'" : "\"", quote == '\'' ? "&apos;" : "&quot;")
            .Replace("\n", "&#10;").Replace("\r", "&#13;").Replace("\t", "&#9;");

    private static string Decode(string raw) => raw.Contains('&') ? WebUtility.HtmlDecode(raw) : raw;

    // ---------------------------------------------------------------- parser

    private sealed class Parser(string text)
    {
        public int Pos;

        private StructuredParseException Error(string message) => new(message, Math.Min(Pos, text.Length));

        private bool At(string s) => string.CompareOrdinal(text, Pos, s, 0, s.Length) == 0;

        private void SkipTo(string end, string what)
        {
            var i = text.IndexOf(end, Pos, StringComparison.Ordinal);
            if (i < 0) throw Error($"{what} not closed");
            Pos = i + end.Length;
        }

        private void SkipBlanks()
        {
            while (Pos < text.Length && char.IsWhiteSpace(text[Pos])) Pos++;
        }

        /// <summary>Blanks, comments, &lt;?…?&gt; and the doctype.</summary>
        public void SkipMisc()
        {
            while (true)
            {
                SkipBlanks();
                if (Pos < text.Length && text[Pos] == '﻿') { Pos++; continue; }
                if (At("<!--")) SkipTo("-->", "Comment");
                else if (At("<?")) SkipTo("?>", "Processing instruction");
                else if (At("<!DOCTYPE") || At("<!doctype")) SkipDoctype();
                else return;
            }
        }

        private void SkipDoctype()
        {
            var depth = 0;
            for (; Pos < text.Length; Pos++)
            {
                if (text[Pos] == '[') depth++;
                else if (text[Pos] == ']') depth--;
                else if (text[Pos] == '>' && depth <= 0) { Pos++; return; }
            }
            throw Error("DOCTYPE not closed");
        }

        private (string Name, int Start, int End) ReadName()
        {
            var start = Pos;
            while (Pos < text.Length && !char.IsWhiteSpace(text[Pos]) && text[Pos] is not ('>' or '/' or '=' or '<')) Pos++;
            if (Pos == start) throw Error("Name expected");
            return (text[start..Pos], start, Pos);
        }

        public StructuredNode ParseElement()
        {
            if (Pos >= text.Length || text[Pos] != '<') throw Error("'<' expected");
            var element = new StructuredNode { Kind = StructuredKind.Element, Start = Pos };
            Pos++;
            var (name, nameStart, nameEnd) = ReadName();
            element.Key = name;
            element.KeyStart = nameStart;
            element.KeyEnd = nameEnd;

            // Attributes
            while (true)
            {
                SkipBlanks();
                if (Pos >= text.Length) throw Error($"<{name}> not closed");
                if (At("/>"))
                {
                    Pos += 2;
                    element.SelfClosing = true;
                    element.Value = "";
                    element.End = Pos;
                    return element;
                }
                if (text[Pos] == '>') { Pos++; break; }
                var (attr, aStart, aEnd) = ReadName();
                SkipBlanks();
                if (Pos >= text.Length || text[Pos] != '=') throw Error($"'=' expected after {attr}");
                Pos++;
                SkipBlanks();
                if (Pos >= text.Length || text[Pos] is not ('"' or '\'')) throw Error("Attribute value in quotes expected");
                var quote = text[Pos++];
                var vStart = Pos;
                var vEnd = text.IndexOf(quote, Pos);
                if (vEnd < 0) throw Error("Attribute value not closed");
                Pos = vEnd + 1;
                element.Add(new StructuredNode
                {
                    Kind = StructuredKind.Attribute, Key = attr, Value = Decode(text[vStart..vEnd]),
                    Start = aStart, End = Pos, KeyStart = aStart, KeyEnd = aEnd, ValueStart = vStart, ValueEnd = vEnd,
                });
            }

            // Content
            element.InnerStart = Pos;
            var texts = new List<StructuredNode>();
            while (true)
            {
                if (Pos >= text.Length) throw Error($"</{name}> expected");
                if (At("</"))
                {
                    element.InnerEnd = Pos;
                    Pos += 2;
                    var (close, cStart, cEnd) = ReadName();
                    if (close != name) { Pos = cStart; throw Error($"</{name}> expected, found </{close}>"); }
                    element.CloseKeyStart = cStart;
                    element.CloseKeyEnd = cEnd;
                    SkipBlanks();
                    if (Pos >= text.Length || text[Pos] != '>') throw Error("'>' expected");
                    Pos++;
                    element.End = Pos;
                    break;
                }
                if (At("<!--")) { SkipTo("-->", "Comment"); continue; }
                if (At("<?")) { SkipTo("?>", "Processing instruction"); continue; }
                if (At("<![CDATA["))
                {
                    var start = Pos;
                    SkipTo("]]>", "CDATA");
                    var node = new StructuredNode
                    {
                        Kind = StructuredKind.Text, Value = text[(start + 9)..(Pos - 3)], Start = start, End = Pos, ValueStart = start, ValueEnd = Pos,
                    };
                    element.Add(node);
                    texts.Add(node);
                    continue;
                }
                if (text[Pos] == '<')
                {
                    element.Add(ParseElement());
                    continue;
                }
                // Text up to the next tag (blank-only text is layout, not content).
                var textStart = Pos;
                while (Pos < text.Length && text[Pos] != '<') Pos++;
                var raw = text[textStart..Pos];
                if (raw.Trim().Length == 0) continue;
                var lead = raw.Length - raw.TrimStart().Length;
                var trail = raw.Length - raw.TrimEnd().Length;
                var t = new StructuredNode
                {
                    Kind = StructuredKind.Text, Value = Decode(raw.Trim()),
                    Start = textStart + lead, End = Pos - trail, ValueStart = textStart + lead, ValueEnd = Pos - trail,
                };
                element.Add(t);
                texts.Add(t);
            }

            // Only text inside: it is the element's value (no separate child).
            if (texts.Count == 1 && element.Children.All(c => c.Kind is StructuredKind.Attribute or StructuredKind.Text))
            {
                var only = texts[0];
                element.Children.Remove(only);
                element.Value = only.Value;
                element.ValueStart = only.ValueStart;
                element.ValueEnd = only.ValueEnd;
            }
            else if (texts.Count == 0 && element.Children.All(c => c.Kind == StructuredKind.Attribute))
            {
                element.Value = "";
            }
            return element;
        }
    }
}
