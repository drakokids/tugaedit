using System.Buffers.Binary;

namespace TugaEdit.Core.Imaging;

/// <summary>
/// One image of an .ico/.cur file: a PNG or a DIB with AND mask. Hotspot only for cursors.
/// Width/height are real pixels (256 is stored as 0 in the file).
/// </summary>
public sealed record IcoImage(int Width, int Height, int BitCount, byte[] Data, int HotspotX = 0, int HotspotY = 0)
{
    public bool IsPng => PngCodec.IsPng(Data);

    /// <summary>The pixels (PNG or DIB+mask); null when the format isn't supported.</summary>
    public RgbaImage? Decode() => IsPng ? PngCodec.Decode(Data) : DibCodec.Decode(Data, iconMask: true);

    /// <summary>An image whose size and depth are read from its data (PNG header or DIB header).</summary>
    public static IcoImage FromData(byte[] data, int hotspotX = 0, int hotspotY = 0)
    {
        if (PngCodec.ReadSize(data) is { } png) return new IcoImage(png.Width, png.Height, 32, data, hotspotX, hotspotY);
        var info = DibCodec.ReadInfo(data, iconMask: true) ?? (0, 0, 0);
        return new IcoImage(info.Width, info.Height, info.BitCount, data, hotspotX, hotspotY);
    }

    /// <summary>A 32-bit PNG image, the form every Windows since Vista reads at any size.</summary>
    public static IcoImage FromPixels(RgbaImage image) => new(image.Width, image.Height, 32, PngCodec.Encode(image));
}

/// <summary>.ico and .cur files (ICONDIR + entries + image data).</summary>
public static class IcoFile
{
    public static bool IsIco(ReadOnlySpan<byte> data) =>
        data.Length >= 6 && data[0] == 0 && data[1] == 0 && data[2] is 1 or 2 && data[3] == 0
        && BinaryPrimitives.ReadUInt16LittleEndian(data[4..]) > 0;

    /// <summary>The images of an .ico/.cur file; empty when it isn't one.</summary>
    public static List<IcoImage> Parse(ReadOnlySpan<byte> data, out bool isCursor)
    {
        isCursor = false;
        var images = new List<IcoImage>();
        if (!IsIco(data)) return images;
        isCursor = data[2] == 2;
        int count = BinaryPrimitives.ReadUInt16LittleEndian(data[4..]);
        for (var i = 0; i < count; i++)
        {
            var e = 6 + i * 16;
            if (e + 16 > data.Length) break;
            var size = (int)BinaryPrimitives.ReadUInt32LittleEndian(data[(e + 8)..]);
            var offset = (int)BinaryPrimitives.ReadUInt32LittleEndian(data[(e + 12)..]);
            if (offset < 0 || size <= 0 || (long)offset + size > data.Length) continue;
            var bytes = data.Slice(offset, size).ToArray();
            var planesOrX = BinaryPrimitives.ReadUInt16LittleEndian(data[(e + 4)..]);
            var bitsOrY = BinaryPrimitives.ReadUInt16LittleEndian(data[(e + 6)..]);
            var image = IcoImage.FromData(bytes, isCursor ? planesOrX : 0, isCursor ? bitsOrY : 0);
            if (image.Width == 0) image = image with { Width = data[e] == 0 ? 256 : data[e], Height = data[e + 1] == 0 ? 256 : data[e + 1] };
            if (!isCursor && image.BitCount == 0) image = image with { BitCount = bitsOrY };
            images.Add(image);
        }
        return images;
    }

    public static byte[] Build(IReadOnlyList<IcoImage> images, bool cursor)
    {
        var headerSize = 6 + images.Count * 16;
        var result = new byte[headerSize + images.Sum(i => i.Data.Length)];
        var span = result.AsSpan();
        BinaryPrimitives.WriteUInt16LittleEndian(span[2..], (ushort)(cursor ? 2 : 1));
        BinaryPrimitives.WriteUInt16LittleEndian(span[4..], (ushort)images.Count);
        var offset = headerSize;
        for (var i = 0; i < images.Count; i++)
        {
            var image = images[i];
            var e = span[(6 + i * 16)..];
            e[0] = (byte)(image.Width >= 256 ? 0 : image.Width);
            e[1] = (byte)(image.Height >= 256 ? 0 : image.Height);
            e[2] = (byte)(image.BitCount < 8 ? 1 << image.BitCount : 0);
            BinaryPrimitives.WriteUInt16LittleEndian(e[4..], (ushort)(cursor ? image.HotspotX : 1));
            BinaryPrimitives.WriteUInt16LittleEndian(e[6..], (ushort)(cursor ? image.HotspotY : image.BitCount));
            BinaryPrimitives.WriteUInt32LittleEndian(e[8..], (uint)image.Data.Length);
            BinaryPrimitives.WriteUInt32LittleEndian(e[12..], (uint)offset);
            image.Data.CopyTo(result, offset);
            offset += image.Data.Length;
        }
        return result;
    }

    /// <summary>The usual icon sizes generated from one picture (16 to 256 pixels, PNG-compressed).</summary>
    public static readonly int[] StandardSizes = [16, 24, 32, 48, 64, 128, 256];

    public static List<IcoImage> FromPicture(RgbaImage picture) =>
        StandardSizes.Where(s => s <= Math.Max(picture.Width, picture.Height) || s <= 48)
            .Select(s => IcoImage.FromPixels(picture.ToSquare(s)))
            .ToList();
}
