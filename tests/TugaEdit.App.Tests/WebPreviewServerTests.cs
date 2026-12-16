using System.Net;
using TugaEdit.App.Services;

namespace TugaEdit.App.Tests;

public sealed class WebPreviewServerTests : IDisposable
{
    private readonly DirectoryInfo _site = Directory.CreateTempSubdirectory("tugaedit-site");
    private readonly WebPreviewServer _server = new();
    private readonly HttpClient _http = new();

    public void Dispose()
    {
        _http.Dispose();
        _server.Dispose();
        _site.Delete(recursive: true);
    }

    [Fact]
    public async Task Markdown_is_rendered_to_html()
    {
        var md = Path.Combine(_site.FullName, "README.md");
        await File.WriteAllTextAsync(md, "# Olá\n\n**negrito**", TestContext.Current.CancellationToken);

        var html = await _http.GetStringAsync(_server.GetUri(md, _site.FullName, 1), TestContext.Current.CancellationToken);

        Assert.Contains("<h1", html);
        Assert.Contains("Olá", html);
        Assert.Contains("<strong>negrito</strong>", html);
    }

    [Fact]
    public async Task Mermaid_diagrams_get_the_bundled_mermaid_script()
    {
        var token = TestContext.Current.CancellationToken;
        var md = Path.Combine(_site.FullName, "diagram.md");
        await File.WriteAllTextAsync(md, "# Fluxo\n\n```mermaid\ngraph TD\n  A[Início] --> B{Ok?}\n```\n", token);

        var html = await _http.GetStringAsync(_server.GetUri(md, _site.FullName, 1), token);
        Assert.Contains("class=\"mermaid\"", html);
        var start = html.IndexOf("class=\"mermaid\"", StringComparison.Ordinal);
        Assert.True(start >= 0 && html.IndexOf("B{Ok?}", start, StringComparison.Ordinal) > start, html[start..Math.Min(html.Length, start + 200)]);
        Assert.Contains(WebPreviewServer.MermaidPath, html);

        // Served by the app itself (works offline), and it defines the mermaid global.
        var uri = new Uri(_server.GetUri(md, _site.FullName, 1), WebPreviewServer.MermaidPath);
        using var response = await _http.GetAsync(uri, token);
        Assert.True(response.IsSuccessStatusCode);
        var script = await response.Content.ReadAsStringAsync(token);
        Assert.True(script.Length > 1_000_000);
        Assert.Contains("globalThis[\"mermaid\"]", script);

        // Pages without diagrams don't load it.
        var plain = Path.Combine(_site.FullName, "plain.md");
        await File.WriteAllTextAsync(plain, "texto", token);
        Assert.DoesNotContain(WebPreviewServer.MermaidPath, await _http.GetStringAsync(_server.GetUri(plain, _site.FullName, 1), token));
    }

    [Fact]
    public async Task Html_and_relative_css_are_served_and_unsaved_text_wins()
    {
        Directory.CreateDirectory(Path.Combine(_site.FullName, "css"));
        var page = Path.Combine(_site.FullName, "index.html");
        await File.WriteAllTextAsync(page, "<link href='css/site.css'>on disk", TestContext.Current.CancellationToken);
        await File.WriteAllTextAsync(Path.Combine(_site.FullName, "css", "site.css"), "body{}", TestContext.Current.CancellationToken);
        _server.BufferProvider = p => Task.FromResult(p == page ? "<p>unsaved</p>" : null);

        var uri = _server.GetUri(page, _site.FullName, 1);
        Assert.Equal("<p>unsaved</p>", await _http.GetStringAsync(uri, TestContext.Current.CancellationToken));

        var css = await _http.GetAsync(new Uri(uri, "css/site.css"), TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, css.StatusCode);
        Assert.Equal("text/css", css.Content.Headers.ContentType?.MediaType);
    }

    [Fact]
    public async Task Requests_cannot_escape_the_site_root()
    {
        var page = Path.Combine(_site.FullName, "a.html");
        await File.WriteAllTextAsync(page, "x", TestContext.Current.CancellationToken);
        var uri = _server.GetUri(page, _site.FullName, 1);

        var escaped = new Uri($"{uri.GetLeftPart(UriPartial.Authority)}{uri.Segments[0]}{uri.Segments[1]}..%2F..%2Fetc%2Fpasswd");
        var response = await _http.GetAsync(escaped, TestContext.Current.CancellationToken);

        // Our own check answers 404; on Windows http.sys may refuse the encoded path first (403).
        Assert.Contains(response.StatusCode, new[] { HttpStatusCode.NotFound, HttpStatusCode.Forbidden });
    }
}
