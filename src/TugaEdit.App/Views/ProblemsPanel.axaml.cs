using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using TugaEdit.App.ViewModels;

namespace TugaEdit.App.Views;

/// <summary>Bottom panel: the problems found by the language servers, or the last references / definitions list.</summary>
public partial class ProblemsPanel : UserControl
{
    public ProblemsPanel()
    {
        InitializeComponent();
        // "Nothing found" only when the list is empty.
        ProblemsList.PropertyChanged += (_, e) =>
        {
            if (e.Property == ItemsControl.ItemCountProperty) EmptyText.Opacity = ProblemsList.ItemCount == 0 ? 0.6 : 0;
        };
    }

    private MainWindowViewModel? Model => DataContext as MainWindowViewModel;

    private void OnItemActivated(object? sender, RoutedEventArgs e)
    {
        if (sender is ListBox { SelectedItem: ProblemItemViewModel item }) _ = Model?.OpenProblemAsync(item);
    }

    private void OnListKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || sender is not ListBox { SelectedItem: ProblemItemViewModel item }) return;
        _ = Model?.OpenProblemAsync(item);
        e.Handled = true;
    }

    private void OnHideClick(object? sender, RoutedEventArgs e)
    {
        if (Model is not { } vm) return;
        vm.ShowProblems = false;
        vm.ShowConsole = false;
    }
}
