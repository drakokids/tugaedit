using AvaloniaEdit.Document;
using CommunityToolkit.Mvvm.ComponentModel;
using TugaEdit.App.Localization;

namespace TugaEdit.App.ViewModels;

/// <summary>A text file in the code editor. In preview mode it is read-only until "Edit" is pressed.</summary>
public sealed partial class EditorTabViewModel : TabViewModel
{
    private static int _untitledCounter;
    private readonly int _untitledNumber;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Header))]
    private bool _isDirty;

    public EditorTabViewModel(string? filePath = null, string content = "", bool isPreview = false)
        : base(filePath, isPreview)
    {
        if (filePath is null) _untitledNumber = Interlocked.Increment(ref _untitledCounter);
        Document = new TextDocument(content);
        Document.TextChanged += (_, _) =>
        {
            IsDirty = true;
            ContentChanged?.Invoke(this, EventArgs.Empty);
        };
    }

    public TextDocument Document { get; }

    /// <summary>Raised on every edit (used to refresh the web preview).</summary>
    public event EventHandler? ContentChanged;

    public string Text => Document.Text;

    public override string Title => FilePath is null ? Loc.Instance.Format("Untitled", _untitledNumber) : base.Title;

    /// <summary>Tab header: title plus a dot when there are unsaved changes.</summary>
    public override string Header => IsDirty ? $"{Title} ●" : Title;
}
