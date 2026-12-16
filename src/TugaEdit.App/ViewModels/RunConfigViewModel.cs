using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using TugaEdit.App.Localization;
using TugaEdit.Core.Projects;

namespace TugaEdit.App.ViewModels;

/// <summary>One profile being edited. Environment variables are edited as "KEY=value" lines.</summary>
public sealed partial class EditableRunProfile : ObservableObject
{
    [ObservableProperty] private string _name = "";
    [ObservableProperty] private string _build = "";
    [ObservableProperty] private string _run = "";
    [ObservableProperty] private string _workingDirectory = "";
    [ObservableProperty] private string _environmentText = "";

    public static EditableRunProfile From(RunProfile p) => new()
    {
        Name = p.Name,
        Build = p.Build,
        Run = p.Run,
        WorkingDirectory = p.WorkingDirectory,
        EnvironmentText = string.Join("\n", p.Env.Select(kv => $"{kv.Key}={kv.Value}")),
    };

    public RunProfile ToProfile() => new()
    {
        Name = Name.Trim(),
        Build = Build.Trim(),
        Run = Run.Trim(),
        WorkingDirectory = WorkingDirectory.Trim(),
        Env = ParseEnvironment(EnvironmentText),
    };

    /// <summary>"KEY=value" per line; blank lines and "# comments" are skipped.</summary>
    public static Dictionary<string, string> ParseEnvironment(string text)
    {
        var env = new Dictionary<string, string>();
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line.StartsWith('#')) continue;
            var eq = line.IndexOf('=');
            if (eq <= 0) continue;
            env[line[..eq].Trim()] = line[(eq + 1)..];
        }
        return env;
    }
}

/// <summary>Run > Configure: the project's build/run profiles, saved to .tugaedit/project.json.</summary>
public sealed partial class RunConfigViewModel : ViewModelBase
{
    public RunConfigViewModel(IEnumerable<RunProfile> profiles, string? selected)
    {
        foreach (var p in profiles) Profiles.Add(EditableRunProfile.From(p));
        Selected = Profiles.FirstOrDefault(p => p.Name == selected) ?? Profiles.FirstOrDefault();
    }

    public ObservableCollection<EditableRunProfile> Profiles { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelection))]
    private EditableRunProfile? _selected;

    public bool HasSelection => Selected is not null;

    [ObservableProperty]
    private string? _error;

    public string? SelectedName => Selected?.Name.Trim();

    /// <summary>Set by the window: closes it with the result.</summary>
    public Action<bool>? Close { get; set; }

    [RelayCommand]
    public void Add()
    {
        var name = Loc.Instance.Plain("RunConfig_NewProfile");
        var unique = name;
        for (var i = 2; Profiles.Any(p => p.Name == unique); i++) unique = $"{name} {i}";
        var profile = new EditableRunProfile { Name = unique };
        Profiles.Add(profile);
        Selected = profile;
    }

    [RelayCommand]
    public void Duplicate()
    {
        if (Selected is null) return;
        var copy = EditableRunProfile.From(Selected.ToProfile());
        copy.Name = Selected.Name + " 2";
        Profiles.Insert(Profiles.IndexOf(Selected) + 1, copy);
        Selected = copy;
    }

    [RelayCommand]
    public void Remove()
    {
        if (Selected is null) return;
        var index = Profiles.IndexOf(Selected);
        Profiles.Remove(Selected);
        Selected = Profiles.Count == 0 ? null : Profiles[Math.Clamp(index, 0, Profiles.Count - 1)];
    }

    /// <summary>Names must be filled in and unique.</summary>
    public bool Validate()
    {
        var names = Profiles.Select(p => p.Name.Trim()).ToList();
        if (names.Any(n => n.Length == 0)) Error = Loc.Instance.Plain("RunConfig_NameRequired");
        else if (names.Distinct().Count() != names.Count) Error = Loc.Instance.Plain("RunConfig_NameDuplicate");
        else Error = null;
        return Error is null;
    }

    [RelayCommand]
    private void Save()
    {
        if (Validate()) Close?.Invoke(true);
    }

    [RelayCommand]
    private void Cancel() => Close?.Invoke(false);

    public List<RunProfile> ToProfiles() => Profiles.Select(p => p.ToProfile()).ToList();
}
