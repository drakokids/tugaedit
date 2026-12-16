using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using TugaEdit.App.ViewModels;

namespace TugaEdit.App.Views;

/// <summary>Commit page of the sidebar.</summary>
public partial class GitPanel : UserControl
{
    public GitPanel()
    {
        InitializeComponent();
        // Mod+Enter commits from the message box.
        MessageBox.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter && (e.KeyModifiers.HasFlag(KeyModifiers.Control) || e.KeyModifiers.HasFlag(KeyModifiers.Meta))
                && DataContext is GitViewModel { CommitCommand: var commit } && commit.CanExecute(null))
            {
                commit.Execute(null);
                e.Handled = true;
            }
        };
    }

    /// <summary>A click on a file (not on its check box) opens it side by side with HEAD.</summary>
    private void OnChangeTapped(object? sender, TappedEventArgs e)
    {
        if (e.Source is Avalonia.Visual v && v.FindAncestorOfType<CheckBox>(includeSelf: true) is not null) return;
        if (sender is Control { DataContext: GitChangeItem item }) item.Owner.OpenChangeCommand.Execute(item);
    }
}
