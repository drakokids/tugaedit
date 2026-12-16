using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using Markdig;
using TugaEdit.App.Localization;

namespace TugaEdit.App.Services;

/// <summary>
/// Tiny localhost HTTP server behind the preview panel. It serves the opened folder so relative
/// CSS/JS/images work, renders Markdown to HTML, runs .php files through the PHP CLI, and serves the
/// unsaved text of open editor tabs instead of what is on disk.
/// </summary>
public sealed class WebPreviewServer : IDisposable
{
    private static readonly HashSet<string> PreviewableExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".md", ".markdown", ".html", ".htm", ".xhtml", ".php", ".phtml", ".svg",
    };

    private static readonly MarkdownPipeline Markdown = new MarkdownPipelineBuilder().UseAdvancedExtensions().Build();

    private readonly Dictionary<string, string> _roots = new();
    private readonly object _lock = new();
    private HttpListener? _listener;
    private int _port;

    /// <summary>Returns the in-memory text of an open, edited file (or null to read from disk).</summary>
    public Func<string, Task<string?>>? BufferProvider { get; set; }

    public Func<string> PhpExecutable { get; set; } = () => "php";

    public bool DarkTheme { get; set; }

    public static bool CanPreview(string? path) =>
        path is not null && !TugaEdit.Core.Archives.FileStore.IsInArchive(path) // served from disk
        && PreviewableExtensions.Contains(Path.GetExtension(path));

    /// <summary>URL for <paramref name="filePath"/>; <paramref name="revision"/> busts the web view cache.</summary>
    public Uri GetUri(string filePath, string? siteRoot, int revision)
    {
        EnsureStarted();

        var root = siteRoot is not null && IsUnder(filePath, siteRoot) ? siteRoot : Path.GetDirectoryName(filePath)!;
        root = Path.GetFullPath(root);
        var id = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(root)))[..10].ToLowerInvariant();
        lock (_lock) _roots[id] = root;

        var relative = Path.GetRelativePath(root, filePath).Replace('\\', '/');
        var encoded = string.Join('/', relative.Split('/').Select(Uri.EscapeDataString));
        return new Uri($"http://localhost:{_port}/{id}/{encoded}?v={revision}&theme={(DarkTheme ? "dark" : "light")}");
    }

    private void EnsureStarted()
    {
        if (_listener is not null) return;

        _port = GetFreePort();
        _listener = new HttpListener();
        _listener.Prefixes.Add($"http://localhost:{_port}/");
        _listener.Start();
        _ = Task.Run(AcceptLoopAsync);
    }

    private async Task AcceptLoopAsync()
    {
        while (_listener is { IsListening: true } listener)
        {
            HttpListenerContext ctx;
            try { ctx = await listener.GetContextAsync(); }
            catch (Exception e) when (e is HttpListenerException or ObjectDisposedException or InvalidOperationException) { return; }

            _ = Task.Run(() => HandleAsync(ctx));
        }
    }

    private async Task HandleAsync(HttpListenerContext ctx)
    {
        var response = ctx.Response;
        try
        {
            var (status, contentType, body) = await BuildResponseAsync(ctx.Request);
            response.StatusCode = status;
            response.ContentType = contentType;
            // The bundled scripts never change within a version: let the web view cache them.
            response.Headers["Cache-Control"] = ctx.Request.Url!.AbsolutePath.StartsWith(AssetPrefix) ? "max-age=86400" : "no-store";
            response.ContentLength64 = body.Length;
            await response.OutputStream.WriteAsync(body);
        }
        catch (Exception e)
        {
            Debug.WriteLine($"Preview server error: {e}");
            try { response.StatusCode = 500; } catch { /* headers already sent */ }
        }
        finally
        {
            try { response.Close(); } catch { /* client went away */ }
        }
    }

    private async Task<(int Status, string ContentType, byte[] Body)> BuildResponseAsync(HttpListenerRequest request)
    {
        if (request.Url!.AbsolutePath == MermaidPath) return MermaidScript();
        // Full-screen window's "Esc" signal; normally cancelled before it gets here.
        if (request.Url.AbsolutePath == Views.PresentationWindow.ExitPath) return (204, "text/plain", []);

        var segments = request.Url!.AbsolutePath.Trim('/').Split('/', StringSplitOptions.RemoveEmptyEntries);
        string? root;
        lock (_lock) root = segments.Length > 0 ? _roots.GetValueOrDefault(segments[0]) : null;
        if (root is null) return NotFound();

        var relative = string.Join(Path.DirectorySeparatorChar, segments.Skip(1).Select(Uri.UnescapeDataString));
        var path = Path.GetFullPath(Path.Combine(root, relative));
        if (!IsUnder(path, root)) return NotFound(); // no escaping the site root

        if (Directory.Exists(path))
        {
            path = new[] { "index.html", "index.htm", "index.php", "README.md" }
                .Select(f => Path.Combine(path, f))
                .FirstOrDefault(File.Exists) ?? "";
        }

        var buffer = BufferProvider is null || path == "" ? null : await BufferProvider(path);
        if (buffer is null && !File.Exists(path)) return NotFound();

        var dark = request.QueryString["theme"] == "dark";
        var ext = Path.GetExtension(path).ToLowerInvariant();
        switch (ext)
        {
            case ".md" or ".markdown":
            {
                var text = buffer ?? await File.ReadAllTextAsync(path);
                return Html(MarkdownPage(Markdig.Markdown.ToHtml(text, Markdown), Path.GetFileName(path), dark));
            }
            case ".php" or ".phtml":
                return Html(await RunPhpAsync(path, buffer, dark));
            default:
            {
                var body = buffer is not null ? Encoding.UTF8.GetBytes(buffer) : await File.ReadAllBytesAsync(path);
                return (200, ContentType(ext), body);
            }
        }
    }

    private async Task<string> RunPhpAsync(string path, string? buffer, bool dark)
    {
        var php = PhpExecutable();
        var psi = new ProcessStartInfo(php)
        {
            WorkingDirectory = Path.GetDirectoryName(path)!,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            StandardOutputEncoding = Encoding.UTF8,
        };
        // Unsaved edits are piped through stdin; otherwise PHP runs the file itself.
        if (buffer is null) psi.ArgumentList.Add(path);

        try
        {
            using var process = Process.Start(psi)!;
            if (buffer is not null) await process.StandardInput.WriteAsync(buffer);
            process.StandardInput.Close();

            var stdout = process.StandardOutput.ReadToEndAsync();
            var stderr = process.StandardError.ReadToEndAsync();
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            try { await process.WaitForExitAsync(cts.Token); }
            catch (OperationCanceledException) { process.Kill(entireProcessTree: true); }

            var output = await stdout;
            var errors = await stderr;
            if (process.ExitCode != 0 && string.IsNullOrWhiteSpace(output))
                return MessagePage(Loc.Instance.Plain("Php_Error"), errors, dark);
            return output;
        }
        catch (System.ComponentModel.Win32Exception)
        {
            return MessagePage(Loc.Instance.Format("Php_NotFound", php), null, dark);
        }
    }

    // ---- mermaid: ```mermaid blocks (Markdig renders them as <div class="mermaid">) are drawn by mermaid.js,
    //      bundled with the app so it works offline.

    private const string AssetPrefix = "/__tugaedit/";
    public const string MermaidPath = AssetPrefix + "mermaid.min.js";
    private static byte[]? _mermaid;

    private static (int, string, byte[]) MermaidScript()
    {
        if (_mermaid is null)
        {
            using var stream = typeof(WebPreviewServer).Assembly.GetManifestResourceStream("web.mermaid.min.js");
            if (stream is null) return NotFound();
            using var copy = new MemoryStream();
            stream.CopyTo(copy);
            _mermaid = copy.ToArray();
        }
        return (200, "text/javascript; charset=utf-8", _mermaid);
    }

    /// <summary>Script tags for pages that contain mermaid diagrams (nothing otherwise).</summary>
    private static string MermaidScripts(string bodyHtml, bool dark) =>
        !bodyHtml.Contains("class=\"mermaid\"") ? "" : $$"""
            <script src="{{MermaidPath}}"></script>
            <script>
              mermaid.initialize({ startOnLoad: false, securityLevel: 'strict', theme: '{{(dark ? "dark" : "default")}}' });
              mermaid.run({ querySelector: '.mermaid', suppressErrors: false }).catch(function (e) {
                // A broken diagram shows its error instead of a blank space.
                document.querySelectorAll('.mermaid:not([data-processed])').forEach(function (el) {
                  el.classList.add('mermaid-error');
                  el.setAttribute('title', String(e && e.message || e));
                });
              });
            </script>
            """;

    private static string MarkdownPage(string bodyHtml, string title, bool dark) => $$"""
        <!DOCTYPE html>
        <html><head><meta charset="utf-8"><title>{{WebUtility.HtmlEncode(title)}}</title>
        <style>
          :root { color-scheme: {{(dark ? "dark" : "light")}}; }
          body { font: 15px/1.6 -apple-system, "Segoe UI", Inter, Helvetica, Arial, sans-serif; margin: 0; padding: 24px 32px;
                 background: {{(dark ? "#1E1E1E" : "#FFFFFF")}}; color: {{(dark ? "#D4D4D4" : "#1F2328")}}; max-width: 900px; }
          h1, h2 { border-bottom: 1px solid {{(dark ? "#3C3C3C" : "#D1D9E0")}}; padding-bottom: .3em; }
          a { color: {{(dark ? "#4FA3FF" : "#0969DA")}}; }
          code, pre { font-family: "Cascadia Code", Menlo, Consolas, monospace; font-size: 13px;
                      background: {{(dark ? "#2D2D2D" : "#F6F8FA")}}; border-radius: 6px; }
          code { padding: .15em .4em; }
          pre { padding: 12px 16px; overflow: auto; }
          pre code { padding: 0; background: none; }
          blockquote { margin: 0; padding: 0 1em; color: {{(dark ? "#9DA5B4" : "#59636E")}};
                       border-left: 4px solid {{(dark ? "#3C3C3C" : "#D1D9E0")}}; }
          table { border-collapse: collapse; }
          th, td { border: 1px solid {{(dark ? "#3C3C3C" : "#D1D9E0")}}; padding: 6px 12px; }
          img { max-width: 100%; }
          .mermaid { margin: 16px 0; text-align: center; }
          .mermaid-error { white-space: pre; text-align: left; font-family: Menlo, Consolas, monospace; font-size: 13px;
                           color: {{(dark ? "#F48771" : "#CF222E")}}; border-left: 3px solid currentColor; padding-left: 12px; }
        </style></head>
        <body>{{bodyHtml}}{{MermaidScripts(bodyHtml, dark)}}</body></html>
        """;

    private static string MessagePage(string title, string? detail, bool dark) => $"""
        <!DOCTYPE html><html><head><meta charset="utf-8"></head>
        <body style="font: 14px -apple-system, 'Segoe UI', sans-serif; padding: 24px;
                     background: {(dark ? "#1E1E1E" : "#FFF")}; color: {(dark ? "#D4D4D4" : "#1F2328")}">
        <h3>{WebUtility.HtmlEncode(title)}</h3>
        {(detail is null ? "" : $"<pre style='white-space: pre-wrap'>{WebUtility.HtmlEncode(detail)}</pre>")}
        </body></html>
        """;

    private static (int, string, byte[]) Html(string html) => (200, "text/html; charset=utf-8", Encoding.UTF8.GetBytes(html));

    private static (int, string, byte[]) NotFound() => (404, "text/plain; charset=utf-8", "Not found"u8.ToArray());

    private static string ContentType(string ext) => ext switch
    {
        ".html" or ".htm" or ".xhtml" => "text/html; charset=utf-8",
        ".css" => "text/css; charset=utf-8",
        ".js" or ".mjs" => "text/javascript; charset=utf-8",
        ".json" => "application/json; charset=utf-8",
        ".svg" => "image/svg+xml",
        ".png" => "image/png",
        ".jpg" or ".jpeg" => "image/jpeg",
        ".gif" => "image/gif",
        ".webp" => "image/webp",
        ".ico" => "image/x-icon",
        ".woff" => "font/woff",
        ".woff2" => "font/woff2",
        ".ttf" => "font/ttf",
        ".txt" => "text/plain; charset=utf-8",
        _ => "application/octet-stream",
    };

    private static bool IsUnder(string path, string root)
    {
        var fullRoot = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        var fullPath = Path.GetFullPath(path);
        var comparison = OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
        return fullPath.StartsWith(fullRoot, comparison) || fullPath.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar == fullRoot;
    }

    private static int GetFreePort()
    {
        var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        var port = ((IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();
        return port;
    }

    public void Dispose()
    {
        try { _listener?.Close(); } catch (ObjectDisposedException) { }
        _listener = null;
    }
}
