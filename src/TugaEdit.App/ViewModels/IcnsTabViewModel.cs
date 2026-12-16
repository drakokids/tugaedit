using System.Collections.ObjectModel;
using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using TugaEdit.App.Localization;
using TugaEdit.App.Services;
using TugaEdit.Core.Imaging;
using TugaEdit.Core.Models;
using TugaEdit.Core.Resources;

namespace TugaEdit.App.ViewModels;

/// <summary>One element of an .icns file in the editor's gallery.</summary>
public sealed class IcnsItemViewModel(IcnsElement element, RgbaImage? image) : IDisposable
{
    public IcnsElement Element { get; } = element;
    public string Code => Element.Code.Trim();
    public RgbaImage? Image { get; } = image;
    public Bitmap? Bitmap { get; } = ImageBridge.ToBitmap(image);
    public bool IsImage => Element.Type?.IsImage == true;

    /// <summary>Size to draw at: the image's own size in logical pixels, capped so 1024 fits.</summary>
    public double DisplaySize => Math.Min(Image?.Width ?? 64, 256);

    public string Label => Element.Type?.Label ?? Code;

    public string Details
    {
        get
        {
            var format = Element.IsJpeg2000 ? "JPEG 2000"
                : PngCodec.IsPng(Element.Data) ? "PNG"
                : Element.Type?.Encoding switch
                {
                    IcnsEncoding.Rgb => "RGB",
                    IcnsEncoding.Argb => "ARGB",
                    IcnsEncoding.Mask => Loc.Instance.Plain("Icns_Mask"),
                    _ => Loc.Instance.Plain("Icns_Other"),
                };
            return $"{Code} · {format} · {MediaTabViewModel.FormatSize(Element.Data.Length)}";
        }
    }

    public void Dispose() => Bitmap?.Dispose();
}

/// <summary>An Apple .icns file: every size it holds, with replace / add / remove / export / generate.</summary>
public sealed partial class IcnsTabViewModel : ResourceTabViewModel
{
    private readonly IcnsFile _file;

    public IcnsTabViewModel(string filePath, IcnsFile file, bool isPreview, IDialogService dialogs, Action<string, FileCategory> openExternal)
        : base(filePath, isPreview, dialogs, openExternal)
    {
        _file = file;
        Rebuild();
    }

    public ObservableCollection<IcnsItemViewModel> Items { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelection), nameof(CanExportSelected))]
    [NotifyCanExecuteChangedFor(nameof(ReplaceSelectedCommand), nameof(RemoveSelectedCommand), nameof(ExportSelectedCommand))]
    private IcnsItemViewModel? _selected;

    public bool HasSelection => Selected is not null;
    public bool CanExportSelected => Selected is not null;

    /// <summary>Image types the file doesn't have yet (offered by "Add size").</summary>
    public IReadOnlyList<IcnsType> MissingTypes =>
        IcnsType.All.Where(t => t.IsImage && _file.Find(t.Code) is null).ToList();

    public override string KindText => Loc.Instance.Plain("Icns_Kind");

    public string SummaryText => Loc.Instance.Format("Icns_Summary", Items.Count(i => i.IsImage));

    public override byte[] Serialize() => _file.Serialize();

    internal IcnsFile File => _file;

    private void Rebuild()
    {
        var code = Selected?.Code;
        foreach (var item in Items) item.Dispose();
        Items.Clear();
        // Images first, largest first; masks and other elements after.
        foreach (var element in _file.Elements
                     .OrderBy(e => e.Type?.IsImage == true ? 0 : 1)
                     .ThenByDescending(e => e.Type?.Pixels ?? 0))
            Items.Add(new IcnsItemViewModel(element, _file.Decode(element)));
        Selected = Items.FirstOrDefault(i => i.Code == code) ?? Items.FirstOrDefault();
        OnPropertyChanged(nameof(MissingTypes));
        OnPropertyChanged(nameof(SummaryText));
    }

    protected override void RefreshTexts()
    {
        base.RefreshTexts();
        OnPropertyChanged(nameof(SummaryText));
        Rebuild();
    }

    protected override void OnEditableChanged()
    {
        ReplaceSelectedCommand.NotifyCanExecuteChanged();
        RemoveSelectedCommand.NotifyCanExecuteChanged();
    }

    private bool CanChangeSelected() => CanEdit && Selected is { IsImage: true };

    /// <summary>Replaces the selected size with a picture (scaled to that size).</summary>
    [RelayCommand(CanExecute = nameof(CanChangeSelected))]
    private Task ReplaceSelected() => RunAsync(async () =>
    {
        if (Selected is not { } item || await PickPictureAsync() is not { } picture) return;
        _file.SetImage(item.Element.Code, picture);
        Changed();
    });

    /// <summary>Adds a size the file doesn't have, from a picture.</summary>
    [RelayCommand]
    private Task AddSize(IcnsType? type) => RunAsync(async () =>
    {
        if (type is null || !CanEdit || await PickPictureAsync() is not { } picture) return;
        _file.SetImage(type.Code, picture);
        Changed();
        Selected = Items.FirstOrDefault(i => i.Code == type.Code.Trim());
    });

    /// <summary>Replaces every image with the standard set (16 to 1024) made from one picture.</summary>
    [RelayCommand]
    private Task GenerateAll() => RunAsync(async () =>
    {
        if (!CanEdit || await PickPictureAsync() is not { } picture) return;
        if (picture.Width < 1024 || picture.Height < 1024)
            Message = Loc.Instance.Format("Icns_SmallPicture", picture.Width, picture.Height);
        _file.GenerateFrom(picture);
        Changed();
    });

    [RelayCommand(CanExecute = nameof(CanChangeSelected))]
    private void RemoveSelected()
    {
        if (Selected is not { } item) return;
        _file.Remove(item.Element);
        Changed();
    }

    /// <summary>Saves the selected element: images as PNG, anything else as its raw bytes.</summary>
    [RelayCommand(CanExecute = nameof(CanExportSelected))]
    private Task ExportSelected() => RunAsync(async () =>
    {
        if (Selected is not { } item) return;
        var name = Path.GetFileNameWithoutExtension(FilePath) + "_" + item.Code;
        if (PngCodec.IsPng(item.Element.Data)) await ExportAsync(name + ".png", item.Element.Data);
        else if (item.Image is { } image) await ExportAsync(name + ".png", PngCodec.Encode(image));
        else await ExportAsync(name + (item.Element.IsJpeg2000 ? ".jp2" : ".bin"), item.Element.Data);
    });

    private async Task<RgbaImage?> PickPictureAsync()
    {
        if (await PickFileAsync() is not { } file) return null;
        return ImageBridge.Decode(file.Data) ?? throw new InvalidDataException(Loc.Instance.Plain("Res_NotAnImage"));
    }

    private void Changed()
    {
        MarkDirty();
        Rebuild();
    }

    public override void Dispose()
    {
        foreach (var item in Items) item.Dispose();
        base.Dispose();
    }
}
