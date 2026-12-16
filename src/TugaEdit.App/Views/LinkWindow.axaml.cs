using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using TugaEdit.App.Localization;
using TugaEdit.App.ViewModels;

namespace TugaEdit.App.Views;

/// <summary>Add / edit a link of the Docs page (closes with true when saved).</summary>
public partial class LinkWindow : Window
{
    public LinkWindow()
    {
        InitializeComponent();
        Opened += (_, _) => TargetBox.Focus();
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (DataContext is LinkEditViewModel vm) vm.Close = result => Close(result);
    }

    private async void OnBrowseClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not LinkEditViewModel vm) return;
        var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = Loc.Instance.Plain("Docs_Browse"),
            AllowMultiple = false,
        });
        if (folders.Count > 0 && folders[0].TryGetLocalPath() is { } path) vm.Target = path;
    }
}
