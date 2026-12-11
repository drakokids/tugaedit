namespace TugaEdit.Core.Models;

/// <summary>A file or folder the user opened recently.</summary>
public sealed record RecentFile(string Path, DateTimeOffset LastOpenedAt, bool IsFolder = false)
{
    /// <summary>File or folder name, without the directory.</summary>
    public string Name
    {
        get
        {
            var trimmed = Path.TrimEnd(System.IO.Path.DirectorySeparatorChar, System.IO.Path.AltDirectorySeparatorChar);
            var name = System.IO.Path.GetFileName(trimmed);
            return string.IsNullOrEmpty(name) ? Path : name;
        }
    }

    /// <summary>Folder that contains it.</summary>
    public string? Directory => System.IO.Path.GetDirectoryName(
        Path.TrimEnd(System.IO.Path.DirectorySeparatorChar, System.IO.Path.AltDirectorySeparatorChar));
}
