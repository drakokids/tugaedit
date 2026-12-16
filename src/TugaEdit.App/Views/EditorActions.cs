using AvaloniaEdit;
using AvaloniaEdit.Document;
using AvaloniaEdit.Editing;
using AvaloniaEdit.Search;
using TugaEdit.App.ViewModels;
using TugaEdit.Core.Text;

namespace TugaEdit.App.Views;

/// <summary>
/// The Edit menu on an AvaloniaEdit <see cref="TextEditor"/>. Line operations work on the selected
/// lines (or the caret's line); whole-file operations (clean, sort, …) on the selection, or the whole
/// file when nothing is selected. Each one is a single undo step.
/// </summary>
public sealed class EditorActions(TextEditor editor, SearchPanel search, Func<EditorTabViewModel?> tab)
{
    private TextDocument Doc => editor.Document;
    private TextArea Area => editor.TextArea;

    public void Execute(EditAction action)
    {
        var readOnly = editor.IsReadOnly;
        switch (action)
        {
            case EditAction.Undo: editor.Undo(); return;
            case EditAction.Redo: editor.Redo(); return;
            case EditAction.Copy: editor.Copy(); return;
            case EditAction.SelectAll: editor.SelectAll(); return;
            case EditAction.Find: OpenSearch(replace: false); return;
            case EditAction.Replace: OpenSearch(replace: !readOnly); return;
            case EditAction.FindNext: search.FindNext(); return;
            case EditAction.FindPrevious: search.FindPrevious(); return;
            case EditAction.ToggleColumnMode:
                if (tab() is { } t) t.IsColumnMode = !t.IsColumnMode;
                return;
        }
        if (readOnly) return; // everything below changes the text

        switch (action)
        {
            case EditAction.Cut: editor.Cut(); break;
            case EditAction.Paste: editor.Paste(); break;
            case EditAction.DuplicateLine: Duplicate(); break;
            case EditAction.DeleteLine: DeleteLines(); break;
            case EditAction.MoveLinesUp: MoveLines(-1); break;
            case EditAction.MoveLinesDown: MoveLines(+1); break;
            case EditAction.RemoveEmptyLines: OnBlock(TextOperations.RemoveEmptyLines); break;
            case EditAction.TrimTrailingWhitespace: OnBlock(TextOperations.TrimTrailingWhitespace); break;
            case EditAction.SortLines: OnBlock(l => TextOperations.SortLines(l)); break;
            case EditAction.SortLinesDescending: OnBlock(l => TextOperations.SortLines(l, descending: true)); break;
            case EditAction.RemoveDuplicateLines: OnBlock(TextOperations.RemoveDuplicateLines); break;
            case EditAction.JoinLines: JoinLines(); break;
            case EditAction.UpperCase: OnSelectionText(TextOperations.ToUpper); break;
            case EditAction.LowerCase: OnSelectionText(TextOperations.ToLower); break;
            case EditAction.TitleCase: OnSelectionText(TextOperations.ToTitleCase); break;
            case EditAction.ToggleComment: ToggleComment(); break;
            case EditAction.Indent: OnLines(l => TextOperations.Indent(l, IndentUnit)); break;
            case EditAction.Outdent: OnLines(l => TextOperations.Outdent(l, tab()?.EffectiveIndentSize ?? 4)); break;
        }
    }

    /// <summary>Set by the view from languages.json.</summary>
    public string? LineComment { get; set; }
    public (string Open, string Close)? BlockComment { get; set; }

    private string IndentUnit => tab() is { EffectiveUseTabs: true } ? "\t" : new string(' ', tab()?.EffectiveIndentSize ?? 4);

    public void GoTo(int line, int column)
    {
        line = Math.Clamp(line, 1, Doc.LineCount);
        var docLine = Doc.GetLineByNumber(line);
        column = Math.Clamp(column, 1, docLine.Length + 1);
        Area.ClearSelection();
        Area.Caret.Position = new TextViewPosition(line, column);
        editor.ScrollTo(line, column);
        Area.Caret.BringCaretToView();
        Area.Focus();
    }

    private void OpenSearch(bool replace)
    {
        // Start with the selected word (single line), like most editors.
        var selected = Area.Selection.IsEmpty ? null : Area.Selection.GetText();
        if (!string.IsNullOrEmpty(selected) && !selected.Contains('\n')) search.SearchPattern = selected;
        search.IsReplaceMode = replace;
        search.Open();
        search.Reactivate();
    }

    // ---- line ranges

    /// <summary>First and last line touched by the selection, or the caret's line.</summary>
    private (int First, int Last) SelectedLines()
    {
        if (Area.Selection.IsEmpty)
        {
            var caret = Area.Caret.Line;
            return (caret, caret);
        }
        var segment = Area.Selection.SurroundingSegment;
        var first = Doc.GetLineByOffset(segment.Offset).LineNumber;
        var lastLine = Doc.GetLineByOffset(segment.EndOffset);
        var last = lastLine.LineNumber;
        // A selection ending at the very start of a line doesn't include that line.
        if (last > first && segment.EndOffset == lastLine.Offset) last--;
        return (first, last);
    }

    private string DelimiterOf(DocumentLine line) =>
        line.DelimiterLength > 0 ? Doc.GetText(line.EndOffset, line.DelimiterLength)
        : TextCodec.Delimiter(tab()?.LineEnding is { } e and not LineEnding.Mixed ? e : TextCodec.PlatformDefault);

    private List<string> LinesText(int first, int last) =>
        Enumerable.Range(first, last - first + 1).Select(n => Doc.GetText(Doc.GetLineByNumber(n))).ToList();

    /// <summary>Replaces lines first..last with the result of <paramref name="op"/> and selects it.</summary>
    private void Replace(int first, int last, Func<List<string>, List<string>> op)
    {
        var firstLine = Doc.GetLineByNumber(first);
        var lastLine = Doc.GetLineByNumber(last);
        var delimiter = DelimiterOf(firstLine);
        var result = op(LinesText(first, last));

        using (Doc.RunUpdate())
        {
            if (result.Count == 0)
            {
                // Remove the lines including one line break.
                var start = firstLine.Offset;
                var end = lastLine.EndOffset + lastLine.DelimiterLength;
                if (lastLine.DelimiterLength == 0 && firstLine.PreviousLine is { } prev) start = prev.EndOffset;
                Doc.Remove(start, end - start);
                Area.ClearSelection();
                Area.Caret.Offset = Math.Min(start, Doc.TextLength);
                return;
            }
            var text = string.Join(delimiter, result);
            Doc.Replace(firstLine.Offset, lastLine.EndOffset - firstLine.Offset, text);
            Area.Selection = Selection.Create(Area, firstLine.Offset, firstLine.Offset + text.Length);
        }
    }

    private void OnLines(Func<List<string>, List<string>> op)
    {
        var (first, last) = SelectedLines();
        Replace(first, last, op);
    }

    /// <summary>The selected lines, or the whole file when nothing is selected.</summary>
    private void OnBlock(Func<List<string>, List<string>> op)
    {
        var (first, last) = Area.Selection.IsEmpty ? (1, Doc.LineCount) : SelectedLines();
        Replace(first, last, op);
    }

    private void OnSelectionText(Func<string, string> op)
    {
        if (Area.Selection.IsEmpty)
        {
            // The word at the caret.
            var offset = Area.Caret.Offset;
            var start = TextUtilities.GetNextCaretPosition(Doc, Math.Min(offset + 1, Doc.TextLength), LogicalDirection.Backward, CaretPositioningMode.WordStart);
            var end = TextUtilities.GetNextCaretPosition(Doc, Math.Max(offset - 1, 0), LogicalDirection.Forward, CaretPositioningMode.WordBorder);
            if (start < 0 || end <= start) return;
            Doc.Replace(start, end - start, op(Doc.GetText(start, end - start)));
            Area.Caret.Offset = offset;
            return;
        }
        if (Area.Selection is RectangleSelection)
        {
            using (Doc.RunUpdate())
                foreach (var segment in Area.Selection.Segments.Reverse())
                    Doc.Replace(segment.StartOffset, segment.Length, op(Doc.GetText(segment)));
            return;
        }
        var whole = Area.Selection.SurroundingSegment;
        var replaced = op(Doc.GetText(whole));
        Doc.Replace(whole.Offset, whole.Length, replaced);
        Area.Selection = Selection.Create(Area, whole.Offset, whole.Offset + replaced.Length);
    }

    // ---- line commands

    private void Duplicate()
    {
        if (!Area.Selection.IsEmpty && Area.Selection is not RectangleSelection)
        {
            var segment = Area.Selection.SurroundingSegment;
            var text = Doc.GetText(segment);
            if (!text.Contains('\n') && !text.Contains('\r'))
            {
                Doc.Insert(segment.EndOffset, text); // duplicates the selected text right after it
                return;
            }
        }
        var (first, last) = SelectedLines();
        var lastLine = Doc.GetLineByNumber(last);
        var delimiter = DelimiterOf(Doc.GetLineByNumber(first));
        var block = string.Join(delimiter, LinesText(first, last));
        var caretColumn = Area.Caret.Column;
        Doc.Insert(lastLine.EndOffset, delimiter + block);
        // Caret moves to the copy.
        var target = Math.Min(Area.Caret.Line + (last - first + 1), Doc.LineCount);
        Area.ClearSelection();
        Area.Caret.Position = new TextViewPosition(target, caretColumn);
    }

    private void DeleteLines()
    {
        var (first, last) = SelectedLines();
        Replace(first, last, _ => []);
    }

    private void MoveLines(int direction)
    {
        var (first, last) = SelectedLines();
        if (direction < 0 && first == 1 || direction > 0 && last == Doc.LineCount) return;
        var caret = Area.Caret.Position;
        var hadSelection = !Area.Selection.IsEmpty;

        if (direction < 0)
            Replace(first - 1, last, lines => [.. lines.Skip(1), lines[0]]);
        else
            Replace(first, last + 1, lines => [lines[^1], .. lines.SkipLast(1)]);

        // Keep the moved block selected (or the caret on the moved line).
        var newFirst = first + direction;
        var newLast = last + direction;
        if (hadSelection)
        {
            var start = Doc.GetLineByNumber(newFirst).Offset;
            var end = Doc.GetLineByNumber(newLast).EndOffset;
            Area.Selection = Selection.Create(Area, start, end);
        }
        else
        {
            Area.ClearSelection();
            Area.Caret.Position = new TextViewPosition(caret.Line + direction, caret.Column);
        }
    }

    private void JoinLines()
    {
        var (first, last) = SelectedLines();
        if (first == last && last < Doc.LineCount) last++; // no selection: join with the next line
        Replace(first, last, lines => [TextOperations.JoinLines(lines)]);
    }

    private void ToggleComment()
    {
        if (LineComment is null && BlockComment is null) return;
        var hadSelection = !Area.Selection.IsEmpty;
        var caret = Area.Caret.Position;
        var before = Doc.GetLineByNumber(caret.Line).Length;
        OnLines(lines => TextOperations.ToggleComment(lines, LineComment, BlockComment));
        if (!hadSelection)
        {
            // Keep the caret where it was in the text (shifted by what was added/removed).
            var line = Doc.GetLineByNumber(Math.Min(caret.Line, Doc.LineCount));
            Area.ClearSelection();
            Area.Caret.Position = new TextViewPosition(line.LineNumber, Math.Max(1, caret.Column + line.Length - before));
        }
    }
}
