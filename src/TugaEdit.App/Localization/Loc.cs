using System.ComponentModel;
using System.Reflection;
using System.Text.Json;

namespace TugaEdit.App.Localization;

/// <summary>
/// UI strings. XAML binds through the indexer (<c>{l:T Key}</c>), so changing language or Tuga Mode
/// updates every bound text at once. Tuga Mode layers each language's rebel texts (tuga.{lang}.json)
/// over its normal texts.
/// </summary>
public sealed class Loc : INotifyPropertyChanged
{
    public static Loc Instance { get; } = new();

    public static readonly IReadOnlyList<string> SupportedLanguages = ["pt", "en", "es", "it", "de", "fr"];

    private readonly Dictionary<string, string> _fallback = Load("en");
    private Dictionary<string, string> _current;

    private Loc() => _current = _fallback;

    public string Language { get; private set; } = "en";
    public bool TugaMode { get; private set; }

    public event PropertyChangedEventHandler? PropertyChanged;

    public string this[string key] =>
        _current.TryGetValue(key, out var value) ? value
        : _fallback.TryGetValue(key, out var fallback) ? fallback
        : key;

    /// <summary>Translated text with access-key underscores removed (for non-menu use).</summary>
    public string Plain(string key) => this[key].Replace("_", "");

    public string Format(string key, params object?[] args) => string.Format(Plain(key), args);

    public void Apply(string language, bool tugaMode)
    {
        if (!SupportedLanguages.Contains(language)) language = "en";

        var strings = tugaMode
            ? Merge(Load(language), Load($"tuga.{language}"))
            : Load(language);

        _current = strings;
        Language = language;
        TugaMode = tugaMode;

        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs("Item[]"));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Language)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(TugaMode)));
    }

    private static Dictionary<string, string> Merge(Dictionary<string, string> baseStrings, Dictionary<string, string> overlay)
    {
        var merged = new Dictionary<string, string>(baseStrings);
        foreach (var (k, v) in overlay) merged[k] = v;
        return merged;
    }

    private static Dictionary<string, string> Load(string code)
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream($"i18n.{code}.json");
        if (stream is null) return new Dictionary<string, string>();
        return JsonSerializer.Deserialize<Dictionary<string, string>>(stream) ?? new Dictionary<string, string>();
    }
}
