namespace TugaEdit.Core.Documents;

/// <summary>Page around converted documents: a white sheet on a background that follows the app theme.</summary>
internal static class DocumentHtml
{
    /// <summary>Escapes markup only; accented letters stay readable (the page is UTF-8).</summary>
    public static string Encode(string? text) => (text ?? "")
        .Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;").Replace("\"", "&quot;").Replace("'", "&#39;");

    public static string Page(string body, bool dark, string? extraCss = null, string? script = null)
    {
        var background = dark ? "#2b2b2b" : "#e9e9e9";
        return $$"""
            <!doctype html>
            <html><head><meta charset="utf-8">
            <meta name="viewport" content="width=device-width, initial-scale=1">
            <style>
              html { background: {{background}}; }
              body { margin: 0; padding: 24px 12px; font: 15px/1.5 -apple-system, "Segoe UI", Calibri, Roboto, "Helvetica Neue", Arial, sans-serif; color: #1f1f1f; }
              .sheet { background: #fff; max-width: 820px; margin: 0 auto; padding: 56px 64px; box-shadow: 0 1px 6px rgba(0,0,0,.25); border-radius: 2px; overflow-wrap: break-word; }
              .sheet img { max-width: 100%; height: auto; }
              .sheet table { border-collapse: collapse; margin: 8px 0; }
              .sheet td, .sheet th { border: 1px solid #c8c8c8; padding: 4px 8px; vertical-align: top; }
              .sheet p { margin: 0 0 8px; min-height: 1em; }
              .note { max-width: 820px; margin: 12px auto 0; color: {{(dark ? "#bbb" : "#555")}}; font-size: 13px; }
              {{extraCss}}
            </style></head>
            <body>{{body}}{{(script is null ? "" : $"<script>{script}</script>")}}</body></html>
            """;
    }
}
