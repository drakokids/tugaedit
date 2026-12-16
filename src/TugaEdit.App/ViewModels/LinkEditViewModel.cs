using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using TugaEdit.App.Localization;
using TugaEdit.Core.Projects;

namespace TugaEdit.App.ViewModels;

/// <summary>Add / edit a Docs link. The kind follows the target until the user picks one.</summary>
public sealed partial class LinkEditViewModel : ViewModelBase
{
    public LinkEditViewModel(ProjectLink link, IReadOnlyList<string> groups, bool isNew)
    {
        IsNew = isNew;
        Groups = groups;
        _title = link.Title;
        _target = link.Target;
        _group = link.Group;
        _kindIndex = (int)link.Kind;
        _kindChosen = !isNew;
    }

    public bool IsNew { get; }

    /// <summary>Groups already used in the project (suggestions).</summary>
    public IReadOnlyList<string> Groups { get; }

    public IReadOnlyList<string> Kinds { get; } =
        [Loc.Instance.Plain("Docs_KindDocs"), Loc.Instance.Plain("Docs_KindFolder"), Loc.Instance.Plain("Docs_KindApp")];

    [ObservableProperty] private string _title;
    [ObservableProperty] private string _target;
    [ObservableProperty] private string _group;
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(IsFolder))] private int _kindIndex;
    [ObservableProperty] private string? _error;

    public LinkKind Kind => (LinkKind)Math.Clamp(KindIndex, 0, 2);
    public bool IsFolder => Kind == LinkKind.Folder;

    private bool _kindChosen;
    private bool _guessing;

    partial void OnTargetChanged(string value)
    {
        if (_kindChosen || string.IsNullOrWhiteSpace(value)) return;
        _guessing = true;
        KindIndex = (int)ProjectLink.GuessKind(value);
        _guessing = false;
    }

    partial void OnKindIndexChanged(int value)
    {
        if (!_guessing) _kindChosen = true;
    }

    /// <summary>Set by the window: closes it with the result.</summary>
    public Action<bool>? Close { get; set; }

    public bool Validate()
    {
        Error = string.IsNullOrWhiteSpace(Target) ? Loc.Instance.Plain("Docs_TargetRequired") : null;
        return Error is null;
    }

    [RelayCommand]
    private void Save()
    {
        if (Validate()) Close?.Invoke(true);
    }

    [RelayCommand]
    private void Cancel() => Close?.Invoke(false);

    public ProjectLink ToLink() => new()
    {
        Title = Title.Trim(),
        Target = Target.Trim(),
        Kind = Kind,
        Group = Group.Trim(),
    };
}
