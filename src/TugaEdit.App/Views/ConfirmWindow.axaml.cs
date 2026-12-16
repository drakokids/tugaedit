using Avalonia.Controls;
using Avalonia.Interactivity;

namespace TugaEdit.App.Views;

/// <summary>A question with Cancel / confirm; closes with true when confirmed.</summary>
public partial class ConfirmWindow : Window
{
    public ConfirmWindow() : this("", "", null) { }

    public ConfirmWindow(string title, string message, string? confirmText, bool showCancel = true)
    {
        InitializeComponent();
        CancelButton.IsVisible = showCancel;
        Title = title;
        MessageText.Text = message;
        if (!string.IsNullOrEmpty(confirmText)) ConfirmButton.Content = confirmText;
    }

    private void OnConfirmClick(object? sender, RoutedEventArgs e) => Close(true);
    private void OnCancelClick(object? sender, RoutedEventArgs e) => Close(false);
}
