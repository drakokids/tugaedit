using Avalonia.Controls;
using Avalonia.Input;
using TugaEdit.App.ViewModels;

namespace TugaEdit.App.Views;

/// <summary>Edit > Find in files. Double click (or Enter) on a result opens the file at the match.</summary>
public partial class FindInFilesWindow : Window
{
    public FindInFilesWindow()
    {
        InitializeComponent();
    }

    public void FocusSearch()
    {
        PatternBox.Focus();
        PatternBox.SelectAll();
    }

    private async void OnResultDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (DataContext is FindInFilesViewModel vm && ResultsList.SelectedItem is SearchResultItem item)
            await vm.Open(item);
    }

    private async void OnResultKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && DataContext is FindInFilesViewModel vm && ResultsList.SelectedItem is SearchResultItem item)
        {
            e.Handled = true;
            await vm.Open(item);
        }
    }
}
