using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using TugaEdit.Core.Archives;
using TugaEdit.Core.Services;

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

    private readonly FileTypeRegistry? _types;

    /// <param name="types">Source of the icons (config file-types.json); without it, plain icons.</param>
    public FileNodeViewModel(string fullPath, bool isDirectory, FileTypeRegistry? types = null)
    {
        FullPath = fullPath;
        IsDirectory = isDirectory;
        IsArchive = isDirectory && FileStore.IsArchive(fullPath);
        Name = Path.GetFileName(fullPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        if (string.IsNullOrEmpty(Name)) Name = fullPath;
        _types = types;
        Icon = types?.GetIcon(fullPath, isDirectory && !IsArchive);
    }

    // ---- icon: a colored folder, a colored badge with a short label, or the plain file icon

    public FileIcon? Icon { get; }
    public bool ShowFolderIcon => IsDirectory && !IsArchive;
    public bool ShowBadge => !IsDirectory && Icon?.Label is not null;
    public bool ShowPlainIcon => !IsDirectory && Icon?.Label is null;
    public string? IconLabel => Icon?.Label;
    public IBrush IconBrush => BrushFor(Icon?.Color);
    public IBrush IconLabelBrush => Icon?.NeedsDarkText == true ? Brushes.Black : Brushes.White;

    private static readonly ConcurrentDictionary<string, IBrush> Brushes_ = new();

    private static IBrush BrushFor(string? color)
    {
        if (color is null || !Color.TryParse(color, out var parsed)) return Brushes.Gray;
        return Brushes_.GetOrAdd(color, _ => new SolidColorBrush(parsed).ToImmutable());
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
                list.Add(new FileNodeViewModel(child.FullPath, child.IsDirectory, _types));
        }
        catch (Exception e) when (FileStore.IsArchiveError(e))
        {
            // No access, or an archive we can't read: show it as empty.
        }
        return list;
    }
}
