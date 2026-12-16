using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using TugaEdit.Core.Imaging;

namespace TugaEdit.App.Services;

/// <summary>Between the Core's <see cref="RgbaImage"/> and Avalonia bitmaps.</summary>
public static class ImageBridge
{
    /// <summary>A bitmap to show; null when the platform can't make one (e.g. headless tests without Skia).</summary>
    public static Bitmap? ToBitmap(RgbaImage? image)
    {
        if (image is null) return null;
        try
        {
            var bitmap = new WriteableBitmap(new PixelSize(image.Width, image.Height), new Vector(96, 96),
                PixelFormat.Rgba8888, AlphaFormat.Unpremul);
            using var buffer = bitmap.Lock();
            var stride = image.Width * 4;
            for (var y = 0; y < image.Height; y++)
                Marshal.Copy(image.Pixels, y * stride, buffer.Address + y * buffer.RowBytes, stride);
            return bitmap;
        }
        catch (Exception e) when (e is NotSupportedException or InvalidOperationException or ArgumentException)
        {
            return null;
        }
    }

    /// <summary>Shows encoded image bytes (PNG, JPEG, GIF, BMP, ICO...) via Avalonia; null when not decodable.</summary>
    public static Bitmap? ToBitmap(byte[] encoded)
    {
        if (PngCodec.Decode(encoded) is { } png) return ToBitmap(png);
        try
        {
            using var stream = new MemoryStream(encoded);
            return new Bitmap(stream);
        }
        catch (Exception)
        {
            return null; // not an image Skia can read
        }
    }

    /// <summary>Signatures of the other formats Skia reads (JPEG, GIF, WebP, HEIF/AVIF, TIFF is not one of them).</summary>
    private static bool LooksLikePicture(ReadOnlySpan<byte> d) =>
        (d.Length > 3 && d[0] == 0xFF && d[1] == 0xD8 && d[2] == 0xFF)
        || (d.Length > 6 && (d[..6].SequenceEqual("GIF87a"u8) || d[..6].SequenceEqual("GIF89a"u8)))
        || (d.Length > 12 && d[..4].SequenceEqual("RIFF"u8) && d.Slice(8, 4).SequenceEqual("WEBP"u8))
        || (d.Length > 12 && d.Slice(4, 4).SequenceEqual("ftyp"u8));

    /// <summary>
    /// Pixels of an image file chosen by the user: PNG, BMP and ICO (largest image) are read by the Core,
    /// anything else (JPEG, GIF, WebP...) by Avalonia. Null when it isn't an image.
    /// </summary>
    public static RgbaImage? Decode(byte[] data)
    {
        if (PngCodec.Decode(data) is { } png) return png;
        if (DibCodec.DibFromBmpFile(data) is { } dib && DibCodec.Decode(dib) is { } bmp) return bmp;
        if (IcoFile.IsIco(data))
            return IcoFile.Parse(data, out _).OrderByDescending(i => i.Width).Select(i => i.Decode()).FirstOrDefault(i => i is not null);
        if (!LooksLikePicture(data)) return null;
        try
        {
            using var stream = new MemoryStream(data);
            using var bitmap = new Bitmap(stream);
            var size = bitmap.PixelSize;
            var stride = size.Width * 4;
            var buffer = new byte[stride * size.Height];
            var handle = GCHandle.Alloc(buffer, GCHandleType.Pinned);
            try
            {
                bitmap.CopyPixels(new PixelRect(size), handle.AddrOfPinnedObject(), buffer.Length, stride);
            }
            finally
            {
                handle.Free();
            }
            var bgra = bitmap.Format == PixelFormat.Bgra8888;
            if (!bgra && bitmap.Format != PixelFormat.Rgba8888) return null;
            var premultiplied = bitmap.AlphaFormat != AlphaFormat.Unpremul;
            var image = new RgbaImage(size.Width, size.Height, buffer);
            for (var i = 0; i < buffer.Length; i += 4)
            {
                if (bgra) (buffer[i], buffer[i + 2]) = (buffer[i + 2], buffer[i]);
                var a = buffer[i + 3];
                if (premultiplied && a is > 0 and < 255)
                    for (var c = 0; c < 3; c++) buffer[i + c] = (byte)Math.Min(255, buffer[i + c] * 255 / a);
            }
            return image;
        }
        catch (Exception)
        {
            return null;
        }
    }
}
