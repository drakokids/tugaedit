using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using TugaEdit.App.ViewModels;

namespace TugaEdit.App.Views;

/// <summary>
/// A PDF page on screen. The list virtualizes, so a page view exists (or is recycled for another page)
/// only while near the viewport: that's when the page is rendered, and it's released when it leaves.
/// </summary>
public sealed class PdfPageView : Border
{
    private PdfPageViewModel? _page;

    public PdfPageView()
    {
        Background = Brushes.White;
        Margin = new Thickness(0, 0, 0, 12);
        HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center;
        BoxShadow = BoxShadows.Parse("0 1 6 0 #50000000");
        // The page image (Child) is bound to PdfPageViewModel.Image in DocumentView's item template.
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (ReferenceEquals(DataContext, _page)) return;
        _page?.Release();                   // container recycled for another page
        _page = DataContext as PdfPageViewModel;
        if (_page is not null && VisualRoot is not null) Realize();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (_page is not null) Realize();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _page?.Release();
        base.OnDetachedFromVisualTree(e);
    }

    private void Realize() => _page!.Realize(TopLevel.GetTopLevel(this)?.RenderScaling ?? 1);
}
