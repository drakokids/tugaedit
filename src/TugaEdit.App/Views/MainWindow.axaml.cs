using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Styling;
using Avalonia.Threading;
using TugaEdit.App.ViewModels;
using TugaEdit.Core.Models;

namespace TugaEdit.App.Views;

public partial class MainWindow : Window
{
    private MainWindowViewModel? _vm;
    private GridLength _previewWidth = new(420);
    private GridLength _consoleHeight = new(260);

    public MainWindow()
    {
        InitializeComponent();
        ActualThemeVariantChanged += (_, _) => _vm?.OnActualThemeChanged(IsDark);

        // Picking a project / folder in the switcher closes it (the ✕ to close a project doesn't).
        // Click is raised *before* the button runs its Command: hiding right away would detach the
        // button and lose the command, so close once the click is done.
        ProjectsFlyoutContent.AddHandler(Button.ClickEvent, (_, e) =>
        {
            if (e.Source is Button button && button.Classes.Contains("go"))
                Dispatcher.UIThread.Post(() => ProjectsButton.Flyout?.Hide());
        });

        // File > Recent: the items are RecentFile objects.
        RecentMenu.AddHandler(MenuItem.ClickEvent, (_, e) =>
        {
            if (e.Source is MenuItem { DataContext: RecentFile recent } && _vm is { } vm)
                vm.OpenRecentCommand.Execute(recent);
        });
    }

    private bool IsDark => ActualThemeVariant == ThemeVariant.Dark;

    private bool _closeConfirmed;

    /// <summary>Asks about unsaved tabs before the window (and the app) closes.</summary>
    protected override async void OnClosing(WindowClosingEventArgs e)
    {
        base.OnClosing(e);
        if (_closeConfirmed || _vm is null || e.Cancel) return;

        e.Cancel = true;
        if (await _vm.ConfirmCloseAllAsync())
        {
            _closeConfirmed = true;
            Close();
        }
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (_vm is not null) _vm.PropertyChanged -= OnViewModelPropertyChanged;

        _vm = DataContext as MainWindowViewModel;
        if (_vm is null) return;

        _vm.PropertyChanged += OnViewModelPropertyChanged;
        RegisterShortcuts(_vm);
        UpdatePreviewPanel();
        UpdateConsolePanel();
        _vm.OnActualThemeChanged(IsDark);
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(MainWindowViewModel.ShowWebPreview):
                UpdatePreviewPanel();
                break;
            case nameof(MainWindowViewModel.ShowConsole):
                UpdateConsolePanel();
                break;
            case nameof(MainWindowViewModel.WebPreviewUri) when _vm?.WebPreviewUri is { } uri:
                WebView.Navigate(uri);
                break;
        }
    }

    /// <summary>Shows/hides the right-hand preview column, remembering its width.</summary>
    private void UpdatePreviewPanel()
    {
        var show = _vm?.ShowWebPreview ?? false;
        var column = MainGrid.ColumnDefinitions[4];
        if (!show && column.Width.Value > 0) _previewWidth = column.Width;

        column.Width = show ? _previewWidth : new GridLength(0);
        MainGrid.ColumnDefinitions[3].Width = new GridLength(show ? 4 : 0);
        PreviewPanel.IsVisible = show;
        PreviewSplitter.IsVisible = show;
    }

    /// <summary>Shows/hides the bottom console row, remembering its height.</summary>
    private void UpdateConsolePanel()
    {
        var show = _vm?.ShowConsole ?? false;
        var row = RootGrid.RowDefinitions[2];
        if (!show && row.Height.Value > 0) _consoleHeight = row.Height;

        row.Height = show ? _consoleHeight : new GridLength(0);
        RootGrid.RowDefinitions[1].Height = new GridLength(show ? 4 : 0);
        ConsoleView.IsVisible = show;
        ConsoleSplitter.IsVisible = show;
    }

    /// <summary>Ctrl on Windows/Linux, Cmd on macOS.</summary>
    private void RegisterShortcuts(MainWindowViewModel vm)
    {
        var mod = Application.Current?.PlatformSettings?.HotkeyConfiguration.CommandModifiers ?? KeyModifiers.Control;
        KeyBindings.Clear();

        void Bind(Key key, System.Windows.Input.ICommand command, MenuItem? menuItem, KeyModifiers extra = KeyModifiers.None)
        {
            var gesture = new KeyGesture(key, mod | extra);
            KeyBindings.Add(new KeyBinding { Gesture = gesture, Command = command });
            if (menuItem is not null) menuItem.InputGesture = gesture;
        }

        Bind(Key.N, vm.NewFileCommand, NewMenuItem);
        Bind(Key.O, vm.OpenFileCommand, OpenMenuItem);
        Bind(Key.S, vm.SaveCommand, SaveMenuItem);
        Bind(Key.S, vm.SaveAsCommand, SaveAsMenuItem, KeyModifiers.Shift);
        Bind(Key.W, vm.CloseTabCommand, CloseMenuItem);
        Bind(Key.OemComma, vm.OpenSettingsCommand, SettingsMenuItem);

        Bind(Key.V, vm.ToggleWebPreviewCommand, WebPreviewMenuItem, KeyModifiers.Shift);

        // Console: Ctrl+` on every platform (same as VS Code; Cmd+` switches windows on macOS).
        var toggleConsole = new KeyGesture(Key.OemTilde, KeyModifiers.Control);
        KeyBindings.Add(new KeyBinding { Gesture = toggleConsole, Command = vm.ToggleConsoleCommand });
        ConsoleMenuItem.InputGesture = toggleConsole;
        var newConsole = new KeyGesture(Key.OemTilde, KeyModifiers.Control | KeyModifiers.Shift);
        KeyBindings.Add(new KeyBinding { Gesture = newConsole, Command = vm.NewConsoleCommand });
        NewConsoleMenuItem.InputGesture = newConsole;
    }

    /// <summary>Double click in the explorer: open for editing (or in the external app).</summary>
    private async void OnExplorerDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (sender is TreeView { SelectedItem: FileNodeViewModel { IsDirectory: false } node } && _vm is { } vm)
            await vm.OpenPathAsync(node.FullPath);
    }

    private async void OnRecentDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (sender is ListBox { SelectedItem: RecentFile recent } && _vm is { } vm)
            await vm.OpenRecentCommand.ExecuteAsync(recent);
    }

    /// <summary>Double click on a preview tab's header keeps it open for editing.</summary>
    private void OnTabHeaderDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (sender is Control { DataContext: TabViewModel { IsPreview: true } tab })
            _vm?.EditPreviewCommand.Execute(tab);
    }

    private void OnExitClick(object? sender, RoutedEventArgs e)
    {
        if (Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
            desktop.Shutdown();
    }
}
