using Avalonia.Headless.XUnit;
using TugaEdit.App.Services;
using TugaEdit.Core;
using TugaEdit.Core.Models;
using TugaEdit.Core.Services;

namespace TugaEdit.App.Tests;

public sealed class EditorConfigTests
{
    [AvaloniaFact]
    public void All_configured_languages_load_their_syntax_in_both_themes()
    {
        var config = new EditorConfigService();
        config.Load();

        foreach (var ext in new[] { ".go", ".pas", ".c", ".cpp", ".cs", ".java", ".js", ".ts", ".css", ".html", ".php",
                                    ".json", ".xml", ".md", ".py", ".sql", ".sh", ".yml" })
        {
            foreach (var dark in new[] { true, false })
            {
                var style = config.GetStyle("file" + ext, dark);
                Assert.True(style.Highlighting is not null, $"{ext} (dark={dark}) has no highlighting");
            }
        }

        Assert.Empty(config.Errors);
    }

    [AvaloniaFact]
    public void Theme_token_colors_override_the_syntax_file_defaults()
    {
        var config = new EditorConfigService();
        config.Load();

        var dark = config.GetStyle("x.go", dark: true).Highlighting!.GetNamedColor("Keyword");
        var light = config.GetStyle("x.go", dark: false).Highlighting!.GetNamedColor("Keyword");

        Assert.NotNull(dark?.Foreground);
        Assert.NotEqual(dark!.Foreground!.ToString(), light!.Foreground!.ToString());
    }

    [Fact]
    public void Files_are_classified_by_extension_or_content()
    {
        var registry = new FileTypeRegistry();
        registry.Load(Path.Combine(AppPaths.DefaultConfigDirectory, "file-types.json"), [".go", ".pas"]);

        Assert.Equal(FileCategory.Image, registry.Classify("photo.PNG"));
        Assert.Equal(FileCategory.Video, registry.Classify("clip.mp4"));
        Assert.Equal(FileCategory.Model3D, registry.Classify("thing.stl"));

        var dir = Directory.CreateTempSubdirectory("tugaedit-test");
        try
        {
            var text = Path.Combine(dir.FullName, "notes.unknownext");
            File.WriteAllText(text, "just text");
            var binary = Path.Combine(dir.FullName, "blob.unknownext");
            File.WriteAllBytes(binary, [1, 2, 0, 3]);

            Assert.Equal(FileCategory.Text, registry.Classify(text));
            Assert.Equal(FileCategory.Binary, registry.Classify(binary));
        }
        finally
        {
            dir.Delete(recursive: true);
        }
    }
}
