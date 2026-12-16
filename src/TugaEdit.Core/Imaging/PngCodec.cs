using System.Buffers.Binary;
using System.IO.Compression;

namespace TugaEdit.Core.Imaging;

/// <summary>
/// Minimal PNG reader/writer for icons: writes 8-bit RGBA; reads non-interlaced PNGs of every colour type and
/// bit depth (interlaced ones return null and are left to the UI toolkit).
/// </summary>
public static class PngCodec
{
    private static readonly byte[] Signature = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];

    public static bool IsPng(ReadOnlySpan<byte> data) => data.Length >= 8 && data[..8].SequenceEqual(Signature);

    /// <summary>Width and height from the IHDR chunk, without decoding.</summary>
    public static (int Width, int Height)? ReadSize(ReadOnlySpan<byte> data)
    {
        if (!IsPng(data) || data.Length < 24) return null;
        return ((int)BinaryPrimitives.ReadUInt32BigEndian(data[16..]), (int)BinaryPrimitives.ReadUInt32BigEndian(data[20..]));
    }

    public static byte[] Encode(RgbaImage image)
    {
        using var output = new MemoryStream();
        output.Write(Signature);

        var header = new byte[13];
        BinaryPrimitives.WriteUInt32BigEndian(header, (uint)image.Width);
        BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(4), (uint)image.Height);
        header[8] = 8; // bit depth
        header[9] = 6; // RGBA
        WriteChunk(output, "IHDR", header);

        using (var compressed = new MemoryStream())
        {
            using (var z = new ZLibStream(compressed, CompressionLevel.SmallestSize, leaveOpen: true))
            {
                var stride = image.Width * 4;
                var previous = new byte[stride];
                var filtered = new byte[stride + 1];
                var best = new byte[stride + 1];
                for (var y = 0; y < image.Height; y++)
                {
                    var row = image.Pixels.AsSpan(y * stride, stride);
                    // Adaptive filter: the one with the smallest sum of absolute values (the usual heuristic).
                    var bestScore = long.MaxValue;
                    for (byte filter = 0; filter <= 4; filter++)
                    {
                        filtered[0] = filter;
                        long score = 0;
                        for (var i = 0; i < stride; i++)
                        {
                            int a = i >= 4 ? row[i - 4] : 0, b = previous[i], c = i >= 4 ? previous[i - 4] : 0;
                            var value = (byte)(row[i] - filter switch
                            {
                                1 => a,
                                2 => b,
                                3 => (a + b) / 2,
                                4 => Paeth(a, b, c),
                                _ => 0,
                            });
                            filtered[i + 1] = value;
                            score += (sbyte)value < 0 ? -(sbyte)value : value;
                        }
                        if (score < bestScore)
                        {
                            bestScore = score;
                            filtered.CopyTo(best, 0);
                        }
                    }
                    z.Write(best);
                    row.CopyTo(previous);
                }
            }
            WriteChunk(output, "IDAT", compressed.ToArray());
        }
        WriteChunk(output, "IEND", []);
        return output.ToArray();
    }

    /// <summary>The image, or null when it isn't a PNG this reader handles (interlaced, corrupt).</summary>
    public static RgbaImage? Decode(ReadOnlySpan<byte> data)
    {
        if (!IsPng(data)) return null;
        try
        {
            return DecodeCore(data);
        }
        catch (Exception e) when (e is InvalidDataException or ArgumentException or IndexOutOfRangeException or EndOfStreamException)
        {
            return null;
        }
    }

    private static RgbaImage? DecodeCore(ReadOnlySpan<byte> data)
    {
        int width = 0, height = 0, depth = 0, colorType = 0, interlace = 0;
        byte[]? palette = null, transparency = null;
        using var idat = new MemoryStream();
        var pos = 8;
        while (pos + 8 <= data.Length)
        {
            var length = (int)BinaryPrimitives.ReadUInt32BigEndian(data[pos..]);
            var type = System.Text.Encoding.ASCII.GetString(data.Slice(pos + 4, 4));
            var body = data.Slice(pos + 8, length);
            switch (type)
            {
                case "IHDR":
                    width = (int)BinaryPrimitives.ReadUInt32BigEndian(body);
                    height = (int)BinaryPrimitives.ReadUInt32BigEndian(body[4..]);
                    depth = body[8];
                    colorType = body[9];
                    interlace = body[12];
                    break;
                case "PLTE": palette = body.ToArray(); break;
                case "tRNS": transparency = body.ToArray(); break;
                case "IDAT": idat.Write(body); break;
            }
            if (type == "IEND") break;
            pos += 12 + length;
        }
        if (width <= 0 || height <= 0 || interlace != 0 || (long)width * height > 64L * 1024 * 1024) return null;

        var channels = colorType switch { 0 => 1, 2 => 3, 3 => 1, 4 => 2, 6 => 4, _ => 0 };
        if (channels == 0 || depth is not (1 or 2 or 4 or 8 or 16)) return null;
        var bitsPerPixel = channels * depth;
        var stride = (width * bitsPerPixel + 7) / 8;
        var bpp = Math.Max(1, bitsPerPixel / 8);

        idat.Position = 0;
        using var z = new ZLibStream(idat, CompressionMode.Decompress);
        var raw = new byte[(stride + 1) * height];
        z.ReadExactly(raw);

        var image = new RgbaImage(width, height);
        var previous = new byte[stride];
        var row = new byte[stride];
        for (var y = 0; y < height; y++)
        {
            var filter = raw[y * (stride + 1)];
            Array.Copy(raw, y * (stride + 1) + 1, row, 0, stride);
            for (var i = 0; i < stride; i++)
            {
                int a = i >= bpp ? row[i - bpp] : 0, b = previous[i], c = i >= bpp ? previous[i - bpp] : 0;
                row[i] = (byte)(row[i] + filter switch
                {
                    1 => a,
                    2 => b,
                    3 => (a + b) / 2,
                    4 => Paeth(a, b, c),
                    _ => 0,
                });
            }
            for (var x = 0; x < width; x++) WritePixel(image, x, y, row, colorType, depth, channels, palette, transparency);
            (previous, row) = (row, previous);
        }
        return image;
    }

    private static void WritePixel(RgbaImage image, int x, int y, byte[] row, int colorType, int depth, int channels,
        byte[]? palette, byte[]? trns)
    {
        int Sample(int channel)
        {
            if (depth == 8) return row[x * channels + channel];
            if (depth == 16) return row[(x * channels + channel) * 2]; // high byte
            // 1/2/4 bits: only gray and palette images (one channel)
            var bit = x * depth;
            var value = (row[bit / 8] >> (8 - depth - bit % 8)) & ((1 << depth) - 1);
            return value;
        }

        int Raw16(int channel) => depth == 16
            ? (row[(x * channels + channel) * 2] << 8) | row[(x * channels + channel) * 2 + 1]
            : Sample(channel);

        switch (colorType)
        {
            case 0:
            {
                var raw = Raw16(0);
                var gray = depth < 8 ? Sample(0) * 255 / ((1 << depth) - 1) : Sample(0);
                var transparent = trns is { Length: >= 2 } && raw == ((trns[0] << 8) | trns[1]);
                image.SetPixel(x, y, (byte)gray, (byte)gray, (byte)gray, transparent ? (byte)0 : (byte)255);
                break;
            }
            case 2:
            {
                var transparent = trns is { Length: >= 6 }
                                  && Raw16(0) == ((trns[0] << 8) | trns[1])
                                  && Raw16(1) == ((trns[2] << 8) | trns[3])
                                  && Raw16(2) == ((trns[4] << 8) | trns[5]);
                image.SetPixel(x, y, (byte)Sample(0), (byte)Sample(1), (byte)Sample(2), transparent ? (byte)0 : (byte)255);
                break;
            }
            case 3:
            {
                var index = Sample(0);
                if (palette is null || index * 3 + 2 >= palette.Length) return;
                var alpha = trns is not null && index < trns.Length ? trns[index] : (byte)255;
                image.SetPixel(x, y, palette[index * 3], palette[index * 3 + 1], palette[index * 3 + 2], alpha);
                break;
            }
            case 4:
                image.SetPixel(x, y, (byte)Sample(0), (byte)Sample(0), (byte)Sample(0), (byte)Sample(1));
                break;
            case 6:
                image.SetPixel(x, y, (byte)Sample(0), (byte)Sample(1), (byte)Sample(2), (byte)Sample(3));
                break;
        }
    }

    private static int Paeth(int a, int b, int c)
    {
        var p = a + b - c;
        int pa = Math.Abs(p - a), pb = Math.Abs(p - b), pc = Math.Abs(p - c);
        return pa <= pb && pa <= pc ? a : pb <= pc ? b : c;
    }

    private static void WriteChunk(Stream output, string type, byte[] body)
    {
        Span<byte> buffer = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(buffer, (uint)body.Length);
        output.Write(buffer);
        var typeBytes = System.Text.Encoding.ASCII.GetBytes(type);
        output.Write(typeBytes);
        output.Write(body);
        var crc = Crc32.Update(Crc32.Update(0xFFFFFFFF, typeBytes), body) ^ 0xFFFFFFFF;
        BinaryPrimitives.WriteUInt32BigEndian(buffer, crc);
        output.Write(buffer);
    }

    private static class Crc32
    {
        private static readonly uint[] Table = Build();

        private static uint[] Build()
        {
            var table = new uint[256];
            for (uint n = 0; n < 256; n++)
            {
                var c = n;
                for (var k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320 ^ (c >> 1) : c >> 1;
                table[n] = c;
            }
            return table;
        }

        public static uint Update(uint crc, ReadOnlySpan<byte> data)
        {
            foreach (var b in data) crc = Table[(crc ^ b) & 0xFF] ^ (crc >> 8);
            return crc;
        }
    }
}
