using Avalonia.Controls;
using Avalonia.Interactivity;
using TugaEdit.App.Services;

namespace TugaEdit.App.Views;

/// <summary>Asks for a database password; closes with it (and whether to remember it), or null when cancelled.</summary>
public partial class PasswordWindow : Window
{
    public PasswordWindow() : this("", "") { }

    public PasswordWindow(string title, string prompt)
    {
        InitializeComponent();
        Title = title;
        PromptText.Text = prompt;
        Opened += (_, _) => Input.Focus();
    }

    private void OnOkClick(object? sender, RoutedEventArgs e) =>
        Close(new PasswordAnswer(Input.Text ?? "", RememberBox.IsChecked == true));

    private void OnCancelClick(object? sender, RoutedEventArgs e) => Close(null);
}
