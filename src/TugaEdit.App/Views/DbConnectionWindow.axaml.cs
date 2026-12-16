using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using TugaEdit.App.Localization;
using TugaEdit.App.ViewModels;

namespace TugaEdit.App.Views;

/// <summary>Add / edit a database connection (closes with true when saved).</summary>
public partial class DbConnectionWindow : Window
{
    public DbConnectionWindow()
    {
        InitializeComponent();
        Opened += (_, _) => NameBox.Focus();
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (DataContext is DbConnectionEditViewModel vm) vm.Close = result => Close(result);
    }

    private async void OnBrowseClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not DbConnectionEditViewModel vm) return;
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = Loc.Instance.Plain("Db_File"),
            AllowMultiple = false,
        });
        if (files.Count > 0 && files[0].TryGetLocalPath() is { } path) vm.File = path;
    }
}
