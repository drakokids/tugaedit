using System.Text;
using RtfPipe;

namespace TugaEdit.Core.Documents;

/// <summary>RTF → HTML via RtfPipe (bold/italic, fonts, colours, lists, tables, pictures).</summary>
public static class RtfConverter
{
    static RtfConverter()
    {
        // RTF uses ANSI code pages (\ansicpg1252 …), not available on .NET by default.
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
    }

    public static string ToHtml(byte[] bytes, bool dark)
    {
        // RTF is 7-bit text with escapes for everything else; Latin-1 keeps every byte as-is.
        var rtf = Encoding.Latin1.GetString(bytes);
        // RtfPipe formats CSS numbers with the current culture: "21,4px" in Portuguese is invalid CSS.
        var culture = System.Globalization.CultureInfo.CurrentCulture;
        string html;
        try
        {
            System.Globalization.CultureInfo.CurrentCulture = System.Globalization.CultureInfo.InvariantCulture;
            html = Rtf.ToHtml(new RtfSource(new StringReader(rtf)));
        }
        finally
        {
            System.Globalization.CultureInfo.CurrentCulture = culture;
        }
        return DocumentHtml.Page($"<div class=\"sheet\">{html}</div>", dark);
    }
}
