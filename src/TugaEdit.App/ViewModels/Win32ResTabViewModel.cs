using System.Collections.ObjectModel;
using System.Globalization;
using System.Text;
using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using TugaEdit.App.Localization;
using TugaEdit.App.Services;
using TugaEdit.Core.Imaging;
using TugaEdit.Core.Models;
using TugaEdit.Core.Resources;

namespace TugaEdit.App.ViewModels;

/// <summary>A resource type in the tree (ICON, STRINGTABLE, MYDATA...) with its entries.</summary>
public sealed class ResTypeNodeViewModel(string name, IReadOnlyList<ResEntryViewModel> entries)
{
    public string Name { get; } = name;
    public IReadOnlyList<ResEntryViewModel> Entries { get; } = entries;
    public string Header => $"{Name} ({Entries.Count})";
}

/// <summary>
/// An entry of the tree: one resource, or (for STRINGTABLE) all the string blocks of one language, which
/// the editor shows and edits as one table.
/// </summary>
public sealed class ResEntryViewModel(Win32Resource? resource, ushort language, string name)
{
    public Win32Resource? Resource { get; } = resource;
    public ushort Language { get; } = language;
    public string Name { get; } = name;
    public bool IsStringTable => Resource is null;
    public string LanguageText => Win32ResTabViewModel.LanguageName(Language);
    public string Header => $"{Name}  [{LanguageText}]";
}

/// <summary>An image of the selected resource (icon/cursor group image, bitmap, picture in RCDATA).</summary>
public sealed class ResImageViewModel(Bitmap? bitmap, int width, int height, string details) : IDisposable
{
    public Bitmap? Bitmap { get; } = bitmap;
    public double DisplayWidth { get; } = Math.Min(Math.Max(width, 16), 256);
    public double DisplayHeight { get; } = Math.Min(Math.Max(height, 16), 256);
    public string Details { get; } = details;
    public bool HasBitmap => Bitmap is not null;
    public void Dispose() => Bitmap?.Dispose();
}

/// <summary>Base of what the right-hand side shows for the selected entry.</summary>
public abstract class ResDetailViewModel : ObservableObject, IDisposable
{
    public virtual void Dispose() { }
}

public sealed class ResImagesDetail(IReadOnlyList<ResImageViewModel> images, string? note) : ResDetailViewModel
{
    public IReadOnlyList<ResImageViewModel> Images { get; } = images;
    public string? Note { get; } = note;
    public bool HasNote => !string.IsNullOrEmpty(Note);
    public override void Dispose() { foreach (var i in Images) i.Dispose(); }
}

public sealed class ResHexDetail(string text) : ResDetailViewModel
{
    public string Text { get; } = text;
}

/// <summary>A text resource (manifest, HTML, text in RCDATA), edited as UTF-8 (or UTF-16 when it was).</summary>
public sealed partial class ResTextDetail(string text, bool canEdit, Action<string> apply) : ResDetailViewModel
{
    private bool _loaded = true;

    [ObservableProperty]
    private string _text = text;

    public bool IsReadOnly { get; } = !canEdit;

    partial void OnTextChanged(string value)
    {
        if (_loaded) apply(value);
    }

    public override void Dispose() => _loaded = false;
}

/// <summary>A row of the string table.</summary>
public sealed partial class ResStringViewModel(ResStringsDetail owner, string id, string text) : ObservableObject
{
    [ObservableProperty]
    private string _id = id;

    [ObservableProperty]
    private string _text = text;

    partial void OnIdChanged(string value) => owner.Apply();
    partial void OnTextChanged(string value) => owner.Apply();
}

/// <summary>The strings of one language; every change rebuilds the STRINGTABLE blocks.</summary>
public sealed partial class ResStringsDetail : ResDetailViewModel
{
    private readonly Func<IReadOnlyDictionary<ushort, string>, string?> _apply;
    private bool _loading;

    public ResStringsDetail(SortedDictionary<ushort, string> strings, bool canEdit, Func<IReadOnlyDictionary<ushort, string>, string?> apply)
    {
        _apply = apply;
        CanEdit = canEdit;
        _loading = true;
        foreach (var (id, text) in strings) Rows.Add(new ResStringViewModel(this, id.ToString(CultureInfo.InvariantCulture), text));
        _loading = false;
    }

    public bool CanEdit { get; }
    public bool IsReadOnly => !CanEdit;
    public ObservableCollection<ResStringViewModel> Rows { get; } = [];

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RemoveRowCommand))]
    private ResStringViewModel? _selectedRow;

    /// <summary>Why the table can't be applied (bad or repeated id), shown under it.</summary>
    [ObservableProperty]
    private string _error = "";

    [RelayCommand]
    private void AddRow()
    {
        if (!CanEdit) return;
        var used = Rows.Select(r => ushort.TryParse(r.Id, out var n) ? n : -1).ToHashSet();
        var next = Enumerable.Range(1, ushort.MaxValue).First(i => !used.Contains(i));
        var row = new ResStringViewModel(this, next.ToString(CultureInfo.InvariantCulture), Loc.Instance.Plain("Res_NewString"));
        Rows.Add(row);
        SelectedRow = row;
        Apply();
    }

    private bool CanRemoveRow() => CanEdit && SelectedRow is not null;

    [RelayCommand(CanExecute = nameof(CanRemoveRow))]
    private void RemoveRow()
    {
        if (SelectedRow is not { } row) return;
        Rows.Remove(row);
        Apply();
    }

    internal void Apply()
    {
        if (_loading || !CanEdit) return;
        var strings = new Dictionary<ushort, string>();
        foreach (var row in Rows)
        {
            if (!ushort.TryParse(row.Id.Trim(), out var id))
            {
                Error = Loc.Instance.Format("Res_BadStringId", row.Id);
                return;
            }
            if (!strings.TryAdd(id, row.Text))
            {
                Error = Loc.Instance.Format("Res_DuplicateStringId", id);
                return;
            }
        }
        Error = _apply(strings) ?? "";
    }
}

/// <summary>A key/value of the version's StringFileInfo.</summary>
public sealed partial class ResVersionValueViewModel(ResVersionDetail owner, string key, string value) : ObservableObject
{
    [ObservableProperty]
    private string _key = key;

    [ObservableProperty]
    private string _value = value;

    partial void OnKeyChanged(string value) => owner.Apply();
    partial void OnValueChanged(string value) => owner.Apply();
}

/// <summary>VERSIONINFO: the binary file/product versions and the texts of the first string table.</summary>
public sealed partial class ResVersionDetail : ResDetailViewModel
{
    private readonly Win32VersionInfo _info;
    private readonly Action<Win32VersionInfo> _apply;
    private readonly bool _loading;

    public ResVersionDetail(Win32VersionInfo info, bool canEdit, Action<Win32VersionInfo> apply)
    {
        _info = info;
        _apply = apply;
        CanEdit = canEdit;
        _loading = true;
        if (info.StringTables.Count == 0) info.StringTables.Add(new VersionStringTable());
        _fileVersion = Win32VersionInfo.FormatVersion(info.FileVersion);
        _productVersion = Win32VersionInfo.FormatVersion(info.ProductVersion);
        _tableKey = info.StringTables[0].Key;
        foreach (var (k, v) in info.StringTables[0].Values) Values.Add(new ResVersionValueViewModel(this, k, v));
        _loading = false;
    }

    public bool CanEdit { get; }
    public bool IsReadOnly => !CanEdit;

    [ObservableProperty]
    private string _fileVersion;

    [ObservableProperty]
    private string _productVersion;

    /// <summary>Language + code page of the string table, e.g. 040904B0.</summary>
    [ObservableProperty]
    private string _tableKey;

    public ObservableCollection<ResVersionValueViewModel> Values { get; } = [];

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RemoveValueCommand))]
    private ResVersionValueViewModel? _selectedValue;

    [ObservableProperty]
    private string _error = "";

    partial void OnFileVersionChanged(string value) => Apply();
    partial void OnProductVersionChanged(string value) => Apply();
    partial void OnTableKeyChanged(string value) => Apply();

    [RelayCommand]
    private void AddValue()
    {
        if (!CanEdit) return;
        var key = Win32VersionInfo.StandardKeys.FirstOrDefault(k => Values.All(v => v.Key != k)) ?? "Comments";
        var row = new ResVersionValueViewModel(this, key, "");
        Values.Add(row);
        SelectedValue = row;
        Apply();
    }

    private bool CanRemoveValue() => CanEdit && SelectedValue is not null;

    [RelayCommand(CanExecute = nameof(CanRemoveValue))]
    private void RemoveValue()
    {
        if (SelectedValue is not { } row) return;
        Values.Remove(row);
        Apply();
    }

    internal void Apply()
    {
        if (_loading || !CanEdit) return;
        if (!Win32VersionInfo.TryParseVersion(FileVersion, out var file) || !Win32VersionInfo.TryParseVersion(ProductVersion, out var product))
        {
            Error = Loc.Instance.Plain("Res_BadVersion");
            return;
        }
        if (TableKey.Trim().Length != 8 || !uint.TryParse(TableKey.Trim(), NumberStyles.HexNumber, null, out var langCp))
        {
            Error = Loc.Instance.Plain("Res_BadTableKey");
            return;
        }
        Error = "";
        _info.FileVersion = file;
        _info.ProductVersion = product;
        var table = _info.StringTables[0];
        table.Key = TableKey.Trim().ToUpperInvariant();
        table.Values.Clear();
        table.Values.AddRange(Values.Where(v => v.Key.Trim().Length > 0).Select(v => new KeyValuePair<string, string>(v.Key.Trim(), v.Value)));
        // The translation list follows the table's language and code page.
        var translation = (langCp >> 16) | ((langCp & 0xFFFF) << 16);
        if (_info.Translations.Count == 0) _info.Translations.Add(translation);
        else _info.Translations[0] = translation;
        _apply(_info);
    }
}

/// <summary>
/// A compiled Windows resource file (.res): resources grouped by type, a preview/editor for the selected one,
/// and add / replace / export / rename / remove.
/// </summary>
public sealed partial class Win32ResTabViewModel : ResourceTabViewModel
{
    private readonly Win32ResFile _file;

    public Win32ResTabViewModel(string filePath, Win32ResFile file, bool isPreview, IDialogService dialogs, Action<string, FileCategory> openExternal)
        : base(filePath, isPreview, dialogs, openExternal)
    {
        _file = file;
        Rebuild(null);
    }

    internal Win32ResFile File => _file;

    public ObservableCollection<ResTypeNodeViewModel> Types { get; } = [];

    /// <summary>Tree selection: a type node or an entry.</summary>
    [ObservableProperty]
    private object? _selectedNode;

    public ResEntryViewModel? SelectedEntry => SelectedNode as ResEntryViewModel;

    [ObservableProperty]
    private ResDetailViewModel? _detail;

    public bool HasSelection => SelectedEntry is not null;

    public override string KindText => Loc.Instance.Plain("Res_Kind");

    /// <summary>Entries shown in the tree (an icon group counts once, a language's string table once).</summary>
    public string SummaryText => Loc.Instance.Format("Res_Summary", Types.Sum(t => t.Entries.Count));

    public override byte[] Serialize() => _file.Serialize();

    partial void OnSelectedNodeChanged(object? value)
    {
        OnPropertyChanged(nameof(SelectedEntry));
        OnPropertyChanged(nameof(HasSelection));
        NotifyCommands();
        ShowDetail();
    }

    protected override void OnEditableChanged()
    {
        NotifyCommands();
        ShowDetail();
    }

    private void NotifyCommands()
    {
        ReplaceSelectedCommand.NotifyCanExecuteChanged();
        RemoveSelectedCommand.NotifyCanExecuteChanged();
        RenameSelectedCommand.NotifyCanExecuteChanged();
        ExportSelectedCommand.NotifyCanExecuteChanged();
    }

    protected override void RefreshTexts()
    {
        base.RefreshTexts();
        OnPropertyChanged(nameof(SummaryText));
        Rebuild(SelectedEntry);
    }

    /// <summary>Language id with its culture name, e.g. "1033 en-US"; 0 = neutral.</summary>
    public static string LanguageName(ushort language)
    {
        if (language == 0) return "0 " + Loc.Instance.Plain("Res_Neutral");
        try
        {
            var culture = CultureInfo.GetCultureInfo(language);
            return $"{language} {culture.Name}";
        }
        catch (CultureNotFoundException)
        {
            return language.ToString(CultureInfo.InvariantCulture);
        }
    }

    // ---------------------------------------------------------------- tree

    private void Rebuild(ResEntryViewModel? keep)
    {
        var inGroups = _file.ImagesInGroups();
        var types = new List<ResTypeNodeViewModel>();
        foreach (var group in _file.Resources.Where(r => !inGroups.Contains(r)).GroupBy(r => r.Type))
        {
            List<ResEntryViewModel> entries = group.Key.Number == ResType.String
                ? group.Select(r => r.Language).Distinct().Select(l => new ResEntryViewModel(null, l, "STRINGTABLE")).ToList()
                : group.Select(r => new ResEntryViewModel(r, r.Language, r.Name.ToString())).ToList();
            types.Add(new ResTypeNodeViewModel(ResType.NameOf(group.Key), entries));
        }
        Types.Clear();
        foreach (var t in types.OrderBy(t => TypeOrder(t.Name))) Types.Add(t);

        var all = Types.SelectMany(t => t.Entries).ToList();
        SelectedNode = keep is null ? all.FirstOrDefault()
            : all.FirstOrDefault(e => keep.Resource is not null ? ReferenceEquals(e.Resource, keep.Resource) : e.IsStringTable && e.Language == keep.Language)
              ?? all.FirstOrDefault();
        OnPropertyChanged(nameof(SummaryText));
    }

    private static int TypeOrder(string name) => name switch
    {
        "GROUP_ICON" => 0,
        "VERSIONINFO" => 1,
        "MANIFEST" => 2,
        "STRINGTABLE" => 3,
        "BITMAP" => 4,
        "GROUP_CURSOR" => 5,
        _ => 10,
    };

    // ---------------------------------------------------------------- detail

    private void ShowDetail()
    {
        Detail?.Dispose();
        Detail = SelectedEntry is { } entry ? CreateDetail(entry) : null;
    }

    private ResDetailViewModel CreateDetail(ResEntryViewModel entry)
    {
        if (entry.IsStringTable)
            return new ResStringsDetail(Win32StringTable.Read(_file, entry.Language), CanEdit, strings =>
            {
                Win32StringTable.Write(_file, entry.Language, strings);
                MarkDirty();
                return null;
            });

        var r = entry.Resource!;
        if (Win32ResFile.IsGroup(r))
        {
            var cursor = r.Is(ResType.GroupCursor);
            var images = _file.GroupImages(r).Select(i =>
            {
                var ico = i.ToIcoImage(cursor);
                var details = $"{i.Width}×{i.Height} · {i.BitCount} bits · #{i.Id}"
                              + (ico is { IsPng: true } ? " · PNG" : "")
                              + (cursor && ico is not null ? $" · hotspot {ico.HotspotX},{ico.HotspotY}" : "")
                              + (i.Resource is null ? " · " + Loc.Instance.Plain("Res_Missing") : "");
                return new ResImageViewModel(ImageBridge.ToBitmap(ico?.Decode()), i.Width, i.Height, details);
            }).ToList();
            return new ResImagesDetail(images, null);
        }
        if (r.Is(ResType.Icon) || r.Is(ResType.Cursor))
        {
            var ico = r.Is(ResType.Cursor) && r.Data.Length > 4 ? IcoImage.FromData(r.Data[4..]) : IcoImage.FromData(r.Data);
            return new ResImagesDetail([new ResImageViewModel(ImageBridge.ToBitmap(ico.Decode()), ico.Width, ico.Height, $"{ico.Width}×{ico.Height} · {ico.BitCount} bits")], null);
        }
        if (r.Is(ResType.Bitmap))
        {
            var image = DibCodec.Decode(r.Data);
            var info = DibCodec.ReadInfo(r.Data, false);
            var details = info is { } i ? $"{i.Width}×{i.Height} · {i.BitCount} bits" : "";
            return new ResImagesDetail([new ResImageViewModel(ImageBridge.ToBitmap(image), info?.Width ?? 64, info?.Height ?? 64, details)],
                image is null ? Loc.Instance.Plain("Res_NoPreview") : null);
        }
        if (r.Is(ResType.Version))
        {
            try
            {
                return new ResVersionDetail(Win32VersionInfo.Parse(r.Data), CanEdit, info =>
                {
                    r.Data = info.Serialize();
                    MarkDirty();
                });
            }
            catch (InvalidDataException)
            {
                return new ResHexDetail(HexDump(r.Data));
            }
        }
        if (PictureFormat(r.Data) is { } format)
        {
            var bitmap = ImageBridge.ToBitmap(r.Data);
            var size = bitmap?.PixelSize;
            return new ResImagesDetail([new ResImageViewModel(bitmap, size?.Width ?? 64, size?.Height ?? 64,
                $"{format} · {MediaTabViewModel.FormatSize(r.Data.Length)}" + (size is { } s ? $" · {s.Width}×{s.Height}" : ""))], null);
        }
        if (DecodeText(r) is { } text)
        {
            var utf16 = text.Utf16;
            var bom = text.Bom;
            return new ResTextDetail(text.Text, CanEdit, value =>
            {
                r.Data = utf16 ? [.. (bom ? new byte[] { 0xFF, 0xFE } : []), .. Encoding.Unicode.GetBytes(value)]
                               : [.. (bom ? new byte[] { 0xEF, 0xBB, 0xBF } : []), .. Encoding.UTF8.GetBytes(value)];
                MarkDirty();
            });
        }
        return new ResHexDetail(HexDump(r.Data));
    }

    /// <summary>"PNG", "JPEG"... for data that is a picture file (Lazarus and Delphi keep images in RCDATA).</summary>
    private static string? PictureFormat(byte[] data)
    {
        var d = data.AsSpan();
        if (PngCodec.IsPng(d)) return "PNG";
        if (d.Length > 3 && d[0] == 0xFF && d[1] == 0xD8 && d[2] == 0xFF) return "JPEG";
        if (d.Length > 6 && (d[..6].SequenceEqual("GIF87a"u8) || d[..6].SequenceEqual("GIF89a"u8))) return "GIF";
        if (DibCodec.IsBmpFile(d)) return "BMP";
        if (IcoFile.IsIco(d) && d.Length > 22) return "ICO";
        return null;
    }

    private sealed record DecodedText(string Text, bool Utf16, bool Bom);

    /// <summary>Text resources: manifest/HTML always, anything else when it is clean UTF-8 or UTF-16 text.</summary>
    private static DecodedText? DecodeText(Win32Resource r)
    {
        var data = r.Data;
        if (data.Length >= 2 && data[0] == 0xFF && data[1] == 0xFE) return new DecodedText(Encoding.Unicode.GetString(data, 2, data.Length - 2), true, true);
        var bom = data.Length >= 3 && data[0] == 0xEF && data[1] == 0xBB && data[2] == 0xBF;
        var body = bom ? data[3..] : data;
        var always = r.Is(ResType.Manifest) || r.Is(ResType.Html) || r.Is(ResType.DlgInclude);
        try
        {
            var text = new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(body);
            if (always || (text.Length > 0 && text.All(c => c >= ' ' || c is '\t' or '\r' or '\n')))
                return new DecodedText(text, false, bom);
        }
        catch (DecoderFallbackException)
        {
            if (always) return new DecodedText(Encoding.Latin1.GetString(body), false, bom);
        }
        return null;
    }

    private const int HexLimit = 64 * 1024;

    internal static string HexDump(byte[] data)
    {
        var sb = new StringBuilder();
        var length = Math.Min(data.Length, HexLimit);
        for (var offset = 0; offset < length; offset += 16)
        {
            sb.Append(offset.ToString("X8", CultureInfo.InvariantCulture)).Append("  ");
            for (var i = 0; i < 16; i++)
            {
                sb.Append(offset + i < length ? data[offset + i].ToString("X2", CultureInfo.InvariantCulture) + " " : "   ");
                if (i == 7) sb.Append(' ');
            }
            sb.Append(' ');
            for (var i = 0; i < 16 && offset + i < length; i++)
            {
                var b = data[offset + i];
                sb.Append(b is >= 32 and < 127 ? (char)b : '.');
            }
            sb.AppendLine();
        }
        if (data.Length > HexLimit) sb.AppendLine(Loc.Instance.Format("Res_HexTruncated", MediaTabViewModel.FormatSize(data.Length)));
        return sb.ToString();
    }

    // ---------------------------------------------------------------- actions

    private bool CanChangeSelected() => CanEdit && SelectedEntry is not null;
    private bool CanExport() => SelectedEntry is not null;

    /// <summary>Adds a resource of the given kind: icon, cursor, bitmap, manifest, version, strings, file.</summary>
    [RelayCommand]
    private Task Add(string? kind) => RunAsync(async () =>
    {
        if (!CanEdit) return;
        var language = _file.DefaultLanguage;
        switch (kind)
        {
            case "icon" or "cursor":
            {
                var cursor = kind == "cursor";
                if (await PickFileAsync() is not { } f) return;
                var images = ImagesFrom(f.Data, cursor);
                var suggested = cursor ? NextNumber(ResType.GroupCursor)
                    : _file.Resources.Any(r => r.Is(ResType.GroupIcon)) ? NextNumber(ResType.GroupIcon) : "MAINICON";
                if (await AskNameAsync(suggested) is not { } name) return;
                Select(_file.ImportGroup(name, language, images, cursor));
                break;
            }
            case "bitmap":
            {
                if (await PickFileAsync() is not { } f) return;
                var dib = BitmapFrom(f.Data);
                if (await AskNameAsync(Path.GetFileNameWithoutExtension(f.Path)) is not { } name) return;
                AddResource(new Win32Resource { Type = ResId.Of(ResType.Bitmap), Name = name, Language = language, Data = dib });
                break;
            }
            case "manifest":
                AddResource(new Win32Resource
                {
                    Type = ResId.Of(ResType.Manifest), Name = ResId.Of(1), Language = language, MemoryFlags = 0x30,
                    Data = Encoding.UTF8.GetBytes(DefaultManifest),
                });
                break;
            case "version":
                AddResource(new Win32Resource
                {
                    Type = ResId.Of(ResType.Version), Name = ResId.Of(1), Language = language, MemoryFlags = 0x30,
                    Data = Win32VersionInfo.CreateDefault(language == 0 ? (ushort)1033 : language).Serialize(),
                });
                break;
            case "strings":
            {
                if (await AskLanguageAsync(language) is not { } lang) return;
                var strings = Win32StringTable.Read(_file, lang);
                if (strings.Count == 0) strings[1] = Loc.Instance.Plain("Res_NewString");
                Win32StringTable.Write(_file, lang, strings);
                MarkDirty();
                Rebuild(new ResEntryViewModel(null, lang, "STRINGTABLE"));
                break;
            }
            default: // any file as RCDATA
            {
                if (await PickFileAsync() is not { } f) return;
                if (await AskNameAsync(Path.GetFileNameWithoutExtension(f.Path)) is not { } name) return;
                AddResource(new Win32Resource { Type = ResId.Of(ResType.RcData), Name = name, Language = language, Data = f.Data });
                break;
            }
        }
    });

    private const string DefaultManifest =
        """
        <?xml version="1.0" encoding="UTF-8" standalone="yes"?>
        <assembly xmlns="urn:schemas-microsoft-com:asm.v1" manifestVersion="1.0">
          <assemblyIdentity type="win32" name="App" version="1.0.0.0" />
          <trustInfo xmlns="urn:schemas-microsoft-com:asm.v3">
            <security>
              <requestedPrivileges>
                <requestedExecutionLevel level="asInvoker" uiAccess="false" />
              </requestedPrivileges>
            </security>
          </trustInfo>
          <application xmlns="urn:schemas-microsoft-com:asm.v3">
            <windowsSettings>
              <dpiAware xmlns="http://schemas.microsoft.com/SMI/2005/WindowsSettings">true</dpiAware>
            </windowsSettings>
          </application>
        </assembly>
        """;

    /// <summary>Replaces the selected resource's content with a file (icons/cursors/bitmaps convert pictures).</summary>
    [RelayCommand(CanExecute = nameof(CanChangeSelected))]
    private Task ReplaceSelected() => RunAsync(async () =>
    {
        if (SelectedEntry is not { Resource: { } r } || await PickFileAsync() is not { } f) return;
        if (Win32ResFile.IsGroup(r))
        {
            Select(_file.ImportGroup(r.Name, r.Language, ImagesFrom(f.Data, r.Is(ResType.GroupCursor)), r.Is(ResType.GroupCursor)));
            return;
        }
        if (r.Is(ResType.Bitmap)) r.Data = BitmapFrom(f.Data);
        else if (r.Is(ResType.Version)) r.Data = Win32VersionInfo.Parse(f.Data).Serialize(); // must be a valid VERSIONINFO
        else r.Data = f.Data;
        MarkDirty();
        Rebuild(SelectedEntry);
    });

    [RelayCommand(CanExecute = nameof(CanExport))]
    private Task ExportSelected() => RunAsync(async () =>
    {
        if (SelectedEntry is not { } entry) return;
        var baseName = SafeFileName(entry.IsStringTable ? $"strings_{entry.Language}" : entry.Name.TrimStart('#'));
        if (entry.IsStringTable)
        {
            await ExportAsync(baseName + ".rc", Encoding.UTF8.GetBytes(StringTableAsRc(entry.Language)));
            return;
        }
        var r = entry.Resource!;
        if (Win32ResFile.IsGroup(r)) await ExportAsync(baseName + (r.Is(ResType.GroupCursor) ? ".cur" : ".ico"), _file.ExportGroup(r));
        else if (r.Is(ResType.Bitmap)) await ExportAsync(baseName + ".bmp", DibCodec.BmpFileFromDib(r.Data));
        else if (r.Is(ResType.Manifest)) await ExportAsync(baseName + ".manifest", r.Data);
        else if (r.Is(ResType.Html)) await ExportAsync(baseName + ".html", r.Data);
        else if (PictureFormat(r.Data) is { } format) await ExportAsync(baseName + "." + format.ToLowerInvariant().Replace("jpeg", "jpg"), r.Data);
        else await ExportAsync(baseName + ".bin", r.Data);
    });

    [RelayCommand(CanExecute = nameof(CanChangeSelected))]
    private Task RenameSelected() => RunAsync(async () =>
    {
        if (SelectedEntry is not { } entry) return;
        if (entry.IsStringTable)
        {
            if (await AskLanguageAsync(entry.Language) is not { } newLanguage || newLanguage == entry.Language) return;
            var strings = Win32StringTable.Read(_file, entry.Language);
            foreach (var (id, text) in Win32StringTable.Read(_file, newLanguage)) strings.TryAdd(id, text);
            Win32StringTable.Write(_file, entry.Language, new Dictionary<ushort, string>());
            Win32StringTable.Write(_file, newLanguage, strings);
            MarkDirty();
            Rebuild(new ResEntryViewModel(null, newLanguage, "STRINGTABLE"));
            return;
        }
        var r = entry.Resource!;
        if (await AskNameAsync(r.Name.ToString()) is not { } name) return;
        if (await AskLanguageAsync(r.Language) is not { } language) return;
        if (_file.Resources.Any(o => !ReferenceEquals(o, r) && o.Type == r.Type && o.Name == name && o.Language == language))
            throw new ArgumentException(Loc.Instance.Format("Res_AlreadyExists", name));
        _file.Rename(r, name, language);
        MarkDirty();
        Rebuild(SelectedEntry);
    });

    [RelayCommand(CanExecute = nameof(CanChangeSelected))]
    private void RemoveSelected()
    {
        if (SelectedEntry is not { } entry) return;
        if (entry.IsStringTable) Win32StringTable.Write(_file, entry.Language, new Dictionary<ushort, string>());
        else _file.Remove(entry.Resource!);
        MarkDirty();
        Rebuild(null);
    }

    // ---------------------------------------------------------------- helpers

    private void AddResource(Win32Resource resource)
    {
        if (_file.Resources.FirstOrDefault(o => o.Type == resource.Type && o.Name == resource.Name && o.Language == resource.Language) is { } existing)
            throw new ArgumentException(Loc.Instance.Format("Res_AlreadyExists", existing.Name));
        _file.Resources.Add(resource);
        Select(resource);
    }

    private void Select(Win32Resource resource)
    {
        MarkDirty();
        Rebuild(new ResEntryViewModel(resource, resource.Language, resource.Name.ToString()));
    }

    private string NextNumber(ushort type) =>
        "#" + (_file.Resources.Where(r => r.Is(type) && r.Name.Number is not null).Select(r => (int)r.Name.Number!.Value).DefaultIfEmpty(0).Max() + 1);

    private async Task<ResId?> AskNameAsync(string initial)
    {
        var text = await Dialogs.AskTextAsync(Loc.Instance.Plain("Res_NameTitle"), Loc.Instance.Plain("Res_NamePrompt"), initial);
        return string.IsNullOrWhiteSpace(text) ? null : ResId.Parse(text);
    }

    private async Task<ushort?> AskLanguageAsync(ushort initial)
    {
        var text = await Dialogs.AskTextAsync(Loc.Instance.Plain("Res_LanguageTitle"), Loc.Instance.Plain("Res_LanguagePrompt"),
            initial.ToString(CultureInfo.InvariantCulture));
        if (string.IsNullOrWhiteSpace(text)) return null;
        text = text.Trim();
        if (ushort.TryParse(text, out var number)) return number;
        if (text.StartsWith("0x", StringComparison.OrdinalIgnoreCase) && ushort.TryParse(text[2..], NumberStyles.HexNumber, null, out var hex)) return hex;
        try
        {
            // A culture name ("pt-PT") gives its Windows language id.
            return (ushort)CultureInfo.GetCultureInfo(text).LCID;
        }
        catch (CultureNotFoundException)
        {
            throw new FormatException(Loc.Instance.Format("Res_BadLanguage", text));
        }
    }

    /// <summary>Icon/cursor images from an .ico/.cur file, or the standard sizes made from any other picture.</summary>
    private static List<IcoImage> ImagesFrom(byte[] data, bool cursor)
    {
        var images = IcoFile.Parse(data, out _);
        if (images.Count > 0) return images;
        var picture = ImageBridge.Decode(data) ?? throw new InvalidDataException(Loc.Instance.Plain("Res_NotAnImage"));
        return cursor ? [IcoImage.FromPixels(picture.ToSquare(Math.Min(256, Math.Max(32, Math.Max(picture.Width, picture.Height)))))]
            : IcoFile.FromPicture(picture);
    }

    /// <summary>A DIB from a .bmp file (as is) or from any other picture (32-bit).</summary>
    private static byte[] BitmapFrom(byte[] data) =>
        DibCodec.DibFromBmpFile(data)
        ?? DibCodec.Encode(ImageBridge.Decode(data) ?? throw new InvalidDataException(Loc.Instance.Plain("Res_NotAnImage")));

    private string StringTableAsRc(ushort language)
    {
        var sb = new StringBuilder();
        sb.AppendLine(CultureInfo.InvariantCulture, $"LANGUAGE 0x{language & 0x3FF:X}, 0x{language >> 10:X}");
        sb.AppendLine("STRINGTABLE");
        sb.AppendLine("BEGIN");
        foreach (var (id, text) in Win32StringTable.Read(_file, language))
            sb.AppendLine(CultureInfo.InvariantCulture, $"    {id}, \"{text.Replace("\\", "\\\\").Replace("\"", "\"\"").Replace("\n", "\\n").Replace("\r", "\\r")}\"");
        sb.AppendLine("END");
        return sb.ToString();
    }

    private static string SafeFileName(string name)
    {
        foreach (var c in Path.GetInvalidFileNameChars()) name = name.Replace(c, '_');
        return name.Length == 0 ? "resource" : name;
    }

    public override void Dispose()
    {
        Detail?.Dispose();
        base.Dispose();
    }
}
