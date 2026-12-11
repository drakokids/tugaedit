using System.Text;
using SharpCompress.Compressors.LZMA;

namespace TugaEdit.Core.Archives;

/// <summary>An item to store in a .7z: a folder, or a file with its contents.</summary>
public sealed record SevenZipItem(string Name, bool IsDirectory, byte[] Data, DateTime? Modified = null, int? Attributes = null);

/// <summary>
/// Minimal .7z writer: every file goes, in order, into one solid LZMA stream; folders and empty files
/// are stored as empty streams. Enough to rewrite an archive after editing one of its files.
/// Format: 7-Zip's DOC/7zFormat.txt. (SharpCompress reads .7z but can't write it.)
/// </summary>
public static class SevenZipWriter
{
    private static readonly byte[] Signature = [(byte)'7', (byte)'z', 0xBC, 0xAF, 0x27, 0x1C];

    private const byte kEnd = 0x00, kHeader = 0x01, kMainStreamsInfo = 0x04, kFilesInfo = 0x05, kPackInfo = 0x06,
        kUnPackInfo = 0x07, kSubStreamsInfo = 0x08, kSize = 0x09, kCRC = 0x0A, kFolder = 0x0B,
        kCodersUnPackSize = 0x0C, kNumUnPackStream = 0x0D, kEmptyStream = 0x0E, kEmptyFile = 0x0F,
        kName = 0x11, kMTime = 0x14, kWinAttributes = 0x15;

    private const int FileAttributeDirectory = 0x10, FileAttributeArchive = 0x20;

    public static void Write(Stream output, IReadOnlyList<SevenZipItem> items)
    {
        var withData = items.Where(HasStream).ToList();

        // Packed (compressed) streams: everything after the 32-byte signature header.
        byte[] packed = [], properties = [];
        if (withData.Count > 0)
        {
            var total = withData.Sum(i => (long)i.Data.Length);
            var dictionary = (int)Math.Clamp(total, 1 << 16, 1 << 24);
            using var buffer = new MemoryStream();
            using (var lzma = new LzmaStream(new LzmaEncoderProperties(false, dictionary), false, buffer))
            {
                foreach (var item in withData) lzma.Write(item.Data, 0, item.Data.Length);
                properties = lzma.Properties;
            }
            packed = buffer.ToArray();
        }

        var header = BuildHeader(items, withData, packed.Length, properties);

        var start = new byte[20];
        BitConverter.TryWriteBytes(start.AsSpan(0, 8), (ulong)packed.Length); // next header offset
        BitConverter.TryWriteBytes(start.AsSpan(8, 8), (ulong)header.Length);  // next header size
        BitConverter.TryWriteBytes(start.AsSpan(16, 4), Crc32.Compute(header));

        output.Write(Signature);
        output.Write([0, 4]); // format version 0.4
        output.Write(BitConverter.GetBytes(Crc32.Compute(start)));
        output.Write(start);
        output.Write(packed);
        output.Write(header);
    }

    private static bool HasStream(SevenZipItem item) => !item.IsDirectory && item.Data.Length > 0;

    private static byte[] BuildHeader(IReadOnlyList<SevenZipItem> items, List<SevenZipItem> withData, long packSize, byte[] properties)
    {
        var h = new HeaderWriter();
        h.Byte(kHeader);

        if (withData.Count > 0)
        {
            h.Byte(kMainStreamsInfo);

            h.Byte(kPackInfo);
            h.Number(0);                  // pack position
            h.Number(1);                  // one pack stream
            h.Byte(kSize);
            h.Number((ulong)packSize);
            h.Byte(kEnd);

            h.Byte(kUnPackInfo);
            h.Byte(kFolder);
            h.Number(1);                  // one folder
            h.Byte(0);                    // not external
            h.Number(1);                  // one coder
            h.Byte(0x23);                 // codec id size 3, has properties
            h.Bytes([0x03, 0x01, 0x01]);  // LZMA
            h.Number((ulong)properties.Length);
            h.Bytes(properties);
            h.Byte(kCodersUnPackSize);
            h.Number((ulong)withData.Sum(i => (long)i.Data.Length));
            h.Byte(kEnd);

            h.Byte(kSubStreamsInfo);
            h.Byte(kNumUnPackStream);
            h.Number((ulong)withData.Count);
            if (withData.Count > 1)
            {
                h.Byte(kSize);
                foreach (var item in withData.Take(withData.Count - 1)) h.Number((ulong)item.Data.Length);
            }
            h.Byte(kCRC);
            h.Byte(1);                    // all defined
            foreach (var item in withData) h.UInt32(Crc32.Compute(item.Data));
            h.Byte(kEnd);

            h.Byte(kEnd);
        }

        if (items.Count > 0)
        {
            h.Byte(kFilesInfo);
            h.Number((ulong)items.Count);

            var empty = items.Select(i => !HasStream(i)).ToArray();
            if (empty.Any(e => e))
            {
                var vector = BitVector(empty);
                h.Byte(kEmptyStream);
                h.Number((ulong)vector.Length);
                h.Bytes(vector);

                var emptyFiles = items.Where(i => !HasStream(i)).Select(i => !i.IsDirectory).ToArray();
                if (emptyFiles.Any(e => e))
                {
                    var files = BitVector(emptyFiles);
                    h.Byte(kEmptyFile);
                    h.Number((ulong)files.Length);
                    h.Bytes(files);
                }
            }

            var names = new MemoryStream();
            foreach (var item in items)
            {
                names.Write(Encoding.Unicode.GetBytes(item.Name.Replace('\\', '/').Trim('/')));
                names.Write([0, 0]);
            }
            h.Byte(kName);
            h.Number((ulong)names.Length + 1);
            h.Byte(0);                    // not external
            h.Bytes(names.ToArray());

            h.Byte(kMTime);
            h.Number((ulong)(2 + 8 * items.Count));
            h.Byte(1);                    // all defined
            h.Byte(0);                    // not external
            foreach (var item in items)
                h.UInt64((ulong)(item.Modified ?? DateTime.UtcNow).ToUniversalTime().ToFileTimeUtc());

            h.Byte(kWinAttributes);
            h.Number((ulong)(2 + 4 * items.Count));
            h.Byte(1);
            h.Byte(0);
            foreach (var item in items)
                h.UInt32((uint)(item.Attributes ?? (item.IsDirectory ? FileAttributeDirectory : FileAttributeArchive)));

            h.Byte(kEnd);
        }

        h.Byte(kEnd);
        return h.ToArray();
    }

    /// <summary>Booleans packed MSB first, as 7z wants.</summary>
    private static byte[] BitVector(bool[] bits)
    {
        var bytes = new byte[(bits.Length + 7) / 8];
        for (var i = 0; i < bits.Length; i++)
            if (bits[i]) bytes[i / 8] |= (byte)(0x80 >> (i % 8));
        return bytes;
    }

    private sealed class HeaderWriter
    {
        private readonly MemoryStream _stream = new();

        public void Byte(byte b) => _stream.WriteByte(b);
        public void Bytes(byte[] bytes) => _stream.Write(bytes);
        public void UInt32(uint v) => _stream.Write(BitConverter.GetBytes(v));
        public void UInt64(ulong v) => _stream.Write(BitConverter.GetBytes(v));
        public byte[] ToArray() => _stream.ToArray();

        /// <summary>7z variable-length number: leading 1-bits of the first byte count extra bytes.</summary>
        public void Number(ulong value)
        {
            byte first = 0, mask = 0x80;
            int i;
            for (i = 0; i < 8; i++)
            {
                if (value < 1UL << (7 * (i + 1)))
                {
                    first |= (byte)(value >> (8 * i));
                    break;
                }
                first |= mask;
                mask >>= 1;
            }
            Byte(first);
            for (; i > 0; i--)
            {
                Byte((byte)value);
                value >>= 8;
            }
        }
    }
}

internal static class Crc32
{
    private static readonly uint[] Table = Enumerable.Range(0, 256).Select(n =>
    {
        var c = (uint)n;
        for (var k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320 ^ (c >> 1) : c >> 1;
        return c;
    }).ToArray();

    public static uint Compute(ReadOnlySpan<byte> data)
    {
        var crc = 0xFFFFFFFFu;
        foreach (var b in data) crc = Table[(crc ^ b) & 0xFF] ^ (crc >> 8);
        return crc ^ 0xFFFFFFFFu;
    }
}
