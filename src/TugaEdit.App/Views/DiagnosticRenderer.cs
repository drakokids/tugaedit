using Avalonia;
using Avalonia.Media;
using AvaloniaEdit.Document;
using AvaloniaEdit.Rendering;
using TugaEdit.Core.Lsp;

namespace TugaEdit.App.Views;

/// <summary>Wavy underlines under the language servers' problems (red errors, orange warnings, blue information).</summary>
public sealed class DiagnosticRenderer(Func<IReadOnlyList<LspDiagnostic>> diagnostics) : IBackgroundRenderer
{
    private static readonly IPen Error = new Pen(new SolidColorBrush(Color.Parse("#E51400")), 1);
    private static readonly IPen Warning = new Pen(new SolidColorBrush(Color.Parse("#D79B00")), 1);
    private static readonly IPen Information = new Pen(new SolidColorBrush(Color.Parse("#1A85FF")), 1);
    private static readonly IPen Hint = new Pen(new SolidColorBrush(Color.Parse("#808080")), 1, new DashStyle([1, 2], 0));

    public KnownLayer Layer => KnownLayer.Selection;

    public void Draw(TextView textView, DrawingContext drawingContext)
    {
        var list = diagnostics();
        if (list.Count == 0 || !textView.VisualLinesValid || textView.VisualLines.Count == 0 || textView.Document is not { } document) return;
        var firstLine = textView.VisualLines[0].FirstDocumentLine.LineNumber - 1;
        var lastLine = textView.VisualLines[^1].LastDocumentLine.LineNumber - 1;

        // Worse ones last, so they are drawn on top.
        foreach (var d in list.Where(d => d.Range.End.Line >= firstLine && d.Range.Start.Line <= lastLine).OrderByDescending(d => d.Severity))
        {
            var start = Offset(document, d.Range.Start);
            var end = Offset(document, d.Range.End);
            if (end <= start)
            {
                // An empty range: underline the word (or character) there.
                end = Math.Min(document.TextLength, start + 1);
                while (end < document.TextLength && char.IsLetterOrDigit(document.GetCharAt(end))) end++;
                if (end <= start && start > 0) start--;
            }
            if (end <= start) continue;
            var pen = d.Severity switch
            {
                LspSeverity.Error => Error,
                LspSeverity.Warning => Warning,
                LspSeverity.Information => Information,
                _ => Hint,
            };
            foreach (var rect in BackgroundGeometryBuilder.GetRectsForSegment(textView, new TextSegment { StartOffset = start, EndOffset = end }))
            {
                if (d.Severity == LspSeverity.Hint)
                    drawingContext.DrawLine(pen, new Point(rect.Left, rect.Bottom - 1), new Point(rect.Right, rect.Bottom - 1));
                else
                    drawingContext.DrawGeometry(null, pen, Wave(rect));
            }
        }
    }

    private static int Offset(TextDocument document, LspPosition position)
    {
        if (position.Line >= document.LineCount) return document.TextLength;
        var line = document.GetLineByNumber(position.Line + 1);
        return line.Offset + Math.Clamp(position.Character, 0, line.Length);
    }

    private static StreamGeometry Wave(Rect rect)
    {
        var geometry = new StreamGeometry();
        using var context = geometry.Open();
        var y = rect.Bottom - 1.5;
        var x = rect.Left;
        context.BeginFigure(new Point(x, y), false);
        var up = true;
        while (x < rect.Right)
        {
            x = Math.Min(x + 2, rect.Right);
            context.LineTo(new Point(x, up ? y - 2 : y));
            up = !up;
        }
        context.EndFigure(false);
        return geometry;
    }
}
