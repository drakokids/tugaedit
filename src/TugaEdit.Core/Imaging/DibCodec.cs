using System.Buffers.Binary;

namespace TugaEdit.Core.Imaging;

/// <summary>
/// Windows device-independent bitmaps: the pixels of .bmp files, of BITMAP resources and of the classic
/// (non-PNG) images inside .ico/.cur files and ICON/CURSOR resources.
/// </summary>
public static class DibCodec
{
    private const int FileHeaderSize = 14;

    public static bool IsBmpFile(ReadOnlySpan<byte> data) => data.Length > FileHeaderSize + 12 && data[0] == 'B' && data[1] == 'M';

    /// <summary>A .bmp file: the DIB after the 14-byte file header, or null when it isn't one.</summary>
    public static byte[]? DibFromBmpFile(ReadOnlySpan<byte> file) => IsBmpFile(file) ? file[FileHeaderSize..].ToArray() : null;

    /// <summary>A .bmp file for a DIB (a BITMAP resource holds the DIB without the file header).</summary>
    public static byte[] BmpFileFromDib(ReadOnlySpan<byte> dib)
    {
        var result = new byte[FileHeaderSize + dib.Length];
        result[0] = (byte)'B';
        result[1] = (byte)'M';
        BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(2), (uint)result.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(10), (uint)(FileHeaderSize + PixelOffset(dib)));
        dib.CopyTo(result.AsSpan(FileHeaderSize));
        return result;
    }

    /// <summary>A 32-bit DIB (BGRA, bottom-up) for a BITMAP resource.</summary>
    public static byte[] Encode(RgbaImage image)
    {
        var stride = image.Width * 4;
        var dib = new byte[40 + stride * image.Height];
        var span = dib.AsSpan();
        BinaryPrimitives.WriteInt32LittleEndian(span, 40);
        BinaryPrimitives.WriteInt32LittleEndian(span[4..], image.Width);
        BinaryPrimitives.WriteInt32LittleEndian(span[8..], image.Height);
        BinaryPrimitives.WriteUInt16LittleEndian(span[12..], 1);
        BinaryPrimitives.WriteUInt16LittleEndian(span[14..], 32);
        BinaryPrimitives.WriteInt32LittleEndian(span[20..], stride * image.Height);
        for (var y = 0; y < image.Height; y++)
        {
            var row = 40 + (image.Height - 1 - y) * stride;
            for (var x = 0; x < image.Width; x++)
            {
                var (r, g, b, a) = image.GetPixel(x, y);
                dib[row + x * 4] = b;
                dib[row + x * 4 + 1] = g;
                dib[row + x * 4 + 2] = r;
                dib[row + x * 4 + 3] = a;
            }
        }
        return dib;
    }

    /// <summary>Width, height (of the image, not of image+mask) and bits per pixel, from the header only.</summary>
    public static (int Width, int Height, int BitCount)? ReadInfo(ReadOnlySpan<byte> dib, bool iconMask)
    {
        if (dib.Length < 12) return null;
        var headerSize = BinaryPrimitives.ReadInt32LittleEndian(dib);
        if (headerSize == 12)
            return (BinaryPrimitives.ReadUInt16LittleEndian(dib[4..]),
                BinaryPrimitives.ReadUInt16LittleEndian(dib[6..]) / (iconMask ? 2 : 1),
                BinaryPrimitives.ReadUInt16LittleEndian(dib[10..]));
        if (headerSize < 40 || dib.Length < 40) return null;
        var width = BinaryPrimitives.ReadInt32LittleEndian(dib[4..]);
        var height = Math.Abs(BinaryPrimitives.ReadInt32LittleEndian(dib[8..]));
        return (width, iconMask ? height / 2 : height, BinaryPrimitives.ReadUInt16LittleEndian(dib[14..]));
    }

    /// <summary>
    /// Decodes a DIB (1/4/8/16/24/32 bits, uncompressed or bit fields). With <paramref name="iconMask"/> the
    /// height is doubled and a 1-bit AND mask follows the pixels (icons and cursors). Null when unsupported.
    /// </summary>
    public static RgbaImage? Decode(ReadOnlySpan<byte> dib, bool iconMask = false)
    {
        try
        {
            return DecodeCore(dib, iconMask);
        }
        catch (Exception e) when (e is ArgumentException or IndexOutOfRangeException or ArgumentOutOfRangeException)
        {
            return null;
        }
    }

    private static RgbaImage? DecodeCore(ReadOnlySpan<byte> dib, bool iconMask)
    {
        if (dib.Length < 12) return null;
        var headerSize = BinaryPrimitives.ReadInt32LittleEndian(dib);
        int width, height, bitCount, compression = 0, colorsUsed = 0, paletteEntrySize = 4;
        if (headerSize == 12)
        {
            width = BinaryPrimitives.ReadUInt16LittleEndian(dib[4..]);
            height = BinaryPrimitives.ReadInt16LittleEndian(dib[6..]);
            bitCount = BinaryPrimitives.ReadUInt16LittleEndian(dib[10..]);
            paletteEntrySize = 3;
        }
        else if (headerSize >= 40)
        {
            width = BinaryPrimitives.ReadInt32LittleEndian(dib[4..]);
            height = BinaryPrimitives.ReadInt32LittleEndian(dib[8..]);
            bitCount = BinaryPrimitives.ReadUInt16LittleEndian(dib[14..]);
            compression = BinaryPrimitives.ReadInt32LittleEndian(dib[16..]);
            colorsUsed = BinaryPrimitives.ReadInt32LittleEndian(dib[32..]);
        }
        else return null;

        var topDown = height < 0;
        height = Math.Abs(height);
        if (iconMask) height /= 2;
        if (width <= 0 || height <= 0 || width > 16384 || height > 16384) return null;
        if (compression is not (0 or 3 or 6)) return null; // RLE / JPEG / PNG inside a DIB: not handled here

        // Bit fields: after a 40-byte header, or inside V4/V5 headers.
        uint rMask = 0, gMask = 0, bMask = 0, aMask = 0;
        var offset = headerSize;
        if (compression is 3 or 6)
        {
            var masks = headerSize >= 52 ? dib[40..] : dib[headerSize..];
            rMask = BinaryPrimitives.ReadUInt32LittleEndian(masks);
            gMask = BinaryPrimitives.ReadUInt32LittleEndian(masks[4..]);
            bMask = BinaryPrimitives.ReadUInt32LittleEndian(masks[8..]);
            if (compression == 6 || headerSize >= 56) aMask = BinaryPrimitives.ReadUInt32LittleEndian(masks[12..]);
            if (headerSize == 40) offset += compression == 6 ? 16 : 12;
        }
        else if (bitCount == 16)
        {
            (rMask, gMask, bMask) = (0x7C00, 0x03E0, 0x001F);
        }

        var paletteSize = bitCount <= 8 ? (colorsUsed > 0 ? colorsUsed : 1 << bitCount) : 0;
        var palette = dib.Slice(offset, paletteSize * paletteEntrySize);
        offset += paletteSize * paletteEntrySize;

        var stride = (width * bitCount + 31) / 32 * 4;
        var pixels = dib.Slice(offset, stride * height);
        var image = new RgbaImage(width, height);
        var anyAlpha = false;

        for (var row = 0; row < height; row++)
        {
            var y = topDown ? row : height - 1 - row;
            var line = pixels.Slice(row * stride, stride);
            for (var x = 0; x < width; x++)
            {
                byte r, g, b, a = 255;
                switch (bitCount)
                {
                    case 1 or 2 or 4 or 8:
                    {
                        var bit = x * bitCount;
                        var index = (line[bit / 8] >> (8 - bitCount - bit % 8)) & ((1 << bitCount) - 1);
                        if (index >= paletteSize) index = 0;
                        b = palette[index * paletteEntrySize];
                        g = palette[index * paletteEntrySize + 1];
                        r = palette[index * paletteEntrySize + 2];
                        break;
                    }
                    case 16:
                    {
                        uint v = BinaryPrimitives.ReadUInt16LittleEndian(line[(x * 2)..]);
                        (r, g, b) = (Field(v, rMask), Field(v, gMask), Field(v, bMask));
                        if (aMask != 0) { a = Field(v, aMask); anyAlpha |= a != 0; }
                        break;
                    }
                    case 24:
                        b = line[x * 3];
                        g = line[x * 3 + 1];
                        r = line[x * 3 + 2];
                        break;
                    case 32:
                        if (compression is 3 or 6)
                        {
                            var v = BinaryPrimitives.ReadUInt32LittleEndian(line[(x * 4)..]);
                            (r, g, b) = (Field(v, rMask), Field(v, gMask), Field(v, bMask));
                            a = aMask != 0 ? Field(v, aMask) : (byte)0;
                        }
                        else
                        {
                            b = line[x * 4];
                            g = line[x * 4 + 1];
                            r = line[x * 4 + 2];
                            a = line[x * 4 + 3];
                        }
                        anyAlpha |= a != 0;
                        break;
                    default:
                        return null;
                }
                image.SetPixel(x, y, r, g, b, a);
            }
        }

        // 32-bit images whose alpha is all zero are opaque (old tools left the byte empty).
        if (bitCount == 32 || aMask != 0)
            if (!anyAlpha)
                for (var i = 3; i < image.Pixels.Length; i += 4) image.Pixels[i] = 255;

        // Icons: the AND mask (1 = transparent) applies when the image has no alpha of its own.
        if (iconMask && !anyAlpha)
        {
            var maskStride = (width + 31) / 32 * 4;
            var maskStart = offset + stride * height;
            if (dib.Length >= maskStart + maskStride * height)
            {
                var mask = dib.Slice(maskStart, maskStride * height);
                for (var row = 0; row < height; row++)
                {
                    var y = topDown ? row : height - 1 - row;
                    for (var x = 0; x < width; x++)
                        if ((mask[row * maskStride + x / 8] & (0x80 >> (x % 8))) != 0)
                            image.Pixels[(y * width + x) * 4 + 3] = 0;
                }
            }
        }
        return image;
    }

    private static byte Field(uint value, uint mask)
    {
        if (mask == 0) return 0;
        var shift = System.Numerics.BitOperations.TrailingZeroCount(mask);
        var max = mask >> shift;
        return (byte)(((value & mask) >> shift) * 255 / max);
    }

    /// <summary>Offset of the pixels inside a DIB: header, bit-field masks and palette.</summary>
    private static int PixelOffset(ReadOnlySpan<byte> dib)
    {
        if (dib.Length < 12) return dib.Length;
        var headerSize = BinaryPrimitives.ReadInt32LittleEndian(dib);
        if (headerSize == 12)
        {
            var bits12 = BinaryPrimitives.ReadUInt16LittleEndian(dib[10..]);
            return 12 + (bits12 <= 8 ? (1 << bits12) * 3 : 0);
        }
        if (dib.Length < 40) return dib.Length;
        var bitCount = BinaryPrimitives.ReadUInt16LittleEndian(dib[14..]);
        var compression = BinaryPrimitives.ReadInt32LittleEndian(dib[16..]);
        var colorsUsed = BinaryPrimitives.ReadInt32LittleEndian(dib[32..]);
        var offset = headerSize;
        if (headerSize == 40 && compression == 3) offset += 12;
        if (headerSize == 40 && compression == 6) offset += 16;
        if (bitCount <= 8) offset += (colorsUsed > 0 ? colorsUsed : 1 << bitCount) * 4;
        else if (colorsUsed > 0) offset += colorsUsed * 4;
        return offset;
    }
}
