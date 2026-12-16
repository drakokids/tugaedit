namespace TugaEdit.Core.Imaging;

/// <summary>
/// A plain image: 8-bit RGBA pixels, not premultiplied, row by row from the top. The resource editors work on
/// these so that decoding, resizing and encoding stay testable without a UI toolkit.
/// </summary>
public sealed class RgbaImage
{
    public RgbaImage(int width, int height, byte[]? pixels = null)
    {
        if (width <= 0 || height <= 0) throw new ArgumentOutOfRangeException(nameof(width), "Empty image.");
        Width = width;
        Height = height;
        Pixels = pixels ?? new byte[width * height * 4];
        if (Pixels.Length != width * height * 4) throw new ArgumentException("Pixel buffer size does not match.", nameof(pixels));
    }

    public int Width { get; }
    public int Height { get; }
    public byte[] Pixels { get; }

    public void SetPixel(int x, int y, byte r, byte g, byte b, byte a)
    {
        var i = (y * Width + x) * 4;
        Pixels[i] = r;
        Pixels[i + 1] = g;
        Pixels[i + 2] = b;
        Pixels[i + 3] = a;
    }

    public (byte R, byte G, byte B, byte A) GetPixel(int x, int y)
    {
        var i = (y * Width + x) * 4;
        return (Pixels[i], Pixels[i + 1], Pixels[i + 2], Pixels[i + 3]);
    }

    /// <summary>
    /// Scaled copy (area average when shrinking, bilinear when growing), with alpha taken into account so that
    /// transparent pixels don't darken the edges.
    /// </summary>
    public RgbaImage Resize(int width, int height)
    {
        if (width == Width && height == Height) return new RgbaImage(width, height, (byte[])Pixels.Clone());
        return width <= Width && height <= Height ? Shrink(width, height) : Bilinear(width, height);
    }

    /// <summary>The image scaled to fit a square of <paramref name="size"/> pixels, centred (icons are square).</summary>
    public RgbaImage ToSquare(int size)
    {
        if (Width == Height) return Resize(size, size);
        var scale = (double)size / Math.Max(Width, Height);
        var w = Math.Max(1, (int)Math.Round(Width * scale));
        var h = Math.Max(1, (int)Math.Round(Height * scale));
        var scaled = Resize(w, h);
        var result = new RgbaImage(size, size);
        int ox = (size - w) / 2, oy = (size - h) / 2;
        for (var y = 0; y < h; y++)
            Buffer.BlockCopy(scaled.Pixels, y * w * 4, result.Pixels, ((y + oy) * size + ox) * 4, w * 4);
        return result;
    }

    private RgbaImage Shrink(int width, int height)
    {
        var result = new RgbaImage(width, height);
        var sx = (double)Width / width;
        var sy = (double)Height / height;
        for (var y = 0; y < height; y++)
        {
            double y0 = y * sy, y1 = y0 + sy;
            for (var x = 0; x < width; x++)
            {
                double x0 = x * sx, x1 = x0 + sx;
                double r = 0, g = 0, b = 0, a = 0, area = 0;
                for (var py = (int)y0; py < Math.Min(Height, (int)Math.Ceiling(y1)); py++)
                {
                    var wy = Math.Min(y1, py + 1) - Math.Max(y0, py);
                    if (wy <= 0) continue;
                    for (var px = (int)x0; px < Math.Min(Width, (int)Math.Ceiling(x1)); px++)
                    {
                        var wx = Math.Min(x1, px + 1) - Math.Max(x0, px);
                        if (wx <= 0) continue;
                        var w = wx * wy;
                        var i = (py * Width + px) * 4;
                        var pa = Pixels[i + 3] * w;
                        r += Pixels[i] * pa;
                        g += Pixels[i + 1] * pa;
                        b += Pixels[i + 2] * pa;
                        a += pa;
                        area += w;
                    }
                }
                var o = (y * width + x) * 4;
                if (a > 0)
                {
                    result.Pixels[o] = ToByte(r / a);
                    result.Pixels[o + 1] = ToByte(g / a);
                    result.Pixels[o + 2] = ToByte(b / a);
                }
                result.Pixels[o + 3] = area > 0 ? ToByte(a / area) : (byte)0;
            }
        }
        return result;
    }

    private RgbaImage Bilinear(int width, int height)
    {
        var result = new RgbaImage(width, height);
        for (var y = 0; y < height; y++)
        {
            var fy = Math.Clamp((y + 0.5) * Height / height - 0.5, 0, Height - 1);
            int y0 = (int)fy, y1 = Math.Min(y0 + 1, Height - 1);
            var ty = fy - y0;
            for (var x = 0; x < width; x++)
            {
                var fx = Math.Clamp((x + 0.5) * Width / width - 0.5, 0, Width - 1);
                int x0 = (int)fx, x1 = Math.Min(x0 + 1, Width - 1);
                var tx = fx - x0;
                double r = 0, g = 0, b = 0, a = 0;
                Accumulate(x0, y0, (1 - tx) * (1 - ty));
                Accumulate(x1, y0, tx * (1 - ty));
                Accumulate(x0, y1, (1 - tx) * ty);
                Accumulate(x1, y1, tx * ty);
                var o = (y * width + x) * 4;
                if (a > 0)
                {
                    result.Pixels[o] = ToByte(r / a);
                    result.Pixels[o + 1] = ToByte(g / a);
                    result.Pixels[o + 2] = ToByte(b / a);
                }
                result.Pixels[o + 3] = ToByte(a);

                void Accumulate(int px, int py, double w)
                {
                    var i = (py * Width + px) * 4;
                    var pa = Pixels[i + 3] * w;
                    r += Pixels[i] * pa;
                    g += Pixels[i + 1] * pa;
                    b += Pixels[i + 2] * pa;
                    a += pa;
                }
            }
        }
        return result;
    }

    private static byte ToByte(double v) => (byte)Math.Clamp((int)Math.Round(v), 0, 255);
}
