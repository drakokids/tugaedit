using System.Text;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;
using static TugaEdit.Core.Documents.DocumentHtml;
using A = DocumentFormat.OpenXml.Drawing;

namespace TugaEdit.Core.Documents;

/// <summary>
/// Word (.docx) → HTML for previewing: headings, paragraphs (alignment), bold/italic/underline/strike,
/// colours, super/subscript, links, bullet and numbered lists, tables (merged cells) and images.
/// Not a layout engine: page size, headers/footers, columns and floating shapes are ignored.
/// </summary>
public static class DocxConverter
{
    public static string ToHtml(byte[] bytes, bool dark)
    {
        using var stream = new MemoryStream(bytes);
        using var document = WordprocessingDocument.Open(stream, false);
        var main = document.MainDocumentPart ?? throw new InvalidDataException("No document body.");
        var body = main.Document?.Body;

        var writer = new Writer(main);
        var html = new StringBuilder("<div class=\"sheet\">");
        if (body is not null) writer.Blocks(body.ChildElements, html);
        writer.CloseList(html);
        html.Append("</div>");

        const string css = """
            .sheet h1, .sheet h2, .sheet h3, .sheet h4, .sheet h5, .sheet h6 { margin: 18px 0 8px; line-height: 1.25; color: #1f3864; }
            .sheet h1.title { font-size: 2.2em; color: #1f1f1f; }
            .sheet ul, .sheet ol { margin: 0 0 8px; padding-left: 28px; }
            .sheet li > p { margin: 0; }
            """;
        return Page(html.ToString(), dark, css);
    }

    private sealed class Writer(MainDocumentPart main)
    {
        // Open list: (numId, level) stack → "ul"/"ol"
        private readonly Stack<string> _lists = new();
        private int? _listNumId;

        public void Blocks(IEnumerable<OpenXmlElement> elements, StringBuilder html)
        {
            foreach (var element in elements)
            {
                switch (element)
                {
                    case Paragraph p:
                        Paragraph(p, html);
                        break;
                    case Table t:
                        CloseList(html);
                        Table(t, html);
                        break;
                    case SdtBlock sdt when sdt.SdtContentBlock is { } content:
                        Blocks(content.ChildElements, html);
                        break;
                }
            }
        }

        private void Paragraph(Paragraph p, StringBuilder html)
        {
            var props = p.ParagraphProperties;
            var style = props?.ParagraphStyleId?.Val?.Value ?? "";
            var numbering = props?.NumberingProperties;

            var inner = new StringBuilder();
            Inlines(p.ChildElements, inner);
            var align = props?.Justification?.Val?.Value;
            var styles = new List<string>();
            if (align == JustificationValues.Center) styles.Add("text-align:center");
            else if (align == JustificationValues.Right) styles.Add("text-align:right");
            else if (align == JustificationValues.Both) styles.Add("text-align:justify");
            // Indentation is in twips (1/20 pt)
            if (numbering is null && int.TryParse(props?.Indentation?.Left?.Value ?? props?.Indentation?.Start?.Value, out var left) && left > 0)
                styles.Add($"margin-left:{left / 20.0:0.#}pt".Replace(',', '.'));
            if (int.TryParse(props?.Indentation?.FirstLine?.Value, out var first) && first > 0)
                styles.Add($"text-indent:{first / 20.0:0.#}pt".Replace(',', '.'));
            var css = styles.Count == 0 ? "" : $" style=\"{string.Join(';', styles)}\"";

            if (numbering?.NumberingId?.Val?.Value is int numId && numId != 0)
            {
                var level = numbering.NumberingLevelReference?.Val?.Value ?? 0;
                ListItem(numId, level, $"<p{css}>{inner}</p>", html);
                return;
            }

            CloseList(html);
            var heading = HeadingLevel(style);
            if (heading > 0)
                html.Append($"<h{heading}{(style.Equals("Title", StringComparison.OrdinalIgnoreCase) ? " class=\"title\"" : "")}{css}>{inner}</h{heading}>");
            else
                html.Append($"<p{css}>{inner}</p>");
        }

        private static int HeadingLevel(string style)
        {
            if (style.Equals("Title", StringComparison.OrdinalIgnoreCase)) return 1;
            if (style.Equals("Subtitle", StringComparison.OrdinalIgnoreCase)) return 2;
            // "Heading1", "heading 2", localized ids like "Ttulo1" all end with the digit
            var digit = style.Length > 0 && char.IsDigit(style[^1]) ? style[^1] - '0' : 0;
            var looksLikeHeading = style.StartsWith("Heading", StringComparison.OrdinalIgnoreCase)
                || style.StartsWith("Titulo", StringComparison.OrdinalIgnoreCase)
                || style.StartsWith("Ttulo", StringComparison.OrdinalIgnoreCase)
                || style.StartsWith("berschrift", StringComparison.OrdinalIgnoreCase)
                || style.StartsWith("Titre", StringComparison.OrdinalIgnoreCase);
            return looksLikeHeading && digit is >= 1 and <= 6 ? digit : 0;
        }

        // ---- lists

        private void ListItem(int numId, int level, string content, StringBuilder html)
        {
            if (_listNumId != numId) CloseList(html);
            _listNumId = numId;
            while (_lists.Count > level + 1) html.Append($"</{_lists.Pop()}>");
            while (_lists.Count < level + 1)
            {
                var tag = IsBullet(numId, _lists.Count) ? "ul" : "ol";
                html.Append($"<{tag}>");
                _lists.Push(tag);
            }
            html.Append($"<li>{content}</li>");
        }

        public void CloseList(StringBuilder html)
        {
            while (_lists.Count > 0) html.Append($"</{_lists.Pop()}>");
            _listNumId = null;
        }

        private bool IsBullet(int numId, int level)
        {
            var numbering = main.NumberingDefinitionsPart?.Numbering;
            var instance = numbering?.Elements<NumberingInstance>().FirstOrDefault(n => n.NumberID?.Value == numId);
            var abstractId = instance?.AbstractNumId?.Val?.Value;
            var abstractNum = numbering?.Elements<AbstractNum>().FirstOrDefault(a => a.AbstractNumberId?.Value == abstractId);
            var format = abstractNum?.Elements<Level>().FirstOrDefault(l => l.LevelIndex?.Value == level)?.NumberingFormat?.Val?.Value;
            return format is null || format == NumberFormatValues.Bullet;
        }

        // ---- runs

        private void Inlines(IEnumerable<OpenXmlElement> elements, StringBuilder html)
        {
            foreach (var element in elements)
            {
                switch (element)
                {
                    case Run run:
                        Run(run, html);
                        break;
                    case Hyperlink link:
                        var url = link.Id?.Value is { } id
                            ? main.HyperlinkRelationships.FirstOrDefault(r => r.Id == id)?.Uri.ToString()
                            : null;
                        var safe = url is not null && (url.StartsWith("http://") || url.StartsWith("https://") || url.StartsWith("mailto:"));
                        if (safe) html.Append($"<a href=\"{Encode(url)}\" title=\"{Encode(url)}\">");
                        Inlines(link.ChildElements, html);
                        if (safe) html.Append("</a>");
                        break;
                    case SimpleField or SdtRun or InsertedRun:
                        Inlines(element.Descendants<Run>(), html);
                        break;
                }
            }
        }

        private void Run(Run run, StringBuilder html)
        {
            var text = new StringBuilder();
            foreach (var child in run.ChildElements)
            {
                switch (child)
                {
                    case DocumentFormat.OpenXml.Wordprocessing.Text t: text.Append(Encode(t.Text)); break;
                    case TabChar: text.Append("&emsp;"); break;
                    case Break: text.Append("<br>"); break;
                    case CarriageReturn: text.Append("<br>"); break;
                    case NoBreakHyphen: text.Append("&#8209;"); break;
                    case Drawing drawing: text.Append(Image(drawing)); break;
                }
            }
            if (text.Length == 0) return;

            var p = run.RunProperties;
            var styles = new List<string>();
            if (p?.Color?.Val?.Value is { Length: 6 } color && color != "000000") styles.Add($"color:#{color}");
            if (p?.Highlight?.Val?.Value is { } highlight && highlight != HighlightColorValues.None)
                styles.Add($"background:{highlight.ToString().ToLowerInvariant()}");
            if (p?.FontSize?.Val?.Value is { } halfPoints && int.TryParse(halfPoints, out var hp) && hp != 22 && hp != 24)
                styles.Add($"font-size:{hp / 2.0:0.#}pt");

            var open = new StringBuilder();
            var close = new StringBuilder();
            void Wrap(string tag)
            {
                open.Append($"<{tag}>");
                close.Insert(0, $"</{tag}>");
            }
            if (On(p?.Bold)) Wrap("b");
            if (On(p?.Italic)) Wrap("i");
            if (p?.Underline?.Val?.Value is { } u && u != UnderlineValues.None) Wrap("u");
            if (On(p?.Strike) || On(p?.DoubleStrike)) Wrap("s");
            var vertical = p?.VerticalTextAlignment?.Val?.Value;
            if (vertical == VerticalPositionValues.Superscript) Wrap("sup");
            if (vertical == VerticalPositionValues.Subscript) Wrap("sub");

            if (styles.Count > 0) html.Append($"<span style=\"{string.Join(';', styles)}\">");
            html.Append(open).Append(text).Append(close);
            if (styles.Count > 0) html.Append("</span>");
        }

        private static bool On(OnOffType? value) => value is not null && (value.Val is null || value.Val.Value);

        private string Image(Drawing drawing)
        {
            var embed = drawing.Descendants<A.Blip>().FirstOrDefault()?.Embed?.Value;
            if (embed is null || main.GetPartById(embed) is not ImagePart part) return "";
            using var stream = part.GetStream();
            using var copy = new MemoryStream();
            stream.CopyTo(copy);
            var extent = drawing.Descendants<DocumentFormat.OpenXml.Drawing.Wordprocessing.Extent>().FirstOrDefault();
            var width = extent?.Cx?.Value is long cx ? $" width=\"{cx / 9525}\"" : ""; // EMU → px
            return $"<img src=\"data:{part.ContentType};base64,{Convert.ToBase64String(copy.ToArray())}\"{width}>";
        }

        // ---- tables

        private void Table(Table table, StringBuilder html)
        {
            html.Append("<table>");
            var rows = table.Elements<TableRow>().ToList();
            for (var r = 0; r < rows.Count; r++)
            {
                html.Append("<tr>");
                var cells = rows[r].Elements<TableCell>().ToList();
                for (var c = 0; c < cells.Count; c++)
                {
                    var cell = cells[c];
                    var props = cell.TableCellProperties;
                    var merge = props?.VerticalMerge;
                    if (merge is not null && merge.Val?.Value != MergedCellValues.Restart) continue; // continuation

                    var span = props?.GridSpan?.Val?.Value ?? 1;
                    var rowSpan = merge is null ? 1 : 1 + CountContinuations(rows, r, GridColumn(cells, c));
                    html.Append("<td");
                    if (span > 1) html.Append($" colspan=\"{span}\"");
                    if (rowSpan > 1) html.Append($" rowspan=\"{rowSpan}\"");
                    if (props?.Shading?.Fill?.Value is { Length: 6 } fill && fill != "auto") html.Append($" style=\"background:#{fill}\"");
                    html.Append('>');
                    var inner = new Writer(main);
                    inner.Blocks(cell.ChildElements, html);
                    inner.CloseList(html);
                    html.Append("</td>");
                }
                html.Append("</tr>");
            }
            html.Append("</table>");
        }

        private static int GridColumn(List<TableCell> cells, int index) =>
            cells.Take(index).Sum(c => c.TableCellProperties?.GridSpan?.Val?.Value ?? 1);

        private static int CountContinuations(List<TableRow> rows, int row, int column)
        {
            var count = 0;
            for (var r = row + 1; r < rows.Count; r++)
            {
                var cells = rows[r].Elements<TableCell>().ToList();
                var position = 0;
                TableCell? atColumn = null;
                foreach (var cell in cells)
                {
                    if (position == column) { atColumn = cell; break; }
                    position += cell.TableCellProperties?.GridSpan?.Val?.Value ?? 1;
                }
                var merge = atColumn?.TableCellProperties?.VerticalMerge;
                if (merge is null || merge.Val?.Value == MergedCellValues.Restart) break;
                count++;
            }
            return count;
        }
    }
}
