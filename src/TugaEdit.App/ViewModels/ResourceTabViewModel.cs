using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using TugaEdit.App.Localization;
using TugaEdit.App.Services;
using TugaEdit.Core.Archives;
using TugaEdit.Core.Models;
using TugaEdit.Core.Resources;

namespace TugaEdit.App.ViewModels;

/// <summary>
/// A binary resource file shown in the app's own editor (.res, .icns). Opened by a single click it is the
/// preview tab; the first change turns it into a normal tab. Saving writes <see cref="Serialize"/>.
/// </summary>
public abstract partial class ResourceTabViewModel : TabViewModel
{
    private readonly Action<string, FileCategory> _openExternal;

    protected ResourceTabViewModel(string filePath, bool isPreview, IDialogService dialogs, Action<string, FileCategory> openExternal)
        : base(filePath, isPreview)
    {
        Dialogs = dialogs;
        _openExternal = openExternal;
        IsReadOnly = FileStore.IsReadOnly(filePath);
        PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(IsDirty)) OnPropertyChanged(nameof(Header));
            if (e.PropertyName is nameof(IsReadOnly))
            {
                OnPropertyChanged(nameof(CanEdit));
                OnEditableChanged();
            }
        };
    }

    /// <summary>
    /// Opens the file in the matching resource editor; null when its content isn't a known resource file.
    /// The file is parsed before the tab exists, so a damaged file (InvalidDataException) leaves nothing behind.
    /// </summary>
    public static ResourceTabViewModel? Create(string path, bool preview, IDialogService dialogs, Action<string, FileCategory> openExternal)
    {
        var bytes = FileStore.ReadAllBytes(path);
        return ResourceFiles.Detect(path, bytes) switch
        {
            ResourceFileKind.Win32Res => new Win32ResTabViewModel(path, Win32ResFile.Parse(bytes), preview, dialogs, openExternal),
            ResourceFileKind.Icns => new IcnsTabViewModel(path, IcnsFile.Parse(bytes), preview, dialogs, openExternal),
            ResourceFileKind.Godot => new GodotResTabViewModel(path, bytes, GodotResource.Parse(bytes), preview, dialogs, openExternal),
            _ => null,
        };
    }

    protected IDialogService Dialogs { get; }

    [ObservableProperty]
    private bool _isDirty;

    [ObservableProperty]
    private bool _isReadOnly;

    /// <summary>Last action's result or error, shown in the editor's bar.</summary>
    [ObservableProperty]
    private string _message = "";

    public override string Header => IsDirty ? $"{Title} ●" : Title;

    /// <summary>The kind of file, for the bar and the status bar ("Windows resources", "Apple icon"...).</summary>
    public abstract string KindText { get; }

    /// <summary>False for formats the app only reads (Godot) and for read-only files.</summary>
    public virtual bool SupportsEditing => true;

    public bool CanEdit => SupportsEditing && !IsReadOnly;

    /// <summary>Re-evaluates the edit commands when <see cref="CanEdit"/> may have changed.</summary>
    protected virtual void OnEditableChanged() { }

    /// <summary>The file's new content.</summary>
    public abstract byte[] Serialize();

    /// <summary>After a change: unsaved, and no longer the throw-away preview tab.</summary>
    protected void MarkDirty()
    {
        IsDirty = true;
        IsPreview = false;
    }

    protected override void RefreshTexts()
    {
        base.RefreshTexts();
        OnPropertyChanged(nameof(KindText));
    }

    [RelayCommand]
    private void OpenExternal() => _openExternal(FilePath!, FileCategory.Binary);

    /// <summary>Runs an edit action, showing what went wrong in the bar instead of failing.</summary>
    protected async Task RunAsync(Func<Task> action)
    {
        try
        {
            Message = "";
            await action();
        }
        catch (Exception e) when (e is IOException or InvalidDataException or FormatException or ArgumentException
                                      or UnauthorizedAccessException or OverflowException)
        {
            Message = Loc.Instance.Format("Res_Error", e.Message);
        }
    }

    /// <summary>Reads a file the user picked; null when cancelled.</summary>
    protected async Task<(string Path, byte[] Data)?> PickFileAsync()
    {
        var path = await Dialogs.PickFileToOpenAsync(Loc.Instance.Plain("Res_PickFile"));
        if (path is null) return null;
        return (path, await File.ReadAllBytesAsync(path));
    }

    /// <summary>Writes bytes to a file the user picks.</summary>
    protected async Task ExportAsync(string suggestedName, byte[] data)
    {
        var path = await Dialogs.PickFileToSaveAsync(Loc.Instance.Plain("Res_Export"), suggestedName);
        if (path is null) return;
        await File.WriteAllBytesAsync(path, data);
        Message = Loc.Instance.Format("Res_Exported", path);
    }
}
