namespace TugaEdit.Core;

/// <summary>Per-OS locations for app data (DB, user config).</summary>
public static class AppPaths
{
    public const string AppName = "TugaEdit";

    /// <summary>
    /// Windows: %APPDATA%\TugaEdit
    /// macOS:   ~/Library/Application Support/TugaEdit
    /// Linux:   $XDG_CONFIG_HOME/TugaEdit (default ~/.config/TugaEdit)
    /// The TUGAEDIT_DATA_DIR environment variable overrides it (tests, portable installs).
    /// </summary>
    public static string DataDirectory
    {
        get
        {
            if (Environment.GetEnvironmentVariable("TUGAEDIT_DATA_DIR") is { Length: > 0 } custom)
            {
                Directory.CreateDirectory(custom);
                return custom;
            }
            var root = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData,
                Environment.SpecialFolderOption.Create);
            var dir = Path.Combine(root, AppName);
            Directory.CreateDirectory(dir);
            return dir;
        }
    }

    public static string DatabasePath => Path.Combine(DataDirectory, "tugaedit.db");

    /// <summary>User-editable config (themes, languages, syntax files). Seeded from the app's defaults.</summary>
    public static string ConfigDirectory => Path.Combine(DataDirectory, "config");

    /// <summary>Defaults shipped next to the executable.</summary>
    public static string DefaultConfigDirectory => Path.Combine(AppContext.BaseDirectory, "Config");

    private const string ManifestName = ".defaults.json";

    /// <summary>
    /// Copies the default config files into the user's config folder and keeps them up to date.
    /// A record (<c>.defaults.json</c>) holds the hash of each default as it was copied, so:
    /// <list type="bullet">
    /// <item>missing file → copied;</item>
    /// <item>file the user never edited and a newer default → replaced;</item>
    /// <item>file the user edited → kept (listed in <see cref="ConfigSeedResult.KeptEdited"/>);</item>
    /// <item>file from before the record existed that differs from the default → backed up as
    /// <c>name.bak</c> and replaced (listed in <see cref="ConfigSeedResult.BackedUp"/>).</item>
    /// </list>
    /// </summary>
    public static ConfigSeedResult SeedUserConfig() => SeedUserConfig(DefaultConfigDirectory, ConfigDirectory);

    public static ConfigSeedResult SeedUserConfig(string source, string target)
    {
        var result = new ConfigSeedResult();
        if (!Directory.Exists(source)) return result;
        Directory.CreateDirectory(target);

        var manifestPath = Path.Combine(target, ManifestName);
        var manifest = ReadManifest(manifestPath);

        foreach (var file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(source, file).Replace('\\', '/');
            var destination = Path.Combine(target, relative);
            var defaultHash = Hash(file);

            if (!File.Exists(destination))
            {
                Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                File.Copy(file, destination);
            }
            else
            {
                var userHash = Hash(destination);
                if (userHash == defaultHash) { /* already current */ }
                else if (manifest.TryGetValue(relative, out var seededHash))
                {
                    if (userHash != seededHash)
                    {
                        // The user edited it: theirs wins.
                        if (seededHash != defaultHash) result.KeptEdited.Add(relative);
                        continue; // keep the old seeded hash so we keep recognising their edit
                    }
                    File.Copy(file, destination, overwrite: true); // untouched: update
                    result.Updated.Add(relative);
                }
                else
                {
                    // Copied before the record existed: can't tell an edit from an old default.
                    File.Copy(destination, destination + ".bak", overwrite: true);
                    File.Copy(file, destination, overwrite: true);
                    result.BackedUp.Add(relative);
                }
            }
            manifest[relative] = defaultHash;
        }

        File.WriteAllText(manifestPath, System.Text.Json.JsonSerializer.Serialize(manifest,
            new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));
        return result;
    }

    private static Dictionary<string, string> ReadManifest(string path)
    {
        try
        {
            if (File.Exists(path))
                return System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(path)) ?? [];
        }
        catch (Exception e) when (e is IOException or System.Text.Json.JsonException) { }
        return [];
    }

    private static string Hash(string path) =>
        Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(path)));
}

/// <summary>What <see cref="AppPaths.SeedUserConfig()"/> did to the user's config files.</summary>
public sealed class ConfigSeedResult
{
    public List<string> Updated { get; } = [];
    public List<string> BackedUp { get; } = [];
    public List<string> KeptEdited { get; } = [];
}
