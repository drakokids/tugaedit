using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using TugaEdit.Core.Imaging;

namespace TugaEdit.Core.Resources;

/// <summary>A property (or array item / dictionary entry) of a Godot resource, as text, with its children.</summary>
public sealed record GodotValue(string Name, string Text, IReadOnlyList<GodotValue> Children);

/// <summary>A resource stored in the file: the main one (last) and its sub-resources.</summary>
public sealed record GodotSubResource(string Path, string Type, IReadOnlyList<GodotValue> Properties, RgbaImage? Image);

/// <summary>A resource of another file the binary resource uses.</summary>
public sealed record GodotExternalResource(string Type, string Path, string? Uid);

/// <summary>
/// Read-only view of a binary Godot resource (.res, "RSRC"; Godot 3 and 4): header, external and internal
/// resources with their properties, and a preview of Image resources stored uncompressed. Compressed files
/// ("RSCC") only show that they are compressed.
/// </summary>
public sealed class GodotResource
{
    public bool Compressed { get; private init; }
    public bool BigEndian { get; private init; }
    public int VersionMajor { get; private init; }
    public int VersionMinor { get; private init; }
    public int FormatVersion { get; private init; }
    public string Type { get; private init; } = "";
    public string? Uid { get; private init; }
    public string? ScriptClass { get; private init; }
    public List<GodotExternalResource> External { get; } = [];
    public List<GodotSubResource> Internal { get; } = [];

    /// <summary>Why the file could not be read completely (what was read is kept).</summary>
    public string? Error { get; private set; }

    public static bool IsGodotResource(ReadOnlySpan<byte> data) =>
        data.Length >= 4 && (data[..4].SequenceEqual("RSRC"u8) || data[..4].SequenceEqual("RSCC"u8));

    public static GodotResource Parse(byte[] data)
    {
        if (!IsGodotResource(data)) throw new InvalidDataException("Not a Godot binary resource.");
        if (data.AsSpan(0, 4).SequenceEqual("RSCC"u8)) return new GodotResource { Compressed = true };
        var reader = new Reader(data) { Position = 4 };
        var bigEndian = reader.U32() != 0;
        reader.BigEndian = bigEndian;
        var useReal64 = reader.U32() != 0;
        var major = (int)reader.U32();
        var minor = (int)reader.U32();
        var format = (int)reader.U32();
        reader.FormatVersion = format;
        var type = reader.Text();
        reader.U64(); // import metadata offset
        var flags = reader.U32();
        var uid = (long)reader.U64();
        var usingUids = (flags & 2) != 0;
        reader.RealIsDouble = (flags & 4) != 0 || (major < 4 && useReal64);
        string? scriptClass = (flags & 8) != 0 ? reader.Text() : null;
        reader.Position += 11 * 4; // reserved

        var resource = new GodotResource
        {
            BigEndian = bigEndian,
            VersionMajor = major,
            VersionMinor = minor,
            FormatVersion = format,
            Type = type,
            Uid = usingUids && uid >= 0 ? UidToText(uid) : null,
            ScriptClass = scriptClass,
        };
        try
        {
            var strings = new string[reader.U32()];
            for (var i = 0; i < strings.Length; i++) strings[i] = reader.Text();
            reader.Strings = strings;

            var external = (int)reader.U32();
            for (var i = 0; i < external; i++)
            {
                var extType = reader.Text();
                var path = reader.Text();
                string? extUid = null;
                if (usingUids && reader.U64() is var u && (long)u >= 0) extUid = UidToText((long)u);
                resource.External.Add(new GodotExternalResource(extType, path, extUid));
            }
            reader.External = resource.External;

            var internals = new List<(string Path, long Offset)>();
            var internalCount = (int)reader.U32();
            for (var i = 0; i < internalCount; i++) internals.Add((reader.Text(), (long)reader.U64()));
            reader.Internal = internals.Select(i => i.Path).ToList();

            foreach (var (path, offset) in internals)
            {
                reader.Position = checked((int)offset);
                var resType = reader.Text();
                var count = (int)reader.U32();
                var properties = new List<GodotValue>();
                object? imageData = null;
                for (var p = 0; p < count; p++)
                {
                    var name = reader.Name();
                    var (text, children, raw) = reader.Variant(0);
                    properties.Add(new GodotValue(name, text, children));
                    if (name == "data") imageData = raw;
                }
                var image = resType == "Image" ? ImageFrom(imageData as Dictionary<string, object?>) : null;
                resource.Internal.Add(new GodotSubResource(path, resType, properties, image));
            }
        }
        catch (Exception e) when (e is InvalidDataException or ArgumentOutOfRangeException or IndexOutOfRangeException or OverflowException)
        {
            resource.Error = e.Message;
        }
        return resource;
    }

    /// <summary>Godot's "uid://…" text for a numeric uid.</summary>
    public static string UidToText(long id)
    {
        const string chars = "abcdefghijklmnopqrstuvwxy012345678";
        var sb = new StringBuilder();
        do
        {
            sb.Insert(0, chars[(int)(id % chars.Length)]);
            id /= chars.Length;
        } while (id > 0);
        return "uid://" + sb;
    }

    /// <summary>The first mip level of an Image's data dictionary, for the formats that are plain bytes.</summary>
    private static RgbaImage? ImageFrom(Dictionary<string, object?>? d)
    {
        if (d is null || d.GetValueOrDefault("width") is not long w || d.GetValueOrDefault("height") is not long h
            || d.GetValueOrDefault("format") is not string format || d.GetValueOrDefault("data") is not byte[] bytes)
            return null;
        if (w <= 0 || h <= 0 || w * h > 64L * 1024 * 1024) return null;
        var channels = format switch { "Lum8" or "L8" => 1, "LumAlpha8" or "LA8" => 2, "RGB8" => 3, "RGBA8" => 4, _ => 0 };
        if (channels == 0 || bytes.Length < w * h * channels) return null;
        var image = new RgbaImage((int)w, (int)h);
        for (var i = 0; i < w * h; i++)
        {
            var s = i * channels;
            var (r, g, b, a) = channels switch
            {
                1 => (bytes[s], bytes[s], bytes[s], (byte)255),
                2 => (bytes[s], bytes[s], bytes[s], bytes[s + 1]),
                3 => (bytes[s], bytes[s + 1], bytes[s + 2], (byte)255),
                _ => (bytes[s], bytes[s + 1], bytes[s + 2], bytes[s + 3]),
            };
            image.SetPixel((int)(i % w), (int)(i / w), r, g, b, a);
        }
        return image;
    }

    private sealed class Reader(byte[] data)
    {
        private const int MaxChildren = 256;
        private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        public int Position { get; set; }
        public bool BigEndian { get; set; }
        public bool RealIsDouble { get; set; }
        public string[] Strings { get; set; } = [];
        public List<GodotExternalResource> External { get; set; } = [];
        public List<string> Internal { get; set; } = [];

        private ReadOnlySpan<byte> Take(int count)
        {
            if (count < 0 || Position + count > data.Length) throw new InvalidDataException("Unexpected end of file.");
            var span = data.AsSpan(Position, count);
            Position += count;
            return span;
        }

        public uint U32() => BigEndian ? BinaryPrimitives.ReadUInt32BigEndian(Take(4)) : BinaryPrimitives.ReadUInt32LittleEndian(Take(4));
        public ulong U64() => BigEndian ? BinaryPrimitives.ReadUInt64BigEndian(Take(8)) : BinaryPrimitives.ReadUInt64LittleEndian(Take(8));
        private ushort U16() => BigEndian ? BinaryPrimitives.ReadUInt16BigEndian(Take(2)) : BinaryPrimitives.ReadUInt16LittleEndian(Take(2));
        private float F32() => BitConverter.Int32BitsToSingle((int)U32());
        private double F64() => BitConverter.Int64BitsToDouble((long)U64());
        private double Real() => RealIsDouble ? F64() : F32();

        public string Text()
        {
            var length = (int)U32();
            if (length == 0) return "";
            return Encoding.UTF8.GetString(Take(length)).TrimEnd('\0');
        }

        /// <summary>A property name: an index into the string table, or inline when the top bit is set.</summary>
        public string Name()
        {
            var id = U32();
            if ((id & 0x80000000) != 0) return Encoding.UTF8.GetString(Take((int)(id & 0x7FFFFFFF))).TrimEnd('\0');
            return id < Strings.Length ? Strings[id] : $"#{id}";
        }

        private string Reals(int n) => string.Join(", ", Enumerable.Range(0, n).Select(_ => Num(Real())));
        private string Ints(int n) => string.Join(", ", Enumerable.Range(0, n).Select(_ => ((int)U32()).ToString(Inv)));
        private static string Num(double v) => v.ToString("0.######", Inv);

        /// <summary>A value as text, its children (arrays, dictionaries) and the raw value for simple types.</summary>
        public (string Text, IReadOnlyList<GodotValue> Children, object? Raw) Variant(int depth)
        {
            if (depth > 64) throw new InvalidDataException("Values nested too deeply.");
            var type = U32();
            switch (type)
            {
                case 1: return ("null", [], null);
                case 2: { var b = U32() != 0; return (b ? "true" : "false", [], b); }
                case 3: { long v = (int)U32(); return (v.ToString(Inv), [], v); }
                case 40: { var v = (long)U64(); return (v.ToString(Inv), [], v); }
                case 4: { var v = Real(); return (Num(v), [], v); }
                case 41: { var v = F64(); return (Num(v), [], v); }
                case 5: { var s = Text(); return (Quote(s), [], s); }
                case 44: { var s = Text(); return ("&" + Quote(s), [], s); }
                case 10: return ($"Vector2({Reals(2)})", [], null);
                case 45: return ($"Vector2i({Ints(2)})", [], null);
                case 11: return ($"Rect2({Reals(4)})", [], null);
                case 46: return ($"Rect2i({Ints(4)})", [], null);
                case 12: return ($"Vector3({Reals(3)})", [], null);
                case 47: return ($"Vector3i({Ints(3)})", [], null);
                case 50: return ($"Vector4({Reals(4)})", [], null);
                case 51: return ($"Vector4i({Ints(4)})", [], null);
                case 13: return ($"Plane({Reals(4)})", [], null);
                case 14: return ($"Quaternion({Reals(4)})", [], null);
                case 15: return ($"AABB({Reals(6)})", [], null);
                case 16: return ($"Basis({Reals(9)})", [], null);
                case 17: return ($"Transform3D({Reals(12)})", [], null);
                case 18: return ($"Transform2D({Reals(6)})", [], null);
                case 52: return ($"Projection({Reals(16)})", [], null);
                case 20:
                {
                    var c = string.Join(", ", Enumerable.Range(0, 4).Select(_ => Num(F32())));
                    return ($"Color({c})", [], null);
                }
                case 22:
                {
                    int names = U16();
                    int subnames = U16();
                    var absolute = (subnames & 0x8000) != 0;
                    subnames &= 0x7FFF;
                    if (FormatVersion < 3) subnames++;
                    var parts = Enumerable.Range(0, names).Select(_ => Name()).ToList();
                    var subs = Enumerable.Range(0, subnames).Select(_ => Name()).ToList();
                    var path = (absolute ? "/" : "") + string.Join("/", parts) + string.Concat(subs.Select(s => ":" + s));
                    return ($"NodePath({Quote(path)})", [], path);
                }
                case 23: U32(); return ("RID()", [], null);
                case 24:
                {
                    var kind = U32();
                    switch (kind)
                    {
                        case 0: return ("null", [], null);
                        case 1: { var t = Text(); var p = Text(); return ($"ExtResource({t}, {Quote(p)})", [], null); }
                        case 2:
                        {
                            var index = (int)U32();
                            var p = index < Internal.Count ? Internal[index] : $"#{index}";
                            return ($"SubResource({Quote(p)})", [], null);
                        }
                        case 3:
                        {
                            var index = (int)U32();
                            var ext = index < External.Count ? External[index] : null;
                            return (ext is null ? $"ExtResource(#{index})" : $"ExtResource({ext.Type}, {Quote(ext.Path)})", [], null);
                        }
                        default: throw new InvalidDataException($"Unknown object reference kind {kind}.");
                    }
                }
                case 25: return ("InputEvent", [], null);
                case 42: return ("Callable()", [], null);
                case 43: return ("Signal()", [], null);
                case 26:
                {
                    var count = (int)(U32() & 0x7FFFFFFF);
                    var children = new List<GodotValue>();
                    var raw = new Dictionary<string, object?>();
                    for (var i = 0; i < count; i++)
                    {
                        var key = Variant(depth + 1);
                        var value = Variant(depth + 1);
                        if (i < MaxChildren) children.Add(new GodotValue(key.Text, value.Text, value.Children));
                        if (key.Raw is string k) raw[k] = value.Raw;
                    }
                    return ($"Dictionary ({count})", children, raw);
                }
                case 30:
                {
                    var count = (int)(U32() & 0x7FFFFFFF);
                    var children = new List<GodotValue>();
                    for (var i = 0; i < count; i++)
                    {
                        var value = Variant(depth + 1);
                        if (i < MaxChildren) children.Add(new GodotValue($"[{i}]", value.Text, value.Children));
                    }
                    return ($"Array ({count})", children, null);
                }
                case 31:
                {
                    var count = (int)U32();
                    var bytes = Take(count).ToArray();
                    Position += (4 - count % 4) % 4;
                    return ($"PackedByteArray ({count})", [], bytes);
                }
                case 32: return Packed("PackedInt32Array", 4, () => ((int)U32()).ToString(Inv));
                case 48: return Packed("PackedInt64Array", 8, () => ((long)U64()).ToString(Inv));
                case 33: return Packed("PackedFloat32Array", 4, () => Num(F32()));
                case 49: return Packed("PackedFloat64Array", 8, () => Num(F64()));
                case 34: return Packed("PackedStringArray", -1, () => Quote(Text()));
                case 37: return Packed("PackedVector2Array", -1, () => $"({Reals(2)})");
                case 35: return Packed("PackedVector3Array", -1, () => $"({Reals(3)})");
                case 53: return Packed("PackedVector4Array", -1, () => $"({Reals(4)})");
                case 36: return Packed("PackedColorArray", -1, () => $"({string.Join(", ", Enumerable.Range(0, 4).Select(_ => Num(F32())))})");
                default: throw new InvalidDataException($"Unknown value type {type} at offset {Position - 4}.");
            }
        }

        public int FormatVersion { get; set; } = 6;

        /// <summary>A packed array: the first items as children, the rest skipped.</summary>
        private (string, IReadOnlyList<GodotValue>, object?) Packed(string name, int fixedSize, Func<string> item)
        {
            var count = (int)U32();
            var children = new List<GodotValue>();
            for (var i = 0; i < count; i++)
            {
                if (i >= MaxChildren && fixedSize > 0)
                {
                    Take((count - i) * fixedSize);
                    break;
                }
                var text = item();
                if (i < MaxChildren) children.Add(new GodotValue($"[{i}]", text, []));
            }
            return ($"{name} ({count})", children, null);
        }

        private static string Quote(string s) => "\"" + s.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\n", "\\n") + "\"";
    }
}
