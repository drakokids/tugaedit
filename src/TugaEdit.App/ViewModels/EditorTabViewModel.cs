using AvaloniaEdit.Document;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using TugaEdit.App.Services;
using TugaEdit.Core.Structured;
using TugaEdit.App.Localization;
using TugaEdit.Core.Text;

namespace TugaEdit.App.ViewModels;

/// <summary>
/// A text file in the code editor. In preview mode it is read-only until "Edit" is pressed.
/// Keeps what the file was stored with (encoding, line ending, indentation) so saving writes it back
/// the same way; all of them can be changed from the editor's footer.
/// </summary>
public sealed partial class EditorTabViewModel : TabViewModel
{
    private static int _untitledCounter;
    private readonly int _untitledNumber;
    private readonly DispatcherTimer _statsTimer;

    public EditorTabViewModel(string? filePath = null, string content = "", bool isPreview = false,
        TextEncoding? encoding = null, bool isReadOnly = false)
        : base(filePath, isPreview)
    {
        if (filePath is null) _untitledNumber = Interlocked.Increment(ref _untitledCounter);
        Document = new TextDocument(content);
        _encoding = encoding ?? TextEncoding.Utf8;
        _lineEnding = TextCodec.DetectLineEnding(content) ?? TextCodec.PlatformDefault;
        if (TextCodec.DetectIndentation(content) is { } indent)
        {
            _indentUseTabs = indent.UseTabs;
            _indentSize = indent.Size;
        }
        _isReadOnly = isReadOnly;
        PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(IsPreview)) OnPropertyChanged(nameof(IsEditable));
            if (e.PropertyName is nameof(IsPreview) or nameof(IsReadOnly)) Tree?.NotifyEditable();
            if (e.PropertyName == nameof(FilePath)) NotifyViewModes(); // Save As can change the type
        };

        // Footer statistics: recounted shortly after typing stops (a 10 MB file takes a few ms).
        _statsTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        _statsTimer.Tick += (_, _) => { _statsTimer.Stop(); UpdateStats(); };
        UpdateStats();

        Document.TextChanged += (_, _) =>
        {
            IsDirty = true;
            _statsTimer.Stop();
            _statsTimer.Start();
            ContentChanged?.Invoke(this, EventArgs.Empty);
            ScheduleDiff();
            Tree?.OnTextChanged();
        };
    }

    // ---- view modes: Text, GUI (tree), Preview and the combinations

    private bool _viewModeSet;

    /// <summary>What the tab shows. GUI needs JSON/YAML/XML, Preview a file the preview panel can show.</summary>
    [ObservableProperty]
    private EditorViewMode _viewMode;

    partial void OnViewModeChanged(EditorViewMode value)
    {
        _viewModeSet = true;
        NotifyViewModes();
    }

    /// <summary>The first mode of a new tab (preview on when the user likes it on and the file has one).</summary>
    public void InitViewMode(bool withPreview)
    {
        if (_viewModeSet) return;
        ViewMode = withPreview && SupportsPreview ? EditorViewMode.TextPreview : EditorViewMode.Text;
    }

    public StructuredFormat? StructuredFormat => Core.Structured.StructuredFormat.For(FilePath);

    public bool SupportsGui => StructuredFormat is not null;
    public bool SupportsPreview => WebPreviewServer.CanPreview(FilePath);
    public bool HasViewModes => SupportsGui || SupportsPreview;
    public bool SupportsGuiPreview => SupportsGui && SupportsPreview;

    private bool WantsGui => ViewMode is EditorViewMode.Gui or EditorViewMode.GuiPreview;
    private bool WantsPreview => ViewMode is EditorViewMode.Preview or EditorViewMode.TextPreview or EditorViewMode.GuiPreview;

    public bool ShowsGui => !IsDiffMode && SupportsGui && WantsGui;
    public bool ShowsPreview => SupportsPreview && WantsPreview;
    public bool IsPreviewOnly => !IsDiffMode && SupportsPreview && ViewMode == EditorViewMode.Preview;
    public bool ShowsText => !ShowsGui && !IsPreviewOnly;

    public bool IsModeText => ViewMode == EditorViewMode.Text || !HasViewModes;
    public bool IsModeGui => ViewMode == EditorViewMode.Gui;
    public bool IsModePreview => ViewMode == EditorViewMode.Preview;
    public bool IsModeTextPreview => ViewMode == EditorViewMode.TextPreview;
    public bool IsModeGuiPreview => ViewMode == EditorViewMode.GuiPreview;

    /// <summary>The tree of the GUI mode (made when first shown).</summary>
    public StructuredTreeViewModel? Tree { get; private set; }

    private void NotifyViewModes()
    {
        if (ShowsGui && StructuredFormat is { } format)
        {
            if (Tree is null || Tree.Format != format)
            {
                Tree = new StructuredTreeViewModel(this, format);
                OnPropertyChanged(nameof(Tree));
            }
            else
            {
                Tree.Refresh(); // may have changed while hidden
            }
        }
        foreach (var name in (string[])[nameof(StructuredFormat), nameof(SupportsGui), nameof(SupportsPreview), nameof(HasViewModes),
                     nameof(SupportsGuiPreview), nameof(ShowsGui), nameof(ShowsPreview), nameof(IsPreviewOnly), nameof(ShowsText),
                     nameof(IsModeText), nameof(IsModeGui), nameof(IsModePreview), nameof(IsModeTextPreview), nameof(IsModeGuiPreview)])
            OnPropertyChanged(name);
    }

    [RelayCommand]
    private void SetViewMode(string? mode)
    {
        if (!Enum.TryParse<EditorViewMode>(mode, out var value)) return;
        if (value is EditorViewMode.Gui or EditorViewMode.GuiPreview && !SupportsGui) return;
        if (value is EditorViewMode.Preview or EditorViewMode.TextPreview or EditorViewMode.GuiPreview && !SupportsPreview) return;
        if (IsDiffMode && value is not (EditorViewMode.Text or EditorViewMode.TextPreview)) IsDiffMode = false;
        ViewMode = value;
    }

    /// <summary>Preview on/off, keeping Text or GUI as it is.</summary>
    public void SetPreview(bool on) => ViewMode = (ViewMode, on) switch
    {
        (EditorViewMode.Gui or EditorViewMode.GuiPreview, true) => EditorViewMode.GuiPreview,
        (EditorViewMode.Gui or EditorViewMode.GuiPreview, false) => EditorViewMode.Gui,
        (_, true) => EditorViewMode.TextPreview,
        _ => EditorViewMode.Text,
    };

    /// <summary>From the tree: back to the text, with the caret on the node.</summary>
    public void ShowNodeInText(int offset)
    {
        ViewMode = ShowsPreview ? EditorViewMode.TextPreview : EditorViewMode.Text;
        var location = Document.GetLocation(Math.Clamp(offset, 0, Document.TextLength));
        GoTo(location.Line, location.Column);
    }

    public TextDocument Document { get; }

    // ---- git: compare with HEAD (diff mode) and old versions (snapshots)

    /// <summary>Set for a file as it was in a commit ("a1b2c3d"): read-only, never saved.</summary>
    public string? SnapshotLabel { get; init; }

    public override bool IsSnapshot => SnapshotLabel is not null;

    /// <summary>Side by side with <see cref="DiffBase"/> (left, read-only); this document is the right side.</summary>
    [ObservableProperty]
    private bool _isDiffMode;

    /// <summary>Text the left side shows (HEAD, or the parent commit for a snapshot).</summary>
    [ObservableProperty]
    private string _diffBase = "";

    /// <summary>What the left side is ("HEAD", "a1b2c3d^").</summary>
    [ObservableProperty]
    private string _diffBaseLabel = "HEAD";

    /// <summary>Repository of the file, for the "include block in commit" buttons (null: no staging).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanStageBlocks))]
    private GitViewModel? _git;

    public bool CanStageBlocks => Git is not null && !IsSnapshot;

    /// <summary>Changed regions (left lines → right lines), recomputed shortly after typing stops.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DiffSummary))]
    private IReadOnlyList<DiffBlock> _diffBlocks = [];

    public string DiffSummary => Loc.Instance.Format("Diff_Summary", DiffBlocks.Count,
        DiffBlocks.Sum(b => b.NewCount), DiffBlocks.Sum(b => b.OldCount));

    private DispatcherTimer? _diffTimer;

    partial void OnIsDiffModeChanged(bool value)
    {
        RecomputeDiff();
        NotifyViewModes();
    }
    partial void OnDiffBaseChanged(string value) => RecomputeDiff();

    private void ScheduleDiff()
    {
        if (!IsDiffMode) return;
        _diffTimer ??= new DispatcherTimer(TimeSpan.FromMilliseconds(300), DispatcherPriority.Background, (_, _) =>
        {
            _diffTimer!.Stop();
            RecomputeDiff();
        });
        _diffTimer.Stop();
        _diffTimer.Start();
    }

    public void RecomputeDiff() => DiffBlocks = IsDiffMode ? LineDiff.Compute(DiffBase, Document.Text) : [];

    /// <summary>Right-side line (1-based) → the matching left-side line, to keep both sides scrolled together.</summary>
    public int MapToBase(int line)
    {
        var zero = line - 1;
        var delta = 0;
        foreach (var block in DiffBlocks)
        {
            if (block.NewStart > zero) break;
            if (zero < block.NewStart + block.NewCount) return block.OldStart + Math.Min(zero - block.NewStart, Math.Max(0, block.OldCount - 1)) + 1;
            delta = block.OldStart + block.OldCount - (block.NewStart + block.NewCount);
        }
        return zero + delta + 1;
    }

    /// <summary>The next (or previous) change from <paramref name="line"/>; null when there is none that way.</summary>
    public int? NextChange(int line, bool forward)
    {
        var starts = DiffBlocks.Select(b => b.NewStart + 1).ToList();
        return forward ? starts.Where(s => s > line).Cast<int?>().FirstOrDefault()
                       : starts.Where(s => s < line).Cast<int?>().LastOrDefault();
    }

    /// <summary>Raised on every edit (used to refresh the web preview).</summary>
    public event EventHandler? ContentChanged;

    public string Text => Document.Text;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Header))]
    private bool _isDirty;

    public override string Title => FilePath is null ? Loc.Instance.Format("Untitled", _untitledNumber)
        : SnapshotLabel is { } label ? $"{base.Title} @ {label}"
        : base.Title;

    /// <summary>Tab header: title plus a dot when there are unsaved changes.</summary>
    public override string Header => IsDirty ? $"{Title} ●" : Title;

    /// <summary>The editor showing this tab (set by the view); runs the Edit-menu actions.</summary>
    public IEditorActions? View { get; set; }

    /// <summary>Where to put the caret once the view shows the tab (go to line, find in files).</summary>
    public (int Line, int Column)? PendingCaret { get; set; }

    /// <summary>Moves the caret now if the tab is shown, otherwise as soon as it is.</summary>
    public void GoTo(int line, int column = 1)
    {
        if (View is { } view) view.GoTo(line, column);
        else PendingCaret = (line, column);
    }

    // ---- encoding

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(EncodingText))]
    private TextEncoding _encoding;

    public string EncodingText => Encoding.Name;

    // ---- line ending

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LineEndingText))]
    private LineEnding _lineEnding;

    public string LineEndingText => LineEnding == LineEnding.Mixed ? Loc.Instance.Plain("Editor_Mixed") : LineEnding.ToString();

    /// <summary>Rewrites every line ending (one undo step).</summary>
    public void ConvertLineEndings(LineEnding ending)
    {
        if (ending == LineEnding.Mixed) return;
        var delimiter = TextCodec.Delimiter(ending);
        Document.BeginUpdate();
        try
        {
            for (var line = Document.GetLineByNumber(Document.LineCount); line is not null; line = line.PreviousLine)
            {
                if (line.DelimiterLength == 0) continue;
                if (Document.GetText(line.EndOffset, line.DelimiterLength) != delimiter)
                    Document.Replace(line.EndOffset, line.DelimiterLength, delimiter);
            }
        }
        finally
        {
            Document.EndUpdate();
        }
        LineEnding = ending;
    }

    // ---- indentation: detected from the content, else the language's (languages.json)

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IndentText), nameof(EffectiveUseTabs), nameof(EffectiveIndentSize))]
    private bool? _indentUseTabs;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IndentText), nameof(EffectiveUseTabs), nameof(EffectiveIndentSize))]
    private int? _indentSize;

    private (bool UseTabs, int Size) _languageIndent = (false, 4);

    /// <summary>The language's indentation, used when the file itself doesn't tell (set by the view).</summary>
    public void SetLanguageIndent(bool useTabs, int size)
    {
        if (_languageIndent == (useTabs, size)) return;
        _languageIndent = (useTabs, size);
        OnPropertyChanged(nameof(IndentText));
        OnPropertyChanged(nameof(EffectiveUseTabs));
        OnPropertyChanged(nameof(EffectiveIndentSize));
    }

    public bool EffectiveUseTabs => IndentUseTabs ?? _languageIndent.UseTabs;
    public int EffectiveIndentSize => IndentSize ?? _languageIndent.Size;

    public string IndentText => EffectiveUseTabs
        ? Loc.Instance.Format("Editor_IndentTabs", EffectiveIndentSize)
        : Loc.Instance.Format("Editor_IndentSpaces", EffectiveIndentSize);

    /// <summary>Changes the indentation and converts the file's existing indents to it (one undo step).</summary>
    public void ChangeIndentation(bool useTabs, int size)
    {
        var from = EffectiveIndentSize;
        Document.BeginUpdate(); // one undo step; line by line so the caret stays sensible
        try
        {
            foreach (var line in Document.Lines)
            {
                var oldText = Document.GetText(line);
                var newText = TextCodec.Reindent(oldText, from, useTabs, size);
                if (oldText != newText) Document.Replace(line.Offset, line.Length, newText);
            }
        }
        finally
        {
            Document.EndUpdate();
        }
        IndentUseTabs = useTabs;
        IndentSize = size;
    }

    // ---- read-only (the file's flag on disk, or just this tab for files inside archives)

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEditable))]
    private bool _isReadOnly;

    public bool IsEditable => !IsReadOnly && !IsPreview;

    // ---- statistics and caret (footer)

    [ObservableProperty] private int _lineCount;
    [ObservableProperty] private int _characterCount;
    [ObservableProperty] private int _emptyLineCount;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PositionText))]
    private int _caretLine = 1;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PositionText))]
    private int _caretColumn = 1;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PositionText))]
    private int _selectionLength;

    [ObservableProperty]
    private bool _isColumnMode;

    /// <summary>Where the selection starts (offset); with <see cref="SelectionLength"/> (set by the view).</summary>
    [ObservableProperty]
    private int _selectionStart;

    /// <summary>The caret as an offset in <see cref="Document"/>.</summary>
    public int CaretOffset => Document.GetOffset(Math.Clamp(CaretLine, 1, Document.LineCount), Math.Max(1, CaretColumn));

    /// <summary>Problems the language servers found in this file (drawn as squiggles, listed in Problems).</summary>
    [ObservableProperty]
    private IReadOnlyList<TugaEdit.Core.Lsp.LspDiagnostic> _diagnostics = [];

    public string StatsText => Loc.Instance.Format("Editor_Stats", LineCount, CharacterCount, EmptyLineCount);

    public string PositionText => SelectionLength > 0
        ? Loc.Instance.Format("Editor_PositionSelection", CaretLine, CaretColumn, SelectionLength)
        : Loc.Instance.Format("Editor_Position", CaretLine, CaretColumn);

    /// <summary>Recounts now (normally done shortly after each edit).</summary>
    public void UpdateStats()
    {
        (LineCount, CharacterCount, EmptyLineCount) = TextOperations.Count(Document.Text);
        OnPropertyChanged(nameof(StatsText));
    }

    protected override void RefreshTexts()
    {
        base.RefreshTexts();
        OnPropertyChanged(nameof(StatsText));
        OnPropertyChanged(nameof(PositionText));
        OnPropertyChanged(nameof(IndentText));
        OnPropertyChanged(nameof(LineEndingText));
    }

    public override void Dispose()
    {
        _statsTimer.Stop();
        base.Dispose();
    }
}

/// <summary>What an editor tab shows.</summary>
public enum EditorViewMode
{
    Text,
    Gui,
    Preview,
    TextPreview,
    GuiPreview,
}

/// <summary>Actions that need the on-screen editor (selection, caret, search panel).</summary>
public interface IEditorActions
{
    void Execute(EditAction action);
    void GoTo(int line, int column);
    string SelectedText { get; }
}

/// <summary>Edit menu entries run by the active editor.</summary>
public enum EditAction
{
    Undo, Redo, Cut, Copy, Paste, SelectAll,
    Find, Replace, FindNext, FindPrevious,
    ToggleColumnMode,
    DuplicateLine, DeleteLine, MoveLinesUp, MoveLinesDown,
    RemoveEmptyLines, TrimTrailingWhitespace, SortLines, SortLinesDescending, RemoveDuplicateLines, JoinLines,
    UpperCase, LowerCase, TitleCase,
    ToggleComment, Indent, Outdent,
}
