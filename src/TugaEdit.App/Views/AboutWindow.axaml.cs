using System.Reflection;
using Avalonia.Controls;
using Avalonia.Interactivity;
using TugaEdit.App.Localization;

namespace TugaEdit.App.Views;

public partial class AboutWindow : Window
{
    public AboutWindow()
    {
        InitializeComponent();
        var version = Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "0.0.0";
        VersionText.Text = Loc.Instance.Format("About_Version", version);
    }

    private void OnCloseClick(object? sender, RoutedEventArgs e) => Close();
}
