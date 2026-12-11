namespace TugaEdit.Core.Models;

/// <summary>How a file is handled: <see cref="Text"/> opens in the editor, the rest in an external app.</summary>
public enum FileCategory
{
    Text,
    Image,
    Video,
    Audio,
    Model3D,
    Document,
    Archive,
    Binary,
}
