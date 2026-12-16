using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace TugaEdit.Core.Projects;

/// <summary>A way to build and run the project ("dev", "test", …). Commands run in the project's shell.</summary>
public sealed class RunProfile
{
    public string Name { get; set; } = "";

    /// <summary>Command for Build (empty: Build is not available for this profile).</summary>
    public string Build { get; set; } = "";

    /// <summary>Command for Run (empty: Run is not available for this profile).</summary>
    public string Run { get; set; } = "";

    /// <summary>Relative to the project folder; empty = the project folder.</summary>
    public string WorkingDirectory { get; set; } = "";

    public Dictionary<string, string> Env { get; set; } = new();

    public RunProfile Clone() => new()
    {
        Name = Name, Build = Build, Run = Run, WorkingDirectory = WorkingDirectory, Env = new Dictionary<string, string>(Env),
    };
}

/// <summary>What a Docs link points to (decides its actions).</summary>
public enum LinkKind
{
    /// <summary>Documentation page: copy, preview, open in the browser.</summary>
    Docs,
    /// <summary>A folder on disk (absolute or relative to the project): show in the explorer, open in the system.</summary>
    Folder,
    /// <summary>The app being developed (e.g. http://localhost:8080/admin): preview, open in the browser.</summary>
    App,
}

/// <summary>A link of the Docs page (sidebar).</summary>
public sealed class ProjectLink
{
    public string Title { get; set; } = "";

    /// <summary>URL or folder path.</summary>
    public string Target { get; set; } = "";

    public LinkKind Kind { get; set; }

    /// <summary>Links with the same group are shown together under its name; empty = no group.</summary>
    public string Group { get; set; } = "";

    public ProjectLink Clone() => new() { Title = Title, Target = Target, Kind = Kind, Group = Group };

    /// <summary>Best guess for a target typed by the user.</summary>
    public static LinkKind GuessKind(string target)
    {
        if (!Uri.TryCreate(target.Trim(), UriKind.Absolute, out var uri) || uri.IsFile) return LinkKind.Folder;
        if (uri.Scheme is not ("http" or "https")) return LinkKind.Docs;
        var host = uri.Host;
        return host is "localhost" or "127.0.0.1" or "0.0.0.0" or "[::1]" or "::1"
               || host.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase)
               || host.EndsWith(".test", StringComparison.OrdinalIgnoreCase)
               || host.EndsWith(".local", StringComparison.OrdinalIgnoreCase)
            ? LinkKind.App
            : LinkKind.Docs;
    }

    /// <summary>The folder of a Folder link (relative paths and "~" resolved against the project).</summary>
    public string ResolveFolder(string projectRoot)
    {
        var path = Target.Trim();
        if (Uri.TryCreate(path, UriKind.Absolute, out var uri) && uri.IsFile) path = uri.LocalPath;
        if (path == "~" || path.StartsWith("~/") || path.StartsWith("~\\"))
            path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), path.Length > 2 ? path[2..] : "");
        return Path.GetFullPath(Path.Combine(projectRoot, path));
    }

    /// <summary>The URL of a Docs/App link ("localhost:3000" gets "http://").</summary>
    public Uri? ResolveUrl()
    {
        var text = Target.Trim();
        if (text.Length == 0) return null;
        if (!text.Contains("://")) text = "http://" + text;
        return Uri.TryCreate(text, UriKind.Absolute, out var uri) && !uri.IsFile ? uri : null;
    }
}

/// <summary>
/// Per-project settings in <c>.tugaedit/project.json</c>: run/build profiles, links, databases and the API page. Unknown sections are kept as they are when saving. Never holds secrets (passwords
/// live in the app's own database), so a team may commit it; the app also writes
/// <c>project.example.json</c> (values of environment variables blanked) to start from.
/// </summary>
public sealed class ProjectConfig
{
    public const string FolderName = ".tugaedit";
    public const string FileName = "project.json";
    public const string ExampleFileName = "project.example.json";

    public List<RunProfile> Profiles { get; set; } = [];

    /// <summary>Links of the Docs page.</summary>
    public List<ProjectLink> Links { get; set; } = [];

    /// <summary>Databases of the Database page (no passwords: those stay in the app's database).</summary>
    public List<TugaEdit.Core.Database.DbConnectionInfo> Databases { get; set; } = [];

    /// <summary>The API page: environments, login, collections folder (secrets stay in the app's database).</summary>
    public TugaEdit.Core.Api.ApiSettings? Api { get; set; }

    /// <summary>Sections this version doesn't know (kept on save).</summary>
    [JsonExtensionData]
    public Dictionary<string, JsonElement>? Extra { get; set; }

    public static string PathFor(string root) => Path.Combine(root, FolderName, FileName);
    public static string ExamplePathFor(string root) => Path.Combine(root, FolderName, ExampleFileName);

    public static bool Exists(string root) => File.Exists(PathFor(root));

    /// <summary>The project's config, or null when it has none. Throws <see cref="JsonException"/> when invalid.</summary>
    public static ProjectConfig? Load(string root)
    {
        var path = PathFor(root);
        if (!File.Exists(path)) return null;
        return JsonSerializer.Deserialize<ProjectConfig>(File.ReadAllText(path), Options) ?? new ProjectConfig();
    }

    /// <summary>Writes project.json and project.example.json.</summary>
    public void Save(string root)
    {
        Directory.CreateDirectory(Path.Combine(root, FolderName));
        File.WriteAllText(PathFor(root), JsonSerializer.Serialize(this, Options) + "\n");
        File.WriteAllText(ExamplePathFor(root), ToExample() + "\n");
    }

    /// <summary>The same config with environment values blanked: what to commit as a template.</summary>
    public string ToExample()
    {
        var example = new ProjectConfig
        {
            Profiles = Profiles.Select(p =>
            {
                var copy = p.Clone();
                copy.Env = p.Env.Keys.ToDictionary(k => k, _ => "");
                return copy;
            }).ToList(),
            Links = Links,
            Databases = Databases,
            Api = Api,
            Extra = Extra,
        };
        var node = JsonSerializer.SerializeToNode(example, Options)!.AsObject();
        node.Insert(0, "_comment", JsonValue.Create(
            "Copy to project.json (cp project.example.json project.json) and fill in the values. Tuga Edit reads project.json."));
        return node.ToJsonString(Options);
    }

    public RunProfile? FindProfile(string? name) =>
        Profiles.FirstOrDefault(p => p.Name == name) ?? Profiles.FirstOrDefault();

    public static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    /// <summary>
    /// Adds ".tugaedit/project.json" to the project's .gitignore (the example stays committable).
    /// Returns false when it was already there.
    /// </summary>
    public static bool AddToGitIgnore(string root)
    {
        var gitignore = Path.Combine(root, ".gitignore");
        var entry = $"{FolderName}/{FileName}";
        var lines = File.Exists(gitignore) ? File.ReadAllLines(gitignore) : [];
        if (lines.Any(l => l.Trim().TrimStart('/') is var t && (t == entry || t == FolderName || t == FolderName + "/"))) return false;
        var text = File.Exists(gitignore) ? File.ReadAllText(gitignore) : "";
        if (text.Length > 0 && !text.EndsWith('\n')) text += "\n";
        File.WriteAllText(gitignore, text + "# Tuga Edit: local project settings (project.example.json is the template)\n" + entry + "\n");
        return true;
    }

    /// <summary>Whether the project's .gitignore already covers project.json.</summary>
    public static bool IsGitIgnored(string root)
    {
        var gitignore = Path.Combine(root, ".gitignore");
        if (!File.Exists(gitignore)) return false;
        var entry = $"{FolderName}/{FileName}";
        return File.ReadAllLines(gitignore).Any(l => l.Trim().TrimStart('/') is var t && (t == entry || t == FolderName || t == FolderName + "/"));
    }
}
