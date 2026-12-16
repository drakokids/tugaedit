using System.Buffers.Binary;
using System.Text;
using TugaEdit.Core.Imaging;

namespace TugaEdit.Core.Resources;

/// <summary>A resource type or name: a number (shown "#3") or a string (stored upper case, as rc does).</summary>
public readonly record struct ResId(ushort? Number, string? Name)
{
    public static ResId Of(ushort number) => new(number, null);

    public bool IsNumber => Number.HasValue;

    /// <summary>"#12" or "12" → number 12; anything else → a name.</summary>
    public static ResId Parse(string text)
    {
        var t = text.Trim();
        var digits = t.StartsWith('#') ? t[1..] : t;
        if (ushort.TryParse(digits, out var n)) return Of(n);
        if (t.Length == 0) throw new FormatException("Empty resource name.");
        return new ResId(null, t.ToUpperInvariant());
    }

    public override string ToString() => Number is { } n ? $"#{n}" : Name ?? "";
}

/// <summary>Standard resource types (RT_*).</summary>
public static class ResType
{
    public const ushort Cursor = 1, Bitmap = 2, Icon = 3, Menu = 4, Dialog = 5, String = 6, FontDir = 7, Font = 8,
        Accelerator = 9, RcData = 10, MessageTable = 11, GroupCursor = 12, GroupIcon = 14, Version = 16,
        DlgInclude = 17, PlugPlay = 19, Vxd = 20, AniCursor = 21, AniIcon = 22, Html = 23, Manifest = 24;

    public static string NameOf(ResId type) => type.Number switch
    {
        Cursor => "CURSOR",
        Bitmap => "BITMAP",
        Icon => "ICON",
        Menu => "MENU",
        Dialog => "DIALOG",
        String => "STRINGTABLE",
        FontDir => "FONTDIR",
        Font => "FONT",
        Accelerator => "ACCELERATORS",
        RcData => "RCDATA",
        MessageTable => "MESSAGETABLE",
        GroupCursor => "GROUP_CURSOR",
        GroupIcon => "GROUP_ICON",
        Version => "VERSIONINFO",
        DlgInclude => "DLGINCLUDE",
        PlugPlay => "PLUGPLAY",
        Vxd => "VXD",
        AniCursor => "ANICURSOR",
        AniIcon => "ANIICON",
        Html => "HTML",
        Manifest => "MANIFEST",
        { } n => $"#{n}",
        null => type.Name ?? "",
    };
}

/// <summary>One entry of a .res file.</summary>
public sealed class Win32Resource
{
    public ResId Type { get; set; }
    public ResId Name { get; set; }
    public ushort Language { get; set; }
    public ushort MemoryFlags { get; set; } = 0x1030; // MOVEABLE | PURE | DISCARDABLE, as rc writes
    public uint DataVersion { get; set; }
    public uint Version { get; set; }
    public uint Characteristics { get; set; }
    public byte[] Data { get; set; } = [];

    public bool Is(ushort type) => Type.Number == type;

    public override string ToString() => $"{ResType.NameOf(Type)} {Name} [{Language}]";
}

/// <summary>An image of an icon or cursor group, with the ICON/CURSOR resource that holds it (null if missing).</summary>
public sealed record GroupImage(int Width, int Height, int BitCount, ushort Id, Win32Resource? Resource)
{
    public IcoImage? ToIcoImage(bool cursor)
    {
        if (Resource is null) return null;
        if (!cursor)
        {
            var icon = IcoImage.FromData(Resource.Data);
            return icon.Width == 0 ? icon with { Width = Width, Height = Height, BitCount = BitCount } : icon;
        }
        // CURSOR resources start with the hotspot (two WORDs), then the image.
        if (Resource.Data.Length < 4) return null;
        var hx = BinaryPrimitives.ReadUInt16LittleEndian(Resource.Data);
        var hy = BinaryPrimitives.ReadUInt16LittleEndian(Resource.Data.AsSpan(2));
        return IcoImage.FromData(Resource.Data[4..], hx, hy);
    }
}

/// <summary>
/// A compiled Win32 resource file (.res, made by rc.exe, windres, Delphi's brcc32, Lazarus/FPC, Go's rsrc...):
/// a list of RESOURCEHEADER + data entries, DWORD aligned, after an empty first entry.
/// </summary>
public sealed class Win32ResFile
{
    private static readonly byte[] EmptyEntry =
    [
        0, 0, 0, 0, 0x20, 0, 0, 0, 0xFF, 0xFF, 0, 0, 0xFF, 0xFF, 0, 0,
        0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,
    ];

    public List<Win32Resource> Resources { get; } = [];

    /// <summary>Whether the last entry is padded to 4 bytes (some tools don't pad it; kept as it was read).</summary>
    public bool PadLastEntry { get; set; } = true;

    /// <summary>True for the 32-byte empty entry every 32-bit .res file starts with.</summary>
    public static bool IsWin32Res(ReadOnlySpan<byte> data) => data.Length >= 32 && data[..16].SequenceEqual(EmptyEntry.AsSpan(0, 16));

    public static Win32ResFile Parse(ReadOnlySpan<byte> data)
    {
        if (!IsWin32Res(data)) throw new InvalidDataException("Not a 32-bit Windows resource file.");
        var file = new Win32ResFile();
        var pos = 0;
        while (pos + 16 <= data.Length)
        {
            var dataSize = (int)BinaryPrimitives.ReadUInt32LittleEndian(data[pos..]);
            var headerSize = (int)BinaryPrimitives.ReadUInt32LittleEndian(data[(pos + 4)..]);
            if (headerSize < 16 || dataSize < 0 || (long)pos + headerSize + dataSize > data.Length)
                throw new InvalidDataException($"Damaged resource entry at offset {pos}.");

            var p = pos + 8;
            var type = ReadId(data, ref p);
            var name = ReadId(data, ref p);
            // The fixed fields are the header's last 16 bytes (some old tools don't align them after the names).
            p = pos + headerSize - 16;
            var resource = new Win32Resource
            {
                Type = type,
                Name = name,
                DataVersion = BinaryPrimitives.ReadUInt32LittleEndian(data[p..]),
                MemoryFlags = BinaryPrimitives.ReadUInt16LittleEndian(data[(p + 4)..]),
                Language = BinaryPrimitives.ReadUInt16LittleEndian(data[(p + 6)..]),
                Version = BinaryPrimitives.ReadUInt32LittleEndian(data[(p + 8)..]),
                Characteristics = BinaryPrimitives.ReadUInt32LittleEndian(data[(p + 12)..]),
                Data = data.Slice(pos + headerSize, dataSize).ToArray(),
            };
            var isEmpty = dataSize == 0 && type.Number == 0 && name.Number == 0;
            if (!isEmpty) file.Resources.Add(resource);
            var end = pos + headerSize + dataSize;
            file.PadLastEntry = end == data.Length ? end % 4 == 0 : true;
            pos = Align4(end);
        }
        return file;
    }

    public byte[] Serialize()
    {
        using var output = new MemoryStream();
        output.Write(EmptyEntry);
        Span<byte> tail = stackalloc byte[16];
        Span<byte> sizes = stackalloc byte[8];
        foreach (var r in Resources)
        {
            using var header = new MemoryStream();
            WriteId(header, r.Type);
            WriteId(header, r.Name);
            while ((header.Length + 8) % 4 != 0) header.WriteByte(0);
            BinaryPrimitives.WriteUInt32LittleEndian(tail, r.DataVersion);
            BinaryPrimitives.WriteUInt16LittleEndian(tail[4..], r.MemoryFlags);
            BinaryPrimitives.WriteUInt16LittleEndian(tail[6..], r.Language);
            BinaryPrimitives.WriteUInt32LittleEndian(tail[8..], r.Version);
            BinaryPrimitives.WriteUInt32LittleEndian(tail[12..], r.Characteristics);
            header.Write(tail);

            BinaryPrimitives.WriteUInt32LittleEndian(sizes, (uint)r.Data.Length);
            BinaryPrimitives.WriteUInt32LittleEndian(sizes[4..], (uint)(header.Length + 8));
            output.Write(sizes);
            header.Position = 0;
            header.CopyTo(output);
            output.Write(r.Data);
            if (PadLastEntry || !ReferenceEquals(r, Resources[^1]))
                while (output.Length % 4 != 0) output.WriteByte(0);
        }
        return output.ToArray();
    }

    // ---------------------------------------------------------------- lookups

    public Win32Resource? Find(ushort type, ResId name, ushort? language = null) =>
        Resources.FirstOrDefault(r => r.Is(type) && r.Name == name && (language is null || r.Language == language))
        ?? (language is null ? null : Resources.FirstOrDefault(r => r.Is(type) && r.Name == name));

    /// <summary>The language most resources use (new resources get it); 0 = neutral when the file is empty.</summary>
    public ushort DefaultLanguage =>
        Resources.Count == 0 ? (ushort)0 : Resources.GroupBy(r => r.Language).OrderByDescending(g => g.Count()).First().Key;

    // ---------------------------------------------------------------- icon and cursor groups

    public static bool IsGroup(Win32Resource r) => r.Is(ResType.GroupIcon) || r.Is(ResType.GroupCursor);

    /// <summary>The images listed by a GROUP_ICON / GROUP_CURSOR resource.</summary>
    public List<GroupImage> GroupImages(Win32Resource group)
    {
        var cursor = group.Is(ResType.GroupCursor);
        var imageType = cursor ? ResType.Cursor : ResType.Icon;
        var data = group.Data.AsSpan();
        var list = new List<GroupImage>();
        if (data.Length < 6) return list;
        int count = BinaryPrimitives.ReadUInt16LittleEndian(data[4..]);
        for (var i = 0; i < count && 6 + i * 14 + 14 <= data.Length; i++)
        {
            var e = data[(6 + i * 14)..];
            int width, height;
            if (cursor)
            {
                width = BinaryPrimitives.ReadUInt16LittleEndian(e);
                height = BinaryPrimitives.ReadUInt16LittleEndian(e[2..]) / 2;
            }
            else
            {
                width = e[0] == 0 ? 256 : e[0];
                height = e[1] == 0 ? 256 : e[1];
            }
            var bits = BinaryPrimitives.ReadUInt16LittleEndian(e[6..]);
            var id = BinaryPrimitives.ReadUInt16LittleEndian(e[12..]);
            list.Add(new GroupImage(width, height, bits, id, Find(imageType, ResId.Of(id), group.Language)));
        }
        return list;
    }

    /// <summary>The group as an .ico / .cur file.</summary>
    public byte[] ExportGroup(Win32Resource group)
    {
        var cursor = group.Is(ResType.GroupCursor);
        var images = GroupImages(group).Select(i => i.ToIcoImage(cursor)).OfType<IcoImage>().ToList();
        return IcoFile.Build(images, cursor);
    }

    /// <summary>
    /// Creates or replaces an icon/cursor group: its old images go (unless another group uses them) and the new
    /// ones get free ids.
    /// </summary>
    public Win32Resource ImportGroup(ResId name, ushort language, IReadOnlyList<IcoImage> images, bool cursor)
    {
        var groupType = cursor ? ResType.GroupCursor : ResType.GroupIcon;
        var imageType = cursor ? ResType.Cursor : ResType.Icon;
        var existing = Resources.FirstOrDefault(r => r.Is(groupType) && r.Name == name && r.Language == language);
        var index = existing is null ? Resources.Count : Resources.IndexOf(existing);
        if (existing is not null) Remove(existing);

        var nextId = (ushort)(Resources.Where(r => r.Is(imageType) && r.Name.Number is not null)
            .Select(r => (int)r.Name.Number!.Value).DefaultIfEmpty(0).Max() + 1);
        var group = new byte[6 + images.Count * 14];
        BinaryPrimitives.WriteUInt16LittleEndian(group.AsSpan(2), (ushort)(cursor ? 2 : 1));
        BinaryPrimitives.WriteUInt16LittleEndian(group.AsSpan(4), (ushort)images.Count);
        var added = new List<Win32Resource>();
        for (var i = 0; i < images.Count; i++)
        {
            var image = images[i];
            var data = image.Data;
            if (cursor)
            {
                data = new byte[4 + image.Data.Length];
                BinaryPrimitives.WriteUInt16LittleEndian(data, (ushort)image.HotspotX);
                BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(2), (ushort)image.HotspotY);
                image.Data.CopyTo(data, 4);
            }
            var id = (ushort)(nextId + i);
            added.Add(new Win32Resource { Type = ResId.Of(imageType), Name = ResId.Of(id), Language = language, Data = data });

            var e = group.AsSpan(6 + i * 14);
            if (cursor)
            {
                BinaryPrimitives.WriteUInt16LittleEndian(e, (ushort)image.Width);
                BinaryPrimitives.WriteUInt16LittleEndian(e[2..], (ushort)(image.Height * 2));
            }
            else
            {
                e[0] = (byte)(image.Width >= 256 ? 0 : image.Width);
                e[1] = (byte)(image.Height >= 256 ? 0 : image.Height);
                e[2] = (byte)(image.BitCount < 8 ? 1 << image.BitCount : 0);
            }
            BinaryPrimitives.WriteUInt16LittleEndian(e[4..], 1);
            BinaryPrimitives.WriteUInt16LittleEndian(e[6..], (ushort)image.BitCount);
            BinaryPrimitives.WriteUInt32LittleEndian(e[8..], (uint)data.Length);
            BinaryPrimitives.WriteUInt16LittleEndian(e[12..], id);
        }

        var groupResource = new Win32Resource { Type = ResId.Of(groupType), Name = name, Language = language, Data = group };
        // Images first, then their group (the order rc uses); the group keeps its old place in the list.
        index = Math.Min(index, Resources.Count);
        Resources.InsertRange(index, added);
        Resources.Insert(index + added.Count, groupResource);
        return groupResource;
    }

    /// <summary>Removes a resource; for a group also the images no other group uses.</summary>
    public void Remove(Win32Resource resource)
    {
        if (IsGroup(resource))
        {
            var images = GroupImages(resource).Select(i => i.Resource).OfType<Win32Resource>().ToList();
            Resources.Remove(resource);
            var stillUsed = Resources.Where(IsGroup).SelectMany(g => GroupImages(g).Select(i => i.Resource)).ToHashSet();
            foreach (var image in images.Where(i => !stillUsed.Contains(i))) Resources.Remove(image);
            return;
        }
        Resources.Remove(resource);
    }

    /// <summary>ICON/CURSOR resources listed by some group (the UI shows the groups instead of these).</summary>
    public HashSet<Win32Resource> ImagesInGroups() =>
        Resources.Where(IsGroup).SelectMany(g => GroupImages(g).Select(i => i.Resource)).OfType<Win32Resource>().ToHashSet();

    /// <summary>Changes name and/or language; a group's images follow its language.</summary>
    public void Rename(Win32Resource resource, ResId name, ushort language)
    {
        if (IsGroup(resource) && language != resource.Language)
            foreach (var image in GroupImages(resource).Select(i => i.Resource).OfType<Win32Resource>())
                image.Language = language;
        resource.Name = name;
        resource.Language = language;
    }

    // ---------------------------------------------------------------- helpers

    private static ResId ReadId(ReadOnlySpan<byte> data, ref int p)
    {
        if (BinaryPrimitives.ReadUInt16LittleEndian(data[p..]) == 0xFFFF)
        {
            var id = BinaryPrimitives.ReadUInt16LittleEndian(data[(p + 2)..]);
            p += 4;
            return ResId.Of(id);
        }
        var sb = new StringBuilder();
        while (true)
        {
            var c = BinaryPrimitives.ReadUInt16LittleEndian(data[p..]);
            p += 2;
            if (c == 0) break;
            sb.Append((char)c);
        }
        return new ResId(null, sb.ToString());
    }

    private static void WriteId(Stream output, ResId id)
    {
        Span<byte> b = stackalloc byte[4];
        if (id.Number is { } n)
        {
            BinaryPrimitives.WriteUInt16LittleEndian(b, 0xFFFF);
            BinaryPrimitives.WriteUInt16LittleEndian(b[2..], n);
            output.Write(b);
            return;
        }
        output.Write(Encoding.Unicode.GetBytes(id.Name ?? ""));
        output.Write([0, 0]);
    }

    internal static int Align4(int value) => (value + 3) & ~3;
}
