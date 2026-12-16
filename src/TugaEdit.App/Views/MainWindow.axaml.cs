using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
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
        if (_vm is not null)
        {
            _vm.PropertyChanged -= OnViewModelPropertyChanged;
            _vm.MakeTargetsChanged -= OnMakeTargetsChanged;
            _vm.QuickFixesReady -= OnQuickFixesReady;
        }

        _vm = DataContext as MainWindowViewModel;
        if (_vm is null) return;

        _vm.PropertyChanged += OnViewModelPropertyChanged;
        _vm.MakeTargetsChanged += OnMakeTargetsChanged;
        _vm.QuickFixesReady += OnQuickFixesReady;
        Activated -= OnWindowActivated;
        Activated += OnWindowActivated;
        RegisterShortcuts(_vm);
        RebuildRunMenus();
        UpdatePreviewPanel();
        UpdateConsolePanel();
        _vm.OnActualThemeChanged(IsDark);
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(MainWindowViewModel.IsPreviewPanelVisible):
            case nameof(MainWindowViewModel.IsPreviewOnly):
                UpdatePreviewPanel();
                break;
            case nameof(MainWindowViewModel.ShowConsole):
            case nameof(MainWindowViewModel.ShowProblems):
                UpdateConsolePanel();
                break;
            case nameof(MainWindowViewModel.ActiveRunProfile):
                UpdateProfileChecks();
                break;
            case nameof(MainWindowViewModel.WebPreviewUri) when _vm?.WebPreviewUri is { } uri:
                WebView.Navigate(uri);
                break;
        }
    }

    /// <summary>Shows/hides the right-hand preview column, remembering its width.</summary>
    private void UpdatePreviewPanel()
    {
        var show = _vm?.IsPreviewPanelVisible ?? false;
        var only = show && (_vm?.IsPreviewOnly ?? false);
        var column = MainGrid.ColumnDefinitions[4];
        if ((!show || only) && column.Width.Value > 0 && Grid.GetColumn(PreviewPanel) == 4) _previewWidth = column.Width;

        var side = show && !only;
        column.Width = side ? _previewWidth : new GridLength(0);
        MainGrid.ColumnDefinitions[3].Width = new GridLength(side ? 4 : 0);
        PreviewSplitter.IsVisible = side;
        PreviewPanel.IsVisible = show;

        // Preview only: the panel takes the editor's place, under the tab strip and the mode bar.
        Grid.SetColumn(PreviewPanel, only ? 2 : 4);
        Grid.SetColumnSpan(PreviewPanel, only ? 3 : 1);
        PreviewPanel.Margin = default;
        if (only) Dispatcher.UIThread.Post(PlacePreviewOverEditor, DispatcherPriority.Loaded);
    }

    /// <summary>Lines the panel up with the active editor's content area (after layout).</summary>
    private void PlacePreviewOverEditor()
    {
        if (_vm?.IsPreviewOnly != true) return;
        var editor = this.GetVisualDescendants().OfType<EditorView>().FirstOrDefault(v => v.IsEffectivelyVisible);
        if (editor?.ContentBoundsIn(MainGrid) is not { } area) return;
        PreviewPanel.Margin = new Thickness(0, area.Top, 0, Math.Max(0, MainGrid.Bounds.Height - area.Bottom));
    }

    /// <summary>Shows/hides the bottom console row, remembering its height.</summary>
    private void UpdateConsolePanel()
    {
        // One row for both: Problems / References over the console when shown.
        var problems = _vm?.ShowProblems ?? false;
        var console = _vm?.ShowConsole ?? false;
        var show = problems || console;
        var row = RootGrid.RowDefinitions[2];
        if (!show && row.Height.Value > 0) _consoleHeight = row.Height;

        row.Height = show ? _consoleHeight : new GridLength(0);
        RootGrid.RowDefinitions[1].Height = new GridLength(show ? 4 : 0);
        ConsoleView.IsVisible = console && !problems;
        ProblemsView.IsVisible = problems;
        ConsoleSplitter.IsVisible = show;
    }

    /// <summary>Quick fixes at the caret: a menu over the editor; choosing one applies it.</summary>
    private void OnQuickFixesReady(IReadOnlyList<CodeActionItem> actions)
    {
        if (_vm is not { } vm) return;
        var editor = this.GetVisualDescendants().OfType<EditorView>().FirstOrDefault(v => v.IsEffectivelyVisible);
        var menu = new ContextMenu
        {
            ItemsSource = actions.Select(action =>
            {
                var item = new MenuItem { Header = action.Title, IsEnabled = action.IsEnabled };
                item.Click += (_, _) => _ = vm.ApplyCodeActionAsync(action);
                return item;
            }).ToList(),
        };
        if (editor is not null) editor.ShowMenuAtCaret(menu);
        else menu.Open(this);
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

        Bind(Key.F, vm.FindInFilesCommand, FindInFilesMenuItem, KeyModifiers.Shift);
        // Ctrl+G everywhere (on macOS Cmd+G is "find next").
        var goToLine = new KeyGesture(Key.G, KeyModifiers.Control);
        KeyBindings.Add(new KeyBinding { Gesture = goToLine, Command = vm.GoToLineCommand });
        GoToLineMenuItem.InputGesture = goToLine;

        RegisterEditShortcuts(vm, mod);

        // Run / Build / Stop (F5 / Mod+Shift+B / Shift+F5, as in most IDEs).
        void BindKey(KeyGesture gesture, System.Windows.Input.ICommand command, MenuItem item)
        {
            KeyBindings.Add(new KeyBinding { Gesture = gesture, Command = command });
            item.InputGesture = gesture;
        }
        // Code (language servers)
        BindKey(new KeyGesture(Key.F12), vm.GoToDefinitionCommand, GoToDefinitionMenuItem);
        BindKey(new KeyGesture(Key.F12, KeyModifiers.Shift), vm.FindReferencesCommand, FindReferencesMenuItem);
        BindKey(OperatingSystem.IsMacOS() ? new KeyGesture(Key.OemMinus, KeyModifiers.Control) : new KeyGesture(Key.Left, KeyModifiers.Alt),
            vm.NavigateBackCommand, NavigateBackMenuItem);
        BindKey(OperatingSystem.IsMacOS() ? new KeyGesture(Key.OemMinus, KeyModifiers.Control | KeyModifiers.Shift) : new KeyGesture(Key.Right, KeyModifiers.Alt),
            vm.NavigateForwardCommand, NavigateForwardMenuItem);
        BindKey(new KeyGesture(Key.OemPeriod, mod), vm.QuickFixCommand, QuickFixMenuItem);
        BindKey(new KeyGesture(Key.F, KeyModifiers.Shift | KeyModifiers.Alt), vm.FormatDocumentCommand, FormatDocumentMenuItem);
        BindKey(new KeyGesture(Key.F8), vm.NextProblemCommand, NextProblemMenuItem);
        BindKey(new KeyGesture(Key.F8, KeyModifiers.Shift), vm.PreviousProblemCommand, PreviousProblemMenuItem);
        BindKey(new KeyGesture(Key.M, mod | KeyModifiers.Shift), vm.ToggleProblemsCommand, ProblemsMenuItem);

        BindKey(new KeyGesture(Key.F5), vm.RunCommand, RunMenuItem);
        BindKey(new KeyGesture(Key.B, mod | KeyModifiers.Shift), vm.BuildCommand, BuildMenuItem);
        BindKey(new KeyGesture(Key.F5, KeyModifiers.Shift), vm.StopCommand, StopMenuItem);
    }

    // ---- Run > Profile and the Make menu (built from the active project's profiles and Makefile targets)

    private void OnMakeTargetsChanged(object? sender, EventArgs e) => RebuildRunMenus();

    private void OnWindowActivated(object? sender, EventArgs e) => _vm?.OnWindowActivated();

    /// <summary>Double click on a Docs link: preview a URL, show a folder in the explorer.</summary>
    private void OnDocLinkDoubleTapped(object? sender, Avalonia.Input.TappedEventArgs e)
    {
        if (sender is Control { DataContext: DocLinkViewModel link }) _ = _vm?.ActivateLinkCommand.ExecuteAsync(link);
    }

    /// <summary>Double click: a table/view shows its first rows, a connection opens a new query.</summary>
    private void OnDbTreeDoubleTapped(object? sender, Avalonia.Input.TappedEventArgs e)
    {
        if (_vm is null || (e.Source as Control)?.DataContext is not DbNodeViewModel node) return;
        if (node.IsTableOrView) _ = _vm.OpenDbTableCommand.ExecuteAsync(node);
        else if (node.IsConnection) _vm.NewDbQueryCommand.Execute(node);
    }

    /// <summary>A single click on a request opens it (or goes to its tab).</summary>
    private void OnApiTreeSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_vm is null || sender is not TreeView tree || tree.SelectedItem is not ApiNodeViewModel { IsRequest: true } node) return;
        _vm.OpenApiRequestCommand.Execute(node);
        tree.SelectedItem = null;
    }

    private void RebuildRunMenus()
    {
        if (_vm is not { } vm) return;

        ProfilesMenu.Items.Clear();
        foreach (var profile in vm.RunProfiles)
        {
            var item = new MenuItem
            {
                Header = new TextBlock { Text = profile.Name },   // TextBlock: "_" in names is not an access key
                ToggleType = MenuItemToggleType.Radio,
                GroupName = "runProfile",
                IsChecked = ReferenceEquals(profile, vm.ActiveRunProfile),
            };
            item.Click += (_, _) => vm.ActiveRunProfile = profile;
            ProfilesMenu.Items.Add(item);
        }

        MakeMenu.Items.Clear();
        var byFile = vm.MakeTargets.GroupBy(t => t.File).ToList();
        foreach (var file in byFile)
        {
            var parent = MakeMenu.Items;
            if (byFile.Count > 1)
            {
                var fileItem = new MenuItem { Header = new TextBlock { Text = Path.GetFileName(file.Key) } };
                MakeMenu.Items.Add(fileItem);
                parent = fileItem.Items;
            }
            var groups = Core.Projects.MakefileParser.Group(file.ToList(), out var single);
            foreach (var group in groups)
            {
                var groupItem = new MenuItem { Header = new TextBlock { Text = group.Title } };
                foreach (var target in group.Targets) groupItem.Items.Add(MakeItem(vm, target));
                parent.Add(groupItem);
            }
            if (groups.Count > 0 && single.Count > 0) parent.Add(new Separator());
            foreach (var target in single) parent.Add(MakeItem(vm, target));
        }
    }

    private static MenuItem MakeItem(MainWindowViewModel vm, Core.Projects.MakeTarget target)
    {
        var header = new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, Spacing = 12 };
        header.Children.Add(new TextBlock { Text = target.Name });
        if (target.Description is { } description)
            header.Children.Add(new TextBlock { Text = description, Opacity = 0.6 });
        return new MenuItem { Header = header, Command = vm.RunMakeTargetCommand, CommandParameter = target };
    }

    private void UpdateProfileChecks()
    {
        if (_vm is not { } vm) return;
        for (var i = 0; i < ProfilesMenu.Items.Count && i < vm.RunProfiles.Count; i++)
            if (ProfilesMenu.Items[i] is MenuItem item) item.IsChecked = ReferenceEquals(vm.RunProfiles[i], vm.ActiveRunProfile);
    }

    /// <summary>
    /// Edit menu shortcuts. Those the editor already handles itself (undo, copy, Tab…) are only shown in
    /// the menu; binding them on the window too would run them twice.
    /// </summary>
    private void RegisterEditShortcuts(MainWindowViewModel vm, KeyModifiers mod)
    {
        var mac = OperatingSystem.IsMacOS();
        var gestures = new Dictionary<EditAction, (KeyGesture Gesture, bool Bind)>
        {
            [EditAction.Undo] = (new KeyGesture(Key.Z, mod), false),
            [EditAction.Redo] = (mac ? new KeyGesture(Key.Z, mod | KeyModifiers.Shift) : new KeyGesture(Key.Y, mod), false),
            [EditAction.Cut] = (new KeyGesture(Key.X, mod), false),
            [EditAction.Copy] = (new KeyGesture(Key.C, mod), false),
            [EditAction.Paste] = (new KeyGesture(Key.V, mod), false),
            [EditAction.SelectAll] = (new KeyGesture(Key.A, mod), false),
            [EditAction.Indent] = (new KeyGesture(Key.Tab), false),
            [EditAction.Outdent] = (new KeyGesture(Key.Tab, KeyModifiers.Shift), false),
            [EditAction.Find] = (new KeyGesture(Key.F, mod), true),
            // Cmd+H hides the app on macOS.
            [EditAction.Replace] = (mac ? new KeyGesture(Key.F, mod | KeyModifiers.Alt) : new KeyGesture(Key.H, mod), true),
            [EditAction.FindNext] = (new KeyGesture(Key.F3), true),
            [EditAction.FindPrevious] = (new KeyGesture(Key.F3, KeyModifiers.Shift), true),
            [EditAction.ToggleColumnMode] = (new KeyGesture(Key.C, KeyModifiers.Alt | KeyModifiers.Shift), true),
            [EditAction.DuplicateLine] = (new KeyGesture(Key.D, mod | KeyModifiers.Shift), true),
            [EditAction.DeleteLine] = (new KeyGesture(Key.K, mod | KeyModifiers.Shift), true),
            [EditAction.MoveLinesUp] = (new KeyGesture(Key.Up, KeyModifiers.Alt), true),
            [EditAction.MoveLinesDown] = (new KeyGesture(Key.Down, KeyModifiers.Alt), true),
            [EditAction.JoinLines] = (new KeyGesture(Key.J, mod), true),
            [EditAction.UpperCase] = (new KeyGesture(Key.U, mod | KeyModifiers.Shift), true),
            [EditAction.ToggleComment] = (new KeyGesture(Key.Oem2, mod), true),
        };

        foreach (var item in EditMenu.GetLogicalDescendants().OfType<MenuItem>())
        {
            if (item.CommandParameter is not string name || !Enum.TryParse<EditAction>(name, out var action)) continue;
            if (!gestures.TryGetValue(action, out var entry)) continue;
            item.InputGesture = entry.Gesture;
            if (entry.Bind)
                KeyBindings.Add(new KeyBinding { Gesture = entry.Gesture, Command = vm.EditActionCommand, CommandParameter = name });
        }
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

    /// <summary>The preview in full screen (to show it to someone); follows the editor live.</summary>
    private void OnFullScreenPreviewClick(object? sender, RoutedEventArgs e)
    {
        if (_vm?.WebPreviewUri is not { } uri) return;
        Presentation?.Close();
        Presentation = new PresentationWindow(_vm, uri, IsDark);
        Presentation.Closed += (_, _) => Presentation = null;
        Presentation.Show();
    }

    /// <summary>The full-screen preview while it is open.</summary>
    internal PresentationWindow? Presentation { get; private set; }

    private void OnExitClick(object? sender, RoutedEventArgs e)
    {
        if (Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
            desktop.Shutdown();
    }
}
