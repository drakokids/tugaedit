using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.Input;
using TugaEdit.App.Localization;
using TugaEdit.Core.Archives;
using TugaEdit.Core.Models;

namespace TugaEdit.App.ViewModels;

/// <summary>Preview of a file that is not edited in the app (image, video, audio, 3D, ...).</summary>
public sealed partial class MediaTabViewModel : TabViewModel
{
    private readonly Action<string, FileCategory> _openExternal;

    public MediaTabViewModel(string filePath, FileCategory category, bool tooLarge, Action<string, FileCategory> openExternal)
        : base(filePath, isPreview: true)
    {
        Category = category;
        TooLarge = tooLarge;
        _openExternal = openExternal;
        SizeText = FormatSize(FileStore.Length(filePath));

        if (category == FileCategory.Image && !tooLarge)
        {
            try
            {
                // Also works for images inside a .zip / .7z.
                using var stream = new MemoryStream(FileStore.ReadAllBytes(filePath));
                Image = new Bitmap(stream);
            }
            catch (Exception) { Image = null; } // format not supported by Skia: show the info card instead
        }
    }

    public FileCategory Category { get; }
    public bool TooLarge { get; }
    public Bitmap? Image { get; }
    public bool HasImage => Image is not null;
    public string SizeText { get; }

    public string CategoryText => Loc.Instance.Plain($"Category_{Category}");

    public string Message => Loc.Instance.Plain(TooLarge ? "Media_TooLarge" : "Media_NoPreview");

    protected override void RefreshTexts()
    {
        base.RefreshTexts();
        OnPropertyChanged(nameof(CategoryText));
        OnPropertyChanged(nameof(Message));
    }

    [RelayCommand]
    private void OpenExternal() => _openExternal(FilePath!, Category);

    internal static string FormatSize(long bytes)
    {
        string[] units = ["B", "KB", "MB", "GB"];
        double size = bytes;
        var unit = 0;
        while (size >= 1024 && unit < units.Length - 1) { size /= 1024; unit++; }
        return $"{size:0.#} {units[unit]}";
    }

    public override void Dispose()
    {
        Image?.Dispose();
        base.Dispose();
    }
}
