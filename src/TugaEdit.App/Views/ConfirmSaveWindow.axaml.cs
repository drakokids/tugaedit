using Avalonia.Controls;
using Avalonia.Interactivity;
using TugaEdit.App.Localization;
using TugaEdit.App.Services;

namespace TugaEdit.App.Views;

/// <summary>"Save changes to X?" — closes with a <see cref="SaveChoice"/> (null = closed by the user = Cancel).</summary>
public partial class ConfirmSaveWindow : Window
{
    public ConfirmSaveWindow() : this("") { }

    public ConfirmSaveWindow(string fileName)
    {
        InitializeComponent();
        MessageText.Text = Loc.Instance.Format("Confirm_SaveMessage", fileName);
    }

    private void OnSaveClick(object? sender, RoutedEventArgs e) => Close(SaveChoice.Save);
    private void OnDontSaveClick(object? sender, RoutedEventArgs e) => Close(SaveChoice.DontSave);
    private void OnCancelClick(object? sender, RoutedEventArgs e) => Close(SaveChoice.Cancel);
}
