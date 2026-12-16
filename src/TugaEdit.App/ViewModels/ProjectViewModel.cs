using System.Collections.ObjectModel;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using TugaEdit.App.Localization;
using TugaEdit.Core.Projects;

namespace TugaEdit.App.ViewModels;

/// <summary>
/// One open project: a folder with its own explorer, open tabs and consoles. Switching project in
/// the window swaps all of them at once; the shells of background projects keep running.
/// </summary>
public sealed partial class ProjectViewModel : ViewModelBase, IDisposable
{
    private readonly Core.Services.FileTypeRegistry? _types;

    public ProjectViewModel(string? rootFolder, double consoleFontSize, Core.Services.FileTypeRegistry? types = null)
    {
        _types = types;
        Console = new ConsoleViewModel(() => RootFolder ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile))
        {
            FontSize = consoleFontSize,
        };
        if (rootFolder is not null) SetRoot(rootFolder);
        Loc.Instance.PropertyChanged += OnLanguageChanged;
    }

    /// <summary>Folder of the project; null for the initial "no folder" project.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Name))]
    private string? _rootFolder;

    /// <summary>Highlighted in the project switcher.</summary>
    [ObservableProperty]
    private bool _isActive;

    public string Name
    {
        get
        {
            if (RootFolder is null) return Loc.Instance.Plain("Project_NoFolder");
            var name = Path.GetFileName(RootFolder.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            return string.IsNullOrEmpty(name) ? RootFolder : name;
        }
    }

    public ObservableCollection<TabViewModel> Tabs { get; } = [];
    public ObservableCollection<FileNodeViewModel> ExplorerRoots { get; } = [];
    public ConsoleViewModel Console { get; }

    // Plain state, exposed to the window through MainWindowViewModel while the project is active.
    public TabViewModel? ActiveTab { get; set; }
    public FileNodeViewModel? SelectedNode { get; set; }

    public void SetRoot(string path)
    {
        RootFolder = path;
        SelectedNode = null;
        ExplorerRoots.Clear();
        ExplorerRoots.Add(new FileNodeViewModel(path, isDirectory: true, _types) { IsExpanded = true });
        WatchRunConfig(path);
        RunConfigLoading = ReloadRunConfigAsync();
        Git = null; // another folder, maybe another repository
    }

    public void ClearRoot()
    {
        RootFolder = null;
        SelectedNode = null;
        ExplorerRoots.Clear();
        WatchRunConfig(null);
        Git = null;
        RunProfiles.Clear();
        MakeTargets = [];
        Links = [];
        ActiveProfile = null;
        RunConfigChanged?.Invoke(this, EventArgs.Empty);
    }

    // ---- build / run profiles (.tugaedit/project.json, else detected) and Makefile targets

    /// <summary>Profiles of project.json, or suggestions detected from the folder when it has none.</summary>
    public ObservableCollection<RunProfile> RunProfiles { get; } = [];

    /// <summary>The project has its own .tugaedit/project.json (false: the profiles are suggestions).</summary>
    public bool HasProjectConfig { get; private set; }

    /// <summary>The loaded project.json (sections other than profiles are kept when saving).</summary>
    public ProjectConfig? Config { get; private set; }

    /// <summary>project.json could not be read (shown in the status bar).</summary>
    public string? ConfigError { get; private set; }

    public IReadOnlyList<MakeTarget> MakeTargets { get; private set; } = [];

    /// <summary>Links of the Docs page (from project.json).</summary>
    public IReadOnlyList<ProjectLink> Links { get; private set; } = [];

    /// <summary>The Commit page of this project (created when first shown).</summary>
    public GitViewModel? Git { get; set; }

    /// <summary>Page shown in the sidebar for this project.</summary>
    public SidebarMode SidebarMode { get; set; } = SidebarMode.Folder;

    /// <summary>Environment chosen on the API page (its name; the first one when not found).</summary>
    [ObservableProperty]
    private string? _apiEnvironment;

    /// <summary>Profile name to select once loaded (remembered between sessions).</summary>
    public string? PreferredProfile { get; set; }

    [ObservableProperty]
    private RunProfile? _activeProfile;

    partial void OnActiveProfileChanged(RunProfile? value)
    {
        if (value is not null) PreferredProfile = value.Name;
    }

    /// <summary>Profiles or Make targets were (re)loaded.</summary>
    public event EventHandler? RunConfigChanged;

    /// <summary>Completes when the last reload is done (tests wait on it).</summary>
    public Task RunConfigLoading { get; private set; } = Task.CompletedTask;

    public async Task ReloadRunConfigAsync()
    {
        if (RootFolder is not { } root) return;
        var (config, error, detected, targets) = await Task.Run(() =>
        {
            ProjectConfig? cfg = null;
            string? err = null;
            try { cfg = ProjectConfig.Load(root); }
            catch (Exception e) when (e is System.Text.Json.JsonException or IOException or UnauthorizedAccessException) { err = e.Message; }
            var suggestions = cfg is not { Profiles.Count: > 0 } ? ProjectDetector.Detect(root) : [];
            return (cfg, err, suggestions, MakefileParser.Scan(root));
        });
        if (RootFolder != root) return; // project changed meanwhile

        Config = config;
        ConfigError = error;
        HasProjectConfig = config is { Profiles.Count: > 0 };
        var wanted = PreferredProfile ?? ActiveProfile?.Name;
        RunProfiles.Clear();
        foreach (var profile in config is { Profiles.Count: > 0 } ? config.Profiles : detected) RunProfiles.Add(profile);
        Links = config?.Links ?? [];
        ActiveProfile = RunProfiles.FirstOrDefault(p => p.Name == wanted) ?? RunProfiles.FirstOrDefault();
        MakeTargets = targets;
        RunConfigChanged?.Invoke(this, EventArgs.Empty);
    }

    private FileSystemWatcher? _rootWatcher;
    private FileSystemWatcher? _configWatcher;
    private DispatcherTimer? _reloadDebounce;

    /// <summary>Makefiles and project.json changed on disk (even by another program): reload.</summary>
    private void WatchRunConfig(string? root)
    {
        _rootWatcher?.Dispose();
        _configWatcher?.Dispose();
        _rootWatcher = _configWatcher = null;
        if (root is null || !Directory.Exists(root)) return;

        _reloadDebounce ??= new DispatcherTimer(TimeSpan.FromMilliseconds(400), DispatcherPriority.Background, (_, _) =>
        {
            _reloadDebounce!.Stop();
            RunConfigLoading = ReloadRunConfigAsync();
        });

        void Changed(object? sender, FileSystemEventArgs e)
        {
            var name = Path.GetFileName(e.FullPath);
            var relevant = name.Equals("Makefile", StringComparison.OrdinalIgnoreCase) || name == "GNUmakefile"
                           || name.EndsWith(".mk", StringComparison.OrdinalIgnoreCase)
                           || name is ProjectConfig.FileName or ProjectConfig.FolderName;
            if (!relevant) return;
            Dispatcher.UIThread.Post(() =>
            {
                if (name == ProjectConfig.FolderName) WatchConfigFolder(root);
                _reloadDebounce?.Stop();
                _reloadDebounce?.Start();
            });
        }

        try
        {
            _rootWatcher = new FileSystemWatcher(root) { NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite };
            _rootWatcher.Changed += Changed;
            _rootWatcher.Created += Changed;
            _rootWatcher.Deleted += Changed;
            _rootWatcher.Renamed += (s, e) => Changed(s, e);
            _rootWatcher.EnableRaisingEvents = true;
            _watcherHandler = Changed;
            WatchConfigFolder(root);
        }
        catch (Exception e) when (e is IOException or ArgumentException or PlatformNotSupportedException)
        {
            // No watching (e.g. network drive): changes show up when the folder is reopened.
        }
    }

    private FileSystemEventHandler? _watcherHandler;

    private void WatchConfigFolder(string root)
    {
        var folder = Path.Combine(root, ProjectConfig.FolderName);
        if (_configWatcher is not null || !Directory.Exists(folder) || _watcherHandler is null) return;
        _configWatcher = new FileSystemWatcher(folder, ProjectConfig.FileName) { NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite };
        _configWatcher.Changed += _watcherHandler;
        _configWatcher.Created += _watcherHandler;
        _configWatcher.Deleted += _watcherHandler;
        _configWatcher.Renamed += (s, e) => _watcherHandler(s, e);
        _configWatcher.EnableRaisingEvents = true;
    }

    private void OnLanguageChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e) =>
        OnPropertyChanged(nameof(Name));

    public void Dispose()
    {
        Loc.Instance.PropertyChanged -= OnLanguageChanged;
        WatchRunConfig(null);
        _reloadDebounce?.Stop();
    }
}

/// <summary>Pages of the sidebar (activity bar on the left).</summary>
public enum SidebarMode
{
    Folder,
    Commit,
    Docs,
    Database,
    Api,
}
