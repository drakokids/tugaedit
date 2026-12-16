using System.Text.Json;
using System.Xml;
using Avalonia.Media;
using AvaloniaEdit.Highlighting;
using AvaloniaEdit.Highlighting.Xshd;
using TugaEdit.Core;
using TugaEdit.Core.Settings;

namespace TugaEdit.App.Services;

/// <summary>Visual settings resolved for one file: syntax colors, font, indentation.</summary>
public sealed record EditorStyle(
    string LanguageName,
    IHighlightingDefinition? Highlighting,
    FontFamily FontFamily,
    double FontSize,
    IBrush Background,
    IBrush Foreground,
    IBrush LineNumbers,
    IBrush CurrentLine,
    IBrush Selection,
    int TabSize,
    bool UseSpaces,
    bool WordWrap,
    string? LineComment = null,
    (string Open, string Close)? BlockComment = null);

/// <summary>
/// Reads the editor configuration files (config/languages.json, config/themes/*.json, config/syntax/*.xshd).
/// Each file is looked up first in the user's config folder, then in the defaults shipped with the app.
/// </summary>
public sealed class EditorConfigService
{
    private readonly SettingsService? _settings;

    /// <param name="settings">Source of the editor font size; without it the theme's size is used.</param>
    public EditorConfigService(SettingsService? settings = null)
    {
        _settings = settings;
        // Changing the font size in Settings restyles open editors.
        if (settings is not null) settings.Changed += (_, _) => Reloaded?.Invoke(this, EventArgs.Empty);
    }

    private LanguagesFile _languages = new();
    private readonly Dictionary<string, ThemeFile> _themes = new();
    private readonly Dictionary<string, IHighlightingDefinition?> _highlightingCache = new();
    private readonly List<string> _errors = [];

    /// <summary>Config files reloaded or editor settings changed: editors must restyle.</summary>
    public event EventHandler? Reloaded;

    public IReadOnlyList<string> Errors => _errors;

    /// <summary>Extensions of every language (file names excluded): these files are text.</summary>
    public IEnumerable<string> TextExtensions => _languages.Languages.SelectMany(l => l.Extensions).Where(e => e.StartsWith('.'));

    public void Load()
    {
        _errors.Clear();
        _highlightingCache.Clear();
        _themes.Clear();

        _languages = ReadJson<LanguagesFile>("languages.json") ?? new LanguagesFile();
        foreach (var variant in new[] { "dark", "light" })
            _themes[variant] = ReadJson<ThemeFile>(Path.Combine("themes", variant + ".json")) ?? new ThemeFile();

        Reloaded?.Invoke(this, EventArgs.Empty);
    }

    public LanguageEntry? FindLanguage(string? path)
    {
        if (string.IsNullOrEmpty(path)) return null;
        var name = Path.GetFileName(path);

        // 1) exact file name ("go.mod", "composer.lock", "Makefile")
        var exact = _languages.Languages.FirstOrDefault(l =>
            l.Extensions.Any(e => !e.StartsWith('.') && e.Equals(name, StringComparison.OrdinalIgnoreCase)));
        if (exact is not null) return exact;

        // 2) longest matching extension (".webp.import" before ".import", ".html.twig" before ".twig")
        return _languages.Languages
            .SelectMany(l => l.Extensions.Where(e => e.StartsWith('.')).Select(e => (Lang: l, Ext: e)))
            .Where(x => name.EndsWith(x.Ext, StringComparison.OrdinalIgnoreCase) && name.Length >= x.Ext.Length)
            .OrderByDescending(x => x.Ext.Length)
            .Select(x => x.Lang)
            .FirstOrDefault();
    }

    public EditorStyle GetStyle(string? path, bool dark)
    {
        var theme = _themes.GetValueOrDefault(dark ? "dark" : "light") ?? new ThemeFile();
        var lang = FindLanguage(path);
        var d = _languages.Defaults;

        return new EditorStyle(
            LanguageName: lang?.Name ?? "Plain text",
            Highlighting: lang is null ? null : GetHighlighting(lang, dark, theme),
            FontFamily: FontFamily.Parse(lang?.FontFamily ?? theme.Editor.FontFamily),
            FontSize: lang?.FontSize ?? _settings?.Current.EditorFontSize ?? theme.Editor.FontSize,
            Background: Brush(theme.Editor.Background, dark ? "#1E1E1E" : "#FFFFFF"),
            Foreground: Brush(theme.Editor.Foreground, dark ? "#D4D4D4" : "#1F1F1F"),
            LineNumbers: Brush(theme.Editor.LineNumbers, "#858585"),
            CurrentLine: Brush(theme.Editor.CurrentLine, dark ? "#2A2D2E" : "#F3F3F3"),
            Selection: Brush(theme.Editor.Selection, dark ? "#264F78" : "#ADD6FF"),
            TabSize: lang?.TabSize ?? d.TabSize ?? 4,
            UseSpaces: lang?.UseSpaces ?? d.UseSpaces ?? true,
            WordWrap: lang?.WordWrap ?? d.WordWrap ?? false,
            LineComment: string.IsNullOrEmpty(lang?.LineComment) ? null : lang.LineComment,
            BlockComment: lang?.BlockComment is [var open, var close] ? (open, close) : null);
    }

    private IHighlightingDefinition? GetHighlighting(LanguageEntry lang, bool dark, ThemeFile theme)
    {
        var key = $"{lang.Id}|{dark}";
        if (_highlightingCache.TryGetValue(key, out var cached)) return cached;

        IHighlightingDefinition? definition = null;
        var file = Resolve(Path.Combine("syntax", lang.Syntax));
        if (file is not null)
        {
            try
            {
                using var reader = XmlReader.Create(file);
                var xshd = HighlightingLoader.LoadXshd(reader);
                foreach (var color in xshd.Elements.OfType<XshdColor>())
                {
                    if (color.Name is null) continue;
                    if (theme.Tokens.TryGetValue(color.Name, out var token)) ApplyToken(color, token);
                    if (lang.Colors?.TryGetValue(color.Name, out var langToken) == true) ApplyToken(color, langToken);
                }
                definition = HighlightingLoader.Load(xshd, HighlightingManager.Instance);
            }
            catch (Exception e) when (e is XmlException or HighlightingDefinitionInvalidException or IOException or FormatException or ArgumentException)
            {
                _errors.Add($"{Path.GetFileName(file)}: {e.Message}");
            }
        }
        else
        {
            _errors.Add($"syntax/{lang.Syntax}: not found");
        }

        _highlightingCache[key] = definition;
        return definition;
    }

    private static void ApplyToken(XshdColor color, TokenStyle token)
    {
        if (TryParseColor(token.Foreground, out var fg)) color.Foreground = new SimpleHighlightingBrush(fg);
        if (TryParseColor(token.Background, out var bg)) color.Background = new SimpleHighlightingBrush(bg);
        if (token.Bold is { } bold) color.FontWeight = bold ? FontWeight.Bold : FontWeight.Normal;
        if (token.Italic is { } italic) color.FontStyle = italic ? FontStyle.Italic : FontStyle.Normal;
        if (token.Underline is { } underline) color.Underline = underline;
    }

    private static bool TryParseColor(string? value, out Color color)
    {
        color = default;
        return !string.IsNullOrWhiteSpace(value) && Color.TryParse(value, out color);
    }

    private static IBrush Brush(string? value, string fallback) =>
        new SolidColorBrush(TryParseColor(value, out var c) ? c : Color.Parse(fallback));

    /// <summary>User config first, then the defaults next to the executable.</summary>
    public static string? Resolve(string relativePath)
    {
        foreach (var dir in new[] { AppPaths.ConfigDirectory, AppPaths.DefaultConfigDirectory })
        {
            var full = Path.Combine(dir, relativePath);
            if (File.Exists(full)) return full;
        }
        return null;
    }

    private T? ReadJson<T>(string relativePath) where T : class
    {
        var file = Resolve(relativePath);
        if (file is null)
        {
            _errors.Add($"{relativePath}: not found");
            return null;
        }
        try
        {
            return JsonSerializer.Deserialize<T>(File.ReadAllText(file), JsonOptions);
        }
        catch (Exception e) when (e is JsonException or IOException)
        {
            _errors.Add($"{relativePath}: {e.Message}");
            return null;
        }
    }

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    // ---- JSON shapes ----

    public sealed class LanguagesFile
    {
        public LanguageDefaults Defaults { get; set; } = new();
        public List<LanguageEntry> Languages { get; set; } = [];
    }

    public sealed class LanguageDefaults
    {
        public int? TabSize { get; set; }
        public bool? UseSpaces { get; set; }
        public bool? WordWrap { get; set; }
    }

    public sealed class LanguageEntry
    {
        public string Id { get; set; } = "";
        public string Name { get; set; } = "";
        public string[] Extensions { get; set; } = [];
        public string Syntax { get; set; } = "";
        public int? TabSize { get; set; }
        public bool? UseSpaces { get; set; }
        public bool? WordWrap { get; set; }
        public string? FontFamily { get; set; }
        public double? FontSize { get; set; }
        public string? LineComment { get; set; }
        public string[]? BlockComment { get; set; }
        public Dictionary<string, TokenStyle>? Colors { get; set; }

        /// <summary>Language servers (LSP) for this language; none = no definitions / problems / quick fixes.</summary>
        public List<TugaEdit.Core.Lsp.LspServerConfig>? LanguageServers { get; set; }
    }

    public sealed class ThemeFile
    {
        public EditorChrome Editor { get; set; } = new();
        public Dictionary<string, TokenStyle> Tokens { get; set; } = new();
    }

    public sealed class EditorChrome
    {
        public string FontFamily { get; set; } = "Cascadia Code, Consolas, Menlo, DejaVu Sans Mono, monospace";
        public double FontSize { get; set; } = 14;
        public string? Background { get; set; }
        public string? Foreground { get; set; }
        public string? LineNumbers { get; set; }
        public string? CurrentLine { get; set; }
        public string? Selection { get; set; }
    }

    public sealed class TokenStyle
    {
        public string? Foreground { get; set; }
        public string? Background { get; set; }
        public bool? Bold { get; set; }
        public bool? Italic { get; set; }
        public bool? Underline { get; set; }
    }
}
