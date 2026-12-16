using TugaEdit.Core.Models;

namespace TugaEdit.Core.Settings;

/// <summary>User preferences, persisted as JSON in the SQLite settings table.</summary>
public sealed class AppSettings
{
    public const string SystemDefaultApp = "";

    /// <summary>UI language: pt, en, es, it, de, fr.</summary>
    public string Language { get; set; } = "pt";

    /// <summary>"Rebel" Portuguese UI texts.</summary>
    public bool TugaMode { get; set; }

    /// <summary>light, dark or system.</summary>
    public string Theme { get; set; } = "system";

    /// <summary>Right-hand web/markdown preview panel visible.</summary>
    public bool ShowWebPreview { get; set; } = true;

    /// <summary>Most rows read per result on the Database page (the rest is not fetched).</summary>
    public int DbMaxRows { get; set; } = 1000;

    public const double MinFontSize = 8;
    public const double MaxFontSize = 40;

    /// <summary>Font size of the application UI (menus, panels, dialogs).</summary>
    public double UiFontSize { get; set; } = 14;

    /// <summary>Font size of the code editor (a language in languages.json can still override it).</summary>
    public double EditorFontSize { get; set; } = 14;

    /// <summary>Font size of the console terminals.</summary>
    public double ConsoleFontSize { get; set; } = 13;

    public static double ClampFontSize(double size) => Math.Clamp(size, MinFontSize, MaxFontSize);

    /// <summary>Start language servers (LSP) for the open files: definitions, problems, quick fixes, formatting.</summary>
    public bool EnableLanguageServers { get; set; } = true;

    /// <summary>Bottom console panel visible.</summary>
    public bool ShowConsole { get; set; }

    /// <summary>Old single-folder setting; only read to migrate to <see cref="Projects"/>.</summary>
    public string? LastFolder { get; set; }

    /// <summary>Projects open when the app was closed, reopened on startup.</summary>
    public List<ProjectState> Projects { get; set; } = [];

    /// <summary>Index in <see cref="Projects"/> of the project that was in front.</summary>
    public int ActiveProject { get; set; }

    /// <summary>PHP CLI used to render .php files in the web preview.</summary>
    public string PhpExecutable { get; set; } = "php";

    /// <summary>
    /// App used to open each non-text category. Missing or empty = system default app.
    /// On macOS this can be a .app bundle; elsewhere an executable path.
    /// </summary>
    public Dictionary<FileCategory, string> ExternalApps { get; set; } = new();

    public string? GetExternalApp(FileCategory category) =>
        ExternalApps.TryGetValue(category, out var app) && !string.IsNullOrWhiteSpace(app) ? app : null;
}

/// <summary>What is saved of an open project: its folder and the files open in it.</summary>
public sealed class ProjectState
{
    public string Root { get; set; } = "";
    public List<string> OpenFiles { get; set; } = [];
    public string? ActiveFile { get; set; }

    /// <summary>Build/run profile chosen in the toolbar.</summary>
    public string? RunProfile { get; set; }

    /// <summary>Sidebar page: folder, commit, docs, database or api.</summary>
    public string? SidebarMode { get; set; }

    /// <summary>Environment chosen on the API page.</summary>
    public string? ApiEnvironment { get; set; }
}
