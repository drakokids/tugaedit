using Avalonia.Controls;
using Avalonia.Interactivity;

namespace TugaEdit.App.Views;

/// <summary>Asks for one line of text; closes with the text, or null when cancelled.</summary>
public partial class InputWindow : Window
{
    public InputWindow() : this("", "", "") { }

    public InputWindow(string title, string prompt, string initial)
    {
        InitializeComponent();
        Title = title;
        PromptText.Text = prompt;
        Input.Text = initial;
        Opened += (_, _) =>
        {
            Input.Focus();
            Input.SelectAll();
        };
    }

    private void OnOkClick(object? sender, RoutedEventArgs e) => Close(Input.Text);
    private void OnCancelClick(object? sender, RoutedEventArgs e) => Close(null);
}
