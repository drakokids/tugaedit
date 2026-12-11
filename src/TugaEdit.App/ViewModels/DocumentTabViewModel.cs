using System.Collections.ObjectModel;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using TugaEdit.App.Localization;
using TugaEdit.Core.Archives;
using TugaEdit.Core.Documents;
using TugaEdit.Core.Models;

namespace TugaEdit.App.ViewModels;

/// <summary>
/// Preview of a document: PDF pages rendered by PDFium (only the visible ones), or Word / Excel / RTF
/// converted to HTML and shown in a web view. Read-only; "Open in app" hands it to the external app.
/// </summary>
public sealed partial class DocumentTabViewModel : TabViewModel
{
    private readonly Action<string, FileCategory> _openExternal;
    private PdfDocument? _pdf;

    private DocumentTabViewModel(string filePath, DocumentKind kind, Action<string, FileCategory> openExternal)
        : base(filePath, isPreview: true)
    {
        Kind = kind;
        _openExternal = openExternal;
    }

    /// <summary>Reads and converts the document off the UI thread. Errors end up in <see cref="Error"/>.</summary>
    public static async Task<DocumentTabViewModel> LoadAsync(string path, bool dark, Action<string, FileCategory> openExternal)
    {
        var tab = new DocumentTabViewModel(path, DocumentPreview.KindOf(path), openExternal);
        try
        {
            var bytes = await Task.Run(() => FileStore.ReadAllBytes(path));
            tab.SizeText = FormatSize(bytes.Length);
            if (tab.Kind == DocumentKind.Pdf)
            {
                var pdf = await Task.Run(() => PdfDocument.Load(bytes));
                tab._pdf = pdf;
                for (var i = 0; i < pdf.PageCount; i++)
                {
                    var (width, height) = pdf.GetPageSize(i);
                    tab.Pages.Add(new PdfPageViewModel(tab, i, width, height));
                }
            }
            else
            {
                tab.Html = await Task.Run(() => DocumentPreview.ToHtml(tab.Kind, bytes, dark));
            }
        }
        catch (Exception e) // any failure (damaged file, password, native lib missing) → message card
        {
            tab.Error = e.Message;
        }
        return tab;
    }

    public DocumentKind Kind { get; }
    public bool IsPdf => Kind == DocumentKind.Pdf && !HasError;
    public bool IsHtml => Html is not null && !HasError;

    public ObservableCollection<PdfPageViewModel> Pages { get; } = [];

    /// <summary>Converted Word / Excel / RTF document.</summary>
    public string? Html { get; private set; }

    public string SizeText { get; private set; } = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError), nameof(IsPdf), nameof(IsHtml), nameof(ErrorText))]
    private string? _error;

    public bool HasError => Error is not null;
    public string ErrorText => Error is null ? "" : Loc.Instance.Format("Document_Error", Error);

    public string KindText => Kind switch
    {
        DocumentKind.Pdf => "PDF",
        DocumentKind.Word => "Word",
        DocumentKind.Excel => "Excel",
        DocumentKind.Rtf => "RTF",
        _ => Loc.Instance.Plain("Category_Document"),
    };

    public string PagesText => IsPdf ? Loc.Instance.Format("Document_Pages", Pages.Count) : "";

    // ---- zoom (PDF)

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ZoomText))]
    private double _zoom = 1.0;

    public string ZoomText => $"{Zoom * 100:0}%";

    partial void OnZoomChanged(double value)
    {
        foreach (var page in Pages) page.OnZoomChanged();
    }

    [RelayCommand]
    private void ZoomIn() => Zoom = Math.Min(4, Math.Round(Zoom * 1.25, 2));

    [RelayCommand]
    private void ZoomOut() => Zoom = Math.Max(0.25, Math.Round(Zoom / 1.25, 2));

    [RelayCommand]
    private void ZoomReset() => Zoom = 1;

    [RelayCommand]
    private void OpenExternal() => _openExternal(FilePath!, FileCategory.Document);

    internal PdfPageImage? RenderPage(int index, int width)
    {
        var pdf = _pdf;
        if (pdf is null) return null;
        try { return pdf.Render(index, width); }
        catch (ObjectDisposedException) { return null; } // tab closed while rendering
    }

    protected override void RefreshTexts()
    {
        base.RefreshTexts();
        OnPropertyChanged(nameof(PagesText));
        OnPropertyChanged(nameof(ErrorText));
        OnPropertyChanged(nameof(KindText));
    }

    private static string FormatSize(long bytes)
    {
        string[] units = ["B", "KB", "MB", "GB"];
        double size = bytes;
        var unit = 0;
        while (size >= 1024 && unit < units.Length - 1) { size /= 1024; unit++; }
        return $"{size:0.#} {units[unit]}";
    }

    public override void Dispose()
    {
        foreach (var page in Pages) page.Release();
        _pdf?.Dispose();
        _pdf = null;
        base.Dispose();
    }
}

/// <summary>One PDF page. The bitmap exists only while the page is on screen (see PdfPageView).</summary>
public sealed partial class PdfPageViewModel(DocumentTabViewModel owner, int index, double widthPoints, double heightPoints)
    : ObservableObject
{
    private double _scaling = 1;
    private int _requestedWidth;
    private bool _realized;

    public int Index { get; } = index;
    public int Number => Index + 1;

    /// <summary>On-screen size in device-independent pixels (1 pt = 96/72 px at 100%).</summary>
    public double DisplayWidth => widthPoints * 96 / 72 * owner.Zoom;
    public double DisplayHeight => heightPoints * 96 / 72 * owner.Zoom;

    [ObservableProperty]
    private Bitmap? _image;

    /// <summary>Width in pixels of the page currently shown (0 = none).</summary>
    public int RenderedWidth { get; private set; }

    /// <summary>The page scrolled into view: render it at the screen's pixel density.</summary>
    public void Realize(double scaling)
    {
        _realized = true;
        _scaling = scaling;
        Render();
    }

    /// <summary>Scrolled away: free the bitmap (big PDFs would otherwise eat memory).</summary>
    public void Release()
    {
        _realized = false;
        _requestedWidth = 0;
        var old = Image;
        Image = null;
        RenderedWidth = 0;
        old?.Dispose();
    }

    internal void OnZoomChanged()
    {
        OnPropertyChanged(nameof(DisplayWidth));
        OnPropertyChanged(nameof(DisplayHeight));
        if (_realized) Render();
    }

    /// <summary>Completes when the current render is shown (tests wait on it).</summary>
    public Task? Rendering { get; private set; }

    private void Render()
    {
        var width = (int)Math.Ceiling(DisplayWidth * _scaling);
        if (width == _requestedWidth) return;
        _requestedWidth = width;

        Rendering = Task.Run(() =>
        {
            var page = owner.RenderPage(Index, width);
            if (page is null) return null;
            var pinned = System.Runtime.InteropServices.GCHandle.Alloc(page.Pixels, System.Runtime.InteropServices.GCHandleType.Pinned);
            try
            {
                // The Bitmap copies the pixels.
                return new Bitmap(PixelFormat.Bgra8888, AlphaFormat.Opaque, pinned.AddrOfPinnedObject(),
                    new PixelSize(page.Width, page.Height), new Vector(96, 96), page.Stride);
            }
            finally
            {
                pinned.Free();
            }
        }).ContinueWith(t =>
        {
            var bitmap = t.IsCompletedSuccessfully ? t.Result : null;
            return Dispatcher.UIThread.InvokeAsync(() =>
            {
                if (!_realized || width != _requestedWidth) { bitmap?.Dispose(); return; } // stale
                var old = Image;
                Image = bitmap;
                RenderedWidth = bitmap is null ? 0 : width;
                old?.Dispose();
            }).GetTask();
        }, TaskScheduler.Default).Unwrap();
    }
}
