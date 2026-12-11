using Avalonia.Headless.XUnit;
using AvaloniaEdit.Document;
using AvaloniaEdit.Highlighting;
using TugaEdit.App.Services;
using TugaEdit.Core;

namespace TugaEdit.App.Tests;

public sealed class NewLanguagesTests
{
    [AvaloniaTheory]
    [InlineData("go.mod", "Go module")]
    [InlineData("go.sum", "Go module")]
    [InlineData("tools.mod", "Go module")]
    [InlineData("setup.ini", "INI")]
    [InlineData("icon.webp.import", "Godot")]
    [InlineData("main.tscn", "Godot")]
    [InlineData("project.godot", "Godot")]
    [InlineData("theme.tres", "Godot")]
    [InlineData("rules.mk", "Makefile")]
    [InlineData("Makefile", "Makefile")]
    [InlineData("page.html.twig", "Twig")]
    [InlineData("base.twig", "Twig")]
    [InlineData("Cargo.lock", "TOML")]
    [InlineData("whatever.lock", "TOML")]
    [InlineData("composer.lock", "JSON")]
    [InlineData("yarn.lock", "YAML")]
    [InlineData("pom.xml", "XML")]
    [InlineData("config.yaml", "YAML")]
    [InlineData("pyproject.toml", "TOML")]
    public void File_is_recognised(string file, string language)
    {
        var config = new EditorConfigService();
        config.Load();

        Assert.Equal(language, config.FindLanguage("/some/dir/" + file)?.Name);
        foreach (var dark in new[] { true, false })
            Assert.NotNull(config.GetStyle(file, dark).Highlighting);
        Assert.Empty(config.Errors);
    }

    [AvaloniaFact]
    public void New_extensions_open_as_text()
    {
        var config = new EditorConfigService();
        config.Load();
        var types = new TugaEdit.Core.Services.FileTypeRegistry();
        types.Load(Path.Combine(AppPaths.DefaultConfigDirectory, "file-types.json"), config.TextExtensions);

        foreach (var file in new[] { "a.mod", "a.sum", "a.ini", "a.webp.import", "a.tscn", "a.godot", "a.mk", "a.twig", "a.lock", "a.xml", "a.yaml" })
            Assert.Equal(TugaEdit.Core.Models.FileCategory.Text, types.Classify(file));
    }

    /// <summary>Color name at <paramref name="column"/> (1-based) of the line that contains <paramref name="marker"/>.</summary>
    private static string? ColorAt(string file, string text, string marker, int offsetInMarker = 0)
    {
        var config = new EditorConfigService();
        config.Load();
        var highlighting = config.GetStyle(file, dark: true).Highlighting!;
        var document = new TextDocument(text);
        var highlighter = new DocumentHighlighter(document, highlighting);

        var offset = text.IndexOf(marker, StringComparison.Ordinal) + offsetInMarker;
        var line = document.GetLineByOffset(offset);
        var highlighted = highlighter.HighlightLine(line.LineNumber);
        return highlighted.Sections
            .Where(s => s.Offset <= offset && offset < s.Offset + s.Length)
            .OrderBy(s => s.Length)                  // innermost section
            .FirstOrDefault()?.Color.Name;
    }

    [AvaloniaFact]
    public void Tokens_get_the_right_colors()
    {
        const string gomod = "module github.com/drakokids/tugaedit\n\ngo 1.23\n\nrequire (\n\tgolang.org/x/text v0.14.0 // indirect\n)\n";
        Assert.Equal("Keyword", ColorAt("go.mod", gomod, "module"));
        Assert.Equal("Keyword", ColorAt("go.mod", gomod, "require"));
        Assert.Equal("Number", ColorAt("go.mod", gomod, "v0.14.0"));
        Assert.Equal("Comment", ColorAt("go.mod", gomod, "// indirect"));
        Assert.Equal("String", ColorAt("go.sum", "golang.org/x/text v0.14.0 h1:ScX5w1eTa3QqT8oi6+ziP7dTV1S2+ALU0bI+0zXKWiQ=\n", "h1:"));

        const string ini = "; comment\n[server]\nport = 8080\nname = \"tuga\"\n";
        Assert.Equal("Comment", ColorAt("a.ini", ini, "; comment"));
        Assert.Equal("Tag", ColorAt("a.ini", ini, "[server]"));
        Assert.Equal("Property", ColorAt("a.ini", ini, "port"));
        Assert.Equal("Number", ColorAt("a.ini", ini, "8080"));
        Assert.Equal("String", ColorAt("a.ini", ini, "\"tuga\""));

        const string tscn = "[gd_scene load_steps=2 format=3 uid=\"uid://b1\"]\n\n[node name=\"Player\" type=\"CharacterBody2D\"]\nposition = Vector2(10, 20.5)\nvisible = false\n";
        Assert.Equal("Tag", ColorAt("main.tscn", tscn, "gd_scene"));
        Assert.Equal("Attribute", ColorAt("main.tscn", tscn, "load_steps"));
        Assert.Equal("AttributeValue", ColorAt("main.tscn", tscn, "\"Player\""));
        Assert.Equal("Property", ColorAt("main.tscn", tscn, "position"));
        Assert.Equal("Type", ColorAt("main.tscn", tscn, "Vector2"));
        Assert.Equal("Number", ColorAt("main.tscn", tscn, "20.5"));
        Assert.Equal("Constant", ColorAt("main.tscn", tscn, "false"));

        const string make = "CC := gcc\n\n.PHONY: build\nbuild: main.o\n\t@$(CC) -o app $^ # link\n";
        Assert.Equal("Property", ColorAt("Makefile", make, "CC :="));
        Assert.Equal("Preprocessor", ColorAt("Makefile", make, ".PHONY"));
        Assert.Equal("Function", ColorAt("Makefile", make, "build: main"));
        Assert.Equal("Variable", ColorAt("Makefile", make, "$(CC)"));
        Assert.Equal("Variable", ColorAt("Makefile", make, "$^"));
        Assert.Equal("Comment", ColorAt("Makefile", make, "# link"));

        const string twig = "{# note #}\n<a href=\"{{ path('home') }}\">{% if user %}{{ user.name|upper }}{% endif %}</a>\n";
        Assert.Equal("Comment", ColorAt("x.twig", twig, "note"));
        Assert.Equal("Tag", ColorAt("x.twig", twig, "<a"));
        Assert.Equal("Attribute", ColorAt("x.twig", twig, "href"));
        Assert.Equal("Function", ColorAt("x.twig", twig, "path("));
        Assert.Equal("Keyword", ColorAt("x.twig", twig, "if user"));
        Assert.Equal("Variable", ColorAt("x.twig", twig, "user %"));
        Assert.Equal("Property", ColorAt("x.twig", twig, "name|"));
        Assert.Equal("Function", ColorAt("x.twig", twig, "upper"));
        Assert.Equal("Keyword", ColorAt("x.twig", twig, "endif"));

        const string toml = "# Cargo.lock\n[[package]]\nname = \"serde\"\nversion = \"1.0.0\"\nchecksum = 'abc'\n";
        Assert.Equal("Comment", ColorAt("Cargo.lock", toml, "# Cargo"));
        Assert.Equal("Tag", ColorAt("Cargo.lock", toml, "[[package]]"));
        Assert.Equal("Property", ColorAt("Cargo.lock", toml, "version"));
        Assert.Equal("String", ColorAt("Cargo.lock", toml, "\"serde\""));
    }
}
