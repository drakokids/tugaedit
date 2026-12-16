using CommunityToolkit.Mvvm.ComponentModel;
using TugaEdit.App.Localization;

namespace TugaEdit.App.ViewModels;

/// <summary>
/// A tab in the editor area. A tab with <see cref="IsPreview"/> is the temporary "single-click" tab:
/// there is at most one, it is always the first tab, and the next single click replaces it.
/// </summary>
public abstract partial class TabViewModel : ViewModelBase, IDisposable
{
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Title), nameof(Header))]
    private string? _filePath;

    [ObservableProperty]
    private bool _isPreview;

    protected TabViewModel(string? filePath, bool isPreview)
    {
        _filePath = filePath;
        _isPreview = isPreview;
        Loc.Instance.PropertyChanged += OnLanguageChanged;
    }

    public virtual string Title => FilePath is null ? "" : Path.GetFileName(FilePath);

    public virtual string Header => Title;

    public string? ToolTip => FilePath;

    /// <summary>
    /// A file as it was in a git commit (history): read-only, never saved, not reopened at startup and
    /// not "the" tab of its path.
    /// </summary>
    public virtual bool IsSnapshot => false;

    private void OnLanguageChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e) => RefreshTexts();

    /// <summary>Re-raises change notifications for translated texts after a language switch.</summary>
    protected virtual void RefreshTexts()
    {
        OnPropertyChanged(nameof(Title));
        OnPropertyChanged(nameof(Header));
    }

    public virtual void Dispose()
    {
        Loc.Instance.PropertyChanged -= OnLanguageChanged;
        GC.SuppressFinalize(this);
    }
}
