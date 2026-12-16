using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.Input;
using TugaEdit.App.Localization;
using TugaEdit.App.Services;
using TugaEdit.Core.Abstractions;
using TugaEdit.Core.Api;
using TugaEdit.Core.Projects;

namespace TugaEdit.App.ViewModels;

/// <summary>
/// The API page (sidebar): the project's Postman collections, the environment selector, request tabs and the
/// settings tab. Environments live in project.json ("api"); secrets and personal values in the app's database.
/// </summary>
public sealed partial class MainWindowViewModel : IApiHost
{
    private readonly IApiStore? _apiStore;
    private readonly Dictionary<string, List<ApiCollection>> _apiCollections = [];
    private readonly HashSet<string> _apiExpanded = [];
    private string _apiFilter = "";

    public ApiSender ApiSender { get; }

    /// <summary>Collections of the active project, filtered.</summary>
    public ObservableCollection<ApiNodeViewModel> ApiTree { get; } = [];

    /// <summary>Names of the active project's environments (a new list when they change, so the selector keeps its choice).</summary>
    public IReadOnlyList<string> ApiEnvironmentNames { get; private set; } = [];

    public bool HasApiProject => RootFolder is not null;
    public bool HasApiSettings => ActiveProject.Config?.Api is not null;
    public bool HasApiRequests => ApiTree.Count > 0;
    public bool ShowApiEmpty => HasApiProject && ApiTree.Count == 0;

    /// <summary>Warnings of the last load (invalid files, the same collection twice).</summary>
    public string? ApiWarning { get; private set; }

    public string ApiFilter
    {
        get => _apiFilter;
        set
        {
            if (!SetProperty(ref _apiFilter, value ?? "")) return;
            RebuildApiTree();
        }
    }

    /// <summary>The environment chosen for the active project (bound to the selector).</summary>
    public string? SelectedApiEnvironment
    {
        get => ActiveApiEnvironmentFor(ActiveProject)?.Name;
        set
        {
            if (value is null || RootFolder is not { } root) return;
            SetApiEnvironment(root, value);
        }
    }

    public Avalonia.Media.IBrush SelectedApiEnvironmentBrush => ApiColors.Environment(ActiveApiEnvironmentFor(ActiveProject)?.Color);

    private ProjectViewModel? ProjectFor(string root) =>
        Projects.FirstOrDefault(p => p.RootFolder is { } r && SamePath(r, root));

    private static ApiEnvironment? ActiveApiEnvironmentFor(ProjectViewModel? project)
    {
        var envs = project?.Config?.Api?.Environments;
        if (envs is null || envs.Count == 0) return null;
        return envs.FirstOrDefault(e => e.Name == project!.ApiEnvironment) ?? envs[0];
    }

    /// <summary>After project.json changed or another project became active.</summary>
    private void RebuildApi()
    {
        var names = (ActiveProject.Config?.Api?.Environments ?? []).Select(e => e.Name).ToList();
        if (!names.SequenceEqual(ApiEnvironmentNames))
        {
            ApiEnvironmentNames = names;
            OnPropertyChanged(nameof(ApiEnvironmentNames));
        }
        OnPropertyChanged(nameof(SelectedApiEnvironment));
        OnPropertyChanged(nameof(SelectedApiEnvironmentBrush));
        OnPropertyChanged(nameof(HasApiSettings));
        OnPropertyChanged(nameof(HasApiProject));
        if (RootFolder is { } root) LoadApiCollections(root);
        RebuildApiTree();
        foreach (var tab in Tabs.OfType<ApiRequestTabViewModel>()) tab.OnEnvironmentChanged();
    }

    private void LoadApiCollections(string root)
    {
        var folder = (ProjectFor(root)?.Config?.Api ?? new ApiSettings()).ResolveFolder(root);
        var warnings = new List<string>();
        try
        {
            _apiCollections[root] = PostmanCollections.LoadFolder(folder, warnings);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            _apiCollections[root] = [];
            warnings.Add(e.Message);
        }
        if (RootFolder is { } active && SamePath(active, root))
        {
            ApiWarning = warnings.Count == 0 ? null : Loc.Instance.Format("Api_LoadWarnings", string.Join(", ", warnings));
            OnPropertyChanged(nameof(ApiWarning));
        }
    }

    private void RebuildApiTree()
    {
        foreach (var node in ApiTree)
        {
            if (_apiFilter.Length > 0) continue; // expanded by the filter, not by the user
            if (node.IsExpanded) _apiExpanded.Add(node.Collection.File);
            else _apiExpanded.Remove(node.Collection.File);
        }
        ApiTree.Clear();
        if (RootFolder is { } root && _apiCollections.TryGetValue(root, out var collections))
        {
            var filter = _apiFilter.Trim();
            foreach (var c in collections)
            {
                var node = ApiNodeViewModel.ForCollection(this, c, filter, _apiExpanded.Contains(c.File) || collections.Count == 1);
                if (filter.Length == 0 || node.Children.Count > 0) ApiTree.Add(node);
            }
        }
        OnPropertyChanged(nameof(HasApiRequests));
        OnPropertyChanged(nameof(ShowApiEmpty));
    }

    private void SetApiEnvironment(string root, string name)
    {
        if (ProjectFor(root) is not { } project || project.ApiEnvironment == name) return;
        project.ApiEnvironment = name;
        SchedulePersist();
        if (ReferenceEquals(project, ActiveProject))
        {
            OnPropertyChanged(nameof(SelectedApiEnvironment));
            OnPropertyChanged(nameof(SelectedApiEnvironmentBrush));
        }
        foreach (var tab in project.Tabs.OfType<ApiRequestTabViewModel>()) tab.OnEnvironmentChanged();
    }

    // ---- commands of the page

    [RelayCommand]
    private void ReloadApi()
    {
        if (RootFolder is not { } root) return;
        LoadApiCollections(root);
        RebuildApiTree();
    }

    [RelayCommand]
    private async Task NewApiRequest(ApiNodeViewModel? collection)
    {
        if (RootFolder is not { } root) return;
        if (!HasApiSettings && !await CreateApiSettingsAsync(root)) return;
        var tab = ApiRequestTabViewModel.CreateNew(this, root, collection?.Collection);
        Tabs.Add(tab);
        ActiveTab = tab;
    }

    [RelayCommand]
    private void OpenApiRequest(ApiNodeViewModel? node)
    {
        if (RootFolder is not { } root || node?.Endpoint is not { } endpoint) return;
        var open = Tabs.OfType<ApiRequestTabViewModel>().FirstOrDefault(t => t.Represents(node.Collection.File, endpoint.ItemPath));
        if (open is not null)
        {
            ActiveTab = open;
            return;
        }
        var tab = ApiRequestTabViewModel.Open(this, root, node.Collection, endpoint);
        Tabs.Add(tab);
        ActiveTab = tab;
    }

    [RelayCommand]
    private async Task DeleteApiRequest(ApiNodeViewModel? node)
    {
        if (RootFolder is not { } root || node?.Endpoint is not { } endpoint) return;
        await DeleteApiItemAsync(root, node.Collection.File, endpoint.ItemPath, node.Name, node.Collection.Name);
    }

    public async Task DeleteApiItemAsync(string root, string file, IReadOnlyList<int> path, string name, string collection)
    {
        if (!await _dialogs.ConfirmAsync(Loc.Instance.Plain("Api_DeleteTitle"),
                Loc.Instance.Format("Api_DeleteQuestion", name, collection), Loc.Instance.Plain("Api_Delete")))
            return;
        try
        {
            PostmanCollections.DeleteRequest(file, path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            StatusText = Loc.Instance.Format("Api_SaveError", e.Message);
            return;
        }
        // Tabs of that file point at item indexes that may have moved.
        foreach (var tab in Projects.SelectMany(p => p.Tabs).OfType<ApiRequestTabViewModel>().Where(t => t.CollectionFile == file).ToList())
            tab.OnItemDeleted(path);
        StatusText = Loc.Instance.Format("Api_Deleted", name, collection);
        ReloadApiCollections(root);
    }

    [RelayCommand]
    private async Task OpenApiSettings()
    {
        if (RootFolder is not { } root) return;
        if (!HasApiSettings && !await CreateApiSettingsAsync(root)) return;
        var open = Tabs.OfType<ApiSettingsTabViewModel>().FirstOrDefault(t => SamePath(t.ProjectRoot, root));
        if (open is null)
        {
            open = await ApiSettingsTabViewModel.CreateAsync(this, root, ActiveProject.Config!.Api!);
            Tabs.Add(open);
        }
        ActiveTab = open;
    }

    [RelayCommand]
    private void ForgetApiToken()
    {
        if (RootFolder is not { } root || ActiveApiEnvironmentFor(ActiveProject) is not { } env) return;
        ApiSender.ForgetToken(TokenKey(root, env.Name));
        StatusText = Loc.Instance.Format("Api_TokenForgotten", env.Name);
        foreach (var tab in Tabs.OfType<ApiRequestTabViewModel>()) tab.OnEnvironmentChanged();
    }

    [RelayCommand]
    private void OpenApiFolder()
    {
        if (RootFolder is not { } root) return;
        var folder = (ActiveProject.Config?.Api ?? new ApiSettings()).ResolveFolder(root);
        Directory.CreateDirectory(folder);
        _dialogs.OpenWithSystem(folder);
    }

    [RelayCommand]
    private async Task ImportSwaggerUrl()
    {
        if (RootFolder is not { } root) return;
        var url = (await _dialogs.AskTextAsync(Loc.Instance.Plain("Api_ImportTitle"), Loc.Instance.Plain("Api_ImportUrlPrompt"), "https://"))?.Trim();
        if (string.IsNullOrEmpty(url) || url == "https://") return;
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https"))
        {
            StatusText = Loc.Instance.Format("Api_ImportError", url);
            return;
        }
        string text;
        try
        {
            var insecure = ActiveApiEnvironmentFor(ActiveProject)?.Insecure ?? false;
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            text = await ApiSenderClient(insecure).GetStringAsync(uri, timeout.Token);
        }
        catch (Exception e) when (e is HttpRequestException or OperationCanceledException or InvalidOperationException)
        {
            StatusText = Loc.Instance.Format("Api_ImportError", e.Message);
            return;
        }
        await ImportSwaggerTextAsync(root, text, uri.GetLeftPart(UriPartial.Authority));
    }

    [RelayCommand]
    private async Task ImportSwaggerFile()
    {
        if (RootFolder is not { } root) return;
        var path = await _dialogs.PickFileToOpenAsync(Loc.Instance.Plain("Api_ImportTitle"));
        if (path is null) return;
        string text;
        try
        {
            text = await File.ReadAllTextAsync(path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            StatusText = Loc.Instance.Format("Api_ImportError", e.Message);
            return;
        }
        await ImportSwaggerTextAsync(root, text, null);
    }

    private readonly Func<bool, HttpClient> _httpClients;

    private HttpClient ApiSenderClient(bool insecure) => _httpClients(insecure);

    /// <summary>
    /// Writes the specification as a new collection. Its server is the variable the user names; when the
    /// address is known (imported from a URL) the active environment gets it, the others get it empty.
    /// </summary>
    internal async Task<string?> ImportSwaggerTextAsync(string root, string text, string? origin)
    {
        if (!HasApiSettings && !await CreateApiSettingsAsync(root)) return null;
        var variable = (await _dialogs.AskTextAsync(Loc.Instance.Plain("Api_ImportTitle"), Loc.Instance.Plain("Api_ImportVariablePrompt"), "api"))?.Trim();
        if (string.IsNullOrEmpty(variable)) return null;
        variable = variable.Trim('{', '}', ' ');
        string file;
        try
        {
            var collection = SwaggerImport.ToCollection(text, variable);
            var settings = ProjectFor(root)!.Config!.Api!;
            var folder = settings.ResolveFolder(root);
            Directory.CreateDirectory(folder);
            var name = collection["info"]?["name"]?.GetValue<string>() ?? variable;
            file = PostmanCollections.NewCollectionFile(folder, name);
            PostmanCollections.WriteDocument(file, collection);
        }
        catch (Exception e) when (e is InvalidDataException or IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            StatusText = Loc.Instance.Format("Api_ImportError", e.Message);
            return null;
        }

        // The server variable in every environment (value only where it is known).
        var copy = ProjectFor(root)!.Config!.Api!.Clone();
        var active = ActiveApiEnvironmentFor(ProjectFor(root))?.Name;
        var changed = false;
        foreach (var env in copy.Environments.Where(e => e.Variables.All(v => v.Name != variable)))
        {
            env.Variables.Add(new ApiVariable { Name = variable, Value = env.Name == active && origin is not null ? origin : "" });
            changed = true;
        }
        if (changed) await SaveApiSettingsAsync(root, copy);
        else ReloadApiCollections(root);
        StatusText = Loc.Instance.Format("Api_Imported", Path.GetFileName(file), variable);
        return file;
    }

    /// <summary>The "api" section with the three default environments, written to project.json.</summary>
    private async Task<bool> CreateApiSettingsAsync(string root)
    {
        var settings = ApiSettings.CreateDefault(Loc.Instance.Plain("Api_EnvLocal"), Loc.Instance.Plain("Api_EnvTesting"),
            Loc.Instance.Plain("Api_EnvProduction"));
        return await SaveApiSettingsAsync(root, settings);
    }

    internal static string TokenKey(string root, string environment) => root + "\n" + environment;

    // ---- IApiHost

    IDialogService IApiHost.Dialogs => _dialogs;
    IApiStore? IApiHost.Store => _apiStore;
    ApiSender IApiHost.Sender => ApiSender;

    ApiSettings? IApiHost.SettingsFor(string root) => ProjectFor(root)?.Config?.Api;

    ApiEnvironment? IApiHost.EnvironmentFor(string root) => ActiveApiEnvironmentFor(ProjectFor(root));

    void IApiHost.SetEnvironment(string root, string name) => SetApiEnvironment(root, name);

    IReadOnlyList<ApiCollection> IApiHost.CollectionsFor(string root) =>
        _apiCollections.TryGetValue(root, out var list) ? list : [];

    public void ReloadApiCollections(string root)
    {
        LoadApiCollections(root);
        if (RootFolder is { } active && SamePath(active, root)) RebuildApiTree();
    }

    void IApiHost.SetStatus(string text) => StatusText = text;

    /// <summary>Writes the "api" section to project.json (and reloads the project's config).</summary>
    public async Task<bool> SaveApiSettingsAsync(string root, ApiSettings settings)
    {
        var project = ProjectFor(root);
        var config = project?.Config ?? new ProjectConfig();
        config.Api = settings;
        try
        {
            config.Save(root);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            StatusText = Loc.Instance.Format("Status_SaveError", e.Message);
            return false;
        }
        await OfferGitIgnoreAsync(root);
        if (project is not null) await project.ReloadRunConfigAsync(); // the active one: RefreshRunState → RebuildApi
        if (project is null || !ReferenceEquals(project, ActiveProject)) ReloadApiCollections(root);
        return true;
    }
}
