using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.Input;
using TugaEdit.App.Localization;
using TugaEdit.Core.Projects;

namespace TugaEdit.App.ViewModels;

/// <summary>Run / Build / Stop (toolbar and Run menu), build profiles, and the Make menu.</summary>
public sealed partial class MainWindowViewModel
{
    /// <summary>Profiles of the active project (project.json, or detected suggestions).</summary>
    public ObservableCollection<RunProfile> RunProfiles => ActiveProject.RunProfiles;

    public RunProfile? ActiveRunProfile
    {
        get => ActiveProject.ActiveProfile;
        set
        {
            if (_switching || value is null || ReferenceEquals(value, ActiveProject.ActiveProfile)) return;
            ActiveProject.ActiveProfile = value;
            OnPropertyChanged();
            NotifyRunCommands();
            SchedulePersist();
        }
    }

    public bool HasRunProfiles => RunProfiles.Count > 0;

    /// <summary>Targets of the active project's Makefiles (the Make menu).</summary>
    public IReadOnlyList<MakeTarget> MakeTargets => ActiveProject.MakeTargets;

    public bool HasMakeTargets => MakeTargets.Count > 0;

    /// <summary>Raised when the Make menu must be rebuilt (targets changed or another project is active).</summary>
    public event EventHandler? MakeTargetsChanged;

    private void OnProjectRunConfigChanged(object? sender, EventArgs e)
    {
        if (!ReferenceEquals(sender, ActiveProject)) return;
        RefreshRunState();
        if (ActiveProject.ConfigError is { } error) StatusText = Loc.Instance.Format("Run_ConfigError", error);
    }

    /// <summary>Everything the toolbar and the Run / Make menus show (after a reload or a project switch).</summary>
    private void RefreshRunState()
    {
        OnPropertyChanged(nameof(RunProfiles));
        OnPropertyChanged(nameof(ActiveRunProfile));
        OnPropertyChanged(nameof(HasRunProfiles));
        OnPropertyChanged(nameof(MakeTargets));
        OnPropertyChanged(nameof(HasMakeTargets));
        NotifyRunCommands();
        MakeTargetsChanged?.Invoke(this, EventArgs.Empty);
        RebuildDocs();
        RebuildDatabases();
        RebuildApi();
    }

    private void NotifyRunCommands()
    {
        RunCommand.NotifyCanExecuteChanged();
        BuildCommand.NotifyCanExecuteChanged();
        StopCommand.NotifyCanExecuteChanged();
    }

    private bool CanRun => ActiveRunProfile is { Run.Length: > 0 } && RootFolder is not null;
    private bool CanBuild => ActiveRunProfile is { Build.Length: > 0 } && RootFolder is not null;

    [RelayCommand(CanExecute = nameof(CanRun))]
    private Task Run() => RunProfileAsync(build: false);

    [RelayCommand(CanExecute = nameof(CanBuild))]
    private Task Build() => RunProfileAsync(build: true);

    private async Task RunProfileAsync(bool build)
    {
        if (RootFolder is not { } root || ActiveRunProfile is not { } profile) return;
        var command = build ? profile.Build : profile.Run;
        if (string.IsNullOrWhiteSpace(command)) return;

        await SaveAllAsync(); // like any IDE: build what is on screen
        var folder = string.IsNullOrWhiteSpace(profile.WorkingDirectory)
            ? root
            : Path.GetFullPath(Path.Combine(root, profile.WorkingDirectory));
        ShowConsole = true;
        Console.RunTask(
            (build ? "build:" : "run:") + profile.Name,
            (build ? "⚒ " : "▶ ") + profile.Name,
            command, folder, profile.Env.Count == 0 ? null : profile.Env);
        StatusText = Loc.Instance.Format(build ? "Run_Building" : "Run_Running", command);
        StopCommand.NotifyCanExecuteChanged();
    }

    [RelayCommand]
    private async Task RunMakeTarget(MakeTarget? target)
    {
        if (target is null || RootFolder is not { } root) return;
        await SaveAllAsync();
        var file = Path.GetFileName(target.File);
        // Only name the file when it isn't one make finds by itself.
        var command = file is "Makefile" or "makefile" or "GNUmakefile"
            ? $"make {target.Name}"
            : $"make -f \"{Path.GetRelativePath(root, target.File)}\" {target.Name}";
        ShowConsole = true;
        Console.RunTask("make", "make", command, root);
        StatusText = Loc.Instance.Format("Run_Running", command);
        StopCommand.NotifyCanExecuteChanged();
    }

    private bool CanStop => Console.HasTasks;

    [RelayCommand(CanExecute = nameof(CanStop))]
    private void Stop()
    {
        var stopped = Console.StopTasks();
        StatusText = Loc.Instance.Format("Run_Stopped", stopped);
    }

    /// <summary>Saves the project's edited files (not previews, not read-only ones).</summary>
    private async Task SaveAllAsync()
    {
        foreach (var tab in Tabs.OfType<EditorTabViewModel>().Where(t => t is { IsDirty: true, IsEditable: true, FilePath: not null }).ToList())
            await SaveTabAsync(tab, tab.FilePath);
        foreach (var tab in Tabs.OfType<ResourceTabViewModel>().Where(t => t is { IsDirty: true, CanEdit: true, FilePath: not null }).ToList())
            await SaveResourceTabAsync(tab, tab.FilePath);
        foreach (var tab in Tabs.OfType<ApiRequestTabViewModel>().Where(t => t is { IsDirty: true, IsNew: false }).ToList())
            await tab.SaveAsync();
    }

    /// <summary>
    /// project.json is local (like any config file): offer to keep it out of git (once per session and project);
    /// the example is the template.
    /// </summary>
    private async Task OfferGitIgnoreAsync(string root)
    {
        if (!Directory.Exists(Path.Combine(root, ".git")) || ProjectConfig.IsGitIgnored(root) || !_gitIgnoreOffered.Add(root)) return;
        if (await _dialogs.ConfirmAsync(Loc.Instance.Plain("Run_GitIgnoreTitle"),
                Loc.Instance.Format("Run_GitIgnoreQuestion", $"{ProjectConfig.FolderName}/{ProjectConfig.FileName}",
                    $"{ProjectConfig.FolderName}/{ProjectConfig.ExampleFileName}"),
                Loc.Instance.Plain("Run_GitIgnoreAdd")))
            ProjectConfig.AddToGitIgnore(root);
    }

    private readonly HashSet<string> _gitIgnoreOffered = [];

    // ---- configure (Run > Configure…)

    [RelayCommand]
    private async Task ConfigureRun()
    {
        if (RootFolder is not { } root)
        {
            StatusText = Loc.Instance.Plain("Run_NoFolder");
            return;
        }
        var profiles = RunProfiles.Select(p => p.Clone()).ToList();
        var editor = new RunConfigViewModel(profiles, ActiveRunProfile?.Name);
        if (!await _dialogs.ShowRunConfigAsync(editor)) return;

        var config = ActiveProject.Config ?? new ProjectConfig();
        config.Profiles = editor.ToProfiles();
        try
        {
            config.Save(root);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            StatusText = Loc.Instance.Format("Status_SaveError", e.Message);
            return;
        }
        ActiveProject.PreferredProfile = editor.SelectedName;

        await OfferGitIgnoreAsync(root);
        await ActiveProject.ReloadRunConfigAsync();
        StatusText = Loc.Instance.Format("Run_ConfigSaved", ProjectConfig.PathFor(root));
    }
}
