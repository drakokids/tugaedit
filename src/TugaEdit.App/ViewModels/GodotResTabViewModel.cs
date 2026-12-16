using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using TugaEdit.App.Localization;
using TugaEdit.App.Services;
using TugaEdit.Core.Models;
using TugaEdit.Core.Resources;

namespace TugaEdit.App.ViewModels;

/// <summary>A node of the Godot resource tree: a section, a sub-resource or a property with its children.</summary>
public sealed class GodotNodeViewModel(string name, string value, IReadOnlyList<GodotNodeViewModel> children, bool isExpanded = false)
{
    public string Name { get; } = name;
    public string Value { get; } = value;
    public IReadOnlyList<GodotNodeViewModel> Children { get; } = children;
    public bool IsExpanded { get; set; } = isExpanded;

    public static GodotNodeViewModel From(GodotValue v) => new(v.Name, v.Text, v.Children.Select(From).ToList());
}

/// <summary>A binary Godot resource (.res): read only — header, dependencies, resources and their properties.</summary>
public sealed partial class GodotResTabViewModel : ResourceTabViewModel
{
    private readonly byte[] _data;
    private readonly GodotResource _resource;

    public GodotResTabViewModel(string filePath, byte[] data, GodotResource resource, bool isPreview, IDialogService dialogs,
        Action<string, FileCategory> openExternal)
        : base(filePath, isPreview, dialogs, openExternal)
    {
        _data = data;
        _resource = resource;
        Nodes = BuildNodes();
        Images = _resource.Internal.Where(r => r.Image is not null)
            .Select(r => new ResImageViewModel(ImageBridge.ToBitmap(r.Image), r.Image!.Width, r.Image.Height,
                $"{r.Path} · {r.Image.Width}×{r.Image.Height}"))
            .ToList();
    }

    public override bool SupportsEditing => false;
    public override string KindText => Loc.Instance.Plain("Godot_Kind");
    public override byte[] Serialize() => _data;

    internal GodotResource Resource => _resource;

    public IReadOnlyList<GodotNodeViewModel> Nodes { get; }
    public IReadOnlyList<ResImageViewModel> Images { get; }
    public bool HasImages => Images.Count > 0;

    public string SummaryText => _resource.Compressed
        ? Loc.Instance.Plain("Godot_Compressed")
        : $"{_resource.Type} · Godot {_resource.VersionMajor}.{_resource.VersionMinor} · format {_resource.FormatVersion}"
          + (_resource.Uid is { } uid ? $" · {uid}" : "");

    public string? ErrorText => _resource.Error is { } e ? Loc.Instance.Format("Godot_Error", e) : null;
    public bool HasError => _resource.Error is not null;

    [ObservableProperty]
    private GodotNodeViewModel? _selectedNode;

    private List<GodotNodeViewModel> BuildNodes()
    {
        var nodes = new List<GodotNodeViewModel>();
        if (_resource.Compressed) return nodes;
        if (_resource.ScriptClass is { } script)
            nodes.Add(new GodotNodeViewModel("script_class", script, []));
        if (_resource.External.Count > 0)
            nodes.Add(new GodotNodeViewModel(Loc.Instance.Plain("Godot_External"), _resource.External.Count.ToString(),
                _resource.External.Select((e, i) => new GodotNodeViewModel($"[{i}] {e.Type}", e.Path + (e.Uid is { } u ? $"  ({u})" : ""), [])).ToList(),
                isExpanded: true));
        for (var i = 0; i < _resource.Internal.Count; i++)
        {
            var r = _resource.Internal[i];
            var main = i == _resource.Internal.Count - 1;
            nodes.Add(new GodotNodeViewModel(main ? $"{r.Type} ({Loc.Instance.Plain("Godot_Main")})" : r.Type, r.Path,
                r.Properties.Select(GodotNodeViewModel.From).ToList(), isExpanded: main || _resource.Internal.Count <= 3));
        }
        return nodes;
    }

    public override void Dispose()
    {
        foreach (var image in Images) image.Dispose();
        base.Dispose();
    }
}
