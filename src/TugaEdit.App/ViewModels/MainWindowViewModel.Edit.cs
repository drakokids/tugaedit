using CommunityToolkit.Mvvm.Input;
using TugaEdit.App.Localization;
using TugaEdit.Core.Archives;
using TugaEdit.Core.Models;
using TugaEdit.Core.Text;

namespace TugaEdit.App.ViewModels;

/// <summary>Edit menu, go to line, find in files, and the editor footer (encoding, read-only).</summary>
public sealed partial class MainWindowViewModel
{
    private FindInFilesViewModel? _findInFiles;

    /// <summary>Edit menu: <paramref name="action"/> is an <see cref="ViewModels.EditAction"/> name.</summary>
    [RelayCommand]
    private void EditAction(string? action)
    {
        if (Enum.TryParse<EditAction>(action, out var parsed)) ActiveEditor?.View?.Execute(parsed);
    }

    [RelayCommand]
    private async Task GoToLine()
    {
        if (ActiveEditor is not { } tab) return;
        var answer = await _dialogs.AskTextAsync(
            Loc.Instance.Plain("Menu_GoToLine"),
            Loc.Instance.Format("GoToLine_Prompt", tab.LineCount),
            $"{tab.CaretLine}");
        if (ParseLineColumn(answer) is { } target) tab.GoTo(target.Line, target.Column);
    }

    /// <summary>"12" or "12:5" (line, column).</summary>
    public static (int Line, int Column)? ParseLineColumn(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var parts = text.Split(':', ',');
        if (!int.TryParse(parts[0].Trim(), out var line) || line < 1) return null;
        var column = parts.Length > 1 && int.TryParse(parts[1].Trim(), out var c) && c > 0 ? c : 1;
        return (line, column);
    }

    /// <summary>Opens a file for editing with the caret at line:column (find in files, later go to definition).</summary>
    public async Task OpenAtAsync(string path, int line, int column)
    {
        await OpenPathAsync(path);
        if (FindTab(path) is EditorTabViewModel tab)
        {
            ActiveTab = tab;
            tab.GoTo(line, column);
        }
    }

    // ---- find in files

    [RelayCommand]
    private void FindInFiles()
    {
        if (RootFolder is not { } root)
        {
            StatusText = Loc.Instance.Plain("FindInFiles_NoFolder");
            return;
        }
        if (_findInFiles is null || !SamePath(_findInFiles.Root, root))
        {
            _findInFiles?.Cancel();
            _findInFiles = new FindInFilesViewModel(root,
                path => _fileTypes.Classify(path) == FileCategory.Text,
                CreateSearchReader,
                OpenAtAsync,
                ReplaceInFilesAsync,
                (title, message) => _dialogs.ConfirmAsync(title, message, Loc.Instance.Plain("FindInFiles_ReplaceAll")));
        }
        if (ActiveEditor?.View?.SelectedText is { Length: > 0 } selected && !selected.Contains('\n'))
            _findInFiles.Pattern = selected;
        _dialogs.ShowFindInFiles(_findInFiles);
    }

    /// <summary>Reads files for the search: open tabs give their current (maybe unsaved) text.</summary>
    private Func<string, string?> CreateSearchReader()
    {
        var open = AllEditorTabs()
            .Where(t => t.FilePath is not null && !t.IsSnapshot)
            .GroupBy(t => Normalize(t.FilePath!))
            .ToDictionary(g => g.Key, g => g.First().Text, OperatingSystem.IsLinux() ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase);
        return path => open.TryGetValue(Normalize(path), out var text) ? text : FileStore.ReadText(path).Text;
    }

    private IEnumerable<EditorTabViewModel> AllEditorTabs() => Projects.SelectMany(p => p.Tabs).OfType<EditorTabViewModel>();

    /// <summary>Replace all: open tabs are changed in the editor (unsaved, undoable); other files are rewritten.</summary>
    private async Task<int> ReplaceInFilesAsync(SearchOptions options, string replacement, IReadOnlyList<string> files)
    {
        var changed = 0;
        foreach (var path in files)
        {
            var tab = AllEditorTabs().FirstOrDefault(t => t.FilePath is { } p && SamePath(p, path));
            try
            {
                if (tab is not null)
                {
                    if (!tab.IsEditable) continue;
                    var text = tab.Text;
                    var replaced = ProjectSearch.Replace(text, options, replacement);
                    if (replaced == text) continue;
                    tab.Document.Replace(0, tab.Document.TextLength, replaced);
                    changed++;
                }
                else
                {
                    if (FileStore.IsReadOnly(path)) continue;
                    var done = await Task.Run(() =>
                    {
                        var (text, encoding) = FileStore.ReadText(path);
                        var replaced = ProjectSearch.Replace(text, options, replacement);
                        if (replaced == text) return false;
                        FileStore.WriteAllText(path, replaced, encoding);
                        return true;
                    });
                    if (done) changed++;
                }
            }
            catch (Exception e) when (FileStore.IsArchiveError(e))
            {
                StatusText = Loc.Instance.Format("Status_SaveError", e.Message);
            }
        }
        StatusText = Loc.Instance.Format("FindInFiles_Replaced", changed);
        return changed;
    }

    // ---- editor footer

    /// <summary>The file will be written with another encoding on the next save.</summary>
    public void SaveWithEncoding(EditorTabViewModel tab, TextEncoding encoding)
    {
        if (tab.Encoding == encoding) return;
        tab.Encoding = encoding;
        if (!tab.IsPreview) tab.IsDirty = true;
        StatusText = Loc.Instance.Format("Status_EncodingChanged", encoding.Name);
    }

    /// <summary>Reads the file again decoding it as <paramref name="encoding"/> (fixes "Ã©" mojibake).</summary>
    public async Task ReopenWithEncodingAsync(EditorTabViewModel tab, TextEncoding encoding)
    {
        if (tab.FilePath is not { } path)
        {
            tab.Encoding = encoding;
            return;
        }
        if (tab.IsDirty && !await _dialogs.ConfirmAsync(
                Loc.Instance.Plain("Editor_ReopenWithEncoding"),
                Loc.Instance.Format("Confirm_ReopenDiscard", tab.Title),
                Loc.Instance.Plain("Confirm_Reopen")))
            return;
        try
        {
            var bytes = await Task.Run(() => FileStore.ReadAllBytes(path));
            var text = TextCodec.Decode(bytes, encoding);
            tab.Document.Text = text;
            tab.Encoding = encoding;
            tab.LineEnding = TextCodec.DetectLineEnding(text) ?? tab.LineEnding;
            tab.IsDirty = false;
            StatusText = Loc.Instance.Format("Status_Reopened", tab.Title, encoding.Name);
        }
        catch (Exception e) when (FileStore.IsArchiveError(e))
        {
            StatusText = Loc.Instance.Format("Status_OpenError", e.Message);
        }
    }

    /// <summary>
    /// Toggles the file's read-only flag on disk. Files inside archives and unsaved files only lock
    /// the tab.
    /// </summary>
    public void ToggleReadOnly(EditorTabViewModel tab)
    {
        if (tab.IsSnapshot) return; // an old version: there is no file attribute to change
        var want = !tab.IsReadOnly;
        if (tab.FilePath is not { } path || FileStore.IsInArchive(path) || !File.Exists(path))
        {
            tab.IsReadOnly = want;
            return;
        }
        try
        {
            FileStore.SetReadOnly(path, want);
            tab.IsReadOnly = FileStore.IsReadOnly(path);
            StatusText = Loc.Instance.Format(tab.IsReadOnly ? "Status_ReadOnlyOn" : "Status_ReadOnlyOff", tab.Title);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            StatusText = Loc.Instance.Format("Status_SaveError", e.Message);
        }
    }
}
