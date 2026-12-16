using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Styling;
using AvaloniaEdit.Editing;
using AvaloniaEdit.Search;
using Microsoft.Extensions.DependencyInjection;
using TugaEdit.App.Services;
using TugaEdit.App.ViewModels;
using TugaEdit.Core.Text;

namespace TugaEdit.App.Views;

/// <summary>
/// Code editor for one tab. Colors, font and indentation come from the config files
/// (themes/*.json, languages.json, syntax/*.xshd) via <see cref="EditorConfigService"/>.
/// The footer shows statistics and the file's format (indentation, encoding, line ending, read-only).
/// </summary>
public partial class EditorView : UserControl, IEditorActions
{
    private readonly EditorConfigService _config = App.Services.GetRequiredService<EditorConfigService>();
    private readonly EditorActions _actions;
    private EditorTabViewModel? _tab;
    private bool _convertingSelection;

    public EditorView()
    {
        InitializeComponent();
        Editor.Options.HighlightCurrentLine = true;
        ActualThemeVariantChanged += (_, _) => ApplyStyle();

        var search = SearchPanel.Install(Editor);
        _actions = new EditorActions(Editor, search, () => _tab);

        Editor.TextArea.Caret.PositionChanged += (_, _) => UpdateCaret();
        Editor.TextArea.SelectionChanged += (_, _) => { ToColumnSelection(); UpdateCaret(); };

        // Compare view: colored lines on both sides, the left side follows the right one's scrolling.
        Editor.TextArea.TextView.BackgroundRenderers.Add(new DiffLineRenderer(
            () => _tab is { IsDiffMode: true } t ? t.DiffBlocks.Select(b => (b.NewStart, b.NewCount)) : [],
            new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.Parse("#332EA043")),
            new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.Parse("#D73A49"))));
        BaseEditor.TextArea.TextView.BackgroundRenderers.Add(new DiffLineRenderer(
            () => _tab is { IsDiffMode: true } t ? t.DiffBlocks.Select(b => (b.OldStart, b.OldCount)) : [],
            new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.Parse("#33D73A49")),
            new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.Parse("#2EA043"))));
        Editor.TextArea.TextView.ScrollOffsetChanged += (_, _) => SyncBaseScroll();

        // Language servers: problems underlined, hover tooltips, Ctrl/Cmd+click goes to the definition.
        Editor.TextArea.TextView.BackgroundRenderers.Add(new DiagnosticRenderer(() => _tab?.Diagnostics ?? []));
        Editor.PointerHover += OnEditorPointerHover;
        Editor.PointerHoverStopped += (_, _) => CloseHover();
        Editor.TextArea.AddHandler(PointerPressedEvent, OnTextAreaPointerPressed, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        Editor.TextArea.AddHandler(KeyDownEvent, (_, _) => CloseHover(), Avalonia.Interactivity.RoutingStrategies.Tunnel);
        BaseEditor.Options.HighlightCurrentLine = false;

        foreach (var encoding in TextEncoding.All)
        {
            SaveWithEncodingMenu.Items.Add(EncodingItem(encoding, reopen: false));
            ReopenWithEncodingMenu.Items.Add(EncodingItem(encoding, reopen: true));
        }
    }

    private MenuItem EncodingItem(TextEncoding encoding, bool reopen)
    {
        var item = new MenuItem { Header = encoding.Name };
        item.Click += async (_, _) =>
        {
            if (Window is not { } vm || _tab is null) return;
            if (reopen) await vm.ReopenWithEncodingAsync(_tab, encoding);
            else vm.SaveWithEncoding(_tab, encoding);
        };
        return item;
    }

    private MainWindowViewModel? Window => TopLevel.GetTopLevel(this)?.DataContext as MainWindowViewModel;

    // ---- language servers

    private int _hoverVersion;

    private async void OnEditorPointerHover(object? sender, Avalonia.Input.PointerEventArgs e)
    {
        if (_tab is not { } tab || Window is not { } vm) return;
        if (Editor.GetPositionFromPoint(e.GetPosition(Editor)) is not { } position) return;
        var offset = Editor.Document.GetOffset(position.Location);
        var version = ++_hoverVersion;
        var text = await vm.HoverTextAsync(tab, offset);
        if (version != _hoverVersion || text is null) return; // moved on meanwhile
        ToolTip.SetTip(Editor, new TextBlock
        {
            Text = text.Length > 4000 ? text[..4000] + "…" : text,
            TextWrapping = Avalonia.Media.TextWrapping.Wrap,
            MaxWidth = 640,
        });
        ToolTip.SetPlacement(Editor, PlacementMode.Pointer);
        ToolTip.SetIsOpen(Editor, true);
    }

    private void CloseHover()
    {
        _hoverVersion++;
        if (ToolTip.GetIsOpen(Editor)) ToolTip.SetIsOpen(Editor, false);
        ToolTip.SetTip(Editor, null);
    }

    /// <summary>Ctrl+click (Cmd+click on macOS): go to the definition of what was clicked.</summary>
    private void OnTextAreaPointerPressed(object? sender, Avalonia.Input.PointerPressedEventArgs e)
    {
        var modifier = OperatingSystem.IsMacOS() ? Avalonia.Input.KeyModifiers.Meta : Avalonia.Input.KeyModifiers.Control;
        if (e.KeyModifiers != modifier || !e.GetCurrentPoint(Editor).Properties.IsLeftButtonPressed || Window is not { } vm) return;
        if (Editor.GetPositionFromPoint(e.GetPosition(Editor)) is not { } position) return;
        e.Handled = true;
        CloseHover();
        Editor.TextArea.Caret.Position = position;
        _ = vm.GoToDefinitionAsync(Editor.Document.GetOffset(position.Location));
    }

    /// <summary>Right click: the code entries only when the file has a language server (they go to the window's commands).</summary>
    private void OnEditorMenuOpening(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        CloseHover();
        var vm = Window;
        var code = vm is not null && _tab is not null && vm.HasCodeServer(_tab);
        foreach (var item in new Control[] { MenuGoToDefinition, MenuFindReferences, MenuQuickFix, MenuFormat, MenuCodeSeparator })
            item.IsVisible = code;
        if (vm is null) return;
        MenuGoToDefinition.Command = vm.GoToDefinitionCommand;
        MenuFindReferences.Command = vm.FindReferencesCommand;
        MenuQuickFix.Command = vm.QuickFixCommand;
        MenuFormat.Command = vm.FormatDocumentCommand;
    }

    private void OnEditorMenuClick(object? sender, RoutedEventArgs e)
    {
        if (sender is MenuItem { Tag: string tag } && Enum.TryParse<EditAction>(tag, out var action)) Execute(action);
    }

    /// <summary>Opens a menu just under the caret (quick fixes).</summary>
    public void ShowMenuAtCaret(ContextMenu menu)
    {
        var textView = Editor.TextArea.TextView;
        var caret = Editor.TextArea.Caret.CalculateCaretRectangle();
        var point = new Point(caret.Left - textView.ScrollOffset.X, caret.Bottom - textView.ScrollOffset.Y);
        menu.PlacementTarget = textView;
        menu.Placement = PlacementMode.AnchorAndGravity;
        menu.PlacementAnchor = Avalonia.Controls.Primitives.PopupPositioning.PopupAnchor.TopLeft;
        menu.PlacementGravity = Avalonia.Controls.Primitives.PopupPositioning.PopupGravity.BottomRight;
        menu.PlacementRect = new Rect(point, new Size(1, 1));
        menu.Open(textView);
    }

    // ---- IEditorActions (Edit menu)

    public void Execute(EditAction action) => _actions.Execute(action);

    public void GoTo(int line, int column) => _actions.GoTo(line, column);

    public string SelectedText => Editor.TextArea.Selection.GetText();

    // ---- lifetime

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _config.Reloaded += OnConfigReloaded;
        if (_tab is not null) _tab.View = this;
        ApplyPendingCaret();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _config.Reloaded -= OnConfigReloaded;
        if (_tab is not null && ReferenceEquals(_tab.View, this)) _tab.View = null;
        base.OnDetachedFromVisualTree(e);
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (_tab is not null)
        {
            _tab.PropertyChanged -= OnTabPropertyChanged;
            if (ReferenceEquals(_tab.View, this)) _tab.View = null;
        }

        _tab = DataContext as EditorTabViewModel;
        if (_tab is null) return;

        _tab.PropertyChanged += OnTabPropertyChanged;
        Editor.Document = _tab.Document;
        ApplyDiffMode();
        if (VisualRoot is not null) _tab.View = this;
        ApplyStyle();
        UpdateCaret();
        ApplyPendingCaret();
    }

    private void ApplyPendingCaret()
    {
        if (_tab?.PendingCaret is not { } caret || VisualRoot is null) return;
        _tab.PendingCaret = null;
        // After layout, so scrolling to the line works on a freshly shown editor.
        Avalonia.Threading.Dispatcher.UIThread.Post(() => GoTo(caret.Line, caret.Column), Avalonia.Threading.DispatcherPriority.Loaded);
    }

    private void OnConfigReloaded(object? sender, EventArgs e) => ApplyStyle();

    private void OnTabPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            // Save As can change the extension (and so the language); Edit makes it writable.
            case nameof(TabViewModel.FilePath):
                ApplyStyle();
                break;
            case nameof(EditorTabViewModel.Diagnostics):
                Editor.TextArea.TextView.InvalidateLayer(AvaloniaEdit.Rendering.KnownLayer.Selection);
                break;
            case nameof(TabViewModel.IsPreview):
            case nameof(EditorTabViewModel.IsReadOnly):
                Editor.IsReadOnly = !_tab!.IsEditable;
                break;
            case nameof(EditorTabViewModel.EffectiveUseTabs):
            case nameof(EditorTabViewModel.EffectiveIndentSize):
                ApplyIndentation();
                break;
            case nameof(EditorTabViewModel.IsColumnMode):
                ToColumnSelection();
                break;
            case nameof(EditorTabViewModel.IsDiffMode):
            case nameof(EditorTabViewModel.DiffBase):
                ApplyDiffMode();
                break;
            case nameof(EditorTabViewModel.DiffBlocks):
                Editor.TextArea.TextView.InvalidateLayer(AvaloniaEdit.Rendering.KnownLayer.Background);
                BaseEditor.TextArea.TextView.InvalidateLayer(AvaloniaEdit.Rendering.KnownLayer.Background);
                break;
        }
    }

    private void ApplyStyle()
    {
        if (_tab is null) return;

        var style = _config.GetStyle(_tab.FilePath, ActualThemeVariant == ThemeVariant.Dark);
        _tab.SetLanguageIndent(!style.UseSpaces, style.TabSize);

        Editor.SyntaxHighlighting = style.Highlighting;
        Editor.FontFamily = style.FontFamily;
        Editor.FontSize = style.FontSize;
        Editor.Background = style.Background;
        Editor.Foreground = style.Foreground;
        Editor.LineNumbersForeground = style.LineNumbers;
        Editor.WordWrap = style.WordWrap;
        ApplyIndentation();
        Editor.TextArea.TextView.CurrentLineBackground = style.CurrentLine;
        Editor.TextArea.SelectionBrush = style.Selection;
        BaseEditor.SyntaxHighlighting = style.Highlighting;
        BaseEditor.FontFamily = style.FontFamily;
        BaseEditor.FontSize = style.FontSize;
        BaseEditor.Background = style.Background;
        BaseEditor.Foreground = style.Foreground;
        BaseEditor.LineNumbersForeground = style.LineNumbers;
        BaseEditor.TextArea.SelectionBrush = style.Selection;
        Editor.IsReadOnly = !_tab.IsEditable;
        _actions.LineComment = style.LineComment;
        _actions.BlockComment = style.BlockComment;
    }

    private void ApplyIndentation()
    {
        if (_tab is null) return;
        Editor.Options.IndentationSize = _tab.EffectiveIndentSize;
        Editor.Options.ConvertTabsToSpaces = !_tab.EffectiveUseTabs;
    }

    private void UpdateCaret()
    {
        if (_tab is null) return;
        var caret = Editor.TextArea.Caret;
        _tab.CaretLine = caret.Line;
        _tab.CaretColumn = caret.Column;
        _tab.SelectionLength = Editor.TextArea.Selection.Length;
        _tab.SelectionStart = Editor.TextArea.Selection.IsEmpty ? Editor.CaretOffset : Editor.SelectionStart;
    }

    /// <summary>Column mode: any multi-line selection becomes a rectangle (typing edits every line).</summary>
    private void ToColumnSelection()
    {
        if (_convertingSelection || _tab is not { IsColumnMode: true }) return;
        var area = Editor.TextArea;
        if (area.Selection is RectangleSelection || area.Selection.IsEmpty || area.Selection.IsMultiline is false) return;
        _convertingSelection = true;
        try
        {
            area.Selection = new RectangleSelection(area, area.Selection.StartPosition, area.Selection.EndPosition);
        }
        finally
        {
            _convertingSelection = false;
        }
    }

    // ---- compare view (git)

    /// <summary>Where the text / tree area is, in <paramref name="target"/>'s coordinates (for the preview-only mode).</summary>
    public Rect? ContentBoundsIn(Visual target)
    {
        // The text may be hidden (not laid out): measure from the footer and the content row's height.
        if (Footer.TranslatePoint(new Point(0, 0), target) is not { } footer) return null;
        var height = LayoutGrid.RowDefinitions[2].ActualHeight;
        return new Rect(footer.X, footer.Y - height, Footer.Bounds.Width, height);
    }

    private void ApplyDiffMode()
    {
        var on = _tab?.IsDiffMode == true;
        var columns = EditorsGrid.ColumnDefinitions;
        columns[0].Width = on ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
        columns[1].Width = new GridLength(on ? 4 : 0);
        BaseEditor.IsVisible = on;
        DiffSplitter.IsVisible = on;
        if (!on || _tab is null) return;
        if (BaseEditor.Document?.Text != _tab.DiffBase) BaseEditor.Document = new AvaloniaEdit.Document.TextDocument(_tab.DiffBase);
        Avalonia.Threading.Dispatcher.UIThread.Post(SyncBaseScroll, Avalonia.Threading.DispatcherPriority.Loaded);
    }

    /// <summary>Scrolls the left side to the line matching the right side's first visible line.</summary>
    private void SyncBaseScroll()
    {
        if (_tab is not { IsDiffMode: true } tab || BaseEditor.Document is null) return;
        var view = Editor.TextArea.TextView;
        var offset = view.ScrollOffset;
        var line = view.GetDocumentLineByVisualTop(offset.Y);
        if (line is null) return;
        var within = offset.Y - view.GetVisualTopByDocumentLine(line.LineNumber);
        var target = Math.Clamp(tab.MapToBase(line.LineNumber), 1, Math.Max(1, BaseEditor.Document.LineCount));
        var baseView = BaseEditor.TextArea.TextView;
        BaseEditor.ScrollToVerticalOffset(baseView.GetVisualTopByDocumentLine(target) + within);
        BaseEditor.ScrollToHorizontalOffset(offset.X);
    }

    private void OnPrevChangeClick(object? sender, RoutedEventArgs e) => JumpToChange(forward: false);

    private void OnNextChangeClick(object? sender, RoutedEventArgs e) => JumpToChange(forward: true);

    private void JumpToChange(bool forward)
    {
        if (_tab?.NextChange(Editor.TextArea.Caret.Line, forward) is not { } line) return;
        GoTo(line, 1);
        Editor.TextArea.Focus();
    }

    // ---- footer

    private void OnIndentClick(object? sender, RoutedEventArgs e)
    {
        if (_tab is null || sender is not MenuItem { Tag: string tag }) return;
        if (tag == "t") _tab.ChangeIndentation(useTabs: true, _tab.EffectiveIndentSize);
        else _tab.ChangeIndentation(useTabs: false, int.Parse(tag[1..]));
        Editor.TextArea.Focus();
    }

    private void OnLineEndingClick(object? sender, RoutedEventArgs e)
    {
        if (_tab is null || sender is not MenuItem { Tag: string tag }) return;
        _tab.ConvertLineEndings(Enum.Parse<LineEnding>(tag));
        Editor.TextArea.Focus();
    }

    private void OnReadOnlyClick(object? sender, RoutedEventArgs e)
    {
        if (_tab is not null) Window?.ToggleReadOnly(_tab);
        // The button follows the tab (OneWay), not its own click.
        ReadOnlyButton.IsChecked = _tab?.IsReadOnly;
    }
}
