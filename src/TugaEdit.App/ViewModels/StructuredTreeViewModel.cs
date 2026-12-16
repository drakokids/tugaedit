using System.Collections.ObjectModel;
using Avalonia.Media;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using TugaEdit.App.Localization;
using TugaEdit.Core.Structured;

namespace TugaEdit.App.ViewModels;

/// <summary>Where a dragged node goes, relative to the node it is dropped on.</summary>
public enum DropPosition
{
    Before,
    After,
    Inside,
}

/// <summary>
/// The GUI view of a JSON / YAML / XML tab: a tree over the same document. Every change is applied as one
/// replacement of only the characters that differ, so undo is shared with the text and the rest of the file
/// (comments, indentation, quotes) stays as written.
/// </summary>
public sealed partial class StructuredTreeViewModel : ObservableObject
{
    private readonly EditorTabViewModel _tab;
    private readonly DispatcherTimer _refreshTimer;
    private bool _applying;

    public StructuredTreeViewModel(EditorTabViewModel tab, StructuredFormat format)
    {
        _tab = tab;
        Format = format;
        _refreshTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) };
        _refreshTimer.Tick += (_, _) => { _refreshTimer.Stop(); Refresh(); };
        Refresh();
    }

    public StructuredFormat Format { get; }

    public StructuredDocument? Document { get; private set; }

    public ObservableCollection<StructuredNodeViewModel> Roots { get; } = [];

    [ObservableProperty] private StructuredNodeViewModel? _selected;

    /// <summary>The text can't be read right now: the tree shows the last version that could.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError), nameof(CanEdit))]
    private string? _error;

    [ObservableProperty] private string? _warning;

    /// <summary>Why the last change was refused (bad number, name taken…).</summary>
    [ObservableProperty] private string? _message;

    public bool HasError => Error is not null;

    public bool IsEmpty => Roots.Count == 0 && Error is null;

    public bool CanEdit => _tab.IsEditable && Error is null;

    public string FormatName => Format.Name;

    /// <summary>The tab became read-only or editable.</summary>
    public void NotifyEditable() => OnPropertyChanged(nameof(CanEdit));

    /// <summary>The text changed (typing in Text mode, undo, reload): read it again shortly.</summary>
    public void OnTextChanged()
    {
        if (_applying) return;
        _refreshTimer.Stop();
        _refreshTimer.Start();
    }

    /// <summary>Reads the text again, keeping what was expanded and selected.</summary>
    public void Refresh()
    {
        _refreshTimer.Stop();
        var text = _tab.Document.Text;
        var doc = Format.Parse(text);
        if (doc.Error is not null)
        {
            var line = doc.ErrorOffset >= 0 ? _tab.Document.GetLocation(Math.Min(doc.ErrorOffset, text.Length)).Line : 0;
            Error = line > 0 ? Loc.Instance.Format("Tree_ParseErrorAt", line, doc.Error) : Loc.Instance.Format("Tree_ParseError", doc.Error);
            OnPropertyChanged(nameof(IsEmpty));
            return;
        }
        Error = null;
        Warning = doc.Warning is null ? null : Loc.Instance.Plain("Tree_FirstDocumentOnly");
        Document = doc;

        var expanded = new HashSet<string>(Roots.SelectMany(r => r.ExpandedPaths()));
        var selected = Selected?.Identity;
        var first = Roots.Count == 0;
        Roots.Clear();
        if (doc.Root is { } root)
        {
            var vm = new StructuredNodeViewModel(root, this, null);
            Roots.Add(vm);
            if (first) expanded.Add(vm.Identity);
            vm.Restore(expanded);
            Selected = selected is null ? null : vm.FindByIdentity(selected);
        }
        else
        {
            Selected = null;
        }
        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(CanEdit));
    }

    /// <summary>The view model at a path (expanding its ancestors), or null.</summary>
    public StructuredNodeViewModel? Find(IReadOnlyList<int> path) => Find(StructuredNodeViewModel.KeyOf(path));

    private StructuredNodeViewModel? Find(string pathKey)
    {
        if (Roots.Count == 0) return null;
        var path = pathKey.Length == 0 ? [] : pathKey.Split('/').Select(int.Parse).ToArray();
        var node = Roots[0];
        foreach (var index in path)
        {
            node.IsExpanded = true;
            if (index < 0 || index >= node.Children.Count) return null;
            node = node.Children[index];
        }
        return node;
    }

    /// <summary>Runs a change on the text; on success the tree is read again and <paramref name="select"/> is selected.</summary>
    private bool Apply(Func<string, string> change, IReadOnlyList<int>? select = null)
    {
        Message = null;
        if (!CanEdit) return false;
        var before = _tab.Document.Text;
        string after;
        try
        {
            after = change(before);
        }
        catch (FormatException e)
        {
            Message = e.Message.StartsWith("Not a number", StringComparison.Ordinal) ? Loc.Instance.Plain("Tree_InvalidNumber")
                : e.Message.StartsWith("Not a valid XML name", StringComparison.Ordinal) ? Loc.Instance.Plain("Tree_InvalidName")
                : e.Message;
            return false;
        }
        catch (InvalidOperationException e)
        {
            Message = e.Message;
            return false;
        }
        if (after == before) return true;

        // Only the characters that differ: one replacement, one undo step, the caret stays sensible.
        var prefix = 0;
        var max = Math.Min(before.Length, after.Length);
        while (prefix < max && before[prefix] == after[prefix]) prefix++;
        var suffix = 0;
        while (suffix < max - prefix && before[before.Length - 1 - suffix] == after[after.Length - 1 - suffix]) suffix++;
        _applying = true;
        try
        {
            _tab.Document.Replace(prefix, before.Length - prefix - suffix, after.Substring(prefix, after.Length - prefix - suffix));
        }
        finally
        {
            _applying = false;
        }
        Refresh();
        if (select is not null) Selected = Find(select) ?? Selected;
        return true;
    }

    // ---------------------------------------------------------------- commands

    public bool CommitValue(StructuredNodeViewModel node, string value)
    {
        var kind = node.Node.Kind is StructuredKind.Element or StructuredKind.Attribute or StructuredKind.Text
            ? StructuredKind.String
            : node.Node.Kind;
        return Apply(text => Format.SetValue(text, node.Node, value, kind), node.Path);
    }

    public bool CommitKey(StructuredNodeViewModel node, string key)
    {
        key = key.Trim();
        if (key == node.Node.Key) return true;
        if (key.Length == 0)
        {
            Message = Loc.Instance.Plain("Tree_KeyRequired");
            return false;
        }
        var parent = node.Node.Parent;
        if (parent is not null && Format.HasUniqueKeys(parent, node.Node.Kind)
            && parent.Children.Any(c => c != node.Node && c.Key == key && (c.Kind == StructuredKind.Attribute) == (node.Node.Kind == StructuredKind.Attribute)))
        {
            Message = Loc.Instance.Format("Tree_KeyTaken", key);
            return false;
        }
        return Apply(text => Format.Rename(text, node.Node, key), node.Path);
    }

    [RelayCommand]
    private void ToggleBoolean(StructuredNodeViewModel? node)
    {
        if (node is { Node.Kind: StructuredKind.Boolean }) CommitValue(node, node.Node.Value == "true" ? "false" : "true");
    }

    [RelayCommand]
    private void ChangeType(object? parameter)
    {
        if (parameter is not KindChoice { Node: var node, Kind: var kind }) return;
        var current = node.Node.Value ?? "";
        var value = kind switch
        {
            StructuredKind.Number => StructuredFormat.IsValidNumber(current) ? current : "0",
            StructuredKind.Boolean => current.Equals("true", StringComparison.OrdinalIgnoreCase) ? "true" : "false",
            StructuredKind.String => node.Node.IsScalar && node.Node.Kind != StructuredKind.Null ? current : "",
            _ => "",
        };
        Apply(text => Format.SetValue(text, node.Node, value, kind), node.Path);
    }

    [RelayCommand]
    private void Delete(StructuredNodeViewModel? node)
    {
        if (node?.Node.Parent is not { } parent || !Format.CanDelete(node.Node)) return;
        var path = node.Path;
        var index = node.Node.Index;
        // Then select the next sibling, the previous one, or the parent.
        IReadOnlyList<int> next = parent.Children.Count > 1
            ? [.. path.Take(path.Count - 1), index < parent.Children.Count - 1 ? index : index - 1]
            : [.. path.Take(path.Count - 1)];
        Apply(text => Format.Delete(text, node.Node), next);
    }

    [RelayCommand]
    private void Duplicate(StructuredNodeViewModel? node)
    {
        if (node?.Node.Parent is null) return;
        var path = node.Path;
        Apply(text => Format.Duplicate(text, node.Node), [.. path.Take(path.Count - 1), path[^1] + 1]);
    }

    /// <summary>Adds a child at the end (attributes after the other attributes), then starts editing it.</summary>
    [RelayCommand]
    private void AddChild(object? parameter)
    {
        if (parameter is not KindChoice { Node: var parent, Kind: var kind } || !Format.ChildKinds(parent.Node).Contains(kind)) return;
        var index = kind == StructuredKind.Attribute
            ? parent.Node.Children.Count(c => c.Kind == StructuredKind.Attribute)
            : parent.Node.Children.Count;
        AddAt(parent.Node, parent.Path, index, kind);
    }

    /// <summary>Adds a sibling right after the node, then starts editing it.</summary>
    [RelayCommand]
    private void AddAfter(object? parameter)
    {
        if (parameter is not KindChoice { Node: var node, Kind: var kind } || node.Node.Parent is not { } parent
            || !Format.ChildKinds(parent).Contains(kind))
            return;
        var path = node.Path;
        var index = node.Node.Index + 1;
        if (kind == StructuredKind.Attribute) index = Math.Min(index, parent.Children.Count(c => c.Kind == StructuredKind.Attribute));
        else if (node.Node.Kind == StructuredKind.Attribute) index = parent.Children.Count(c => c.Kind == StructuredKind.Attribute);
        AddAt(parent, path.Take(path.Count - 1).ToList(), index, kind);
    }

    private void AddAt(StructuredNode parent, IReadOnlyList<int> parentPath, int index, StructuredKind kind)
    {
        string? key = null;
        if (parent.Kind == StructuredKind.Object || kind is StructuredKind.Attribute or StructuredKind.Element)
            key = StructuredFormat.UniqueKey(parent, kind switch
            {
                StructuredKind.Attribute => "name",
                StructuredKind.Element => "item",
                _ => "new",
            });
        if (!Apply(text => Format.Insert(text, parent, index, key, kind), [.. parentPath, index])) return;
        if (Selected is { } added)
        {
            if (added.CanEditKey) added.BeginEditKey();
            else if (added.CanEditValue) added.BeginEditValue();
        }
    }

    [RelayCommand]
    private void MoveUp(StructuredNodeViewModel? node) => MoveBy(node, -1);

    [RelayCommand]
    private void MoveDown(StructuredNodeViewModel? node) => MoveBy(node, +1);

    private void MoveBy(StructuredNodeViewModel? node, int delta)
    {
        if (node?.Node.Parent is not { } parent) return;
        var index = node.Node.Index;
        var other = index + delta;
        if (other < 0 || other >= parent.Children.Count) return;
        // Attributes and content don't mix (XML).
        if ((parent.Children[other].Kind == StructuredKind.Attribute) != (node.Node.Kind == StructuredKind.Attribute)) return;
        var path = node.Path;
        Apply(text => Format.Move(text, node.Node, parent, delta < 0 ? other : other + 1), [.. path.Take(path.Count - 1), other]);
    }

    public bool CanDrop(StructuredNodeViewModel dragged, StructuredNodeViewModel target, DropPosition position)
    {
        if (!CanEdit || dragged == target) return false;
        var parent = position == DropPosition.Inside ? target.Node : target.Node.Parent;
        if (parent is null) return false;
        if (position != DropPosition.Inside && (target.Node.Kind == StructuredKind.Attribute) != (dragged.Node.Kind == StructuredKind.Attribute))
            return false;
        return Format.CanMove(dragged.Node, parent);
    }

    /// <summary>Drag &amp; drop: before / after a node, or inside a container (at its end).</summary>
    public bool MoveTo(StructuredNodeViewModel dragged, StructuredNodeViewModel target, DropPosition position)
    {
        if (!CanDrop(dragged, target, position))
        {
            Message = Loc.Instance.Plain("Tree_CantMove");
            return false;
        }
        var parent = position == DropPosition.Inside ? target.Node : target.Node.Parent!;
        var index = position switch
        {
            DropPosition.Before => target.Node.Index,
            DropPosition.After => target.Node.Index + 1,
            _ => dragged.Node.Kind == StructuredKind.Attribute
                ? parent.Children.Count(c => c.Kind == StructuredKind.Attribute)
                : parent.Children.Count,
        };
        var before = _tab.Document.Text;
        if (!Apply(text => Format.Move(text, dragged.Node, parent, index))) return false;
        if (_tab.Document.Text == before) return true;

        // Select it where it landed: the first node, in document order, at its new place with its key/value.
        Selected = SelectMoved(dragged, parent, index) ?? Selected;
        return true;
    }

    private StructuredNodeViewModel? SelectMoved(StructuredNodeViewModel dragged, StructuredNode oldParent, int index)
    {
        var oldParentPath = oldParent.Path.ToList();
        var draggedPath = dragged.Path;
        var draggedParentPath = draggedPath.Take(draggedPath.Count - 1).ToList();
        if (oldParentPath.SequenceEqual(draggedParentPath) && index > draggedPath[^1]) index--;
        if (oldParentPath.Count > draggedParentPath.Count && oldParentPath.Take(draggedParentPath.Count).SequenceEqual(draggedParentPath)
            && oldParentPath[draggedParentPath.Count] > draggedPath[^1])
            oldParentPath[draggedParentPath.Count]--;
        return Find([.. oldParentPath, index]);
    }

    [RelayCommand]
    private void ShowInText(StructuredNodeViewModel? node)
    {
        if (node is null) return;
        _tab.ShowNodeInText(node.Node.Start);
    }

    [RelayCommand]
    private void ExpandAll()
    {
        foreach (var root in Roots) root.SetExpandedDeep(true, maxNodes: 5000);
    }

    [RelayCommand]
    private void CollapseAll()
    {
        foreach (var root in Roots)
        {
            root.SetExpandedDeep(false, int.MaxValue);
            root.IsExpanded = true;
        }
    }

    [RelayCommand]
    private void BeginEditKey(StructuredNodeViewModel? node)
    {
        if (node is { CanEditKey: true } && CanEdit) node.BeginEditKey();
    }

    [RelayCommand]
    private void BeginEditValue(StructuredNodeViewModel? node)
    {
        if (node is { CanEditValue: true } && CanEdit) node.BeginEditValue();
    }
}

/// <summary>One row of the tree. Children are made when it is first expanded (big files stay fast).</summary>
public sealed partial class StructuredNodeViewModel : ObservableObject
{
    private bool _childrenMade;

    public StructuredNodeViewModel(StructuredNode node, StructuredTreeViewModel owner, StructuredNodeViewModel? parent)
    {
        Node = node;
        Owner = owner;
        Parent = parent;
        if (node.Children.Count > 0) Children.Add(Placeholder);
    }

    private static readonly StructuredNodeViewModel Placeholder =
        new(new StructuredNode { Kind = StructuredKind.Null }, null!, null);

    public StructuredNode Node { get; }
    public StructuredTreeViewModel Owner { get; }
    public StructuredNodeViewModel? Parent { get; }

    public ObservableCollection<StructuredNodeViewModel> Children { get; } = [];

    public IReadOnlyList<int> Path => Node.Path;

    /// <summary>
    /// Names from the root ("db/host", "tags/#2", "item:1"): what stays the same when nodes move around, used to keep
    /// rows expanded and selected after the text is read again.
    /// </summary>
    public string Identity => Parent is null ? "" : Parent.Identity + "/" + Segment;

    private string Segment
    {
        get
        {
            if (Node.Key is null || Node.Kind == StructuredKind.Text) return "#" + Node.Index;
            var prefix = Node.Kind == StructuredKind.Attribute ? "@" : "";
            var occurrence = Node.Parent!.Children.Take(Node.Index).Count(c => c.Key == Node.Key && c.Kind == Node.Kind);
            return prefix + Node.Key + (occurrence > 0 ? ":" + occurrence : "");
        }
    }

    internal StructuredNodeViewModel? FindByIdentity(string identity)
    {
        if (Identity == identity) return this;
        if (!identity.StartsWith(Identity + "/", StringComparison.Ordinal)) return null;
        IsExpanded = true;
        foreach (var child in Children)
            if (child.FindByIdentity(identity) is { } found) return found;
        return null;
    }
    public string PathKey => KeyOf(Path);
    public static string KeyOf(IReadOnlyList<int> path) => string.Join('/', path);

    [ObservableProperty] private bool _isExpanded;

    partial void OnIsExpandedChanged(bool value)
    {
        if (value) MakeChildren();
    }

    private void MakeChildren()
    {
        if (_childrenMade) return;
        _childrenMade = true;
        Children.Clear();
        foreach (var child in Node.Children) Children.Add(new StructuredNodeViewModel(child, Owner, this));
    }

    internal IEnumerable<string> ExpandedPaths()
    {
        if (!IsExpanded) yield break;
        yield return Identity;
        foreach (var child in Children.Where(c => c.Owner is not null))
            foreach (var p in child.ExpandedPaths()) yield return p;
    }

    internal void Restore(HashSet<string> expanded)
    {
        if (!expanded.Contains(Identity)) return;
        IsExpanded = true;
        foreach (var child in Children) child.Restore(expanded);
    }

    internal int SetExpandedDeep(bool expanded, int maxNodes)
    {
        if (Node.Children.Count == 0 || maxNodes <= 0) return 0;
        if (expanded) IsExpanded = true;
        var done = 1;
        if (_childrenMade)
            foreach (var child in Children)
                done += child.SetExpandedDeep(expanded, maxNodes - done);
        if (!expanded) IsExpanded = false;
        return done;
    }

    // ---- what the row shows

    public bool HasKey => Node.Key is not null || Parent?.Node.Kind == StructuredKind.Array;

    public string KeyText => Node.Kind switch
    {
        StructuredKind.Text => "#text",
        StructuredKind.Attribute => "@" + Node.Key,
        _ => Node.Key ?? (Parent?.Node.Kind == StructuredKind.Array ? $"[{Node.Index}]" : Owner?.FormatName ?? ""),
    };

    public string ValueText => Node.Kind switch
    {
        StructuredKind.Object => "{" + Node.Children.Count + "}",
        StructuredKind.Array => "[" + Node.Children.Count + "]",
        StructuredKind.Element when Node.Value is null => Loc.Instance.Format("Tree_Children", Node.Children.Count(c => c.Kind != StructuredKind.Attribute)),
        StructuredKind.Null => "null",
        _ => OneLine(Node.Value ?? ""),
    };

    private static string OneLine(string value)
    {
        var line = value.Replace("\r\n", "⏎").Replace('\n', '⏎');
        return line.Length > 300 ? line[..300] + "…" : line;
    }

    public bool IsBoolean => Node.Kind == StructuredKind.Boolean;
    public bool IsChecked => Node.Value == "true";
    public bool ShowsValueText => !IsBoolean && !IsEditingValue;
    public bool ShowsKeyText => HasKey && !IsEditingKey;
    public bool IsSummary => Node.Kind is StructuredKind.Object or StructuredKind.Array || Node.Kind == StructuredKind.Element && Node.Value is null;

    public string KindText => Loc.Instance.Plain("Kind_" + Node.Kind);

    public IBrush KindBrush => Node.Kind switch
    {
        StructuredKind.String or StructuredKind.Text => Brushes.SeaGreen,
        StructuredKind.Number => Brushes.RoyalBlue,
        StructuredKind.Boolean => Brushes.DarkOrange,
        StructuredKind.Null or StructuredKind.Alias => Brushes.Gray,
        StructuredKind.Attribute => Brushes.Peru,
        _ => Brushes.MediumPurple,
    };

    public bool CanEditKey => Owner is not null && Owner.Format.CanRename(Node);
    public bool CanEditValue => Owner is not null && Owner.Format.CanSetValue(Node) && !(Node.Kind is StructuredKind.Object or StructuredKind.Array or StructuredKind.Boolean);
    public bool CanDelete => Owner is not null && Owner.Format.CanDelete(Node);
    public bool CanMove => Node.Parent is not null;
    public bool IsContainer => Owner is not null && Owner.Format.ChildKinds(Node).Count > 0;

    /// <summary>Menu entries "Add inside ▸ kind" (command parameter: this row + the kind).</summary>
    public IReadOnlyList<KindChoice> AddInsideChoices => Owner is null ? [] : Owner.Format.ChildKinds(Node).Select(k => new KindChoice(this, k)).ToList();

    /// <summary>Menu entries "Add after ▸ kind".</summary>
    public IReadOnlyList<KindChoice> AddAfterChoices => Owner is not null && Node.Parent is { } p
        ? Owner.Format.ChildKinds(p).Select(k => new KindChoice(this, k)).ToList()
        : [];

    /// <summary>Menu entries "Change type ▸ kind".</summary>
    public IReadOnlyList<KindChoice> TypeChoices => Owner is null ? [] : Owner.Format.ValueKinds(Node).Where(k => k != Node.Kind).Select(k => new KindChoice(this, k)).ToList();

    public bool HasAddInside => AddInsideChoices.Count > 0;
    public bool HasAddAfter => AddAfterChoices.Count > 0;
    public bool HasTypeChoices => TypeChoices.Count > 0;

    // ---- editing in place

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsKeyText))]
    private bool _isEditingKey;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsValueText))]
    private bool _isEditingValue;

    /// <summary>Drop marker while dragging over this row ("before", "after", "inside" or null).</summary>
    [ObservableProperty] private string? _dropMarker;
    [ObservableProperty] private string _editText = "";

    public void BeginEditKey()
    {
        EditText = Node.Key ?? "";
        IsEditingValue = false;
        IsEditingKey = true;
    }

    public void BeginEditValue()
    {
        EditText = Node.Value ?? "";
        IsEditingKey = false;
        IsEditingValue = true;
    }

    /// <summary>Enter / focus lost: writes what was typed. False (and stays editing) when refused.</summary>
    public bool Commit()
    {
        if (IsEditingKey)
        {
            IsEditingKey = false;
            return Owner.CommitKey(this, EditText);
        }
        if (IsEditingValue)
        {
            IsEditingValue = false;
            return Owner.CommitValue(this, EditText);
        }
        return true;
    }

    public void CancelEdit()
    {
        IsEditingKey = false;
        IsEditingValue = false;
    }
}

/// <summary>A node and a kind, for menu entries such as "Add inside ▸ Number".</summary>
public sealed record KindChoice(StructuredNodeViewModel Node, StructuredKind Kind)
{
    public string Text => Loc.Instance.Plain("Kind_" + Kind);
}
