using System.Buffers.Binary;
using System.Text;
using TugaEdit.Core.Imaging;
using TugaEdit.Core.Resources;

namespace TugaEdit.App.Tests;

/// <summary>Image codecs, Win32 .res, .icns and Godot binary resources (no UI).</summary>
public sealed class ResourceCoreTests
{
    internal static RgbaImage Gradient(int w, int h)
    {
        var image = new RgbaImage(w, h);
        for (var y = 0; y < h; y++)
            for (var x = 0; x < w; x++)
                image.SetPixel(x, y, (byte)(x * 255 / Math.Max(1, w - 1)), (byte)(y * 255 / Math.Max(1, h - 1)), 128, (byte)(x < w / 2 ? 255 : 64));
        return image;
    }

    // ---- images

    [Fact]
    public void Png_round_trips_pixels()
    {
        var image = Gradient(37, 21);
        var png = PngCodec.Encode(image);
        Assert.True(PngCodec.IsPng(png));
        Assert.Equal((37, 21), PngCodec.ReadSize(png));
        var back = PngCodec.Decode(png)!;
        Assert.Equal(image.Pixels, back.Pixels);
    }

    [Fact]
    public void Resize_keeps_flat_colours_and_alpha()
    {
        var image = new RgbaImage(64, 64);
        for (var i = 0; i < 64 * 64; i++) image.SetPixel(i % 64, i / 64, 10, 200, 30, 255);
        var small = image.Resize(16, 16);
        Assert.Equal((10, 200, 30, 255), Tuple(small.GetPixel(5, 5)));
        var big = image.Resize(100, 100);
        Assert.Equal((10, 200, 30, 255), Tuple(big.GetPixel(50, 50)));

        var wide = new RgbaImage(40, 20);
        var square = wide.ToSquare(32);
        Assert.Equal(32, square.Width);
        Assert.Equal(32, square.Height);
    }

    private static (int, int, int, int) Tuple((byte R, byte G, byte B, byte A) p) => (p.R, p.G, p.B, p.A);

    [Fact]
    public void Dib_icon_with_and_mask_is_decoded()
    {
        // 2×2, 24-bit, bottom-up: bottom row red/green, top row blue/white; AND mask hides top-left.
        var dib = new byte[40 + 2 * 8 + 2 * 4];
        BinaryPrimitives.WriteInt32LittleEndian(dib, 40);
        BinaryPrimitives.WriteInt32LittleEndian(dib.AsSpan(4), 2);
        BinaryPrimitives.WriteInt32LittleEndian(dib.AsSpan(8), 4); // image + mask
        BinaryPrimitives.WriteUInt16LittleEndian(dib.AsSpan(12), 1);
        BinaryPrimitives.WriteUInt16LittleEndian(dib.AsSpan(14), 24);
        byte[] rows = [0, 0, 255, 0, 255, 0, 0, 0, /* top */ 255, 0, 0, 255, 255, 255, 0, 0];
        rows.CopyTo(dib, 40);
        dib[40 + 16 + 4] = 0x80; // mask row 2 (top), first pixel transparent

        var image = DibCodec.Decode(dib, iconMask: true)!;
        Assert.Equal((0, 0, 255, 0), Tuple(image.GetPixel(0, 0)));     // blue, masked
        Assert.Equal((255, 255, 255, 255), Tuple(image.GetPixel(1, 0)));
        Assert.Equal((255, 0, 0, 255), Tuple(image.GetPixel(0, 1)));
        Assert.Equal((0, 255, 0, 255), Tuple(image.GetPixel(1, 1)));

        var bmp = DibCodec.BmpFileFromDib(dib);
        Assert.True(DibCodec.IsBmpFile(bmp));
        Assert.Equal(dib, DibCodec.DibFromBmpFile(bmp));
    }

    [Fact]
    public void Ico_files_round_trip()
    {
        var images = IcoFile.FromPicture(Gradient(300, 300));
        Assert.Equal(IcoFile.StandardSizes, images.Select(i => i.Width));
        var ico = IcoFile.Build(images, cursor: false);
        var back = IcoFile.Parse(ico, out var cursor);
        Assert.False(cursor);
        Assert.Equal(images.Select(i => (i.Width, i.Height)), back.Select(i => (i.Width, i.Height)));
        Assert.Equal(256, back[^1].Decode()!.Width);
    }

    // ---- Win32 .res

    private static Win32ResFile SampleRes()
    {
        var file = new Win32ResFile();
        file.ImportGroup(ResId.Parse("MAINICON"), 1033, IcoFile.FromPicture(Gradient(64, 64)), cursor: false);
        file.Resources.Add(new Win32Resource
        {
            Type = ResId.Of(ResType.Manifest), Name = ResId.Of(1), Language = 1033, MemoryFlags = 0x30,
            Data = Encoding.UTF8.GetBytes("<assembly/>"),
        });
        file.Resources.Add(new Win32Resource { Type = new ResId(null, "MYDATA"), Name = new ResId(null, "BLOB"), Data = [1, 2, 3] });
        Win32StringTable.Write(file, 1033, new Dictionary<ushort, string> { [1] = "Olá", [17] = "Mundo", [300] = "x" });
        var version = Win32VersionInfo.CreateDefault(1033);
        version.FileVersion = [2, 5, 0, 7];
        file.Resources.Add(new Win32Resource { Type = ResId.Of(ResType.Version), Name = ResId.Of(1), Language = 1033, Data = version.Serialize() });
        return file;
    }

    [Fact]
    public void Res_file_round_trips()
    {
        var bytes = SampleRes().Serialize();
        Assert.True(Win32ResFile.IsWin32Res(bytes));
        Assert.Equal(0, bytes.Length % 4);

        var file = Win32ResFile.Parse(bytes);
        Assert.Equal(bytes, file.Serialize());
        var blob = Assert.Single(file.Resources, r => r.Type.Name == "MYDATA");
        Assert.Equal("BLOB", blob.Name.Name);
        Assert.Equal([1, 2, 3], blob.Data);
        Assert.Equal("<assembly/>", Encoding.UTF8.GetString(file.Find(ResType.Manifest, ResId.Of(1))!.Data));
        Assert.Equal((ushort)1033, file.DefaultLanguage);
    }

    [Fact]
    public void Icon_groups_import_export_and_remove_their_images()
    {
        var file = SampleRes();
        var group = Assert.Single(file.Resources, Win32ResFile.IsGroup);
        var images = file.GroupImages(group);
        Assert.Equal(IcoFile.StandardSizes.Where(s => s <= 64 || s <= 48), images.Select(i => i.Width));
        Assert.All(images, i => Assert.NotNull(i.Resource));
        Assert.Equal(images.Count, file.ImagesInGroups().Count);

        var ico = IcoFile.Parse(file.ExportGroup(group), out _);
        Assert.Equal(images.Count, ico.Count);
        Assert.NotNull(ico[0].Decode());

        // Replacing keeps one group with new images; the old images go.
        file.ImportGroup(group.Name, group.Language, IcoFile.FromPicture(Gradient(16, 16)), cursor: false);
        var replaced = Assert.Single(file.Resources, Win32ResFile.IsGroup);
        Assert.Equal(file.Resources.Count(r => r.Is(ResType.Icon)), file.GroupImages(replaced).Count);

        file.Remove(replaced);
        Assert.DoesNotContain(file.Resources, r => r.Is(ResType.Icon) || r.Is(ResType.GroupIcon));
    }

    [Fact]
    public void Cursor_groups_keep_the_hotspot()
    {
        var file = new Win32ResFile();
        var image = IcoImage.FromPixels(Gradient(32, 32)) with { HotspotX = 3, HotspotY = 9 };
        var group = file.ImportGroup(ResId.Of(1), 0, [image], cursor: true);
        var cur = IcoFile.Parse(file.ExportGroup(group), out var isCursor);
        Assert.True(isCursor);
        Assert.Equal((3, 9), (cur[0].HotspotX, cur[0].HotspotY));
        Assert.Equal(32, file.GroupImages(group)[0].Height);
    }

    [Fact]
    public void String_tables_are_edited_per_language()
    {
        var file = SampleRes();
        var strings = Win32StringTable.Read(file, 1033);
        Assert.Equal(new ushort[] { 1, 17, 300 }, strings.Keys);
        Assert.Equal("Olá", strings[1]);
        Assert.Equal(3, file.Resources.Count(r => r.Is(ResType.String))); // blocks 1, 2 and 19

        strings.Remove(300);
        strings[2] = "Dois";
        Win32StringTable.Write(file, 1033, strings);
        Assert.Equal(2, file.Resources.Count(r => r.Is(ResType.String)));
        Assert.Equal("Dois", Win32StringTable.Read(Win32ResFile.Parse(file.Serialize()), 1033)[2]);
    }

    [Fact]
    public void Version_info_round_trips()
    {
        var info = Win32VersionInfo.CreateDefault(0x0816);
        info.ProductVersion = [3, 1, 4, 1];
        info.StringTables[0].Values[0] = new("CompanyName", "Tuga Lda.");
        info.StringTables[0].Values.Add(new("Comments", ""));

        var back = Win32VersionInfo.Parse(info.Serialize());
        Assert.Equal([3, 1, 4, 1], back.ProductVersion);
        Assert.Equal("081604B0", back.StringTables[0].Key);
        Assert.Equal(info.StringTables[0].Values, back.StringTables[0].Values);
        Assert.Equal(info.Translations, back.Translations);
        Assert.Equal(info.Serialize(), back.Serialize());

        Assert.True(Win32VersionInfo.TryParseVersion("1.2.3", out var v));
        Assert.Equal([1, 2, 3, 0], v);
        Assert.False(Win32VersionInfo.TryParseVersion("1.x", out _));
    }

    public static TheoryData<string> RealResFiles()
    {
        var data = new TheoryData<string>();
        // Free Pascal sources (if installed) ship real .res files made by several tools.
        foreach (var dir in new[] { "/usr/local/share/fpcsrc/packages", "/opt/homebrew/share/fpcsrc/packages" })
            if (Directory.Exists(dir))
                foreach (var f in Directory.EnumerateFiles(dir, "*.res", SearchOption.AllDirectories).Take(40))
                    data.Add(f);
        if (data.Count == 0) data.Add("");
        return data;
    }

    [Theory]
    [MemberData(nameof(RealResFiles))]
    public void Real_res_files_parse_and_rewrite_identically(string path)
    {
        if (path == "") { Assert.Skip("no sample .res files on this machine"); return; }
        var bytes = File.ReadAllBytes(path);
        if (!Win32ResFile.IsWin32Res(bytes)) return; // 16-bit or other formats share the extension
        var file = Win32ResFile.Parse(bytes);
        // Same resources after writing (byte-identical except for odd padding some old tools wrote).
        var again = Win32ResFile.Parse(file.Serialize());
        Assert.Equal(file.Resources.Select(r => (r.Type, r.Name, r.Language, r.MemoryFlags, r.Data.Length)),
            again.Resources.Select(r => (r.Type, r.Name, r.Language, r.MemoryFlags, r.Data.Length)));
        Assert.True(file.Resources.Zip(again.Resources).All(p => p.First.Data.SequenceEqual(p.Second.Data)));
        Assert.Equal(again.Serialize(), file.Serialize());
        foreach (var group in file.Resources.Where(Win32ResFile.IsGroup))
            Assert.All(IcoFile.Parse(file.ExportGroup(group), out _), i => Assert.NotNull(i.Decode()));
        foreach (var v in file.Resources.Where(r => r.Is(ResType.Version)))
            Assert.NotEmpty(Win32VersionInfo.Parse(v.Data).StringTables);
    }

    // ---- icns

    [Fact]
    public void Icns_generates_reads_and_rewrites_every_size()
    {
        var file = new IcnsFile();
        file.GenerateFrom(Gradient(1024, 1024));
        file.SetImage("is32", Gradient(16, 16));  // RGB + mask, run-length packed
        file.SetImage("ic04", Gradient(16, 16));  // ARGB

        var bytes = file.Serialize();
        Assert.True(IcnsFile.IsIcns(bytes));
        Assert.Equal((uint)bytes.Length, BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(4)));

        var back = IcnsFile.Parse(bytes);
        Assert.Equal(file.Elements.Select(e => e.Code), back.Elements.Select(e => e.Code));
        foreach (var e in back.Elements.Where(e => e.Type!.IsImage))
        {
            var image = back.Decode(e)!;
            Assert.Equal(e.Type!.Pixels, image.Width);
        }
        Assert.Equal(Gradient(16, 16).Pixels, back.Decode(back.Find("is32")!)!.Pixels);
        Assert.Equal(Gradient(16, 16).Pixels, back.Decode(back.Find("ic04")!)!.Pixels);

        back.Remove(back.Find("is32")!);
        Assert.Null(back.Find("s8mk")); // the mask goes with its image
    }

    public static TheoryData<string> RealIcnsFiles()
    {
        var data = new TheoryData<string>();
        const string dir = "/System/Library/CoreServices/CoreTypes.bundle/Contents/Resources";
        if (Directory.Exists(dir))
            foreach (var f in Directory.EnumerateFiles(dir, "*.icns").Order().Take(15)) data.Add(f);
        if (data.Count == 0) data.Add("");
        return data;
    }

    [Theory]
    [MemberData(nameof(RealIcnsFiles))]
    public void Real_icns_files_decode(string path)
    {
        if (path == "") { Assert.Skip("no system .icns files on this machine"); return; }
        var file = IcnsFile.Parse(File.ReadAllBytes(path));
        var images = file.Elements.Where(e => e.Type is { IsImage: true } && !e.IsJpeg2000).ToList();
        Assert.NotEmpty(images);
        Assert.All(images, e => Assert.NotNull(file.Decode(e)));
        Assert.Equal(file.Elements.Count, IcnsFile.Parse(file.Serialize()).Elements.Count);
    }

    // ---- Godot

    /// <summary>A small RSRC file (format 6) the way Godot 4 writes it: an Image sub-resource and a main resource.</summary>
    internal static byte[] GodotSample()
    {
        var o = new MemoryStream();
        var w = new BinaryWriter(o);
        void Str(string s) { var b = Encoding.UTF8.GetBytes(s + "\0"); w.Write(b.Length); w.Write(b); }
        w.Write("RSRC"u8);
        w.Write(0); w.Write(0); w.Write(4); w.Write(3); w.Write(6);
        Str("Resource");
        w.Write(0L);            // import metadata
        w.Write(1 | 2);         // named scene ids, uids
        w.Write(123456789L);    // uid
        for (var i = 0; i < 11; i++) w.Write(0);
        string[] names = ["data", "resource_name", "image", "tags", "position"];
        w.Write(names.Length);
        foreach (var n in names) Str(n);
        w.Write(1);             // external
        Str("Texture2D"); Str("res://icon.png"); w.Write(-1L);
        w.Write(2);             // internal
        Str("local://img"); var imgOffset = o.Position; w.Write(0L);
        Str("res://main.res"); var mainOffset = o.Position; w.Write(0L);

        var img = o.Position;
        Str("Image");
        w.Write(1);
        w.Write(0);             // "data"
        w.Write(26); w.Write(5);
        w.Write(5); Str("width"); w.Write(3); w.Write(2);
        w.Write(5); Str("height"); w.Write(3); w.Write(1);
        w.Write(5); Str("format"); w.Write(5); Str("RGBA8");
        w.Write(5); Str("mipmaps"); w.Write(2); w.Write(0);
        w.Write(5); Str("data"); w.Write(31); w.Write(8); w.Write(new byte[] { 255, 0, 0, 255, 0, 0, 255, 128 });

        var main = o.Position;
        Str("Resource");
        w.Write(4);
        w.Write(1); w.Write(5); Str("Olá");
        w.Write(2); w.Write(24); w.Write(2); w.Write(0);          // SubResource #0
        w.Write(3); w.Write(34); w.Write(2); Str("a"); Str("b");    // PackedStringArray
        w.Write(4); w.Write(10); w.Write(1.5f); w.Write(-2f);      // Vector2

        o.Position = imgOffset; w.Write(img);
        o.Position = mainOffset; w.Write(main);
        return o.ToArray();
    }

    [Fact]
    public void Godot_binary_resources_are_read()
    {
        var res = GodotResource.Parse(GodotSample());
        Assert.Null(res.Error);
        Assert.Equal((4, 3, 6), (res.VersionMajor, res.VersionMinor, res.FormatVersion));
        Assert.Equal("Resource", res.Type);
        Assert.StartsWith("uid://", res.Uid);
        Assert.Equal("res://icon.png", Assert.Single(res.External).Path);

        Assert.Equal(2, res.Internal.Count);
        var image = res.Internal[0].Image!;
        Assert.Equal((2, 1), (image.Width, image.Height));
        Assert.Equal((0, 0, 255, 128), Tuple(image.GetPixel(1, 0)));

        var props = res.Internal[1].Properties;
        Assert.Equal("\"Olá\"", props[0].Text);
        Assert.Equal("SubResource(\"local://img\")", props[1].Text);
        Assert.Equal(["\"a\"", "\"b\""], props[2].Children.Select(c => c.Text));
        Assert.Equal("Vector2(1.5, -2)", props[3].Text);

        Assert.True(GodotResource.Parse([.. "RSCC"u8, 0, 0, 0, 0]).Compressed);
        Assert.Equal("uid://a", GodotResource.UidToText(0));
    }
}
