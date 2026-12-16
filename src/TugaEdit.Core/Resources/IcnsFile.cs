using System.Buffers.Binary;
using System.Text;
using TugaEdit.Core.Imaging;

namespace TugaEdit.Core.Resources;

/// <summary>How the pixels of an .icns element are stored.</summary>
public enum IcnsEncoding
{
    /// <summary>PNG (or JPEG 2000 in very old files) — every modern size.</summary>
    Png,

    /// <summary>24-bit RGB, run-length packed per channel, with a separate 8-bit mask element (is32/il32/ih32/it32).</summary>
    Rgb,

    /// <summary>"ARGB" + run-length packed channels (ic04/ic05/icsb...).</summary>
    Argb,

    /// <summary>8-bit alpha mask of an RGB element (s8mk/l8mk/h8mk/t8mk).</summary>
    Mask,

    /// <summary>Not an image (TOC, version, nested dark-mode icon...) or an old 1/4/8-bit one: kept as it is.</summary>
    Other,
}

/// <summary>A known .icns element type: its pixel size, how it is stored and, for RGB, its mask's type.</summary>
public sealed record IcnsType(string Code, int Pixels, IcnsEncoding Encoding, string Label, string? MaskCode = null)
{
    /// <summary>Known image types, the modern ones first (the order the editor offers new sizes in).</summary>
    public static readonly IReadOnlyList<IcnsType> All =
    [
        new("icp4", 16, IcnsEncoding.Png, "16×16"),
        new("ic11", 32, IcnsEncoding.Png, "16×16@2x"),
        new("icp5", 32, IcnsEncoding.Png, "32×32"),
        new("ic12", 64, IcnsEncoding.Png, "32×32@2x"),
        new("icp6", 64, IcnsEncoding.Png, "64×64"),
        new("ic07", 128, IcnsEncoding.Png, "128×128"),
        new("ic13", 256, IcnsEncoding.Png, "128×128@2x"),
        new("ic08", 256, IcnsEncoding.Png, "256×256"),
        new("ic14", 512, IcnsEncoding.Png, "256×256@2x"),
        new("ic09", 512, IcnsEncoding.Png, "512×512"),
        new("ic10", 1024, IcnsEncoding.Png, "512×512@2x"),
        new("is32", 16, IcnsEncoding.Rgb, "16×16 RGB", "s8mk"),
        new("il32", 32, IcnsEncoding.Rgb, "32×32 RGB", "l8mk"),
        new("ih32", 48, IcnsEncoding.Rgb, "48×48 RGB", "h8mk"),
        new("it32", 128, IcnsEncoding.Rgb, "128×128 RGB", "t8mk"),
        new("ic04", 16, IcnsEncoding.Argb, "16×16 ARGB"),
        new("ic05", 32, IcnsEncoding.Argb, "32×32 ARGB"),
        new("icsb", 18, IcnsEncoding.Argb, "18×18 ARGB"),
        new("icsB", 36, IcnsEncoding.Argb, "18×18@2x"),
        new("sb24", 24, IcnsEncoding.Png, "24×24"),
        new("SB24", 48, IcnsEncoding.Png, "24×24@2x"),
        new("s8mk", 16, IcnsEncoding.Mask, "16×16 mask"),
        new("l8mk", 32, IcnsEncoding.Mask, "32×32 mask"),
        new("h8mk", 48, IcnsEncoding.Mask, "48×48 mask"),
        new("t8mk", 128, IcnsEncoding.Mask, "128×128 mask"),
    ];

    /// <summary>What "generate from a picture" writes: the set iconutil makes, plus the small PNG ones.</summary>
    public static readonly IReadOnlyList<string> GeneratedCodes = ["icp4", "ic11", "icp5", "ic12", "ic07", "ic13", "ic08", "ic14", "ic09", "ic10"];

    public static IcnsType? Find(string code) => All.FirstOrDefault(t => t.Code == code);

    public bool IsImage => Encoding is IcnsEncoding.Png or IcnsEncoding.Rgb or IcnsEncoding.Argb;
}

/// <summary>One element of an .icns file: a four-character type and its data.</summary>
public sealed class IcnsElement(string code, byte[] data)
{
    public string Code { get; } = code;
    public byte[] Data { get; set; } = data;
    public IcnsType? Type => IcnsType.Find(Code);
    public bool IsJpeg2000 => Data.Length > 12 && (Data.AsSpan(0, 12).SequenceEqual(Jp2Signature) || Data.AsSpan(0, 4).SequenceEqual(new byte[] { 0xFF, 0x4F, 0xFF, 0x51 }));

    private static readonly byte[] Jp2Signature = [0, 0, 0, 0x0C, 0x6A, 0x50, 0x20, 0x20, 0x0D, 0x0A, 0x87, 0x0A];
}

/// <summary>
/// Apple icon files: "icns" + total length, then elements (type + length + data), all big-endian.
/// Decodes PNG, RGB+mask and ARGB elements; keeps everything else untouched; rewrites the TOC on save.
/// </summary>
public sealed class IcnsFile
{
    public List<IcnsElement> Elements { get; } = [];

    public static bool IsIcns(ReadOnlySpan<byte> data) => data.Length >= 8 && data[..4].SequenceEqual("icns"u8);

    public static IcnsFile Parse(ReadOnlySpan<byte> data)
    {
        if (!IsIcns(data)) throw new InvalidDataException("Not an .icns file.");
        var file = new IcnsFile();
        var total = (int)Math.Min(data.Length, BinaryPrimitives.ReadUInt32BigEndian(data[4..]));
        var pos = 8;
        while (pos + 8 <= total)
        {
            var code = Encoding.Latin1.GetString(data.Slice(pos, 4));
            var length = (int)BinaryPrimitives.ReadUInt32BigEndian(data[(pos + 4)..]);
            if (length < 8 || pos + length > total) throw new InvalidDataException($"Damaged element '{code}' at offset {pos}.");
            if (code != "TOC ") file.Elements.Add(new IcnsElement(code, data.Slice(pos + 8, length - 8).ToArray()));
            pos += length;
        }
        return file;
    }

    public byte[] Serialize()
    {
        using var output = new MemoryStream();
        var header = new byte[8];
        void Write(string code, int length)
        {
            Encoding.Latin1.GetBytes(code, header);
            BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(4), (uint)length);
            output.Write(header);
        }

        var total = 8 + 8 + Elements.Count * 8 + Elements.Sum(e => 8 + e.Data.Length);
        Write("icns", total);
        // Table of contents (as iconutil writes it): type + length of each element.
        Write("TOC ", 8 + Elements.Count * 8);
        foreach (var e in Elements) Write(e.Code, 8 + e.Data.Length);
        foreach (var e in Elements)
        {
            Write(e.Code, 8 + e.Data.Length);
            output.Write(e.Data);
        }
        return output.ToArray();
    }

    public IcnsElement? Find(string code) => Elements.FirstOrDefault(e => e.Code == code);

    /// <summary>
    /// The picture of an image element (with its mask for RGB ones); null for other elements, JPEG 2000 and
    /// damaged data.
    /// </summary>
    public RgbaImage? Decode(IcnsElement element)
    {
        var type = element.Type;
        try
        {
            if (PngCodec.IsPng(element.Data)) return PngCodec.Decode(element.Data);
            if (type is null) return null;
            switch (type.Encoding)
            {
                case IcnsEncoding.Rgb:
                {
                    var data = element.Data.AsSpan();
                    if (element.Code == "it32" && data.Length >= 4 && BinaryPrimitives.ReadUInt32BigEndian(data) == 0) data = data[4..];
                    var size = type.Pixels;
                    var image = new RgbaImage(size, size);
                    var count = size * size;
                    // Uncompressed when the data is exactly 3 bytes per pixel (allowed for small sizes).
                    if (data.Length == count * 3)
                        for (var i = 0; i < count; i++)
                            image.SetPixel(i % size, i / size, data[i * 3], data[i * 3 + 1], data[i * 3 + 2], 255);
                    else
                        UnpackChannels(data, image, [0, 1, 2]);
                    if (type.MaskCode is { } maskCode && Find(maskCode) is { } mask && mask.Data.Length >= count)
                        for (var i = 0; i < count; i++) image.Pixels[i * 4 + 3] = mask.Data[i];
                    else
                        for (var i = 0; i < count; i++) image.Pixels[i * 4 + 3] = 255;
                    return image;
                }
                case IcnsEncoding.Argb:
                {
                    var data = element.Data.AsSpan();
                    if (data.Length < 4 || !data[..4].SequenceEqual("ARGB"u8)) return null;
                    var image = new RgbaImage(type.Pixels, type.Pixels);
                    UnpackChannels(data[4..], image, [3, 0, 1, 2]);
                    return image;
                }
                default:
                    return null;
            }
        }
        catch (Exception e) when (e is ArgumentOutOfRangeException or IndexOutOfRangeException)
        {
            return null;
        }
    }

    /// <summary>Stores a picture in an element type (scaled to its size), adding the element if missing.</summary>
    public void SetImage(string code, RgbaImage picture)
    {
        var type = IcnsType.Find(code) ?? throw new ArgumentException($"Unknown icon type '{code}'.", nameof(code));
        if (!type.IsImage) throw new ArgumentException($"'{code}' is not an image type.", nameof(code));
        var image = picture.Width == type.Pixels && picture.Height == type.Pixels ? picture : picture.ToSquare(type.Pixels);
        switch (type.Encoding)
        {
            case IcnsEncoding.Png:
                Put(code, PngCodec.Encode(image));
                break;
            case IcnsEncoding.Argb:
                Put(code, [.. "ARGB"u8, .. PackChannels(image, [3, 0, 1, 2])]);
                break;
            case IcnsEncoding.Rgb:
            {
                var packed = PackChannels(image, [0, 1, 2]);
                Put(code, code == "it32" ? [0, 0, 0, 0, .. packed] : packed);
                var mask = new byte[type.Pixels * type.Pixels];
                for (var i = 0; i < mask.Length; i++) mask[i] = image.Pixels[i * 4 + 3];
                Put(type.MaskCode!, mask);
                break;
            }
        }
    }

    /// <summary>Removes an element; an RGB image takes its mask with it.</summary>
    public void Remove(IcnsElement element)
    {
        Elements.Remove(element);
        if (element.Type?.MaskCode is { } mask && Find(mask) is { } m) Elements.Remove(m);
    }

    /// <summary>Replaces all images with the standard set made from one picture (other elements stay).</summary>
    public void GenerateFrom(RgbaImage picture)
    {
        Elements.RemoveAll(e => e.Type is { } t && (t.IsImage || t.Encoding == IcnsEncoding.Mask));
        foreach (var code in IcnsType.GeneratedCodes) SetImage(code, picture);
    }

    private void Put(string code, byte[] data)
    {
        if (Find(code) is { } existing)
        {
            existing.Data = data;
            return;
        }
        // Keep image elements sorted by size, like iconutil.
        var pixels = IcnsType.Find(code)?.Pixels ?? int.MaxValue;
        var index = Elements.FindIndex(e => e.Type is { } t && t.Pixels > pixels);
        Elements.Insert(index < 0 ? Elements.Count : index, new IcnsElement(code, data));
    }

    /// <summary>
    /// Apple's run-length packing, one channel after the other: a byte below 0x80 = copy the next n+1 bytes,
    /// otherwise repeat the next byte n-125 times.
    /// </summary>
    private static void UnpackChannels(ReadOnlySpan<byte> data, RgbaImage image, int[] channels)
    {
        var count = image.Width * image.Height;
        var p = 0;
        foreach (var channel in channels)
        {
            var i = 0;
            while (i < count && p < data.Length)
            {
                var b = data[p++];
                if (b < 0x80)
                {
                    for (var k = 0; k <= b && i < count; k++) image.Pixels[i++ * 4 + channel] = data[p++];
                }
                else
                {
                    var value = data[p++];
                    for (var k = 0; k < b - 125 && i < count; k++) image.Pixels[i++ * 4 + channel] = value;
                }
            }
        }
    }

    private static byte[] PackChannels(RgbaImage image, int[] channels)
    {
        var count = image.Width * image.Height;
        using var output = new MemoryStream();
        var literal = new List<byte>(128);
        foreach (var channel in channels)
        {
            byte At(int index) => image.Pixels[index * 4 + channel];
            var i = 0;
            while (i < count)
            {
                var run = 1;
                while (i + run < count && run < 130 && At(i + run) == At(i)) run++;
                if (run >= 3)
                {
                    Flush();
                    output.WriteByte((byte)(run + 125));
                    output.WriteByte(At(i));
                    i += run;
                }
                else
                {
                    literal.Add(At(i++));
                    if (literal.Count == 128) Flush();
                }
            }
            Flush();
        }
        return output.ToArray();

        void Flush()
        {
            if (literal.Count == 0) return;
            output.WriteByte((byte)(literal.Count - 1));
            output.Write(literal.ToArray());
            literal.Clear();
        }
    }
}
