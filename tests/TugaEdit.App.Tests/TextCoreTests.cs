using System.Globalization;
using System.Text;
using TugaEdit.Core;
using TugaEdit.Core.Services;
using TugaEdit.Core.Text;

namespace TugaEdit.App.Tests;

/// <summary>Encoding / line ending / indentation detection, Edit-menu operations, search, icons.</summary>
public sealed class TextCoreTests
{
    // ---- encodings

    [Fact]
    public void Encoding_is_detected_and_written_back_the_same_way()
    {
        var text = "Olá, coração — ação\n";

        Assert.Equal(TextEncoding.Utf8, TextCodec.Detect(Encoding.UTF8.GetBytes(text)));

        var withBom = TextCodec.Encode(text, TextEncoding.Utf8Bom);
        Assert.Equal([0xEF, 0xBB, 0xBF], withBom[..3]);
        var (decoded, encoding) = TextCodec.Decode(withBom);
        Assert.Equal(text, decoded);                         // BOM not part of the text
        Assert.Equal(TextEncoding.Utf8Bom, encoding);

        var utf16 = TextCodec.Encode(text, TextEncoding.Utf16Le);
        Assert.Equal(TextEncoding.Utf16Le, TextCodec.Decode(utf16).Encoding);
        Assert.Equal(text, TextCodec.Decode(utf16).Text);

        // Legacy Western file: not valid UTF-8 → Windows-1252, and round-trips byte for byte.
        var latin = TextCodec.Encode(text, TextEncoding.Windows1252);
        var (latinText, latinEncoding) = TextCodec.Decode(latin);
        Assert.Equal(TextEncoding.Windows1252, latinEncoding);
        Assert.Equal(text, latinText);
        Assert.Equal(latin, TextCodec.Encode(latinText, latinEncoding));
    }

    [Fact]
    public void Characters_missing_from_an_encoding_are_reported()
    {
        Assert.True(TextCodec.CanEncode("ação €", TextEncoding.Windows1252));
        Assert.False(TextCodec.CanEncode("ação €", TextEncoding.Latin1));   // no € in ISO-8859-1
        Assert.False(TextCodec.CanEncode("日本", TextEncoding.Windows1252));
        Assert.True(TextCodec.CanEncode("日本", TextEncoding.Utf8));
    }

    [Theory]
    [InlineData("a\nb\n", LineEnding.LF)]
    [InlineData("a\r\nb\r\n", LineEnding.CRLF)]
    [InlineData("a\rb", LineEnding.CR)]
    [InlineData("a\r\nb\nc", LineEnding.Mixed)]
    public void Line_endings_are_detected(string text, LineEnding expected) =>
        Assert.Equal(expected, TextCodec.DetectLineEnding(text));

    [Fact]
    public void Single_line_has_no_line_ending() => Assert.Null(TextCodec.DetectLineEnding("abc"));

    [Fact]
    public void Indentation_is_detected()
    {
        Assert.Equal((true, 4), TextCodec.DetectIndentation("func a() {\n\tb()\n\tif x {\n\t\tc()\n\t}\n}\n"));
        Assert.Equal((false, 2), TextCodec.DetectIndentation("a:\n  b:\n    c: 1\n  d: 2\n"));
        Assert.Equal((false, 4), TextCodec.DetectIndentation("class A {\n    void B() {\n        C();\n    }\n}\n"));
        // Doc-comment continuation lines (" * ") don't make it 1-space indented.
        Assert.Equal((false, 4), TextCodec.DetectIndentation("/**\n * doc\n */\nclass A {\n    int b;\n}\n"));
        Assert.Null(TextCodec.DetectIndentation("no\nindent\nhere\n"));
    }

    [Fact]
    public void Reindent_converts_tabs_and_spaces()
    {
        Assert.Equal("a\n    b\n        c\n", TextCodec.Reindent("a\n\tb\n\t\tc\n", 4, toTabs: false, toSize: 4));
        Assert.Equal("a\n\tb\n\t\tc\n", TextCodec.Reindent("a\n  b\n    c\n", 2, toTabs: true, toSize: 4));
        Assert.Equal("a\n    b\n     odd\n", TextCodec.Reindent("a\n  b\n   odd\n", 2, toTabs: false, toSize: 4)); // leftover kept
        Assert.Equal("x\r\n  y\r\n", TextCodec.Reindent("x\r\n    y\r\n", 4, toTabs: false, toSize: 2));       // CRLF kept
    }

    // ---- Edit menu operations

    [Fact]
    public void Line_operations()
    {
        Assert.Equal(["a", "b"], TextOperations.RemoveEmptyLines(["a", "", "  ", "b"]));
        Assert.Equal(["a", "\tb"], TextOperations.TrimTrailingWhitespace(["a  ", "\tb\t"]));
        Assert.Equal(["a", "b"], TextOperations.RemoveDuplicateLines(["a", "b", "a", "b"]));
        Assert.Equal("  x y z", TextOperations.JoinLines(["  x", "   y  ", "", "z"]));
        Assert.Equal(["\tx", "", "\ty"], TextOperations.Indent(["x", "", "y"], "\t"));
        Assert.Equal(["x", "  y", "z"], TextOperations.Outdent(["\tx", "      y", " z"], 4));
    }

    [Fact]
    public void Sorting_ignores_case_and_follows_the_culture()
    {
        var previous = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = new CultureInfo("pt-PT");
        try
        {
            Assert.Equal(["abelha", "Água", "banana", "Zebra"], TextOperations.SortLines(["Zebra", "banana", "Água", "abelha"]));
            Assert.Equal(["Zebra", "banana", "Água", "abelha"], TextOperations.SortLines(["Água", "abelha", "Zebra", "banana"], descending: true));
            Assert.Equal("Olá Mundo", TextOperations.ToTitleCase("olá MUNDO"));
            Assert.Equal("AÇÃO", TextOperations.ToUpper("ação"));
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
        }
    }

    [Fact]
    public void Comments_toggle_with_line_or_block_syntax()
    {
        var code = new List<string> { "    a();", "", "        b();" };
        var commented = TextOperations.ToggleComment(code, "//", ("/*", "*/"));
        Assert.Equal(["    // a();", "", "    //     b();"], commented);            // aligned at the outer indent
        Assert.Equal(code, TextOperations.ToggleComment(commented, "//", null)); // and back

        var html = TextOperations.ToggleComment(["  <p>hi</p>", "  <p>yo</p>"], null, ("<!--", "-->"));
        Assert.Equal(["  <!-- <p>hi</p>", "  <p>yo</p> -->"], html);
        Assert.Equal(["  <p>hi</p>", "  <p>yo</p>"], TextOperations.ToggleComment(html, null, ("<!--", "-->")));

        Assert.Equal(["# x"], TextOperations.ToggleComment(["x"], "#", null));
    }

    [Fact]
    public void Statistics_count_lines_characters_and_blank_lines()
    {
        Assert.Equal((1, 0, 1), TextOperations.Count(""));
        Assert.Equal((4, 6, 2), TextOperations.Count("abc\r\n\n\ndef"));
        Assert.Equal((3, 5, 1), TextOperations.Count("ab\n \ncd"));        // " " is a blank line but counts as a char
    }

    // ---- find in files

    [Fact]
    public void Project_search_finds_matches_with_lines_and_skips_dependency_folders()
    {
        var root = Directory.CreateTempSubdirectory("tugaedit-search").FullName;
        try
        {
            File.WriteAllText(Path.Combine(root, "a.go"), "package main\r\n\r\nfunc Hello() {}\r\nfunc hello2() {}\r\n");
            Directory.CreateDirectory(Path.Combine(root, "node_modules"));
            File.WriteAllText(Path.Combine(root, "node_modules", "x.js"), "Hello");
            Directory.CreateDirectory(Path.Combine(root, "sub"));
            File.WriteAllText(Path.Combine(root, "sub", "b.txt"), "say hello\nHELLO");

            var all = ProjectSearch.Search(root, new SearchOptions("hello"), _ => true, File.ReadAllText);
            Assert.Equal(4, all.Count);
            var first = all.Single(m => m.Path.EndsWith("a.go") && m.Line == 3);
            Assert.Equal(6, first.Column);
            Assert.Equal("func Hello() {}", first.LineText);
            Assert.DoesNotContain(all, m => m.Path.Contains("node_modules"));

            Assert.Equal(2, ProjectSearch.Search(root, new SearchOptions("Hello", MatchCase: true), _ => true, File.ReadAllText).Count
                            + ProjectSearch.Search(root, new SearchOptions("HELLO", MatchCase: true), _ => true, File.ReadAllText).Count);
            Assert.Equal(3, ProjectSearch.Search(root, new SearchOptions("hello", WholeWord: true), _ => true, File.ReadAllText).Count);
            Assert.Equal(2, ProjectSearch.Search(root, new SearchOptions(@"func \w+\(", UseRegex: true), _ => true, File.ReadAllText).Count);

            Assert.Equal("func Hi() {} $1", ProjectSearch.Replace("func Hello() {} $1", new SearchOptions("Hello"), "Hi"));
            Assert.Equal("func Hi_x() {}", ProjectSearch.Replace("func Hello_x() {}", new SearchOptions(@"Hello(_\w)", UseRegex: true), "Hi$1"));
            Assert.ThrowsAny<ArgumentException>(() => new SearchOptions("(", UseRegex: true).ToRegex());
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    // ---- icons

    [Fact]
    public void Explorer_icons_come_from_the_config()
    {
        var types = new FileTypeRegistry();
        types.Load(Path.Combine(AppPaths.DefaultConfigDirectory, "file-types.json"), []);

        Assert.Equal(new FileIcon("GO", "#00ADD8"), types.GetIcon("/p/main.go", false));
        Assert.Equal("MOD", types.GetIcon("/p/go.mod", false)?.Label);       // exact name before extension
        Assert.Equal("DKR", types.GetIcon("/p/Dockerfile", false)?.Label);
        Assert.Equal("IMG", types.GetIcon("/p/photo.png", false)?.Label);    // by category
        Assert.Null(types.GetIcon("/p/unknown.zzz", false));                 // plain file icon
        Assert.Equal("#F05032", types.GetIcon("/p/.git", true)?.Color);
        Assert.Null(types.GetIcon("/p/.git", true)?.Label);
        Assert.Equal("#C09553", types.GetIcon("/p/whatever", true)?.Color);  // default folder
        Assert.True(types.GetIcon("/p/a.js", false)!.NeedsDarkText);         // yellow badge, dark text
        Assert.False(types.GetIcon("/p/a.go", false)!.NeedsDarkText);
    }
}
