using System.Globalization;
using System.Text;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using TugaEdit.App.ViewModels;
using TugaEdit.App.Views;
using TugaEdit.Core.Archives;
using TugaEdit.Core.Documents;
using S = DocumentFormat.OpenXml.Spreadsheet;
using W = DocumentFormat.OpenXml.Wordprocessing;

namespace TugaEdit.App.Tests;

public sealed class DocumentTests
{
    // ------------------------------------------------------------------ sample documents

    /// <summary>
    /// A real 2-page PDF: page 1 is 300×200 pt with a black square at (50,50)-(150,130) and some text,
    /// page 2 is A4. Built by hand with correct xref offsets.
    /// </summary>
    internal static byte[] SamplePdf()
    {
        const string content1 = "0 0 0 rg 50 50 100 80 re f BT /F1 18 Tf 170 90 Td (Tuga) Tj ET";
        const string content2 = "BT /F1 24 Tf 72 700 Td (Page two) Tj ET";
        var objects = new[]
        {
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R 4 0 R] /Count 2 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 300 200] /Contents 5 0 R /Resources << /Font << /F1 7 0 R >> >> >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 595 842] /Contents 6 0 R /Resources << /Font << /F1 7 0 R >> >> >>",
            $"<< /Length {content1.Length} >>\nstream\n{content1}\nendstream",
            $"<< /Length {content2.Length} >>\nstream\n{content2}\nendstream",
            "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>",
        };
        var pdf = new StringBuilder("%PDF-1.4\n");
        var offsets = new List<int>();
        for (var i = 0; i < objects.Length; i++)
        {
            offsets.Add(pdf.Length);
            pdf.Append($"{i + 1} 0 obj\n{objects[i]}\nendobj\n");
        }
        var xref = pdf.Length;
        pdf.Append($"xref\n0 {objects.Length + 1}\n0000000000 65535 f \n");
        foreach (var offset in offsets) pdf.Append($"{offset:D10} 00000 n \n");
        pdf.Append($"trailer\n<< /Size {objects.Length + 1} /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF\n");
        return Encoding.ASCII.GetBytes(pdf.ToString());
    }

    // 1×1 red PNG
    private static readonly byte[] RedPixel = Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8DwHwAFBQIAX8jx0gAAAABJRU5ErkJggg==");

    internal static byte[] SampleDocx()
    {
        using var stream = new MemoryStream();
        using (var doc = WordprocessingDocument.Create(stream, WordprocessingDocumentType.Document))
        {
            var main = doc.AddMainDocumentPart();

            // Numbering: numId 1 = bullets, numId 2 = decimal
            var numbering = main.AddNewPart<NumberingDefinitionsPart>();
            numbering.Numbering = new W.Numbering(
                new W.AbstractNum(new W.Level(new W.NumberingFormat { Val = W.NumberFormatValues.Bullet }) { LevelIndex = 0 }) { AbstractNumberId = 10 },
                new W.AbstractNum(new W.Level(new W.NumberingFormat { Val = W.NumberFormatValues.Decimal }) { LevelIndex = 0 }) { AbstractNumberId = 20 },
                new W.NumberingInstance(new W.AbstractNumId { Val = 10 }) { NumberID = 1 },
                new W.NumberingInstance(new W.AbstractNumId { Val = 20 }) { NumberID = 2 });

            var link = main.AddHyperlinkRelationship(new Uri("https://example.com/tuga"), true);
            var image = main.AddImagePart(ImagePartType.Png);
            image.FeedData(new MemoryStream(RedPixel));

            W.Paragraph P(string style, params OpenXmlElement[] runs) =>
                new(new OpenXmlElement[] { new W.ParagraphProperties(new W.ParagraphStyleId { Val = style }) }.Concat(runs));
            W.Run R(string text, W.RunProperties? props = null) =>
                new(props ?? new W.RunProperties(), new W.Text(text) { Space = SpaceProcessingModeValues.Preserve });
            W.Paragraph Item(int numId, string text) =>
                new(new W.ParagraphProperties(new W.NumberingProperties(new W.NumberingLevelReference { Val = 0 }, new W.NumberingId { Val = numId })), R(text));
            W.TableCell Cell(string text, OpenXmlElement? props = null) =>
                new(props is null ? new W.TableCellProperties() : new W.TableCellProperties(props), new W.Paragraph(R(text)));

            var drawing = new W.Drawing(new DocumentFormat.OpenXml.Drawing.Wordprocessing.Inline(
                new DocumentFormat.OpenXml.Drawing.Wordprocessing.Extent { Cx = 952500, Cy = 952500 },
                new DocumentFormat.OpenXml.Drawing.Graphic(new DocumentFormat.OpenXml.Drawing.GraphicData(
                    new DocumentFormat.OpenXml.Drawing.Pictures.Picture(
                        new DocumentFormat.OpenXml.Drawing.Pictures.BlipFill(new DocumentFormat.OpenXml.Drawing.Blip { Embed = main.GetIdOfPart(image) })))
                { Uri = "http://schemas.openxmlformats.org/drawingml/2006/picture" })));

            main.Document = new W.Document(new W.Body(
                P("Title", R("Relatório Tuga")),
                P("Heading2", R("Introdução")),
                new W.Paragraph(
                    R("Texto "), R("negrito", new W.RunProperties(new W.Bold())), R(" e "),
                    R("itálico", new W.RunProperties(new W.Italic())), R(" e "),
                    R("vermelho", new W.RunProperties(new W.Color { Val = "FF0000" })), R(" <script>"),
                    new W.Hyperlink(R("um link")) { Id = link.Id }),
                Item(1, "primeiro"), Item(1, "segundo"),
                Item(2, "passo um"),
                new W.Table(
                    new W.TableRow(Cell("A", new W.GridSpan { Val = 2 }), Cell("B", new W.VerticalMerge { Val = W.MergedCellValues.Restart })),
                    new W.TableRow(Cell("C"), Cell("D"), Cell("", new W.VerticalMerge()))),
                new W.Paragraph(new W.Run(drawing))));
        }
        return stream.ToArray();
    }

    internal static byte[] SampleXlsx()
    {
        using var stream = new MemoryStream();
        using (var doc = SpreadsheetDocument.Create(stream, SpreadsheetDocumentType.Workbook))
        {
            var workbook = doc.AddWorkbookPart();
            workbook.Workbook = new S.Workbook(new S.Sheets());

            var styles = workbook.AddNewPart<WorkbookStylesPart>();
            styles.Stylesheet = new S.Stylesheet(
                new S.Fonts(new S.Font(), new S.Font(new S.Bold())),
                new S.Fills(new S.Fill(new S.PatternFill { PatternType = S.PatternValues.None }),
                            new S.Fill(new S.PatternFill { PatternType = S.PatternValues.Gray125 }),
                            new S.Fill(new S.PatternFill(new S.ForegroundColor { Rgb = "FFFFFF00" }) { PatternType = S.PatternValues.Solid })),
                new S.Borders(new S.Border()),
                new S.CellFormats(
                    new S.CellFormat(),                                            // 0 general
                    new S.CellFormat { NumberFormatId = 9, ApplyNumberFormat = true }, // 1 percent
                    new S.CellFormat { NumberFormatId = 14, ApplyNumberFormat = true },// 2 date
                    new S.CellFormat { FontId = 1, FillId = 2 },                    // 3 bold + yellow
                    new S.CellFormat { NumberFormatId = 4, ApplyNumberFormat = true }));// 4 #,##0.00

            var shared = workbook.AddNewPart<SharedStringTablePart>();
            shared.SharedStringTable = new S.SharedStringTable(
                new S.SharedStringItem(new S.Text("Nome")), new S.SharedStringItem(new S.Text("Taxa")), new S.SharedStringItem(new S.Text("Olá & <adeus>")));

            S.Cell C(string reference, string value, S.CellValues? type = null, uint style = 0, string? formula = null) =>
                new(formula is null ? [new S.CellValue(value)] : [new S.CellFormula(formula), new S.CellValue(value)])
                { CellReference = reference, DataType = type, StyleIndex = style == 0 ? null : style };

            void AddSheet(string name, uint id, S.SheetData data, S.MergeCells? merges = null)
            {
                var part = workbook.AddNewPart<WorksheetPart>();
                part.Worksheet = merges is null ? new S.Worksheet(data) : new S.Worksheet(data, merges);
                workbook.Workbook.Sheets!.Append(new S.Sheet { Name = name, SheetId = id, Id = workbook.GetIdOfPart(part) });
            }

            AddSheet("Resumo", 1, new S.SheetData(
                new S.Row(C("A1", "0", S.CellValues.SharedString, 3), C("B1", "1", S.CellValues.SharedString, 3)) { RowIndex = 1 },
                new S.Row(C("A2", "2", S.CellValues.SharedString), C("B2", "0.25", style: 1)) { RowIndex = 2 },
                new S.Row(C("A3", "45366", style: 2), C("B3", "1234.5", style: 4), C("D3", "1", S.CellValues.Boolean)) { RowIndex = 3 },
                new S.Row(C("A5", "42", formula: "SUM(1,41)")) { RowIndex = 5 }),
                new S.MergeCells(new S.MergeCell { Reference = "A5:B6" }));
            AddSheet("Dados", 2, new S.SheetData(new S.Row(C("C2", "7")) { RowIndex = 2 }));
        }
        return stream.ToArray();
    }

    internal const string SampleRtf = @"{\rtf1\ansi\ansicpg1252\deff0{\fonttbl{\f0 Arial;}}\f0\fs24 Ol\'e1 {\b negrito} e {\i it\'e1lico}\par Linha dois\par}";

    // ------------------------------------------------------------------ PDF

    [Fact]
    public void Pdf_pages_render_with_the_right_size_and_content()
    {
        using var pdf = PdfDocument.Load(SamplePdf());
        Assert.Equal(2, pdf.PageCount);
        Assert.Equal((300d, 200d), pdf.GetPageSize(0));
        Assert.Equal((595d, 842d), pdf.GetPageSize(1));

        var page = pdf.Render(0, 600); // 2 px per point
        Assert.Equal((600, 400), (page.Width, page.Height));

        (byte B, byte G, byte R) Pixel(int x, int yFromTop)
        {
            var i = yFromTop * page.Stride + x * 4;
            return (page.Pixels[i], page.Pixels[i + 1], page.Pixels[i + 2]);
        }
        // Black square: PDF (50..150, 50..130) from the bottom → pixels x 100..300, y (200-130)*2..(200-50)*2
        Assert.Equal((0, 0, 0), Pixel(200, 200));
        Assert.Equal((255, 255, 255), Pixel(20, 20));   // white background
        // "Tuga" text was drawn: some dark pixels right of the square
        var dark = 0;
        for (var y = 160; y < 260; y++)
            for (var x = 340; x < 500; x++)
                if (Pixel(x, y).R < 100) dark++;
        Assert.True(dark > 50, $"text not rendered ({dark} dark pixels)");
    }

    [Fact]
    public void A_damaged_pdf_says_so()
    {
        var error = Assert.Throws<PdfException>(() => PdfDocument.Load(Encoding.ASCII.GetBytes("not a pdf at all")));
        Assert.Contains("damaged", error.Message);
    }

    // ------------------------------------------------------------------ Word / Excel / RTF

    [Fact]
    public void Docx_becomes_html_with_headings_formatting_lists_tables_and_images()
    {
        var html = DocxConverter.ToHtml(SampleDocx(), dark: false);

        Assert.Contains("<h1 class=\"title\">Relatório Tuga</h1>", html);
        Assert.Contains("<h2>Introdução</h2>", html);
        Assert.Contains("<b>negrito</b>", html);
        Assert.Contains("<i>itálico</i>", html);
        Assert.Contains("<span style=\"color:#FF0000\">vermelho</span>", html);
        Assert.Contains("&lt;script&gt;", html);                 // text is escaped
        Assert.DoesNotContain("<script>", html);
        Assert.Contains("<a href=\"https://example.com/tuga\"", html);
        Assert.Contains("<ul><li><p>primeiro</p></li><li><p>segundo</p></li></ul>", html);
        Assert.Contains("<ol><li><p>passo um</p></li></ol>", html);
        Assert.Contains("<td colspan=\"2\">", html);
        Assert.Contains("<td rowspan=\"2\">", html);
        Assert.Contains("src=\"data:image/png;base64,", html);
        Assert.Contains("width=\"100\"", html);                  // 952500 EMU = 100 px
    }

    [Fact]
    public void Xlsx_becomes_html_with_sheets_values_formats_and_merges()
    {
        var html = XlsxConverter.ToHtml(SampleXlsx(), dark: false, CultureInfo.InvariantCulture);

        Assert.Contains(">Resumo</button>", html);
        Assert.Contains(">Dados</button>", html);
        Assert.Contains("font-weight:bold;background:#FFFF00\">Nome<", html);
        Assert.Contains(">Olá &amp; &lt;adeus&gt;<", html);
        Assert.Contains(">25%<", html);            // 0.25 with format 9
        Assert.Contains(">2024-03-15<", html);     // 45366 with format 14
        Assert.Contains(">1,234.50<", html);       // #,##0.00
        Assert.Contains(">TRUE<", html);
        Assert.Contains("colspan=\"2\" rowspan=\"2\" class=\"n\">42<", html); // cached formula result, merged A5:B6
        Assert.Contains("<th>D</th>", html);
        Assert.Contains("<th>C</th>", html);       // second sheet's grid
    }

    [Fact]
    public void Column_letters_round_trip()
    {
        foreach (var (index, name) in new[] { (1, "A"), (26, "Z"), (27, "AA"), (52, "AZ"), (703, "AAA") })
        {
            Assert.Equal(name, XlsxConverter.ColumnName(index));
            Assert.Equal(index, XlsxConverter.ColumnIndex(name + "12"));
        }
    }

    [Fact]
    public void Rtf_becomes_html()
    {
        var html = RtfConverter.ToHtml(Encoding.ASCII.GetBytes(SampleRtf), dark: true);
        Assert.Contains("Olá", html);
        Assert.Contains("negrito</strong>", html);
        Assert.Contains("itálico</em>", html);
        Assert.Contains("Linha dois", html);
    }

    [Fact]
    public void Rtf_css_numbers_use_dots_whatever_the_language()
    {
        var culture = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = new CultureInfo("pt-PT");
            var rtf = @"{\rtf1\ansi{\fonttbl{\f0 Arial;}}\f0\fs21\sa107 Um\par}";
            var html = RtfConverter.ToHtml(Encoding.ASCII.GetBytes(rtf), dark: false);
            Assert.DoesNotMatch(@"\d,\d+(px|pt)", html);
            Assert.Equal("pt-PT", CultureInfo.CurrentCulture.Name); // restored
        }
        finally
        {
            CultureInfo.CurrentCulture = culture;
        }
    }

    // ------------------------------------------------------------------ in the app

    [AvaloniaFact]
    public async Task Clicking_documents_in_the_explorer_previews_them()
    {
        using var env = new TestEnvironment();
        File.WriteAllBytes(Path.Combine(env.Dir.FullName, "a.pdf"), SamplePdf());
        File.WriteAllBytes(Path.Combine(env.Dir.FullName, "b.docx"), SampleDocx());
        File.WriteAllBytes(Path.Combine(env.Dir.FullName, "c.xlsx"), SampleXlsx());
        File.WriteAllBytes(Path.Combine(env.Dir.FullName, "d.rtf"), Encoding.ASCII.GetBytes(SampleRtf));
        File.WriteAllBytes(Path.Combine(env.Dir.FullName, "broken.pdf"), [1, 2, 3]);
        var vm = await env.CreateViewModelAsync();

        await vm.PreviewPathAsync(Path.Combine(env.Dir.FullName, "a.pdf"));
        var pdf = Assert.IsType<DocumentTabViewModel>(vm.ActiveTab);
        Assert.True(pdf.IsPdf);
        Assert.Equal(2, pdf.Pages.Count);
        Assert.Equal(400, pdf.Pages[0].DisplayWidth, 3);   // 300 pt at 96/72
        pdf.ZoomInCommand.Execute(null);
        Assert.Equal(500, pdf.Pages[0].DisplayWidth, 3);
        Assert.Equal("125%", pdf.ZoomText);

        foreach (var (file, text) in new[] { ("b.docx", "Relatório Tuga"), ("c.xlsx", "Resumo"), ("d.rtf", "negrito") })
        {
            await vm.PreviewPathAsync(Path.Combine(env.Dir.FullName, file));
            var doc = Assert.IsType<DocumentTabViewModel>(vm.ActiveTab);
            Assert.True(doc.IsHtml, file);
            Assert.Contains(text, doc.Html);
            Assert.Single(vm.Tabs);                          // all in the one preview tab
        }

        await vm.PreviewPathAsync(Path.Combine(env.Dir.FullName, "broken.pdf"));
        var broken = Assert.IsType<DocumentTabViewModel>(vm.ActiveTab);
        Assert.True(broken.HasError);
        Assert.False(broken.IsPdf);
        Assert.Contains("damaged", broken.ErrorText);
    }

    [AvaloniaFact]
    public async Task Pdf_inside_a_zip_previews_and_pages_render_when_shown()
    {
        using var env = new TestEnvironment();
        var zip = Path.Combine(env.Dir.FullName, "docs.zip");
        using (var archive = System.IO.Compression.ZipFile.Open(zip, System.IO.Compression.ZipArchiveMode.Create))
        using (var entry = archive.CreateEntry("manual/guide.pdf").Open())
            entry.Write(SamplePdf());
        var vm = await env.CreateViewModelAsync();
        var window = new MainWindow { DataContext = vm };
        window.Show();

        await vm.PreviewPathAsync(FileStore.Combine(zip, "manual/guide.pdf"));
        var tab = Assert.IsType<DocumentTabViewModel>(vm.ActiveTab);
        Assert.Equal("guide.pdf", tab.Title);
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();

        var pages = window.GetVisualDescendants().OfType<PdfPageView>().ToList();
        Assert.NotEmpty(pages);                              // the view realized the first page(s)
        var first = tab.Pages[0];
        if (first.Rendering is { } rendering) await rendering;
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        Assert.NotNull(first.Image);
        Assert.Equal(400, first.RenderedWidth);              // 300 pt × 96/72 × headless scaling 1
        // ...and it is what the page view on screen shows (not just a white sheet)
        var shown = pages.First(p => p.DataContext == first).GetVisualDescendants().OfType<Image>().Single();
        Assert.Same(first.Image, shown.Source);

        // Closing the tab frees the bitmaps and the document
        await vm.CloseTabCommand.ExecuteAsync(tab);
        Assert.Null(first.Image);
        window.Close();
    }
}
