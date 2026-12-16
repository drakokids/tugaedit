using Avalonia;
using Avalonia.Media;
using AvaloniaEdit.Rendering;

namespace TugaEdit.App.Views;

/// <summary>
/// Colors changed lines of one side of the compare view. A range with no lines (a deletion seen from the
/// other side) is drawn as a thin line where the text was.
/// </summary>
public sealed class DiffLineRenderer(Func<IEnumerable<(int Start, int Count)>> ranges, IBrush fill, IBrush marker) : IBackgroundRenderer
{
    public KnownLayer Layer => KnownLayer.Background;

    public void Draw(TextView textView, DrawingContext drawingContext)
    {
        if (!textView.VisualLinesValid || textView.VisualLines.Count == 0) return;
        var width = Math.Max(textView.Bounds.Width, textView.DocumentHeight > 0 ? textView.Bounds.Width : 0);
        var first = textView.VisualLines[0].FirstDocumentLine.LineNumber;
        var last = textView.VisualLines[^1].LastDocumentLine.LineNumber;
        var lineCount = textView.Document?.LineCount ?? 0;

        foreach (var (start, count) in ranges())
        {
            if (count == 0)
            {
                // Between lines: the top of line start+1 (or the bottom of the last line).
                var number = start + 1;
                double y;
                if (number <= lineCount) y = textView.GetVisualTopByDocumentLine(number);
                else if (lineCount > 0) y = textView.GetVisualTopByDocumentLine(lineCount) + textView.DefaultLineHeight;
                else y = 0;
                y -= textView.ScrollOffset.Y;
                drawingContext.FillRectangle(marker, new Rect(0, y - 1, width, 2));
                continue;
            }
            var from = Math.Max(start + 1, first);
            var to = Math.Min(start + count, last);
            if (from > to) continue;
            var top = textView.GetVisualTopByDocumentLine(from) - textView.ScrollOffset.Y;
            var bottom = (to < lineCount ? textView.GetVisualTopByDocumentLine(to + 1) : textView.GetVisualTopByDocumentLine(to) + textView.DefaultLineHeight)
                         - textView.ScrollOffset.Y;
            drawingContext.FillRectangle(fill, new Rect(0, top, width, bottom - top));
        }
    }
}
