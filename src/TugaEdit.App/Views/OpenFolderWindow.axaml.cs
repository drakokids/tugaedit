using Avalonia.Controls;
using Avalonia.Interactivity;
using TugaEdit.App.Localization;
using TugaEdit.App.Services;

namespace TugaEdit.App.Views;

/// <summary>Replace the current project or open one more — closes with an <see cref="OpenFolderChoice"/>.</summary>
public partial class OpenFolderWindow : Window
{
    public OpenFolderWindow() : this("", "") { }

    public OpenFolderWindow(string currentProject, string newFolder)
    {
        InitializeComponent();
        MessageText.Text = Loc.Instance.Format("OpenFolder_Message", newFolder, currentProject);
    }

    private void OnReplaceClick(object? sender, RoutedEventArgs e) => Close(OpenFolderChoice.Replace);
    private void OnNewProjectClick(object? sender, RoutedEventArgs e) => Close(OpenFolderChoice.NewProject);
    private void OnCancelClick(object? sender, RoutedEventArgs e) => Close(OpenFolderChoice.Cancel);
}
