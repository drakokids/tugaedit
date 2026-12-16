using System.Buffers.Binary;
using System.Text;

namespace TugaEdit.Core.Resources;

/// <summary>
/// STRINGTABLE resources: block N holds strings (N-1)*16 .. (N-1)*16+15, each as a WORD length + UTF-16 text.
/// The editor works on all the strings of one language at once and rebuilds the blocks when applying.
/// </summary>
public static class Win32StringTable
{
    /// <summary>Languages that have string tables, in file order.</summary>
    public static List<ushort> Languages(Win32ResFile file) =>
        file.Resources.Where(r => r.Is(ResType.String)).Select(r => r.Language).Distinct().ToList();

    /// <summary>Every non-empty string of a language, by id.</summary>
    public static SortedDictionary<ushort, string> Read(Win32ResFile file, ushort language)
    {
        var strings = new SortedDictionary<ushort, string>();
        foreach (var block in file.Resources.Where(r => r.Is(ResType.String) && r.Language == language && r.Name.Number is > 0))
        {
            var first = (block.Name.Number!.Value - 1) * 16;
            var data = block.Data.AsSpan();
            var p = 0;
            for (var i = 0; i < 16 && p + 2 <= data.Length; i++)
            {
                int length = BinaryPrimitives.ReadUInt16LittleEndian(data[p..]);
                p += 2;
                if (p + length * 2 > data.Length) break;
                if (length > 0) strings[(ushort)(first + i)] = Encoding.Unicode.GetString(data.Slice(p, length * 2));
                p += length * 2;
            }
        }
        return strings;
    }

    /// <summary>Replaces the string tables of a language (no strings = the tables are removed).</summary>
    public static void Write(Win32ResFile file, ushort language, IReadOnlyDictionary<ushort, string> strings)
    {
        var old = file.Resources.Where(r => r.Is(ResType.String) && r.Language == language).ToList();
        var index = old.Count > 0 ? file.Resources.IndexOf(old[0]) : file.Resources.Count;
        var flags = old.Count > 0 ? old[0].MemoryFlags : (ushort)0x1030;
        foreach (var r in old) file.Resources.Remove(r);

        var blocks = strings.Where(s => s.Value.Length > 0).GroupBy(s => s.Key / 16).OrderBy(g => g.Key);
        var added = new List<Win32Resource>();
        Span<byte> len = stackalloc byte[2];
        foreach (var block in blocks)
        {
            using var data = new MemoryStream();
            for (var i = 0; i < 16; i++)
            {
                var id = (ushort)(block.Key * 16 + i);
                var text = strings.TryGetValue(id, out var s) ? s : "";
                BinaryPrimitives.WriteUInt16LittleEndian(len, (ushort)text.Length);
                data.Write(len);
                data.Write(Encoding.Unicode.GetBytes(text));
            }
            added.Add(new Win32Resource
            {
                Type = ResId.Of(ResType.String),
                Name = ResId.Of((ushort)(block.Key + 1)),
                Language = language,
                MemoryFlags = flags,
                Data = data.ToArray(),
            });
        }
        file.Resources.InsertRange(Math.Min(index, file.Resources.Count), added);
    }
}
