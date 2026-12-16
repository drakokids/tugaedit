using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using TugaEdit.App.Localization;
using TugaEdit.Core.Text;

namespace TugaEdit.App.ViewModels;

/// <summary>A line of the results list: "relative/path.go:12  the line's text".</summary>
public sealed record SearchResultItem(SearchMatch Match, string RelativePath)
{
    public string Location => $"{RelativePath}:{Match.Line}";
    public string Text => Match.LineText.Trim();
}

/// <summary>
/// Edit > Find in files: searches the project's text files (open tabs with their unsaved text),
/// lists the matches (double click opens the file at the match) and can replace in all of them.
/// </summary>
public sealed partial class FindInFilesViewModel(
    string root,
    Func<string, bool> isText,
    Func<Func<string, string?>> createReader,
    Func<string, int, int, Task> openAt,
    Func<SearchOptions, string, IReadOnlyList<string>, Task<int>> replaceAll,
    Func<string, string, Task<bool>> confirm) : ViewModelBase
{
    private CancellationTokenSource? _cancel;

    public string Root { get; } = root;

    [ObservableProperty] private string _pattern = "";
    [ObservableProperty] private string _replacement = "";
    [ObservableProperty] private bool _matchCase;
    [ObservableProperty] private bool _wholeWord;
    [ObservableProperty] private bool _useRegex;
    [ObservableProperty] private bool _isSearching;
    [ObservableProperty] private string _statusText = "";

    public ObservableCollection<SearchResultItem> Results { get; } = [];

    private SearchOptions Options => new(Pattern, MatchCase, WholeWord, UseRegex);

    [RelayCommand]
    public async Task Search()
    {
        _cancel?.Cancel();
        Results.Clear();
        if (string.IsNullOrEmpty(Pattern)) { StatusText = ""; return; }

        var cancel = _cancel = new CancellationTokenSource();
        var options = Options;
        var readText = createReader(); // on the UI thread: snapshots the open tabs' unsaved text
        IsSearching = true;
        StatusText = Loc.Instance.Plain("FindInFiles_Searching");
        try
        {
            options.ToRegex(); // invalid regex → message, not an exception later
            var matches = await Task.Run(() => ProjectSearch.Search(Root, options, isText, readText, cancel.Token), cancel.Token);
            foreach (var match in matches)
                Results.Add(new SearchResultItem(match, Path.GetRelativePath(Root, match.Path)));
            var files = matches.Select(m => m.Path).Distinct().Count();
            StatusText = matches.Count >= ProjectSearch.MaxMatches
                ? Loc.Instance.Format("FindInFiles_TooMany", matches.Count, files)
                : Loc.Instance.Format("FindInFiles_Found", matches.Count, files);
        }
        catch (OperationCanceledException) { }
        catch (ArgumentException e)
        {
            StatusText = Loc.Instance.Format("FindInFiles_BadPattern", e.Message);
        }
        finally
        {
            if (ReferenceEquals(_cancel, cancel)) IsSearching = false;
        }
    }

    [RelayCommand]
    public async Task ReplaceAll()
    {
        await Search();
        if (Results.Count == 0) return;
        var files = Results.Select(r => r.Match.Path).Distinct().ToList();
        var question = Loc.Instance.Format("FindInFiles_ConfirmReplace", Results.Count, files.Count, Replacement);
        if (!await confirm(Loc.Instance.Plain("FindInFiles_ReplaceAll"), question)) return;

        var changed = await replaceAll(Options, Replacement, files);
        Results.Clear();
        StatusText = Loc.Instance.Format("FindInFiles_Replaced", changed);
    }

    [RelayCommand]
    public Task Open(SearchResultItem? item) =>
        item is null ? Task.CompletedTask : openAt(item.Match.Path, item.Match.Line, item.Match.Column);

    public void Cancel() => _cancel?.Cancel();
}
