using System.Text.Json;
using System.Text.Json.Serialization;
using TugaEdit.Core.Models;

namespace TugaEdit.Core.Services;

/// <summary>
/// Classifies files by extension using config/file-types.json; unknown extensions are sniffed
/// (a NUL byte in the first 8 KB means binary).
/// </summary>
public sealed class FileTypeRegistry
{
    private Dictionary<string, FileCategory> _byExtension = new(StringComparer.OrdinalIgnoreCase);
    private HashSet<string> _textExtensions = new(StringComparer.OrdinalIgnoreCase);
    private IconsConfig _icons = new();

    /// <summary>Text files bigger than this are not opened in the editor.</summary>
    public long MaxEditorBytes { get; private set; } = 10 * 1024 * 1024;

    public void Load(string fileTypesJsonPath, IEnumerable<string> extraTextExtensions)
    {
        var byExt = new Dictionary<string, FileCategory>(StringComparer.OrdinalIgnoreCase);
        var text = new HashSet<string>(extraTextExtensions, StringComparer.OrdinalIgnoreCase);

        if (File.Exists(fileTypesJsonPath))
        {
            var cfg = JsonSerializer.Deserialize<FileTypesConfig>(File.ReadAllText(fileTypesJsonPath), JsonOptions)
                      ?? new FileTypesConfig();
            foreach (var (category, exts) in cfg.Categories)
                foreach (var ext in exts)
                    byExt[Normalize(ext)] = category;
            foreach (var ext in cfg.TextExtensions) text.Add(Normalize(ext));
            if (cfg.MaxEditorBytes > 0) MaxEditorBytes = cfg.MaxEditorBytes;
            _icons = cfg.Icons ?? new IconsConfig();
        }
        else _icons = new IconsConfig();

        _byExtension = byExt;
        _textExtensions = text;
    }

    public FileCategory Classify(string path)
    {
        var ext = Path.GetExtension(path);
        if (_byExtension.TryGetValue(ext, out var category)) return category;
        if (_textExtensions.Contains(ext)) return FileCategory.Text;
        return LooksLikeText(path) ? FileCategory.Text : FileCategory.Binary;
    }

    private static bool LooksLikeText(string path)
    {
        try
        {
            // Works for files inside archives too.
            return !Archives.FileStore.ReadPrefix(path, 8192).AsSpan().Contains((byte)0);
        }
        catch (Exception e) when (Archives.FileStore.IsArchiveError(e))
        {
            return false;
        }
    }

    /// <summary>
    /// Explorer icon of a file or folder (config "icons" in file-types.json). Files: exact name, then the
    /// longest matching extension, then the category of the extension; null = the plain file icon.
    /// Folders: by name, else the default folder color. Never reads the file.
    /// </summary>
    public FileIcon? GetIcon(string path, bool isDirectory)
    {
        var name = Path.GetFileName(path.TrimEnd('/', '\\'));
        if (isDirectory)
        {
            var color = _icons.Folders.FirstOrDefault(f => f.Key.Equals(name, StringComparison.OrdinalIgnoreCase)).Value
                        ?? _icons.DefaultFolder;
            return new FileIcon(null, color);
        }

        foreach (var (key, value) in _icons.Files)
            if (!key.StartsWith('.') && key.Equals(name, StringComparison.OrdinalIgnoreCase)) return ToIcon(value);

        var best = _icons.Files
            .Where(f => f.Key.StartsWith('.') && name.EndsWith(f.Key, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(f => f.Key.Length)
            .Select(f => f.Value)
            .FirstOrDefault();
        if (best is not null) return ToIcon(best);

        if (_byExtension.TryGetValue(Path.GetExtension(name), out var category)
            && _icons.Categories.TryGetValue(category.ToString(), out var byCategory))
            return ToIcon(byCategory);
        return null;
    }

    private static FileIcon? ToIcon(string[] value) => value is [var label, var color] ? new FileIcon(label, color) : null;

    private static string Normalize(string ext) => ext.StartsWith('.') ? ext : "." + ext;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        Converters = { new JsonStringEnumConverter() },
    };

    private sealed class FileTypesConfig
    {
        public Dictionary<FileCategory, string[]> Categories { get; set; } = new();
        public string[] TextExtensions { get; set; } = [];
        public long MaxEditorBytes { get; set; }
        public IconsConfig? Icons { get; set; }
    }

    private sealed class IconsConfig
    {
        public Dictionary<string, string[]> Files { get; set; } = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, string[]> Categories { get; set; } = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, string> Folders { get; set; } = new(StringComparer.OrdinalIgnoreCase);
        public string DefaultFolder { get; set; } = "#C09553";
    }
}

/// <summary>Explorer icon: a short label on a colored badge (files), or a colored folder (label null).</summary>
public sealed record FileIcon(string? Label, string Color)
{
    /// <summary>Dark text on light badges (JS yellow), white text on dark ones.</summary>
    public bool NeedsDarkText
    {
        get
        {
            var hex = Color.TrimStart('#');
            if (hex.Length < 6 || !int.TryParse(hex[..6], System.Globalization.NumberStyles.HexNumber, null, out var rgb)) return false;
            double r = (rgb >> 16) & 0xFF, g = (rgb >> 8) & 0xFF, b = rgb & 0xFF;
            return (0.299 * r + 0.587 * g + 0.114 * b) / 255 > 0.62;
        }
    }
}
