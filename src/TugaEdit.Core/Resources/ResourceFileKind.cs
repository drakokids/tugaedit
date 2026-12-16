namespace TugaEdit.Core.Resources;

/// <summary>Binary resource files the app shows and edits in its own resource editors.</summary>
public enum ResourceFileKind
{
    None,

    /// <summary>Windows compiled resources (.res: rc.exe, windres, Delphi, Lazarus/FPC, Go rsrc...).</summary>
    Win32Res,

    /// <summary>Godot binary resource (.res, "RSRC"); read only.</summary>
    Godot,

    /// <summary>Apple icon file (.icns).</summary>
    Icns,
}

public static class ResourceFiles
{
    /// <summary>Extensions that may hold a resource file (the content decides which kind it is).</summary>
    public static bool HasResourceExtension(string path) =>
        Path.GetExtension(path).ToLowerInvariant() is ".res" or ".icns";

    /// <summary>The kind of resource file, from its extension and its first bytes.</summary>
    public static ResourceFileKind Detect(string path, ReadOnlySpan<byte> start)
    {
        switch (Path.GetExtension(path).ToLowerInvariant())
        {
            case ".icns":
                return IcnsFile.IsIcns(start) ? ResourceFileKind.Icns : ResourceFileKind.None;
            case ".res":
                if (Win32ResFile.IsWin32Res(start)) return ResourceFileKind.Win32Res;
                if (GodotResource.IsGodotResource(start)) return ResourceFileKind.Godot;
                return ResourceFileKind.None;
            default:
                return ResourceFileKind.None;
        }
    }
}
