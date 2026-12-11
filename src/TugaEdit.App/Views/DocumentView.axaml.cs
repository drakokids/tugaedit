using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using TugaEdit.App.ViewModels;

namespace TugaEdit.App.Views;

public partial class DocumentView : UserControl
{
    private NativeWebView? _web;

    public DocumentView()
    {
        InitializeComponent();
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        ShowHtml();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        ShowHtml();
    }

    /// <summary>The web view is only created for Word / Excel / RTF (PDFs don't need one).</summary>
    private void ShowHtml()
    {
        if (DataContext is not DocumentTabViewModel { IsHtml: true, Html: { } html } || VisualRoot is null) return;
        if (_web is null)
        {
            _web = new NativeWebView();
            WebHost.Children.Add(_web);
        }
        _web.NavigateToString(html);
    }
}
