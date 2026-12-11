using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using TugaEdit.Core.Archives;

namespace TugaEdit.App.ViewModels;

/// <summary>
/// A file or folder in the explorer tree. Folder children load lazily. A .zip / .7z file behaves as a
/// folder: its entries are listed through <see cref="FileStore"/> with virtual paths (<c>a.zip!/dir/file</c>).
/// </summary>
public sealed partial class FileNodeViewModel : ViewModelBase
{
    [ObservableProperty]
    private bool _isExpanded;

    private ObservableCollection<FileNodeViewModel>? _children;

    public FileNodeViewModel(string fullPath, bool isDirectory)
    {
        FullPath = fullPath;
        IsDirectory = isDirectory;
        IsArchive = isDirectory && FileStore.IsArchive(fullPath);
        Name = Path.GetFileName(fullPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        if (string.IsNullOrEmpty(Name)) Name = fullPath;
    }

    public string FullPath { get; }
    public string Name { get; }
    public bool IsDirectory { get; }

    /// <summary>A .zip / .7z shown as a folder.</summary>
    public bool IsArchive { get; }

    /// <summary>Inside an archive (saving rewrites the archive).</summary>
    public bool IsInArchive => FileStore.IsInArchive(FullPath);

    public ObservableCollection<FileNodeViewModel> Children => _children ??= LoadChildren();

    private ObservableCollection<FileNodeViewModel> LoadChildren()
    {
        var list = new ObservableCollection<FileNodeViewModel>();
        if (!IsDirectory) return list;

        try
        {
            foreach (var child in FileStore.ListChildren(FullPath))
                list.Add(new FileNodeViewModel(child.FullPath, child.IsDirectory));
        }
        catch (Exception e) when (FileStore.IsArchiveError(e))
        {
            // No access, or an archive we can't read: show it as empty.
        }
        return list;
    }
}
