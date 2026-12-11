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
        }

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
    }
}
