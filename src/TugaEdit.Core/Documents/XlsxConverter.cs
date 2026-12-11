using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Spreadsheet;
using static TugaEdit.Core.Documents.DocumentHtml;

namespace TugaEdit.Core.Documents;

/// <summary>
/// Excel (.xlsx) → HTML: one tab per sheet, a grid with column letters and row numbers, values as
/// Excel shows them (cached formula results, dates, percentages, decimals), merged cells, bold and fills.
/// Big sheets are cut to <see cref="MaxRows"/> × <see cref="MaxColumns"/>.
/// </summary>
public static partial class XlsxConverter
{
    public const int MaxRows = 2000;
    public const int MaxColumns = 200;

    public static string ToHtml(byte[] bytes, bool dark, CultureInfo? culture = null)
    {
        culture ??= CultureInfo.CurrentCulture;
        using var stream = new MemoryStream(bytes);
        using var document = SpreadsheetDocument.Open(stream, false);
        var workbook = document.WorkbookPart ?? throw new InvalidDataException("No workbook.");
        var shared = workbook.SharedStringTablePart?.SharedStringTable?.Elements<SharedStringItem>().Select(i => i.InnerText).ToArray() ?? [];
        var styles = new Styles(workbook.WorkbookStylesPart?.Stylesheet);

        var sheets = workbook.Workbook?.Sheets?.Elements<Sheet>()
            .Where(s => s.State?.Value != SheetStateValues.VeryHidden).ToList() ?? [];

        var tabs = new StringBuilder("<div class=\"tabs\">");
        var bodies = new StringBuilder();
        for (var i = 0; i < sheets.Count; i++)
        {
            var sheet = sheets[i];
            tabs.Append($"<button class=\"tab{(i == 0 ? " active" : "")}\" onclick=\"show({i})\">{Encode(sheet.Name?.Value)}</button>");
            bodies.Append($"<div class=\"sheet-body\" id=\"s{i}\"{(i == 0 ? "" : " hidden")}>");
            if (sheet.Id?.Value is { } id && workbook.GetPartById(id) is WorksheetPart part)
                Sheet(part.Worksheet, shared, styles, culture, bodies);
            else
                bodies.Append("<p class=\"note\">(chart sheet)</p>");
            bodies.Append("</div>");
        }
        tabs.Append("</div>");

        var fg = dark ? "#ddd" : "#333";
        var css = $$"""
            body { padding: 0; }
            .tabs { position: sticky; top: 0; z-index: 2; display: flex; gap: 2px; padding: 6px 8px 0; background: {{(dark ? "#2b2b2b" : "#e9e9e9")}}; }
            .tab { border: 0; padding: 6px 14px; border-radius: 6px 6px 0 0; background: transparent; color: {{fg}}; font: inherit; cursor: pointer; }
            .tab.active { background: #fff; color: #1f1f1f; font-weight: 600; }
            .sheet-body { overflow: auto; background: #fff; }
            table.grid { border-collapse: collapse; font-size: 13px; }
            .grid td, .grid th { border: 1px solid #d4d4d4; padding: 2px 6px; white-space: nowrap; height: 20px; }
            .grid th { background: #f3f3f3; color: #666; font-weight: normal; position: sticky; }
            .grid thead th { top: 0; z-index: 1; }
            .grid tbody th { left: 0; text-align: right; min-width: 32px; }
            .grid td.n { text-align: right; }
            .note { margin: 8px 12px; }
            """;
        const string script = """
            function show(i) {
              document.querySelectorAll('.sheet-body').forEach((b, j) => b.hidden = j !== i);
              document.querySelectorAll('.tab').forEach((t, j) => t.classList.toggle('active', j === i));
            }
            """;
        return Page(tabs.ToString() + bodies, dark, css, script);
    }

    private static void Sheet(Worksheet? worksheet, string[] shared, Styles styles, CultureInfo culture, StringBuilder html)
    {
        var data = worksheet?.GetFirstChild<SheetData>();
        var rows = new SortedDictionary<int, Dictionary<int, Cell>>();
        var maxColumn = 0;
        var truncated = false;

        foreach (var row in data?.Elements<Row>() ?? [])
        {
            var rowIndex = (int)(row.RowIndex?.Value ?? (uint)(rows.Count + 1));
            if (rowIndex > MaxRows) { truncated = true; break; }
            var cells = new Dictionary<int, Cell>();
            var next = 1;
            foreach (var cell in row.Elements<Cell>())
            {
                var column = cell.CellReference?.Value is { } reference ? ColumnIndex(reference) : next;
                next = column + 1;
                if (column > MaxColumns) { truncated = true; continue; }
                cells[column] = cell;
                maxColumn = Math.Max(maxColumn, column);
            }
            rows[rowIndex] = cells;
        }

        if (rows.Count == 0 || maxColumn == 0)
        {
            html.Append("<p class=\"note\">—</p>");
            return;
        }

        // Merged ranges: top-left gets colspan/rowspan, the rest is skipped
        var spans = new Dictionary<(int Row, int Col), (int Rows, int Cols)>();
        var covered = new HashSet<(int, int)>();
        foreach (var merge in worksheet?.GetFirstChild<MergeCells>()?.Elements<MergeCell>() ?? [])
        {
            if (merge.Reference?.Value?.Split(':') is not [var from, var to]) continue;
            var (r1, c1) = (RowIndex(from), ColumnIndex(from));
            var (r2, c2) = (RowIndex(to), ColumnIndex(to));
            spans[(r1, c1)] = (r2 - r1 + 1, c2 - c1 + 1);
            for (var r = r1; r <= r2; r++)
                for (var c = c1; c <= c2; c++)
                    if (r != r1 || c != c1) covered.Add((r, c));
        }

        var lastRow = rows.Keys.Max();
        html.Append("<table class=\"grid\"><thead><tr><th></th>");
        for (var c = 1; c <= maxColumn; c++) html.Append($"<th>{ColumnName(c)}</th>");
        html.Append("</tr></thead><tbody>");
        for (var r = 1; r <= lastRow; r++)
        {
            rows.TryGetValue(r, out var cells);
            html.Append($"<tr><th>{r}</th>");
            for (var c = 1; c <= maxColumn; c++)
            {
                if (covered.Contains((r, c))) continue;
                var cell = cells?.GetValueOrDefault(c);
                var (text, numeric) = cell is null ? ("", false) : Value(cell, shared, styles, culture);
                var style = cell is null ? "" : styles.Css(cell.StyleIndex?.Value ?? 0);
                html.Append("<td");
                if (spans.TryGetValue((r, c), out var span))
                {
                    if (span.Cols > 1) html.Append($" colspan=\"{span.Cols}\"");
                    if (span.Rows > 1) html.Append($" rowspan=\"{span.Rows}\"");
                }
                if (numeric) html.Append(" class=\"n\"");
                if (style.Length > 0) html.Append($" style=\"{style}\"");
                html.Append('>').Append(Encode(text)).Append("</td>");
            }
            html.Append("</tr>");
        }
        html.Append("</tbody></table>");
        if (truncated)
            html.Append($"<p class=\"note\">… (preview limited to {MaxRows} rows × {MaxColumns} columns)</p>");
    }

    /// <summary>The text Excel would show, and whether it's a number (right-aligned).</summary>
    internal static (string Text, bool Numeric) Value(Cell cell, string[] shared, Styles styles, CultureInfo culture)
    {
        var raw = cell.CellValue?.Text ?? "";
        var type = cell.DataType?.Value;

        if (type == CellValues.SharedString)
            return (int.TryParse(raw, out var i) && i >= 0 && i < shared.Length ? shared[i] : "", false);
        if (type == CellValues.InlineString) return (cell.InlineString?.InnerText ?? "", false);
        if (type == CellValues.Boolean) return (raw == "1" ? "TRUE" : "FALSE", false);
        if (type == CellValues.String || type == CellValues.Error) return (raw, false);
        if (raw.Length == 0) return ("", false);
        if (!double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var number)) return (raw, false);

        return (styles.Format(cell.StyleIndex?.Value ?? 0, number, culture), true);
    }

    public static int ColumnIndex(string reference)
    {
        var index = 0;
        foreach (var ch in reference)
        {
            if (!char.IsLetter(ch)) break;
            index = index * 26 + (char.ToUpperInvariant(ch) - 'A' + 1);
        }
        return index;
    }

    private static int RowIndex(string reference) =>
        int.TryParse(new string(reference.SkipWhile(char.IsLetter).ToArray()), out var row) ? row : 1;

    public static string ColumnName(int index)
    {
        var name = "";
        while (index > 0)
        {
            index--;
            name = (char)('A' + index % 26) + name;
            index /= 26;
        }
        return name;
    }

    /// <summary>Number formats, fonts and fills of the workbook.</summary>
    internal sealed partial class Styles(Stylesheet? stylesheet)
    {
        private readonly CellFormat[] _formats = stylesheet?.CellFormats?.Elements<CellFormat>().ToArray() ?? [];
        private readonly Font[] _fonts = stylesheet?.Fonts?.Elements<Font>().ToArray() ?? [];
        private readonly Fill[] _fills = stylesheet?.Fills?.Elements<Fill>().ToArray() ?? [];
        private readonly Dictionary<uint, string> _custom = stylesheet?.NumberingFormats?.Elements<NumberingFormat>()
            .Where(f => f.NumberFormatId is not null)
            .ToDictionary(f => f.NumberFormatId!.Value, f => f.FormatCode?.Value ?? "") ?? [];

        private static readonly Dictionary<uint, string> BuiltIn = new()
        {
            [1] = "0", [2] = "0.00", [3] = "#,##0", [4] = "#,##0.00", [9] = "0%", [10] = "0.00%", [11] = "0.00E+00",
            [14] = "yyyy-mm-dd", [15] = "d-mmm-yy", [16] = "d-mmm", [17] = "mmm-yy", [18] = "h:mm AM/PM",
            [19] = "h:mm:ss AM/PM", [20] = "h:mm", [21] = "h:mm:ss", [22] = "yyyy-mm-dd h:mm",
            [45] = "mm:ss", [46] = "[h]:mm:ss", [47] = "mm:ss.0", [49] = "@",
        };

        private string FormatCode(uint styleIndex)
        {
            if (styleIndex >= _formats.Length) return "General";
            var id = _formats[styleIndex].NumberFormatId?.Value ?? 0;
            return _custom.GetValueOrDefault(id) ?? BuiltIn.GetValueOrDefault(id) ?? "General";
        }

        [GeneratedRegex("\"[^\"]*\"|\\[[^\\]]*\\]|\\\\.")]
        private static partial Regex QuotedOrBracketed();

        public string Format(uint styleIndex, double value, CultureInfo culture)
        {
            var code = FormatCode(styleIndex).Split(';')[0];
            var bare = QuotedOrBracketed().Replace(code, "");

            var isDate = Regex.IsMatch(bare, "[dDyY]") || Regex.IsMatch(bare, "[hH]") || Regex.IsMatch(bare, "(?<![0#])[sS]");
            if (isDate && !code.Equals("General", StringComparison.OrdinalIgnoreCase) && value is > -657435 and < 2958466)
            {
                var date = DateTime.FromOADate(value);
                var hasDate = Regex.IsMatch(bare, "[dDyY]") || (Regex.IsMatch(bare, "[mM]") && !Regex.IsMatch(bare, "[hHsS]"));
                var hasTime = Regex.IsMatch(bare, "[hHsS]");
                return hasDate && hasTime ? date.ToString("yyyy-MM-dd HH:mm", culture)
                    : hasTime ? date.ToString(bare.Contains('s', StringComparison.OrdinalIgnoreCase) ? "HH:mm:ss" : "HH:mm", culture)
                    : date.ToString("yyyy-MM-dd", culture);
            }

            var decimals = bare.Contains('.') ? bare[(bare.IndexOf('.') + 1)..].TakeWhile(c => c is '0' or '#').Count() : 0;
            if (bare.Contains('%')) return (value * 100).ToString("F" + decimals, culture) + "%";
            if (bare.Contains('E', StringComparison.OrdinalIgnoreCase) && bare.Contains('+')) return value.ToString("0." + new string('0', Math.Max(decimals, 1)) + "E+00", culture);
            if (code.Equals("General", StringComparison.OrdinalIgnoreCase) || code == "@")
                return Math.Abs(value) >= 1e11 || (value != 0 && Math.Abs(value) < 1e-9)
                    ? value.ToString("0.#####E+00", culture)
                    : Math.Round(value, 10).ToString("0.##########", culture);
            return value.ToString((bare.Contains(',') ? "N" : "F") + decimals, culture);
        }

        public string Css(uint styleIndex)
        {
            if (styleIndex >= _formats.Length) return "";
            var format = _formats[styleIndex];
            var css = new List<string>();
            if (format.FontId?.Value is { } fontId && fontId < _fonts.Length)
            {
                var font = _fonts[fontId];
                if (font.Bold is not null && (font.Bold.Val?.Value ?? true)) css.Add("font-weight:bold");
                if (font.Italic is not null && (font.Italic.Val?.Value ?? true)) css.Add("font-style:italic");
                if (Rgb(font.Color?.Rgb?.Value) is { } color && color != "#000000") css.Add($"color:{color}");
            }
            if (format.FillId?.Value is { } fillId && fillId < _fills.Length
                && _fills[fillId].PatternFill is { PatternType.Value: var pattern } fill && pattern == PatternValues.Solid
                && Rgb(fill.ForegroundColor?.Rgb?.Value) is { } background)
                css.Add($"background:{background}");
            if (format.Alignment?.Horizontal?.Value is { } align)
            {
                if (align == HorizontalAlignmentValues.Center) css.Add("text-align:center");
                else if (align == HorizontalAlignmentValues.Right) css.Add("text-align:right");
                else if (align == HorizontalAlignmentValues.Left) css.Add("text-align:left");
            }
            return string.Join(';', css);
        }

        private static string? Rgb(string? argb) => argb is { Length: 8 } ? "#" + argb[2..] : argb is { Length: 6 } ? "#" + argb : null;
    }
}
