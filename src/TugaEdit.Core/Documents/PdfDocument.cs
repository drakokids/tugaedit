using System.Runtime.InteropServices;

namespace TugaEdit.Core.Documents;

/// <summary>A rendered PDF page: 32-bit BGRA pixels (opaque, white background).</summary>
public sealed record PdfPageImage(int Width, int Height, int Stride, byte[] Pixels);

public sealed class PdfException(string message) : Exception(message);

/// <summary>
/// A PDF opened with PDFium (the engine in Chrome), through its C API. The native library ships per OS
/// in the bblanchon.PDFium.* packages. PDFium isn't thread-safe: every call goes through one lock.
/// </summary>
public sealed class PdfDocument : IDisposable
{
    private static readonly object Gate = new();
    private static bool _initialized;

    private IntPtr _document;
    private IntPtr _data; // PDFium reads from this buffer for as long as the document is open

    private PdfDocument(IntPtr document, IntPtr data, int pageCount)
    {
        _document = document;
        _data = data;
        PageCount = pageCount;
    }

    public int PageCount { get; }

    public static PdfDocument Load(byte[] bytes, string? password = null)
    {
        lock (Gate)
        {
            if (!_initialized)
            {
                Native.FPDF_InitLibrary();
                _initialized = true;
            }

            var data = Marshal.AllocHGlobal(bytes.Length);
            Marshal.Copy(bytes, 0, data, bytes.Length);
            var document = Native.FPDF_LoadMemDocument(data, bytes.Length, password);
            if (document == IntPtr.Zero)
            {
                var error = Native.FPDF_GetLastError();
                Marshal.FreeHGlobal(data);
                throw new PdfException(error switch
                {
                    3 => "Not a PDF, or the file is damaged.",
                    4 => "The PDF is password-protected.",
                    5 => "The PDF uses an unsupported security handler.",
                    _ => $"The PDF can't be opened (PDFium error {error}).",
                });
            }
            return new PdfDocument(document, data, Native.FPDF_GetPageCount(document));
        }
    }

    /// <summary>Page size in points (1/72 inch).</summary>
    public (double Width, double Height) GetPageSize(int index)
    {
        lock (Gate)
        {
            ThrowIfDisposed();
            return Native.FPDF_GetPageSizeByIndex(_document, index, out var width, out var height) != 0
                ? (width, height)
                : (612, 792); // US Letter, if PDFium can't tell
        }
    }

    /// <summary>Renders page <paramref name="index"/> at <paramref name="width"/> pixels wide.</summary>
    public PdfPageImage Render(int index, int width)
    {
        var (pageWidth, pageHeight) = GetPageSize(index);
        width = Math.Clamp(width, 16, 8000);
        var height = Math.Max(1, (int)Math.Round(pageHeight * width / pageWidth));
        var stride = width * 4;
        var pixels = new byte[stride * height];

        lock (Gate)
        {
            ThrowIfDisposed();
            var handle = GCHandle.Alloc(pixels, GCHandleType.Pinned);
            var bitmap = IntPtr.Zero;
            var page = IntPtr.Zero;
            try
            {
                bitmap = Native.FPDFBitmap_CreateEx(width, height, Native.BitmapBgra, handle.AddrOfPinnedObject(), stride);
                Native.FPDFBitmap_FillRect(bitmap, 0, 0, width, height, 0xFFFFFFFF);
                page = Native.FPDF_LoadPage(_document, index);
                if (page == IntPtr.Zero) throw new PdfException($"Page {index + 1} can't be read.");
                Native.FPDF_RenderPageBitmap(bitmap, page, 0, 0, width, height, 0, Native.RenderAnnotations);
            }
            finally
            {
                if (page != IntPtr.Zero) Native.FPDF_ClosePage(page);
                if (bitmap != IntPtr.Zero) Native.FPDFBitmap_Destroy(bitmap);
                handle.Free();
            }
        }
        return new PdfPageImage(width, height, stride, pixels);
    }

    private void ThrowIfDisposed() => ObjectDisposedException.ThrowIf(_document == IntPtr.Zero, this);

    public void Dispose()
    {
        lock (Gate)
        {
            if (_document == IntPtr.Zero) return;
            Native.FPDF_CloseDocument(_document);
            Marshal.FreeHGlobal(_data);
            _document = IntPtr.Zero;
            _data = IntPtr.Zero;
        }
    }

    private static class Native
    {
        private const string Lib = "pdfium";
        public const int BitmapBgra = 4;       // FPDFBitmap_BGRA
        public const int RenderAnnotations = 0x01; // FPDF_ANNOT

        [DllImport(Lib)] public static extern void FPDF_InitLibrary();
        [DllImport(Lib, CharSet = CharSet.Ansi)] public static extern IntPtr FPDF_LoadMemDocument(IntPtr data, int size, string? password);
        [DllImport(Lib)] public static extern uint FPDF_GetLastError();
        [DllImport(Lib)] public static extern int FPDF_GetPageCount(IntPtr document);
        [DllImport(Lib)] public static extern int FPDF_GetPageSizeByIndex(IntPtr document, int index, out double width, out double height);
        [DllImport(Lib)] public static extern IntPtr FPDF_LoadPage(IntPtr document, int index);
        [DllImport(Lib)] public static extern void FPDF_ClosePage(IntPtr page);
        [DllImport(Lib)] public static extern void FPDF_CloseDocument(IntPtr document);
        [DllImport(Lib)] public static extern IntPtr FPDFBitmap_CreateEx(int width, int height, int format, IntPtr buffer, int stride);
        [DllImport(Lib)] public static extern int FPDFBitmap_FillRect(IntPtr bitmap, int left, int top, int width, int height, uint color);
        [DllImport(Lib)] public static extern void FPDFBitmap_Destroy(IntPtr bitmap);
        [DllImport(Lib)] public static extern void FPDF_RenderPageBitmap(IntPtr bitmap, IntPtr page, int x, int y, int width, int height, int rotate, int flags);
    }
}
