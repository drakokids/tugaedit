using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using TugaEdit.App.Localization;
using TugaEdit.App.Services;
using TugaEdit.App.ViewModels;

namespace TugaEdit.App.Views;

/// <summary>
/// The web preview in full screen, to show it to someone (diagrams, a page). It follows the editor live,
/// like the side panel. Esc (also while the page has the keyboard) or the button closes it.
/// </summary>
public sealed class PresentationWindow : Window
{
    /// <summary>Navigating here (Esc inside the page) means "close"; the navigation itself is cancelled.</summary>
    public const string ExitPath = "/__tugaedit/exit-fullscreen";

    private readonly MainWindowViewModel _vm;
    private readonly NativeWebView _web = new();

    public PresentationWindow(MainWindowViewModel vm, Uri uri, bool dark)
    {
        _vm = vm;
        Title = Loc.Instance.Plain("WebPreview_Title");
        Background = new SolidColorBrush(Color.Parse(dark ? "#1E1E1E" : "#FFFFFF"));
        RequestedThemeVariant = dark ? Avalonia.Styling.ThemeVariant.Dark : Avalonia.Styling.ThemeVariant.Light;

        // A slim bar on top: the web view is a native view, nothing can be drawn over it.
        var exit = new Button
        {
            Content = Loc.Instance.Plain("WebPreview_ExitFullScreen"),
            Padding = new Thickness(10, 2),
            FontSize = 12,
            Background = Brushes.Transparent,
            HorizontalAlignment = HorizontalAlignment.Right,
        };
        exit.Click += (_, _) => Close();
        var bar = new Border
        {
            Padding = new Thickness(8, 2),
            Child = exit,
            Background = new SolidColorBrush(Color.Parse(dark ? "#252526" : "#F3F3F3")),
        };
        DockPanel.SetDock(bar, Dock.Top);
        Content = new DockPanel { Children = { bar, _web } };

        _web.NavigationStarted += (_, e) =>
        {
            if (e.Request?.AbsolutePath == ExitPath)
            {
                e.Cancel = true;
                Close();
            }
        };
        // Esc pressed inside the page never reaches Avalonia: the page asks to "navigate" to ExitPath.
        _web.NavigationCompleted += async (_, _) =>
        {
            try
            {
                await _web.InvokeScript(
                    "document.addEventListener('keydown', function (e) { if (e.key === 'Escape') location.href = '" + ExitPath + "'; });");
            }
            catch (Exception) { /* page without scripting: the button still works */ }
        };
        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) Close();
        };

        _vm.PropertyChanged += OnViewModelPropertyChanged;
        Opened += (_, _) =>
        {
            WindowState = WindowState.FullScreen;
            _web.Navigate(uri);
        };
        Closed += (_, _) => _vm.PropertyChanged -= OnViewModelPropertyChanged;
    }

    /// <summary>Keeps following the editor; a file without preview keeps the last page on screen.</summary>
    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainWindowViewModel.WebPreviewUri) && _vm.WebPreviewUri is { } uri)
            _web.Navigate(uri);
    }
}
