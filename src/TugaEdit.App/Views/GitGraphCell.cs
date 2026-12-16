using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using TugaEdit.Core.Git;

namespace TugaEdit.App.Views;

/// <summary>Draws one row of the history graph: lines of the branches and the commit's dot.</summary>
public sealed class GitGraphCell : Control
{
    public const double LaneWidth = 14;

    public static readonly StyledProperty<GraphRow?> RowProperty =
        AvaloniaProperty.Register<GitGraphCell, GraphRow?>(nameof(Row));

    public GraphRow? Row
    {
        get => GetValue(RowProperty);
        set => SetValue(RowProperty, value);
    }

    /// <summary>Lane colors (cycled): readable on light and dark themes.</summary>
    private static readonly IBrush[] Palette =
    [
        new SolidColorBrush(Color.Parse("#2EA043")), new SolidColorBrush(Color.Parse("#1F78D1")),
        new SolidColorBrush(Color.Parse("#D73A49")), new SolidColorBrush(Color.Parse("#B07D2B")),
        new SolidColorBrush(Color.Parse("#8250DF")), new SolidColorBrush(Color.Parse("#0E9F9F")),
        new SolidColorBrush(Color.Parse("#E36209")), new SolidColorBrush(Color.Parse("#BF3989")),
    ];

    public static IBrush ColorOf(int index) => Palette[((index % Palette.Length) + Palette.Length) % Palette.Length];

    static GitGraphCell()
    {
        AffectsRender<GitGraphCell>(RowProperty);
        AffectsMeasure<GitGraphCell>(RowProperty);
    }

    protected override Size MeasureOverride(Size availableSize) =>
        new(Row is { } row ? row.Width * LaneWidth + 4 : 0, 0);

    public override void Render(DrawingContext context)
    {
        if (Row is not { } row) return;
        var h = Bounds.Height;
        var mid = h / 2;
        double X(int lane) => LaneWidth / 2 + lane * LaneWidth + 2;

        foreach (var segment in row.Segments)
        {
            var pen = new Pen(ColorOf(segment.Color), 2);
            var (from, to) = segment.Kind switch
            {
                GraphSegmentKind.TopToNode => (new Point(X(segment.From), 0), new Point(X(segment.To), mid)),
                GraphSegmentKind.NodeToBottom => (new Point(X(segment.From), mid), new Point(X(segment.To), h)),
                _ => (new Point(X(segment.From), 0), new Point(X(segment.To), h)),
            };
            if (from.X == to.X)
            {
                context.DrawLine(pen, from, to);
                continue;
            }
            // Smooth curve between lanes.
            var geometry = new StreamGeometry();
            using (var g = geometry.Open())
            {
                g.BeginFigure(from, false);
                var midY = (from.Y + to.Y) / 2;
                g.CubicBezierTo(new Point(from.X, midY), new Point(to.X, midY), to);
                g.EndFigure(false);
            }
            context.DrawGeometry(null, pen, geometry);
        }

        var brush = ColorOf(row.Color);
        var center = new Point(X(row.Lane), mid);
        if (row.Commit.IsMerge)
            context.DrawEllipse(Brushes.Transparent, new Pen(brush, 2), center, 3.5, 3.5);
        else
            context.DrawEllipse(brush, new Pen(Brushes.White, 1), center, 4, 4);
    }
}
