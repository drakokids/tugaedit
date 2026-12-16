using System.Buffers.Binary;
using System.Text;

namespace TugaEdit.Core.Resources;

/// <summary>A StringFileInfo table ("040904B0" = US English, Unicode) with its key/value pairs, in order.</summary>
public sealed class VersionStringTable
{
    public string Key { get; set; } = "040904B0";
    public List<KeyValuePair<string, string>> Values { get; } = [];
}

/// <summary>
/// VERSIONINFO resource: VS_FIXEDFILEINFO (numbers) + StringFileInfo (texts) + VarFileInfo (translations).
/// Read into this model and written back from it (unknown blocks are dropped; there are none in practice).
/// </summary>
public sealed class Win32VersionInfo
{
    private const uint FixedSignature = 0xFEEF04BD;

    public ushort[] FileVersion { get; set; } = [1, 0, 0, 0];
    public ushort[] ProductVersion { get; set; } = [1, 0, 0, 0];
    public uint FileFlagsMask { get; set; } = 0x3F;
    public uint FileFlags { get; set; }
    public uint FileOS { get; set; } = 0x40004; // VOS_NT_WINDOWS32
    public uint FileType { get; set; } = 1;     // VFT_APP
    public uint FileSubtype { get; set; }
    public ulong FileDate { get; set; }
    public List<VersionStringTable> StringTables { get; } = [];

    /// <summary>VarFileInfo\Translation: language in the low word, code page in the high word.</summary>
    public List<uint> Translations { get; } = [];

    /// <summary>The usual fields, offered when a table is new.</summary>
    public static readonly string[] StandardKeys =
    [
        "CompanyName", "FileDescription", "FileVersion", "InternalName", "LegalCopyright",
        "OriginalFilename", "ProductName", "ProductVersion",
    ];

    public static Win32VersionInfo CreateDefault(ushort language)
    {
        var info = new Win32VersionInfo();
        var table = new VersionStringTable { Key = $"{language:X4}04B0" };
        foreach (var key in StandardKeys)
            table.Values.Add(new(key, key is "FileVersion" or "ProductVersion" ? "1.0.0.0" : ""));
        info.StringTables.Add(table);
        info.Translations.Add((uint)(language | (1200 << 16)));
        return info;
    }

    public static string FormatVersion(ushort[] v) => string.Join('.', v);

    public static bool TryParseVersion(string text, out ushort[] version)
    {
        version = [0, 0, 0, 0];
        var parts = text.Trim().Split('.', ',');
        if (parts.Length is 0 or > 4) return false;
        for (var i = 0; i < parts.Length; i++)
            if (!ushort.TryParse(parts[i].Trim(), out version[i])) return false;
        return true;
    }

    // ---------------------------------------------------------------- parse

    private sealed record Block(string Key, int Type, byte[] Value, List<Block> Children);

    public static Win32VersionInfo Parse(byte[] data)
    {
        var root = ReadBlock(data, 0, out _) ?? throw new InvalidDataException("Empty version resource.");
        var info = new Win32VersionInfo();
        if (root.Value.Length >= 52 && BinaryPrimitives.ReadUInt32LittleEndian(root.Value) == FixedSignature)
        {
            var v = root.Value;
            uint U(int at) => BinaryPrimitives.ReadUInt32LittleEndian(v.AsSpan(at));
            info.FileVersion = Split(U(8), U(12));
            info.ProductVersion = Split(U(16), U(20));
            info.FileFlagsMask = U(24);
            info.FileFlags = U(28);
            info.FileOS = U(32);
            info.FileType = U(36);
            info.FileSubtype = U(40);
            info.FileDate = ((ulong)U(44) << 32) | U(48);
        }
        foreach (var child in root.Children)
        {
            if (child.Key == "StringFileInfo")
            {
                foreach (var t in child.Children)
                {
                    var table = new VersionStringTable { Key = t.Key };
                    foreach (var s in t.Children) table.Values.Add(new(s.Key, DecodeText(s.Value)));
                    info.StringTables.Add(table);
                }
            }
            else if (child.Key == "VarFileInfo")
            {
                foreach (var v in child.Children.Where(c => c.Key == "Translation"))
                    for (var i = 0; i + 4 <= v.Value.Length; i += 4)
                        info.Translations.Add(BinaryPrimitives.ReadUInt32LittleEndian(v.Value.AsSpan(i)));
            }
        }
        return info;
    }

    private static ushort[] Split(uint ms, uint ls) => [(ushort)(ms >> 16), (ushort)ms, (ushort)(ls >> 16), (ushort)ls];

    private static string DecodeText(byte[] value)
    {
        var text = Encoding.Unicode.GetString(value);
        var end = text.IndexOf('\0');
        return end >= 0 ? text[..end] : text;
    }

    private static Block? ReadBlock(byte[] data, int start, out int next)
    {
        next = data.Length;
        if (start + 6 > data.Length) return null;
        var span = data.AsSpan();
        int length = BinaryPrimitives.ReadUInt16LittleEndian(span[start..]);
        int valueLength = BinaryPrimitives.ReadUInt16LittleEndian(span[(start + 2)..]);
        int type = BinaryPrimitives.ReadUInt16LittleEndian(span[(start + 4)..]);
        if (length < 6) return null;
        var end = Math.Min(data.Length, start + length);
        next = Win32ResFile.Align4(start + length);

        var p = start + 6;
        var key = new StringBuilder();
        while (p + 2 <= end)
        {
            var c = BinaryPrimitives.ReadUInt16LittleEndian(span[p..]);
            p += 2;
            if (c == 0) break;
            key.Append((char)c);
        }
        p = Win32ResFile.Align4(p);
        var valueBytes = type == 1 ? valueLength * 2 : valueLength;
        valueBytes = Math.Clamp(valueBytes, 0, Math.Max(0, end - p));
        var value = span.Slice(Math.Min(p, end), valueBytes).ToArray();
        p = Win32ResFile.Align4(p + valueBytes);

        var children = new List<Block>();
        while (p + 6 <= end)
        {
            var child = ReadBlock(data, p, out var after);
            if (child is null || after <= p) break;
            children.Add(child);
            p = after;
        }
        return new Block(key.ToString(), type, value, children);
    }

    // ---------------------------------------------------------------- serialize

    public byte[] Serialize()
    {
        var fixedInfo = new byte[52];
        void W(int at, uint value) => BinaryPrimitives.WriteUInt32LittleEndian(fixedInfo.AsSpan(at), value);
        W(0, FixedSignature);
        W(4, 0x10000);
        W(8, (uint)(FileVersion[0] << 16 | FileVersion[1]));
        W(12, (uint)(FileVersion[2] << 16 | FileVersion[3]));
        W(16, (uint)(ProductVersion[0] << 16 | ProductVersion[1]));
        W(20, (uint)(ProductVersion[2] << 16 | ProductVersion[3]));
        W(24, FileFlagsMask);
        W(28, FileFlags);
        W(32, FileOS);
        W(36, FileType);
        W(40, FileSubtype);
        W(44, (uint)(FileDate >> 32));
        W(48, (uint)FileDate);

        var children = new List<Block>();
        if (StringTables.Count > 0)
            children.Add(new Block("StringFileInfo", 1, [],
                StringTables.Select(t => new Block(t.Key, 1, [],
                    t.Values.Select(v => new Block(v.Key, 1, Encoding.Unicode.GetBytes(v.Value + "\0"), [])).ToList())).ToList()));
        if (Translations.Count > 0)
        {
            var value = new byte[Translations.Count * 4];
            for (var i = 0; i < Translations.Count; i++) BinaryPrimitives.WriteUInt32LittleEndian(value.AsSpan(i * 4), Translations[i]);
            children.Add(new Block("VarFileInfo", 1, [], [new Block("Translation", 0, value, [])]));
        }

        using var output = new MemoryStream();
        WriteBlock(output, new Block("VS_VERSION_INFO", 0, fixedInfo, children));
        return output.ToArray();
    }

    private static void WriteBlock(MemoryStream output, Block block)
    {
        while (output.Length % 4 != 0) output.WriteByte(0);
        var start = (int)output.Length;
        Span<byte> header = stackalloc byte[6];
        var valueLength = block.Type == 1 ? block.Value.Length / 2 : block.Value.Length;
        BinaryPrimitives.WriteUInt16LittleEndian(header[2..], (ushort)valueLength);
        BinaryPrimitives.WriteUInt16LittleEndian(header[4..], (ushort)block.Type);
        output.Write(header);
        output.Write(Encoding.Unicode.GetBytes(block.Key + "\0"));
        if (block.Value.Length > 0 || block.Children.Count > 0)
            while (output.Length % 4 != 0) output.WriteByte(0);
        output.Write(block.Value);
        foreach (var child in block.Children) WriteBlock(output, child);

        var length = (int)output.Length - start;
        var buffer = output.GetBuffer();
        BinaryPrimitives.WriteUInt16LittleEndian(buffer.AsSpan(start), (ushort)length);
    }
}
