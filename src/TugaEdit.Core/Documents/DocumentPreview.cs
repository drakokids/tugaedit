namespace TugaEdit.Core.Documents;

public enum DocumentKind { None, Pdf, Word, Excel, Rtf }

/// <summary>Which documents get a preview, and HTML for the ones shown in a web view.</summary>
public static class DocumentPreview
{
    /// <summary>Bigger documents get the "open in external app" card instead.</summary>
    public const long MaxBytes = 200L * 1024 * 1024;

    public static DocumentKind KindOf(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".pdf" => DocumentKind.Pdf,
        ".docx" or ".docm" or ".dotx" or ".dotm" => DocumentKind.Word,
        ".xlsx" or ".xlsm" or ".xltx" or ".xltm" => DocumentKind.Excel,
        ".rtf" => DocumentKind.Rtf,
        _ => DocumentKind.None,
    };

    public static bool CanPreview(string path) => KindOf(path) != DocumentKind.None;

    /// <summary>HTML for Word, Excel and RTF (PDF pages are rendered as images instead).</summary>
    public static string ToHtml(DocumentKind kind, byte[] bytes, bool dark) => kind switch
    {
        DocumentKind.Word => DocxConverter.ToHtml(bytes, dark),
        DocumentKind.Excel => XlsxConverter.ToHtml(bytes, dark),
        DocumentKind.Rtf => RtfConverter.ToHtml(bytes, dark),
        _ => throw new NotSupportedException(kind.ToString()),
    };
}
