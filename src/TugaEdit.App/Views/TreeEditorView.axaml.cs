using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using TugaEdit.App.Localization;
using TugaEdit.App.ViewModels;
using TugaEdit.Core.Structured;

namespace TugaEdit.App.Views;

/// <summary>
/// The GUI mode: the document as a tree. Double click (or F2 / Enter) edits a name or value in place, the context
/// menu adds, duplicates, deletes and changes types, Alt+↑/↓ and drag &amp; drop move nodes.
/// </summary>
public partial class TreeEditorView : UserControl
{
    private static readonly DataFormat<string> NodeFormat = DataFormat.CreateStringApplicationFormat("tugaedit-tree-node");

    private StructuredNodeViewModel? _pressedNode;
    private PointerPressedEventArgs? _pressedArgs;
    private Point _pressedAt;
    private StructuredNodeViewModel? _dragged;
    private StructuredNodeViewModel? _marked;

    public TreeEditorView()
    {
        InitializeComponent();
        Tree.AddHandler(KeyDownEvent, OnTreeKeyDown, RoutingStrategies.Tunnel);
        Tree.AddHandler(DragDrop.DragOverEvent, OnDragOver);
        Tree.AddHandler(DragDrop.DragLeaveEvent, (_, _) => Mark(null, null));
        Tree.AddHandler(DragDrop.DropEvent, OnDrop);
    }

    private StructuredTreeViewModel? Model => DataContext as StructuredTreeViewModel;

    // ---------------------------------------------------------------- keyboard

    private void OnTreeKeyDown(object? sender, KeyEventArgs e)
    {
        if (Model is not { } model || model.Selected is not { } node || e.Source is TextBox) return;
        var command = (e.KeyModifiers & (KeyModifiers.Control | KeyModifiers.Meta)) != 0;
        switch (e.Key)
        {
            case Key.F2:
                model.BeginEditKeyCommand.Execute(node);
                break;
            case Key.Enter when node.IsBoolean:
                model.ToggleBooleanCommand.Execute(node);
                break;
            case Key.Enter:
                model.BeginEditValueCommand.Execute(node);
                break;
            case Key.Delete or Key.Back when model.CanEdit:
                model.DeleteCommand.Execute(node);
                break;
            case Key.D when command && model.CanEdit:
                model.DuplicateCommand.Execute(node);
                break;
            case Key.Up when e.KeyModifiers == KeyModifiers.Alt && model.CanEdit:
                model.MoveUpCommand.Execute(node);
                break;
            case Key.Down when e.KeyModifiers == KeyModifiers.Alt && model.CanEdit:
                model.MoveDownCommand.Execute(node);
                break;
            default:
                return;
        }
        e.Handled = true;
        Dispatcher.UIThread.Post(() => { if (!IsEditing) Tree.Focus(); });
    }

    private bool IsEditing => Model?.Selected is { IsEditingKey: true } or { IsEditingValue: true };

    // ---------------------------------------------------------------- editing in place

    private void OnKeyDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (sender is Control { DataContext: StructuredNodeViewModel node }) Model?.BeginEditKeyCommand.Execute(node);
        e.Handled = true;
    }

    private void OnValueDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (sender is not Control { DataContext: StructuredNodeViewModel node }) return;
        if (node.IsContainer) return; // the tree item expands/collapses
        Model?.BeginEditValueCommand.Execute(node);
        e.Handled = true;
    }

    /// <summary>When an edit box appears: focus it with everything selected.</summary>
    private void OnEditBoxPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property != IsVisibleProperty || e.NewValue is not true || sender is not TextBox box) return;
        Dispatcher.UIThread.Post(() =>
        {
            box.Focus();
            box.SelectAll();
        }, DispatcherPriority.Input);
    }

    private void OnEditKeyDown(object? sender, KeyEventArgs e)
    {
        if (sender is not TextBox { DataContext: StructuredNodeViewModel node }) return;
        if (e.Key == Key.Escape)
        {
            node.CancelEdit();
            e.Handled = true;
            Tree.Focus();
        }
        else if (e.Key == Key.Enter && !e.KeyModifiers.HasFlag(KeyModifiers.Shift)) // Shift+Enter: a new line in the value
        {
            e.Handled = true;
            Commit(node);
        }
    }

    private void OnEditLostFocus(object? sender, RoutedEventArgs e)
    {
        if (sender is TextBox { DataContext: StructuredNodeViewModel node } && (node.IsEditingKey || node.IsEditingValue)) Commit(node);
    }

    private void Commit(StructuredNodeViewModel node)
    {
        node.Commit();
        Dispatcher.UIThread.Post(() => Tree.Focus());
    }

    // ---------------------------------------------------------------- context menu

    private void OnRowContextRequested(object? sender, ContextRequestedEventArgs e)
    {
        if (sender is not Control { DataContext: StructuredNodeViewModel node } row || Model is not { } model) return;
        model.Selected = node;
        var menu = new ContextMenu { ItemsSource = MenuItems(model, node) };
        menu.Open(row);
        e.Handled = true;
    }

    private static List<Control> MenuItems(StructuredTreeViewModel model, StructuredNodeViewModel node)
    {
        var editable = model.CanEdit;
        MenuItem Item(string key, System.Windows.Input.ICommand command, object? parameter, bool enabled = true, string? gesture = null) => new()
        {
            Header = Loc.Instance.Plain(key), Command = command, CommandParameter = parameter, IsEnabled = enabled && editable,
            InputGesture = gesture is null ? null : KeyGesture.Parse(gesture),
        };
        MenuItem Kinds(string key, IReadOnlyList<KindChoice> choices, System.Windows.Input.ICommand command) => new()
        {
            Header = Loc.Instance.Plain(key), IsEnabled = editable && choices.Count > 0,
            ItemsSource = choices.Select(c => new MenuItem { Header = c.Text, Command = command, CommandParameter = c }).ToList(),
        };

        var items = new List<Control>();
        if (node.CanEditKey) items.Add(Item("Tree_EditKey", model.BeginEditKeyCommand, node, gesture: "F2"));
        if (node.CanEditValue) items.Add(Item("Tree_EditValue", model.BeginEditValueCommand, node, gesture: "Enter"));
        if (node.HasTypeChoices) items.Add(Kinds("Tree_ChangeType", node.TypeChoices, model.ChangeTypeCommand));
        if (items.Count > 0) items.Add(new Separator());
        if (node.HasAddInside) items.Add(Kinds("Tree_AddInside", node.AddInsideChoices, model.AddChildCommand));
        if (node.HasAddAfter) items.Add(Kinds("Tree_AddAfter", node.AddAfterChoices, model.AddAfterCommand));
        if (node.CanMove)
        {
            items.Add(Item("Tree_Duplicate", model.DuplicateCommand, node, gesture: OperatingSystem.IsMacOS() ? "Cmd+D" : "Ctrl+D"));
            items.Add(Item("Tree_MoveUp", model.MoveUpCommand, node, gesture: "Alt+Up"));
            items.Add(Item("Tree_MoveDown", model.MoveDownCommand, node, gesture: "Alt+Down"));
        }
        if (node.CanDelete) items.Add(Item("Tree_Delete", model.DeleteCommand, node, gesture: "Delete"));
        items.Add(new Separator());
        items.Add(new MenuItem { Header = Loc.Instance.Plain("Tree_ShowInText"), Command = model.ShowInTextCommand, CommandParameter = node });
        return items;
    }

    // ---------------------------------------------------------------- drag & drop

    private void OnRowPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (sender is not Control { DataContext: StructuredNodeViewModel node } row || e.Source is TextBox) return;
        if (!e.GetCurrentPoint(row).Properties.IsLeftButtonPressed || !node.CanMove) return;
        _pressedNode = node;
        _pressedArgs = e;
        _pressedAt = e.GetPosition(this);
    }

    private void OnRowPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        _pressedNode = null;
        _pressedArgs = null;
    }

    private async void OnRowPointerMoved(object? sender, PointerEventArgs e)
    {
        if (_pressedNode is not { } node || _pressedArgs is not { } pressed || Model is not { CanEdit: true }) return;
        var delta = e.GetPosition(this) - _pressedAt;
        if (Math.Abs(delta.X) < 5 && Math.Abs(delta.Y) < 5) return;
        _pressedNode = null;
        _pressedArgs = null;
        _dragged = node;
        try
        {
            var item = new DataTransferItem();
            item.Set(NodeFormat, node.PathKey);
            var data = new DataTransfer();
            data.Add(item);
            await DragDrop.DoDragDropAsync(pressed, data, DragDropEffects.Move);
        }
        finally
        {
            _dragged = null;
            Mark(null, null);
        }
    }

    /// <summary>The row under the pointer and where in it: top quarter before, bottom quarter after, middle inside.</summary>
    private (StructuredNodeViewModel Node, DropPosition Position)? DropTarget(DragEventArgs e)
    {
        var row = (e.Source as Visual)?.GetSelfAndVisualAncestors().OfType<Border>().FirstOrDefault(b => b.Classes.Contains("row"));
        if (row?.DataContext is not StructuredNodeViewModel node) return null;
        var y = e.GetPosition(row).Y;
        var h = Math.Max(1, row.Bounds.Height);
        var position = node.IsContainer
            ? y < h * 0.25 ? DropPosition.Before : y > h * 0.75 ? DropPosition.After : DropPosition.Inside
            : y < h * 0.5 ? DropPosition.Before : DropPosition.After;
        return (node, position);
    }

    private void OnDragOver(object? sender, DragEventArgs e)
    {
        e.DragEffects = DragDropEffects.None;
        if (_dragged is null || Model is not { } model || DropTarget(e) is not var (target, position)) { Mark(null, null); return; }
        if (!model.CanDrop(_dragged, target, position)) { Mark(null, null); return; }
        e.DragEffects = DragDropEffects.Move;
        Mark(target, position.ToString().ToLowerInvariant());
    }

    private void OnDrop(object? sender, DragEventArgs e)
    {
        Mark(null, null);
        if (_dragged is not { } dragged || Model is not { } model || DropTarget(e) is not var (target, position)) return;
        model.MoveTo(dragged, target, position);
        e.Handled = true;
    }

    private void Mark(StructuredNodeViewModel? node, string? marker)
    {
        if (_marked is not null && _marked != node) _marked.DropMarker = null;
        _marked = node;
        if (node is not null) node.DropMarker = marker;
    }
}
