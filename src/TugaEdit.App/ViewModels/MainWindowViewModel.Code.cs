using System.Collections.ObjectModel;
using Avalonia.Media;
using Avalonia.Threading;
using AvaloniaEdit.Document;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using TugaEdit.App.Localization;
using TugaEdit.Core.Archives;
using TugaEdit.Core.Lsp;

namespace TugaEdit.App.ViewModels;

/// <summary>
/// Code intelligence through language servers (LSP): keeps the servers told about the open files, go to definition
/// (and back), references, hover, problems (squiggles + panel), quick fixes and formatting.
/// </summary>
public sealed partial class MainWindowViewModel
{
    private LspManager? _lsp;
    private DispatcherTimer _lspSyncTimer = null!;
    private readonly HashSet<EditorTabViewModel> _lspPending = [];
    private readonly List<NavLocation> _navBack = [];
    private readonly List<NavLocation> _navForward = [];
    private bool _problemsQueued;

    /// <summary>A place to go back to (Code → Back).</summary>
    public sealed record NavLocation(string Path, int Line, int Column);

    private void InitLsp(LspManager? lsp)
    {
        _lspSyncTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        _lspSyncTimer.Tick += (_, _) =>
        {
            _lspSyncTimer.Stop();
            foreach (var tab in _lspPending.ToList()) LspFlush(tab);
        };
        _lsp = lsp;
        if (lsp is null) return;
        lsp.Enabled = Settings.EnableLanguageServers;
        lsp.DiagnosticsChanged += path => Dispatcher.UIThread.Post(() => OnDiagnosticsChanged(path));
        lsp.ServersChanged += () => Dispatcher.UIThread.Post(RebuildLspServers);
        lsp.ServerMessage += (server, type, text) =>
        {
            if (type <= 2) Dispatcher.UIThread.Post(() => StatusText = $"{server}: {FirstLine(text)}"); // errors and warnings only
        };
        lsp.ApplyEdit = edit => Dispatcher.UIThread.InvokeAsync(() => ApplyWorkspaceEditAsync(edit));
    }

    public bool HasLanguageServers => _lsp is not null;

    private static string FirstLine(string text)
    {
        var line = text.Split('\n', 2)[0].Trim();
        return line.Length > 200 ? line[..200] + "…" : line;
    }

    // ---------------------------------------------------------------- documents

    private string? ProjectRootOf(string path) =>
        Projects.Select(p => p.RootFolder).Where(r => r is not null && IsUnder(path, r))
            .OrderByDescending(r => r!.Length).FirstOrDefault();

    private static bool IsUnder(string path, string folder)
    {
        var root = Normalize(folder) + Path.DirectorySeparatorChar;
        return Normalize(path).StartsWith(root, OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>The servers of a file, or none (no LSP, untitled, inside an archive, an old version…).</summary>
    private (IReadOnlyList<LspServerConfig> Servers, string Language)? ServersOf(EditorTabViewModel tab)
    {
        if (_lsp is null || !Settings.EnableLanguageServers || tab.FilePath is not { } path || tab.IsSnapshot || FileStore.IsInArchive(path))
            return null;
        var language = _editorConfig.FindLanguage(path);
        if (language?.LanguageServers is not { Count: > 0 } servers) return null;
        return (servers, language.Id);
    }

    private void LspOpen(EditorTabViewModel tab)
    {
        if (ServersOf(tab) is not var (servers, language) || tab.FilePath is not { } path) return;
        _lsp!.Open(path, tab.Text, servers, language, ProjectRootOf(path));
        tab.Diagnostics = _lsp.DiagnosticsFor(path);
    }

    private void LspClose(EditorTabViewModel tab)
    {
        _lspPending.Remove(tab);
        if (_lsp is null || tab.FilePath is not { } path || tab.IsSnapshot) return;
        // The same file may still be open in another project's tabs.
        if (Projects.SelectMany(p => p.Tabs).OfType<EditorTabViewModel>().Any(t => t != tab && !t.IsSnapshot && t.FilePath is { } other && SamePath(other, path)))
            return;
        _lsp.Close(path);
    }

    private void LspScheduleChange(EditorTabViewModel tab)
    {
        if (_lsp is null || tab.FilePath is null) return;
        _lspPending.Add(tab);
        _lspSyncTimer.Stop();
        _lspSyncTimer.Start();
    }

    /// <summary>Sends the tab's text now (before asking a server about positions in it).</summary>
    private void LspFlush(EditorTabViewModel tab)
    {
        _lspPending.Remove(tab);
        if (_lsp is not null && tab.FilePath is { } path) _lsp.Change(path, tab.Text);
    }

    private void LspSaved(EditorTabViewModel tab, string? oldPath)
    {
        if (_lsp is null || tab.FilePath is not { } path) return;
        if (oldPath is null || !SamePath(oldPath, path))
        {
            if (oldPath is not null) _lsp.Close(oldPath);
            LspOpen(tab); // Save As: maybe another language, another server
            return;
        }
        _lspPending.Remove(tab);
        _lsp.Saved(path, tab.Text);
    }

    private async Task FormatBeforeSaveAsync(EditorTabViewModel tab)
    {
        if (_lsp is null || tab.FilePath is not { } path || !tab.IsEditable || !_lsp.FormatsOnSave(path)) return;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        try
        {
            await FormatAsync(tab, null, timeout.Token);
        }
        catch (Exception e) when (e is LspException or OperationCanceledException)
        {
            // saving matters more than formatting
        }
    }

    /// <summary>Settings: servers on/off.</summary>
    public async Task SetLanguageServersEnabledAsync(bool enabled)
    {
        if (_lsp is null) return;
        _lsp.Enabled = enabled;
        if (!enabled)
        {
            await _lsp.StopAllAsync();
            foreach (var tab in Projects.SelectMany(p => p.Tabs).OfType<EditorTabViewModel>()) tab.Diagnostics = [];
            return;
        }
        foreach (var tab in Projects.SelectMany(p => p.Tabs).OfType<EditorTabViewModel>()) LspOpen(tab);
    }

    // ---------------------------------------------------------------- positions

    private static LspPosition ToLsp(TextDocument document, int offset)
    {
        var location = document.GetLocation(Math.Clamp(offset, 0, document.TextLength));
        return new LspPosition(location.Line - 1, location.Column - 1);
    }

    private static int FromLsp(TextDocument document, LspPosition position)
    {
        if (document.LineCount == 0) return 0;
        if (position.Line >= document.LineCount) return document.TextLength;
        var line = document.GetLineByNumber(Math.Max(1, position.Line + 1));
        return line.Offset + Math.Clamp(position.Character, 0, line.Length);
    }

    /// <summary>The tab has a language server (for the editor's menu).</summary>
    public bool HasCodeServer(EditorTabViewModel tab) => ServersOf(tab) is not null;

    private (EditorTabViewModel Tab, string Path)? ActiveCodeTab() =>
        ActiveEditor is { FilePath: { } path } tab && ServersOf(tab) is not null ? (tab, path) : null;

    // ---------------------------------------------------------------- go to definition, back / forward

    private NavLocation? CurrentLocation() =>
        ActiveEditor is { FilePath: { } path } tab ? new NavLocation(path, tab.CaretLine, tab.CaretColumn) : null;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(NavigateBackCommand))]
    private bool _canNavigateBack;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(NavigateForwardCommand))]
    private bool _canNavigateForward;

    private void UpdateNavigation()
    {
        CanNavigateBack = _navBack.Count > 0;
        CanNavigateForward = _navForward.Count > 0;
    }

    /// <summary>Opens a file at a place, remembering where we were (for Back).</summary>
    public async Task OpenLocationAsync(string path, int line, int column, bool remember = true)
    {
        if (remember && CurrentLocation() is { } here && !(SamePath(here.Path, path) && here.Line == line))
        {
            _navBack.Add(here);
            if (_navBack.Count > 100) _navBack.RemoveAt(0);
            _navForward.Clear();
            UpdateNavigation();
        }
        await OpenPathAsync(path);
        if (ActiveEditor is { FilePath: { } open } tab && SamePath(open, path))
        {
            tab.GoTo(line, column);
            tab.CaretLine = line;
            tab.CaretColumn = column;
        }
    }

    private Task OpenLocationAsync(LspLocation location, bool remember = true) =>
        OpenLocationAsync(location.Path, location.Range.Start.Line + 1, location.Range.Start.Character + 1, remember);

    [RelayCommand(CanExecute = nameof(CanNavigateBack))]
    private async Task NavigateBack() => await NavigateAsync(_navBack, _navForward);

    [RelayCommand(CanExecute = nameof(CanNavigateForward))]
    private async Task NavigateForward() => await NavigateAsync(_navForward, _navBack);

    private async Task NavigateAsync(List<NavLocation> from, List<NavLocation> to)
    {
        if (from.Count == 0) return;
        var target = from[^1];
        from.RemoveAt(from.Count - 1);
        if (CurrentLocation() is { } here) to.Add(here);
        UpdateNavigation();
        await OpenLocationAsync(target.Path, target.Line, target.Column, remember: false);
    }

    /// <summary>F12 / Ctrl+click: jumps to where the symbol at <paramref name="offset"/> (default: the caret) is defined.</summary>
    public async Task GoToDefinitionAsync(int? offset = null)
    {
        if (ActiveCodeTab() is not var (tab, path))
        {
            StatusText = Loc.Instance.Plain("Code_NoServer");
            return;
        }
        LspFlush(tab);
        var position = ToLsp(tab.Document, offset ?? tab.CaretOffset);
        try
        {
            var locations = await _lsp!.DefinitionAsync(path, position);
            switch (locations.Count)
            {
                case 0:
                    StatusText = Loc.Instance.Plain("Code_NoDefinition");
                    break;
                case 1:
                    await OpenLocationAsync(locations[0]);
                    break;
                default:
                    ShowLocations(Loc.Instance.Format("Code_Definitions", locations.Count), locations);
                    await OpenLocationAsync(locations[0]);
                    break;
            }
        }
        catch (LspException e)
        {
            StatusText = Loc.Instance.Format("Code_ServerError", e.Message);
        }
    }

    [RelayCommand]
    private Task GoToDefinition() => GoToDefinitionAsync();

    [RelayCommand]
    private async Task FindReferences()
    {
        if (ActiveCodeTab() is not var (tab, path))
        {
            StatusText = Loc.Instance.Plain("Code_NoServer");
            return;
        }
        LspFlush(tab);
        try
        {
            var locations = await _lsp!.ReferencesAsync(path, ToLsp(tab.Document, tab.CaretOffset));
            if (locations.Count == 0)
            {
                StatusText = Loc.Instance.Plain("Code_NoReferences");
                return;
            }
            ShowLocations(Loc.Instance.Format("Code_References", locations.Count), locations);
        }
        catch (LspException e)
        {
            StatusText = Loc.Instance.Format("Code_ServerError", e.Message);
        }
    }

    /// <summary>Hover text for the editor's tooltip: the problems at that place, then what the server says.</summary>
    public async Task<string?> HoverTextAsync(EditorTabViewModel tab, int offset)
    {
        var position = ToLsp(tab.Document, offset);
        var parts = tab.Diagnostics
            .Where(d => d.Range.Start <= position && position <= d.Range.End)
            .Select(d => $"{SeverityText(d.Severity)}: {d.Message}{(d.Source is null ? "" : $" ({d.Source}{(d.Code is null ? "" : " " + d.Code)})")}")
            .ToList();
        if (_lsp is not null && tab.FilePath is { } path && ServersOf(tab) is not null)
        {
            LspFlush(tab);
            try
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                if (await _lsp.HoverAsync(path, position, timeout.Token) is { } hover) parts.Add(hover);
            }
            catch (Exception e) when (e is LspException or OperationCanceledException)
            {
                // no tooltip then
            }
        }
        return parts.Count == 0 ? null : string.Join("\n\n", parts);
    }

    private static string SeverityText(LspSeverity severity) => Loc.Instance.Plain("Problems_" + severity);

    // ---------------------------------------------------------------- problems and references (bottom panel)

    /// <summary>The bottom panel shows Problems / References (over the console).</summary>
    [ObservableProperty]
    private bool _showProblems;

    /// <summary>The panel's page: references (true) or problems (false).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsProblemsPage))]
    private bool _isReferencesPage;

    public bool IsProblemsPage => !IsReferencesPage;

    public ObservableCollection<ProblemItemViewModel> Problems { get; } = [];

    public ObservableCollection<ProblemItemViewModel> References { get; } = [];

    [ObservableProperty]
    private string _referencesTitle = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ProblemCountsText), nameof(HasProblems))]
    private int _errorCount;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ProblemCountsText), nameof(HasProblems))]
    private int _warningCount;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ProblemCountsText), nameof(HasProblems))]
    private int _infoCount;

    public bool HasProblems => ErrorCount + WarningCount + InfoCount > 0;

    /// <summary>Status bar: "⛔ 1  ⚠ 3  ℹ 2".</summary>
    public string ProblemCountsText => $"⛔ {ErrorCount}  ⚠ {WarningCount}" + (InfoCount > 0 ? $"  ℹ {InfoCount}" : "");

    public string ProblemsTabText => Loc.Instance.Format("Problems_Tab", Problems.Count);

    private void OnDiagnosticsChanged(string path)
    {
        if (_lsp is null) return;
        foreach (var tab in Projects.SelectMany(p => p.Tabs).OfType<EditorTabViewModel>())
            if (tab.FilePath is { } tabPath && !tab.IsSnapshot && (path.Length == 0 || SamePath(tabPath, path)))
                tab.Diagnostics = _lsp.DiagnosticsFor(tabPath);
        if (_problemsQueued) return;
        _problemsQueued = true;
        Dispatcher.UIThread.Post(RebuildProblems, DispatcherPriority.Background);
    }

    /// <summary>Every problem the servers know, by file and line.</summary>
    public void RebuildProblems()
    {
        _problemsQueued = false;
        if (_lsp is null) return;
        var all = _lsp.AllDiagnostics();
        Problems.Clear();
        foreach (var (path, list) in all.OrderBy(p => p.Key, StringComparer.OrdinalIgnoreCase))
            foreach (var d in list)
                Problems.Add(new ProblemItemViewModel(path, d.Range.Start.Line + 1, d.Range.Start.Character + 1, d.Message,
                    d.Severity, d.Source is null ? d.Code : d.Code is null ? d.Source : $"{d.Source} {d.Code}", ProjectRootOf(path), this));
        var flat = all.Values.SelectMany(l => l).ToList();
        ErrorCount = flat.Count(d => d.Severity == LspSeverity.Error);
        WarningCount = flat.Count(d => d.Severity == LspSeverity.Warning);
        InfoCount = flat.Count(d => d.Severity is LspSeverity.Information or LspSeverity.Hint);
        OnPropertyChanged(nameof(ProblemsTabText));
    }

    private void ShowLocations(string title, IReadOnlyList<LspLocation> locations)
    {
        References.Clear();
        var lines = new Dictionary<string, string[]>(StringComparer.Ordinal);
        foreach (var location in locations)
        {
            if (!lines.TryGetValue(location.Path, out var text))
            {
                var open = FindTab(location.Path) as EditorTabViewModel;
                try
                {
                    text = (open?.Text ?? File.ReadAllText(location.Path)).Replace("\r\n", "\n").Split('\n');
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    text = [];
                }
                lines[location.Path] = text;
            }
            var line = location.Range.Start.Line < text.Length ? text[location.Range.Start.Line].Trim() : "";
            References.Add(new ProblemItemViewModel(location.Path, location.Range.Start.Line + 1, location.Range.Start.Character + 1,
                line, null, null, ProjectRootOf(location.Path), this));
        }
        ReferencesTitle = title;
        IsReferencesPage = true;
        ShowProblems = true;
        StatusText = title;
    }

    [RelayCommand]
    private void ToggleProblems()
    {
        if (ShowProblems && IsProblemsPage)
        {
            ShowProblems = false;
            return;
        }
        IsReferencesPage = false;
        ShowProblems = true;
    }

    [RelayCommand]
    private void ShowProblemsPage(string? page)
    {
        IsReferencesPage = page == "references";
        ShowProblems = true;
    }

    [RelayCommand]
    private void HideProblems() => ShowProblems = false;

    /// <summary>The panel's "Console" button: the console takes the bottom panel again.</summary>
    [RelayCommand]
    private void BackToConsole()
    {
        ShowProblems = false;
        ShowConsole = true;
    }

    /// <summary>A row of Problems / References was chosen.</summary>
    public Task OpenProblemAsync(ProblemItemViewModel item) => OpenLocationAsync(item.Path, item.Line, item.Column);

    [RelayCommand]
    private Task NextProblem() => GoToProblemAsync(forward: true);

    [RelayCommand]
    private Task PreviousProblem() => GoToProblemAsync(forward: false);

    /// <summary>F8 / Shift+F8: the next problem in this file (wrapping around).</summary>
    private async Task GoToProblemAsync(bool forward)
    {
        if (ActiveEditor is not { } tab || tab.Diagnostics.Count == 0)
        {
            StatusText = Loc.Instance.Plain("Problems_None");
            return;
        }
        var here = new LspPosition(tab.CaretLine - 1, tab.CaretColumn - 1);
        var sorted = tab.Diagnostics.OrderBy(d => d.Range.Start.Line).ThenBy(d => d.Range.Start.Character).ToList();
        var next = forward
            ? sorted.FirstOrDefault(d => d.Range.Start > here) ?? sorted[0]
            : sorted.LastOrDefault(d => d.Range.Start < here) ?? sorted[^1];
        var line = next.Range.Start.Line + 1;
        var column = next.Range.Start.Character + 1;
        tab.GoTo(line, column);
        tab.CaretLine = line;
        tab.CaretColumn = column;
        StatusText = $"{SeverityText(next.Severity)}: {FirstLine(next.Message)}";
        await Task.CompletedTask;
    }

    // ---------------------------------------------------------------- quick fixes, formatting

    /// <summary>The quick fixes at the caret are ready: the window shows them as a menu.</summary>
    public event Action<IReadOnlyList<CodeActionItem>>? QuickFixesReady;

    /// <summary>Quick fixes and refactorings for the selection (or the caret).</summary>
    public async Task<IReadOnlyList<CodeActionItem>> GetCodeActionsAsync()
    {
        if (ActiveCodeTab() is not var (tab, path)) return [];
        LspFlush(tab);
        var start = tab.SelectionLength > 0 ? tab.SelectionStart : tab.CaretOffset;
        var range = new LspRange(ToLsp(tab.Document, start), ToLsp(tab.Document, start + tab.SelectionLength));
        try
        {
            var actions = await _lsp!.CodeActionsAsync(path, range);
            return actions.Select(a => new CodeActionItem(a.Client, a.Action)).ToList();
        }
        catch (LspException e)
        {
            StatusText = Loc.Instance.Format("Code_ServerError", e.Message);
            return [];
        }
    }

    [RelayCommand]
    private async Task QuickFix()
    {
        if (ActiveCodeTab() is null)
        {
            StatusText = Loc.Instance.Plain("Code_NoServer");
            return;
        }
        var actions = await GetCodeActionsAsync();
        if (actions.Count == 0) StatusText = Loc.Instance.Plain("Code_NoQuickFixes");
        else QuickFixesReady?.Invoke(actions);
    }

    public async Task ApplyCodeActionAsync(CodeActionItem item)
    {
        if (item.Action.DisabledReason is { } reason)
        {
            StatusText = reason;
            return;
        }
        try
        {
            var action = await item.Client.ResolveAsync(item.Action);
            if (action.Edit is { IsEmpty: false } edit) await ApplyWorkspaceEditAsync(edit);
            if (action.Command is { } command) await item.Client.ExecuteCommandAsync(command);
            StatusText = Loc.Instance.Format("Code_Applied", action.Title);
        }
        catch (LspException e)
        {
            StatusText = Loc.Instance.Format("Code_ServerError", e.Message);
        }
    }

    [RelayCommand]
    private async Task FormatDocument()
    {
        if (ActiveCodeTab() is not var (tab, _)) { StatusText = Loc.Instance.Plain("Code_NoServer"); return; }
        await FormatWithStatusAsync(tab, null);
    }

    [RelayCommand]
    private async Task FormatSelection()
    {
        if (ActiveCodeTab() is not var (tab, _)) { StatusText = Loc.Instance.Plain("Code_NoServer"); return; }
        if (tab.SelectionLength == 0)
        {
            await FormatWithStatusAsync(tab, null);
            return;
        }
        var range = new LspRange(ToLsp(tab.Document, tab.SelectionStart), ToLsp(tab.Document, tab.SelectionStart + tab.SelectionLength));
        await FormatWithStatusAsync(tab, range);
    }

    private async Task FormatWithStatusAsync(EditorTabViewModel tab, LspRange? range)
    {
        try
        {
            StatusText = await FormatAsync(tab, range, default) switch
            {
                null => Loc.Instance.Plain("Code_CantFormat"),
                0 => Loc.Instance.Plain("Code_AlreadyFormatted"),
                var n => Loc.Instance.Format("Code_Formatted", n),
            };
        }
        catch (LspException e)
        {
            StatusText = Loc.Instance.Format("Code_ServerError", e.Message);
        }
    }

    /// <returns>Edits applied, or null when no server formats this.</returns>
    private async Task<int?> FormatAsync(EditorTabViewModel tab, LspRange? range, CancellationToken ct)
    {
        if (_lsp is null || tab.FilePath is not { } path || !tab.IsEditable) return null;
        LspFlush(tab);
        var version = tab.Text;
        var edits = await _lsp.FormatAsync(path, tab.EffectiveIndentSize, !tab.EffectiveUseTabs, range, ct);
        if (edits is null) return null;
        if (tab.Text != version) return 0; // typed meanwhile: the edits no longer fit
        ApplyEdits(tab, edits);
        return edits.Count;
    }

    /// <summary>Edits of a server on an open tab: from the last to the first, one undo step.</summary>
    private static void ApplyEdits(EditorTabViewModel tab, IReadOnlyList<LspTextEdit> edits)
    {
        if (edits.Count == 0) return;
        var document = tab.Document;
        var ordered = edits.Select(e => (Start: FromLsp(document, e.Range.Start), End: FromLsp(document, e.Range.End), e.NewText))
            .OrderByDescending(e => e.Start).ThenByDescending(e => e.End).ToList();
        document.BeginUpdate();
        try
        {
            foreach (var (start, end, text) in ordered)
                if (end > start || text.Length > 0) document.Replace(start, Math.Max(0, end - start), text);
        }
        finally
        {
            document.EndUpdate();
        }
    }

    /// <summary>Edits to several files (quick fix, rename…): each opens in a tab (if not open) and is changed there, unsaved.</summary>
    public async Task<bool> ApplyWorkspaceEditAsync(LspWorkspaceEdit edit)
    {
        var applied = false;
        foreach (var (path, edits) in edit.Changes)
        {
            if (FindTab(path) is not EditorTabViewModel tab)
            {
                var active = ActiveTab;
                await OpenPathAsync(path);
                tab = FindTab(path) as EditorTabViewModel;
                if (active is not null && Tabs.Contains(active)) ActiveTab = active; // stay where the fix was asked
            }
            if (tab is null || !tab.IsEditable) continue;
            ApplyEdits(tab, edits);
            applied = true;
        }
        if (edit.UnsupportedOperations > 0) StatusText = Loc.Instance.Format("Code_UnsupportedEdit", edit.UnsupportedOperations);
        return applied;
    }

    // ---------------------------------------------------------------- servers (Settings)

    public ObservableCollection<LspServerRowViewModel> LspServers { get; } = [];

    private void RebuildLspServers()
    {
        if (_lsp is null) return;
        var servers = _lsp.Servers;
        LspServers.Clear();
        foreach (var server in servers.OrderBy(s => s.Language).ThenBy(s => s.Root))
            LspServers.Add(new LspServerRowViewModel(server, () => _lsp.RestartAsync(server)));
    }

    [RelayCommand]
    private async Task RestartLanguageServers()
    {
        if (_lsp is null) return;
        await _lsp.RestartAllAsync();
        StatusText = Loc.Instance.Plain("Code_Restarted");
    }
}

/// <summary>A row of Problems or References.</summary>
public sealed partial class ProblemItemViewModel(string path, int line, int column, string text, LspSeverity? severity, string? source,
    string? projectRoot, MainWindowViewModel owner) : ObservableObject
{
    public string Path { get; } = path;
    public int Line { get; } = line;
    public int Column { get; } = column;
    public string Text { get; } = text.Replace("\r\n", " ").Replace('\n', ' ');
    public LspSeverity? Severity { get; } = severity;
    public string? Source { get; } = source;
    public string FileName => System.IO.Path.GetFileName(Path);

    /// <summary>"src/api · 12:5".</summary>
    public string Where
    {
        get
        {
            var dir = System.IO.Path.GetDirectoryName(Path) ?? "";
            if (projectRoot is not null && dir.StartsWith(projectRoot, StringComparison.OrdinalIgnoreCase))
                dir = dir[projectRoot.Length..].TrimStart(System.IO.Path.DirectorySeparatorChar, '/');
            return (dir.Length > 0 ? dir + " · " : "") + $"{Line}:{Column}";
        }
    }

    public string Icon => Severity switch
    {
        LspSeverity.Error => "⛔",
        LspSeverity.Warning => "⚠",
        LspSeverity.Information or LspSeverity.Hint => "ℹ",
        _ => "→",
    };

    public IBrush IconBrush => Severity switch
    {
        LspSeverity.Error => Brushes.IndianRed,
        LspSeverity.Warning => Brushes.Orange,
        LspSeverity.Information or LspSeverity.Hint => Brushes.SteelBlue,
        _ => Brushes.Gray,
    };

    [RelayCommand]
    private Task Open() => owner.OpenProblemAsync(this);
}

/// <summary>An entry of the quick-fix menu.</summary>
public sealed record CodeActionItem(LspClient Client, LspCodeAction Action)
{
    public string Title => Action.IsPreferred ? "★ " + Action.Title : Action.Title;
    public bool IsEnabled => Action.DisabledReason is null;
}

/// <summary>A language server as Settings shows it.</summary>
public sealed partial class LspServerRowViewModel(LspServerStatus status, Func<Task> restart) : ObservableObject
{
    public string Name => status.Name;
    public string Language => status.Language;
    public string Root => status.Root;
    public string StateText => Loc.Instance.Plain("Lsp_State" + status.State);
    public string? Message => status.State == LspServerState.NotInstalled
        ? Loc.Instance.Format("Lsp_NotInstalledHelp", status.Config.Command)
        : status.Message;
    public bool IsProblem => status.State is LspServerState.Failed or LspServerState.NotInstalled;

    [RelayCommand]
    private Task Restart() => restart();
}
