using System.Collections.ObjectModel;
using System.Collections.Specialized;
using Avalonia;
using Avalonia.Styling;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using TugaEdit.App.Localization;
using TugaEdit.App.Services;
using TugaEdit.Core;
using TugaEdit.Core.Abstractions;
using TugaEdit.Core.Archives;
using TugaEdit.Core.Documents;
using TugaEdit.Core.Lsp;
using TugaEdit.Core.Models;
using TugaEdit.Core.Resources;
using TugaEdit.Core.Services;
using TugaEdit.Core.Settings;
using TugaEdit.Core.Text;

namespace TugaEdit.App.ViewModels;

public sealed partial class MainWindowViewModel : ViewModelBase
{
    private readonly IDialogService _dialogs;
    private readonly IDbSecretsRepository? _dbSecrets;
    private readonly IRecentFilesRepository _recentFiles;
    private readonly IFileHistoryRepository _history;
    private readonly SettingsService _settings;
    private readonly FileTypeRegistry _fileTypes;
    private readonly EditorConfigService _editorConfig;
    private readonly WebPreviewServer _previewServer;
    private readonly DispatcherTimer _previewDebounce;
    private readonly DispatcherTimer _persistDebounce;
    private int _previewRevision;
    private bool _dark = Application.Current?.ActualThemeVariant == ThemeVariant.Dark;
    private ProjectViewModel _activeProject = default!;
    private bool _switching;   // while swapping projects, ignore selection write-backs from the UI
    private bool _restoring;   // while reopening last session's files, don't persist a half state

    public MainWindowViewModel(
        IDialogService dialogs,
        IRecentFilesRepository recentFiles,
        IFileHistoryRepository history,
        SettingsService settings,
        FileTypeRegistry fileTypes,
        EditorConfigService editorConfig,
        WebPreviewServer previewServer,
        IDbSecretsRepository? dbSecrets = null,
        LspManager? lsp = null,
        IApiStore? apiStore = null,
        Func<bool, HttpClient>? httpClients = null)
    {
        _dbSecrets = dbSecrets;
        _apiStore = apiStore;
        _httpClients = httpClients ?? TugaEdit.Core.Api.ApiSender.DefaultClients();
        ApiSender = new TugaEdit.Core.Api.ApiSender(_httpClients);
        _dialogs = dialogs;
        _recentFiles = recentFiles;
        _history = history;
        _settings = settings;
        _fileTypes = fileTypes;
        _editorConfig = editorConfig;
        _previewServer = previewServer;
        InitLsp(lsp);

        _previewServer.BufferProvider = GetUnsavedTextAsync;
        _previewServer.PhpExecutable = () => _settings.Current.PhpExecutable;
        _previewDebounce = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(600) };
        _previewDebounce.Tick += (_, _) => { _previewDebounce.Stop(); RefreshWebPreview(); };

        _persistDebounce = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(800) };
        _persistDebounce.Tick += (_, _) => { _persistDebounce.Stop(); _ = PersistProjectsAsync(); };

        Loc.Instance.PropertyChanged += (_, _) => OnPropertyChanged(nameof(ActiveLanguageName));
        PropertyChanged += (_, e) =>
        {
            // Another folder: another repository for the Commit page.
            if (e.PropertyName == nameof(RootFolder)) OnGitFolderChanged();
        };
        _statusText = Loc.Instance.Plain("Status_Ready");

        Initialization = RestoreProjectsAsync();

        ApplyTheme();
        ApplyFontSizes();
        _settings.Changed += (_, _) => ApplyFontSizes();
        _ = LoadRecentFilesAsync();
        if (Settings.ShowConsole) Console.EnsureSession();
    }

    /// <summary>Completes when last session's projects and files are reopened.</summary>
    public Task Initialization { get; }

    // ---------------------------------------------------------------- Projects

    /// <summary>Projects open in this window (the switcher at the top left).</summary>
    public ObservableCollection<ProjectViewModel> Projects { get; } = [];

    /// <summary>The project in front: explorer, tabs and consoles shown are its own.</summary>
    public ProjectViewModel ActiveProject
    {
        get => _activeProject;
        set
        {
            // null comes from the switcher's list while it is being refreshed
            if (value is null || ReferenceEquals(value, _activeProject) || !Projects.Contains(value)) return;
            SwitchTo(value);
        }
    }

    public ObservableCollection<TabViewModel> Tabs => ActiveProject.Tabs;
    public ObservableCollection<FileNodeViewModel> ExplorerRoots => ActiveProject.ExplorerRoots;
    public string? RootFolder => ActiveProject.RootFolder;

    /// <summary>Bottom panel with the active project's shell sessions.</summary>
    public ConsoleViewModel Console => ActiveProject.Console;

    private ProjectViewModel AddProject(string? root)
    {
        var project = new ProjectViewModel(root, Settings.ConsoleFontSize, _fileTypes);
        project.Tabs.CollectionChanged += OnTabsChanged;
        project.RunConfigChanged += OnProjectRunConfigChanged;
        project.Console.Sessions.CollectionChanged += (_, _) => StopCommand.NotifyCanExecuteChanged();
        Projects.Add(project);
        return project;
    }

    private void SwitchTo(ProjectViewModel project)
    {
        _switching = true;
        try
        {
            if (_activeProject is not null) _activeProject.IsActive = false;
            _activeProject = project;
            project.IsActive = true;

            OnPropertyChanged(nameof(ActiveProject));
            OnPropertyChanged(nameof(Tabs));
            OnPropertyChanged(nameof(ExplorerRoots));
            OnPropertyChanged(nameof(RootFolder));
            OnPropertyChanged(nameof(Console));
        }
        finally
        {
            _switching = false;
        }

        // Now let the UI select what this project had selected.
        OnPropertyChanged(nameof(SelectedNode));
        _pinnedPreview = null;
        OnActiveTabChanged();
        RefreshRunState();
        NotifySidebarMode();
        if (ShowConsole) Console.EnsureSession();
        if (project.RootFolder is { } root) StatusText = Loc.Instance.Format("Status_Folder", root);
        SchedulePersist();
    }

    [RelayCommand]
    private void SwitchProject(ProjectViewModel project) => ActiveProject = project;

    /// <summary>
    /// Opens a folder. If it is already open, switches to it; if the current project has no folder,
    /// uses it; otherwise asks whether to replace the current project or open one more.
    /// </summary>
    public async Task OpenFolderAsync(string path)
    {
        if (!Directory.Exists(path))
        {
            StatusText = Loc.Instance.Format("Status_OpenError", path);
            return;
        }
        path = Normalize(path);

        if (Projects.FirstOrDefault(p => p.RootFolder is not null && SamePath(p.RootFolder, path)) is { } open)
        {
            ActiveProject = open;
        }
        else if (ActiveProject.RootFolder is null)
        {
            ActiveProject.SetRoot(path);
            OnPropertyChanged(nameof(RootFolder));
        }
        else
        {
            var choice = await _dialogs.AskOpenFolderModeAsync(ActiveProject.Name, Path.GetFileName(path) is { Length: > 0 } n ? n : path);
            switch (choice)
            {
                case OpenFolderChoice.Replace:
                    if (!await CloseProjectContentsAsync(ActiveProject)) return;
                    ActiveProject.SetRoot(path);
                    OnPropertyChanged(nameof(RootFolder));
                    OnPropertyChanged(nameof(SelectedNode));
                    OnActiveTabChanged();
                    if (ShowConsole) Console.EnsureSession();
                    break;
                case OpenFolderChoice.NewProject:
                    ActiveProject = AddProject(path);
                    break;
                default:
                    return;
            }
        }

        StatusText = Loc.Instance.Format("Status_Folder", path);
        await TouchRecentAsync(path, isFolder: true);
        SchedulePersist();
    }

    /// <summary>Closes a project (asking about unsaved files). The last one becomes an empty project.</summary>
    [RelayCommand]
    private async Task CloseProject(ProjectViewModel? project)
    {
        project ??= ActiveProject;
        if (!await CloseProjectContentsAsync(project)) return;

        if (Projects.Count == 1)
        {
            project.ClearRoot();
            OnPropertyChanged(nameof(RootFolder));
            OnActiveTabChanged();
        }
        else
        {
            var index = Projects.IndexOf(project);
            if (ReferenceEquals(project, ActiveProject))
                SwitchTo(Projects[index == Projects.Count - 1 ? index - 1 : index + 1]);
            Projects.Remove(project);
            project.Tabs.CollectionChanged -= OnTabsChanged;
            project.Dispose();
        }
        SchedulePersist();
    }

    /// <summary>Closes all tabs (asking to save) and consoles of a project. False if the user cancelled.</summary>
    private async Task<bool> CloseProjectContentsAsync(ProjectViewModel project)
    {
        if (project.Tabs.Any(HasUnsavedChanges) && !ReferenceEquals(project, ActiveProject))
            SwitchTo(project);

        foreach (var tab in project.Tabs.ToList())
            if (!await ConfirmDiscardAsync(tab)) return false;

        while (project.Tabs.Count > 0) project.Tabs.RemoveAt(project.Tabs.Count - 1);
        project.ActiveTab = null;
        project.Console.CloseAll();
        if (ReferenceEquals(project, ActiveProject)) OnActiveTabChanged();
        return true;
    }

    // ---------------------------------------------------------------- Session persistence

    private void SchedulePersist()
    {
        if (_restoring) return;
        _persistDebounce.Stop();
        _persistDebounce.Start();
    }

    /// <summary>Saves the open projects and their files, to reopen them next time.</summary>
    public Task PersistProjectsAsync()
    {
        var withFolder = Projects.Where(p => p.RootFolder is not null).ToList();
        var states = withFolder.Select(p => new ProjectState
        {
            Root = p.RootFolder!,
            OpenFiles = p.Tabs.Where(t => !t.IsPreview && !t.IsSnapshot && t.FilePath is not null).Select(t => t.FilePath!).ToList(),
            ActiveFile = p.ActiveTab is { IsPreview: false, IsSnapshot: false } active ? active.FilePath : null,
            RunProfile = p.PreferredProfile,
            SidebarMode = p.SidebarMode.ToString(),
            ApiEnvironment = p.ApiEnvironment,
        }).ToList();
        var activeIndex = Math.Max(0, withFolder.IndexOf(ActiveProject));

        return _settings.SaveStateAsync(s =>
        {
            s.Projects = states;
            s.ActiveProject = activeIndex;
            s.LastFolder = null;
        });
    }

    private async Task RestoreProjectsAsync()
    {
        _restoring = true; // don't save a half-restored session
        var states = Settings.Projects.Where(p => Directory.Exists(p.Root)).ToList();
        if (states.Count == 0 && Settings.LastFolder is { } last && Directory.Exists(last))
            states.Add(new ProjectState { Root = last });

        if (states.Count == 0)
        {
            SwitchTo(AddProject(null));
            _restoring = false;
            return;
        }

        var projects = states.Select(s =>
        {
            var project = AddProject(s.Root);
            project.PreferredProfile = s.RunProfile;
            if (Enum.TryParse<SidebarMode>(s.SidebarMode, out var mode)) project.SidebarMode = mode;
            project.ApiEnvironment = s.ApiEnvironment;
            return project;
        }).ToList();
        SwitchTo(projects[Math.Clamp(Settings.ActiveProject, 0, projects.Count - 1)]);

        try
        {
            for (var i = 0; i < states.Count; i++)
            {
                var project = projects[i];
                foreach (var file in states[i].OpenFiles.Where(FileStore.Exists))
                {
                    if (await CreateTabAsync(file, preview: false, touchRecent: false) is not { } tab) continue;
                    project.Tabs.Add(tab);
                    if (states[i].ActiveFile is { } active && SamePath(active, file)) project.ActiveTab = tab;
                }
                project.ActiveTab ??= project.Tabs.FirstOrDefault();
            }
        }
        finally
        {
            _restoring = false;
        }
        OnActiveTabChanged();
    }

    public bool ShowConsole
    {
        get => Settings.ShowConsole;
        set
        {
            if (value == Settings.ShowConsole) return;
            _ = _settings.UpdateAsync(s => s.ShowConsole = value);
            if (value) Console.EnsureSession();
            OnPropertyChanged();
        }
    }

    [RelayCommand]
    private void ToggleConsole() => ShowConsole = !ShowConsole;

    [RelayCommand]
    private void HideConsole() => ShowConsole = false;

    /// <summary>Opens the panel (if hidden) with a new session.</summary>
    [RelayCommand]
    private void NewConsole()
    {
        var hadSessions = Console.Sessions.Count > 0;
        ShowConsole = true;                  // creates the first session if there was none
        if (hadSessions) Console.NewSession();
    }

    private AppSettings Settings => _settings.Current;


    /// <summary>Selected tab of the active project.</summary>
    public TabViewModel? ActiveTab
    {
        get => ActiveProject.ActiveTab;
        set
        {
            if (_switching || ReferenceEquals(value, ActiveProject.ActiveTab)) return;
            if (value is not null && !Tabs.Contains(value)) return; // stale write-back from the UI
            ActiveProject.ActiveTab = value;
            _pinnedPreview = null; // the preview follows the chosen file again
            OnActiveTabChanged();
        }
    }

    private void OnActiveTabChanged()
    {
        OnPropertyChanged(nameof(ActiveTab));
        OnPropertyChanged(nameof(ActiveEditor));
        OnPropertyChanged(nameof(ActiveLanguageName));
        SaveCommand.NotifyCanExecuteChanged();
        SaveAsCommand.NotifyCanExecuteChanged();
        CloseTabCommand.NotifyCanExecuteChanged();
        RefreshWebPreview();
        SchedulePersist();
    }

    /// <summary>Explorer selection of the active project. A single click previews the file.</summary>
    public FileNodeViewModel? SelectedNode
    {
        get => ActiveProject.SelectedNode;
        set
        {
            if (_switching || ReferenceEquals(value, ActiveProject.SelectedNode)) return;
            ActiveProject.SelectedNode = value;
            OnPropertyChanged();
            if (value is { IsDirectory: false })
            {
                _pinnedPreview = null;
                _ = PreviewPathAsync(value.FullPath);
            }
        }
    }

    [ObservableProperty]
    private string _statusText;

    [ObservableProperty]
    private Uri? _webPreviewUri;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsPreviewPanelVisible), nameof(IsPreviewOnly))]
    private bool _hasWebPreview;

    public EditorTabViewModel? ActiveEditor => ActiveTab as EditorTabViewModel;

    public string ActiveLanguageName => ActiveTab switch
    {
        EditorTabViewModel e => _editorConfig.FindLanguage(e.FilePath)?.Name ?? Loc.Instance.Plain("Category_Text"),
        MediaTabViewModel m => m.CategoryText,
        ResourceTabViewModel r => r.KindText,
        _ => "",
    };

    // ---------------------------------------------------------------- Interface menu

    public bool TugaMode
    {
        get => Settings.TugaMode;
        set
        {
            if (value == Settings.TugaMode) return;
            _ = _settings.UpdateAsync(s => s.TugaMode = value);
            ApplyLanguage();
            OnPropertyChanged();
        }
    }

    public string Language
    {
        get => Settings.Language;
        set
        {
            if (value == Settings.Language) return;
            _ = _settings.UpdateAsync(s => s.Language = value);
            ApplyLanguage();
            OnPropertyChanged();
            foreach (var code in Loc.SupportedLanguages) OnPropertyChanged(LangProperty(code));
        }
    }

    // Menu check marks (one-way). Avalonia 12 menu items don't toggle IsChecked themselves,
    // so every checkable menu item runs a command and only displays the state.
    public bool IsLangPt => Language == "pt";
    public bool IsLangEn => Language == "en";
    public bool IsLangEs => Language == "es";
    public bool IsLangIt => Language == "it";
    public bool IsLangDe => Language == "de";
    public bool IsLangFr => Language == "fr";

    [RelayCommand]
    private void SetLanguage(string code) => Language = code;

    [RelayCommand]
    private void ToggleTugaMode() => TugaMode = !TugaMode;

    private static string LangProperty(string code) => "IsLang" + char.ToUpperInvariant(code[0]) + code[1..];

    public void ApplyLanguage() => Loc.Instance.Apply(Settings.Language, Settings.TugaMode);

    // ---------------------------------------------------------------- View menu

    public bool IsThemeLight => Settings.Theme == "light";
    public bool IsThemeDark => Settings.Theme == "dark";
    public bool IsThemeSystem => Settings.Theme == "system";

    [RelayCommand]
    private void SetTheme(string theme)
    {
        if (theme == Settings.Theme) return;
        _ = _settings.UpdateAsync(s => s.Theme = theme);
        ApplyTheme();
        OnPropertyChanged(nameof(IsThemeLight));
        OnPropertyChanged(nameof(IsThemeDark));
        OnPropertyChanged(nameof(IsThemeSystem));
    }

    private void ApplyTheme()
    {
        if (Application.Current is not { } app) return;
        app.RequestedThemeVariant = Settings.Theme switch
        {
            "light" => ThemeVariant.Light,
            "dark" => ThemeVariant.Dark,
            _ => ThemeVariant.Default,
        };
    }

    private void ApplyFontSizes()
    {
        if (Application.Current is { } app) Appearance.ApplyUiFontSize(app, Settings.UiFontSize);
        foreach (var project in Projects) project.Console.FontSize = Settings.ConsoleFontSize;
    }

    /// <summary>Called by the window when the effective light/dark variant changes.</summary>
    public void OnActualThemeChanged(bool dark)
    {
        _dark = dark;
        _previewServer.DarkTheme = dark;
        RefreshWebPreview();
    }

    public bool ShowWebPreview
    {
        get => Settings.ShowWebPreview;
        set
        {
            if (value == Settings.ShowWebPreview) return;
            _ = _settings.UpdateAsync(s => s.ShowWebPreview = value);
            OnPropertyChanged();
            RefreshWebPreview();
        }
    }

    /// <summary>The panel's ✕: the active tab stops showing its preview (or a Docs link is let go).</summary>
    [RelayCommand]
    private void HideWebPreview()
    {
        if (_pinnedPreview is not null)
        {
            _pinnedPreview = null;
            RefreshWebPreview();
        }
        else if (ActiveTab is EditorTabViewModel { ShowsPreview: true } editor)
        {
            editor.SetPreview(false);
        }
        else
        {
            ShowWebPreview = false;
        }
    }

    /// <summary>View > Preview: for an editor tab, adds or removes the preview of its view mode.</summary>
    [RelayCommand]
    private void ToggleWebPreview()
    {
        if (_pinnedPreview is null && ActiveTab is EditorTabViewModel { SupportsPreview: true } editor)
            editor.SetPreview(!editor.ShowsPreview);
        else
            ShowWebPreview = !ShowWebPreview;
    }

    // ---------------------------------------------------------------- Files

    [RelayCommand]
    private void NewFile()
    {
        var tab = new EditorTabViewModel();
        Tabs.Add(tab);
        ActiveTab = tab;
    }

    [RelayCommand]
    private async Task OpenFile()
    {
        var path = await _dialogs.PickFileToOpenAsync(Loc.Instance.Plain("Dialog_OpenFile"));
        if (path is not null) await OpenPathAsync(path);
    }

    [RelayCommand]
    private async Task OpenFolder()
    {
        var path = await _dialogs.PickFolderAsync(Loc.Instance.Plain("Dialog_OpenFolder"));
        if (path is not null) await OpenFolderAsync(path);
    }

    /// <summary>Recent list (sidebar, File menu, switcher): folders go through <see cref="OpenFolderAsync"/>.</summary>
    [RelayCommand]
    private async Task OpenRecent(RecentFile recent)
    {
        var exists = recent.IsFolder ? Directory.Exists(recent.Path) : FileStore.Exists(recent.Path);
        if (!exists)
        {
            StatusText = Loc.Instance.Format("Status_OpenError", recent.Path);
            await _recentFiles.RemoveAsync(recent.Path);
            await LoadRecentFilesAsync();
            return;
        }

        if (recent.IsFolder) await OpenFolderAsync(recent.Path);
        else await OpenPathAsync(recent.Path);
    }

    /// <summary>Single click: show <paramref name="path"/> in the (single) preview tab, kept first.</summary>
    public async Task PreviewPathAsync(string path)
    {
        if (FindTab(path) is { } existing)
        {
            ActiveTab = existing;
            return;
        }

        var tab = await CreateTabAsync(path, preview: true);
        if (tab is null) return;

        var oldPreview = Tabs.FirstOrDefault(t => t.IsPreview);
        if (oldPreview is not null)
        {
            var index = Tabs.IndexOf(oldPreview);
            Tabs[index] = tab;
        }
        else
        {
            Tabs.Insert(0, tab);
        }
        ActiveTab = tab;
    }

    /// <summary>Double click / Open: text goes to an editable tab, anything else to the external app.</summary>
    public async Task OpenPathAsync(string path)
    {
        var category = _fileTypes.Classify(path);
        if (category != FileCategory.Text && !IsResourceFile(path))
        {
            OpenExternal(path, category);
            return;
        }

        if (FindTab(path) is { } existing)
        {
            if (existing.IsPreview) EditPreview(existing);
            ActiveTab = existing;
            return;
        }

        if (await CreateTabAsync(path, preview: false) is not { } tab) return;
        Tabs.Add(tab);
        ActiveTab = tab;
    }

    private async Task<TabViewModel?> CreateTabAsync(string path, bool preview, bool touchRecent = true)
    {
        try
        {
            var category = _fileTypes.Classify(path);
            var size = FileStore.Length(path);
            var tooLarge = category == FileCategory.Text && size > _fileTypes.MaxEditorBytes;

            TabViewModel tab;
            if (TryCreateResourceTab(path, preview) is { } resourceTab)
            {
                tab = resourceTab; // .res / .icns: the app's own resource editors
            }
            else if (category == FileCategory.Text && !tooLarge)
            {
                // Disk or inside an archive; the encoding is detected and kept for saving.
                var (content, encoding) = await Task.Run(() => FileStore.ReadText(path));
                tab = new EditorTabViewModel(path, content, preview, encoding, FileStore.IsReadOnly(path));
            }
            else if (preview && DocumentPreview.CanPreview(path) && size <= DocumentPreview.MaxBytes)
            {
                tab = await DocumentTabViewModel.LoadAsync(path, _dark, OpenExternal); // PDF, Word, Excel, RTF
            }
            else if (preview)
            {
                tab = new MediaTabViewModel(path, category, tooLarge, OpenExternal);
            }
            else
            {
                StatusText = Loc.Instance.Format("Status_OpenError", path);
                return null;
            }

            if (!preview && touchRecent) await TouchRecentAsync(path);
            return tab;
        }
        catch (Exception e) when (FileStore.IsArchiveError(e))
        {
            StatusText = Loc.Instance.Format("Status_OpenError", e.Message);
            return null;
        }
    }

    /// <summary>A .res / .icns file whose content the resource editors understand.</summary>
    private static bool IsResourceFile(string path)
    {
        if (!ResourceFiles.HasResourceExtension(path)) return false;
        try
        {
            return ResourceFiles.Detect(path, FileStore.ReadPrefix(path, 64)) != ResourceFileKind.None;
        }
        catch (Exception e) when (FileStore.IsArchiveError(e))
        {
            return false;
        }
    }

    /// <summary>The resource editor for a .res / .icns file; null when it isn't one (or is damaged: then shown as binary).</summary>
    private ResourceTabViewModel? TryCreateResourceTab(string path, bool preview)
    {
        if (!ResourceFiles.HasResourceExtension(path) || FileStore.Length(path) > MaxResourceBytes) return null;
        try
        {
            return ResourceTabViewModel.Create(path, preview, _dialogs, OpenExternal);
        }
        catch (InvalidDataException e)
        {
            StatusText = Loc.Instance.Format("Status_OpenError", e.Message);
            return null;
        }
    }

    private const long MaxResourceBytes = 256L * 1024 * 1024;

    /// <summary>"Edit" button on a preview tab: it becomes a normal, editable tab.</summary>
    [RelayCommand]
    private void EditPreview(TabViewModel? tab)
    {
        tab ??= ActiveTab;
        if (tab is null) return;

        if (tab is MediaTabViewModel media)
        {
            OpenExternal(media.FilePath!, media.Category);
            return;
        }
        if (tab is DocumentTabViewModel document)
        {
            OpenExternal(document.FilePath!, FileCategory.Document);
            return;
        }

        tab.IsPreview = false;
        if (tab.FilePath is { } path) _ = TouchRecentAsync(path);
    }

    public void OpenExternal(string path, FileCategory category)
    {
        try
        {
            // Apps can't open a file inside an archive: give them a temp copy.
            ExternalLauncher.Open(FileStore.MaterializeForExternalApp(path), Settings.GetExternalApp(category));
            StatusText = Loc.Instance.Format("Status_OpenedExternal", path);
        }
        catch (Exception e)
        {
            StatusText = Loc.Instance.Format("Status_ExternalError", e.Message);
        }
    }

    private bool CanSave => ActiveTab is EditorTabViewModel { IsPreview: false } or ResourceTabViewModel { SupportsEditing: true } or ISelfSavingTab;

    [RelayCommand(CanExecute = nameof(CanSave))]
    private async Task Save()
    {
        if (ActiveTab is EditorTabViewModel tab) await SaveTabAsync(tab, tab.FilePath);
        else if (ActiveTab is ResourceTabViewModel resource) await SaveResourceTabAsync(resource, resource.FilePath);
        else if (ActiveTab is ISelfSavingTab own) await own.SaveAsync();
    }

    [RelayCommand(CanExecute = nameof(CanSave))]
    private async Task SaveAs()
    {
        if (ActiveTab is EditorTabViewModel tab) await SaveTabAsync(tab, null);
        else if (ActiveTab is ResourceTabViewModel resource) await SaveResourceTabAsync(resource, null);
        else if (ActiveTab is ApiRequestTabViewModel api) api.SaveAsCommand.Execute(null);
        else if (ActiveTab is ISelfSavingTab own) await own.SaveAsync();
    }

    /// <summary>Writes a .res / .icns tab. True when the file was written.</summary>
    private async Task<bool> SaveResourceTabAsync(ResourceTabViewModel tab, string? path)
    {
        path ??= await _dialogs.PickFileToSaveAsync(Loc.Instance.Plain("Dialog_SaveAs"), tab.Title);
        if (path is null) return false;
        if (tab.IsReadOnly && tab.FilePath is { } current && SamePath(path, current))
        {
            StatusText = Loc.Instance.Format("Status_ReadOnly", tab.Title);
            return false;
        }
        try
        {
            var data = tab.Serialize();
            await Task.Run(() => FileStore.WriteAllBytes(path, data));
            tab.FilePath = path;
            tab.IsDirty = false;
            tab.IsPreview = false;
            await TouchRecentAsync(path);
            StatusText = Loc.Instance.Format("Status_Saved", path);
            return true;
        }
        catch (Exception e) when (FileStore.IsArchiveError(e))
        {
            StatusText = Loc.Instance.Format("Status_SaveError", e.Message);
            return false;
        }
    }

    /// <summary>A tab with changes that are not on disk.</summary>
    private static bool HasUnsavedChanges(TabViewModel tab) =>
        tab is EditorTabViewModel { IsDirty: true } or ResourceTabViewModel { IsDirty: true } or ISelfSavingTab { IsDirty: true };

    /// <returns>True when the file was written.</returns>
    private async Task<bool> SaveTabAsync(EditorTabViewModel tab, string? path)
    {
        path ??= await _dialogs.PickFileToSaveAsync(Loc.Instance.Plain("Dialog_SaveAs"), tab.Title);
        if (path is null) return false;

        if (tab.IsReadOnly && tab.FilePath is { } current && SamePath(path, current))
        {
            StatusText = Loc.Instance.Format("Status_ReadOnly", tab.Title);
            return false;
        }

        try
        {
            if (tab.FilePath is { } formatPath && SamePath(path, formatPath)) await FormatBeforeSaveAsync(tab);
            var text = tab.Text;
            var encoding = tab.Encoding;
            if (!TextCodec.CanEncode(text, encoding) && !await _dialogs.ConfirmAsync(
                    Loc.Instance.Plain("Confirm_EncodingTitle"),
                    Loc.Instance.Format("Confirm_EncodingLoss", encoding.Name),
                    Loc.Instance.Plain("Menu_Save")))
                return false;

            // Inside a .zip / .7z this rewrites the archive (in a temp file first, then swapped in).
            await Task.Run(() => FileStore.WriteAllText(path, text, encoding));
            var oldPath = tab.FilePath;
            if (tab.FilePath is not { } previous || !SamePath(path, previous)) tab.IsReadOnly = FileStore.IsReadOnly(path);
            tab.FilePath = path;
            tab.IsDirty = false;
            LspSaved(tab, oldPath);
            OnPropertyChanged(nameof(ActiveLanguageName));

            await _history.AddSnapshotAsync(path, text);
            await TouchRecentAsync(path);
            StatusText = Loc.Instance.Format("Status_Saved", path);
            RefreshWebPreview();
            return true;
        }
        catch (Exception e) when (FileStore.IsArchiveError(e))
        {
            StatusText = Loc.Instance.Format("Status_SaveError", e.Message);
            return false;
        }
    }

    private bool HasActiveTab => ActiveTab is not null;

    [RelayCommand(CanExecute = nameof(HasActiveTab))]
    private async Task CloseTab(TabViewModel? tab)
    {
        tab ??= ActiveTab;
        if (tab is null || !await ConfirmDiscardAsync(tab)) return;

        var index = Tabs.IndexOf(tab);
        var wasActive = ReferenceEquals(ActiveTab, tab);
        Tabs.Remove(tab);
        if (wasActive || ActiveTab is null)
            ActiveTab = Tabs.Count == 0 ? null : Tabs[Math.Clamp(index, 0, Tabs.Count - 1)];
    }

    /// <summary>
    /// For a tab with unsaved changes asks Save / Don't save / Cancel.
    /// Returns false when the tab must stay open (Cancel, or the save failed / was cancelled).
    /// </summary>
    private async Task<bool> ConfirmDiscardAsync(TabViewModel tab)
    {
        if (!HasUnsavedChanges(tab)) return true;

        ActiveTab = tab;
        return await _dialogs.AskSaveChangesAsync(tab.Title) switch
        {
            SaveChoice.Save => tab switch
            {
                ResourceTabViewModel resource => await SaveResourceTabAsync(resource, resource.FilePath),
                ISelfSavingTab own => await own.SaveAsync(),
                _ => await SaveTabAsync((EditorTabViewModel)tab, tab.FilePath),
            },
            SaveChoice.DontSave => true,
            _ => false,
        };
    }

    /// <summary>Before quitting: asks about every tab with unsaved changes. False = don't quit.</summary>
    public async Task<bool> ConfirmCloseAllAsync()
    {
        await PersistProjectsAsync(); // remember what was open before tabs start closing
        foreach (var project in Projects.ToList())
        {
            if (!project.Tabs.Any(HasUnsavedChanges)) continue;
            if (!ReferenceEquals(project, ActiveProject)) SwitchTo(project);
            foreach (var tab in project.Tabs.ToList())
                if (!await ConfirmDiscardAsync(tab)) return false;
        }
        return true;
    }

    private TabViewModel? FindTab(string path) =>
        Tabs.FirstOrDefault(t => t.FilePath is not null && !t.IsSnapshot && SamePath(t.FilePath, path));

    private static bool SamePath(string a, string b) =>
        string.Equals(Normalize(a), Normalize(b),
            OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase);

    /// <summary>Full path without a trailing separator ("/a/web/" and "/a/web" are the same folder).</summary>
    private static string Normalize(string path)
    {
        var full = Path.GetFullPath(path);
        var trimmed = full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        return trimmed.Length == 0 || trimmed.EndsWith(':') ? full : trimmed; // keep "/" and "C:\"
    }

    private void OnTabsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        foreach (var old in e.OldItems?.OfType<TabViewModel>() ?? [])
        {
            if (old is EditorTabViewModel editor)
            {
                editor.ContentChanged -= OnEditorContentChanged;
                editor.PropertyChanged -= OnEditorTabPropertyChanged;
                LspClose(editor);
            }
            old.Dispose();
        }
        foreach (var added in e.NewItems?.OfType<EditorTabViewModel>() ?? [])
        {
            added.ContentChanged += OnEditorContentChanged;
            added.InitViewMode(Settings.ShowWebPreview);
            added.PropertyChanged += OnEditorTabPropertyChanged;
            LspOpen(added);
        }
        SchedulePersist();
    }

    // ---------------------------------------------------------------- Web preview panel

    /// <summary>The active tab's view mode decides whether the preview panel shows (and is remembered for new tabs).</summary>
    private void OnEditorTabPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(EditorTabViewModel.ViewMode) || !ReferenceEquals(sender, ActiveTab)) return;
        if (sender is EditorTabViewModel { SupportsPreview: true } editor && editor.ShowsPreview != Settings.ShowWebPreview)
        {
            _ = _settings.UpdateAsync(s => s.ShowWebPreview = editor.ShowsPreview);
            OnPropertyChanged(nameof(ShowWebPreview));
        }
        _pinnedPreview = null;
        RefreshWebPreview();
    }

    /// <summary>The right-hand preview column is shown.</summary>
    public bool IsPreviewPanelVisible => HasWebPreview;

    /// <summary>The active tab shows only the preview: it takes the editor's place.</summary>
    public bool IsPreviewOnly => _pinnedPreview is null && HasWebPreview && ActiveTab is EditorTabViewModel { IsPreviewOnly: true };

    private void OnEditorContentChanged(object? sender, EventArgs e)
    {
        if (sender is EditorTabViewModel editor) LspScheduleChange(editor);
        if (!HasWebPreview) return;
        _previewDebounce.Stop();
        _previewDebounce.Start();
    }

    private void RefreshWebPreview()
    {
        UpdateWebPreview();
        OnPropertyChanged(nameof(IsPreviewOnly)); // also depends on the active tab
    }

    private void UpdateWebPreview()
    {
        if (ShowWebPreview && _pinnedPreview is { } pinned)
        {
            WebPreviewUri = pinned; // a Docs link
            HasWebPreview = true;
            return;
        }

        var path = ActiveTab?.FilePath;
        // An editor tab follows its view mode; other tabs (images…) the panel switch.
        var wanted = ActiveTab is EditorTabViewModel editor ? editor.ShowsPreview : ShowWebPreview;
        if (!wanted || !WebPreviewServer.CanPreview(path))
        {
            HasWebPreview = false;
            WebPreviewUri = null;
            return;
        }

        try
        {
            WebPreviewUri = _previewServer.GetUri(path!, RootFolder, ++_previewRevision);
            HasWebPreview = true;
        }
        catch (Exception e) when (e is System.Net.HttpListenerException or System.Net.Sockets.SocketException)
        {
            HasWebPreview = false;
            StatusText = e.Message;
        }
    }

    /// <summary>Called from the preview server's thread: unsaved text of an open tab, if any.</summary>
    private async Task<string?> GetUnsavedTextAsync(string path) =>
        await Dispatcher.UIThread.InvokeAsync(() =>
            Projects.SelectMany(p => p.Tabs).OfType<EditorTabViewModel>()
                .FirstOrDefault(t => t.IsDirty && !t.IsSnapshot && t.FilePath is not null && SamePath(t.FilePath, path))
                ?.Text);

    // ---------------------------------------------------------------- Settings / config / about

    [RelayCommand]
    private async Task OpenSettings()
    {
        var vm = new SettingsViewModel(_settings, _dialogs, OpenConfigFolder, ReloadConfig)
        {
            LanguageServers = LspServers,
            ApplyLanguageServers = SetLanguageServersEnabledAsync,
            RestartLanguageServersCommand = RestartLanguageServersCommand,
        };
        await _dialogs.ShowSettingsAsync(vm);
    }

    [RelayCommand]
    private Task ShowAbout() => _dialogs.ShowAboutAsync();

    [RelayCommand]
    private void OpenConfigFolder()
    {
        Directory.CreateDirectory(AppPaths.ConfigDirectory);
        ExternalLauncher.Open(AppPaths.ConfigDirectory);
    }

    [RelayCommand]
    private void ReloadConfig()
    {
        _editorConfig.Load();
        _fileTypes.Load(Path.Combine(AppPaths.ConfigDirectory, "file-types.json"), _editorConfig.TextExtensions);
        OnPropertyChanged(nameof(ActiveLanguageName));
        StatusText = _editorConfig.Errors.Count == 0
            ? Loc.Instance.Plain("Status_ConfigReloaded")
            : Loc.Instance.Format("Status_ConfigError", string.Join("; ", _editorConfig.Errors));
    }

    private async Task TouchRecentAsync(string path, bool isFolder = false)
    {
        await _recentFiles.TouchAsync(path, isFolder);
        await LoadRecentFilesAsync();
    }

    private async Task LoadRecentFilesAsync()
    {
        var items = await _recentFiles.ListAsync(20);
        RecentFiles.Clear();
        foreach (var item in items) RecentFiles.Add(item);
        RecentFolders.Clear();
        foreach (var folder in items.Where(i => i.IsFolder).Take(8)) RecentFolders.Add(folder);
        OnPropertyChanged(nameof(HasRecentFiles));
    }

    /// <summary>Recently opened files and folders, newest first.</summary>
    public ObservableCollection<RecentFile> RecentFiles { get; } = [];

    /// <summary>Recently opened folders (shown in the project switcher).</summary>
    public ObservableCollection<RecentFile> RecentFolders { get; } = [];

    public bool HasRecentFiles => RecentFiles.Count > 0;
}
