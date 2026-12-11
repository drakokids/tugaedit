using TugaEdit.Core;

namespace TugaEdit.App.Tests;

public sealed class ConfigSeedTests : IDisposable
{
    private readonly DirectoryInfo _dir = Directory.CreateTempSubdirectory("tugaedit-seed");
    private string Source => Path.Combine(_dir.FullName, "defaults");
    private string Target => Path.Combine(_dir.FullName, "user");

    public ConfigSeedTests()
    {
        Directory.CreateDirectory(Path.Combine(Source, "themes"));
        File.WriteAllText(Path.Combine(Source, "languages.json"), "v1");
        File.WriteAllText(Path.Combine(Source, "themes", "dark.json"), "dark v1");
    }

    public void Dispose() => _dir.Delete(recursive: true);

    private string User(string name) => File.ReadAllText(Path.Combine(Target, name));

    [Fact]
    public void Untouched_files_follow_new_defaults_and_edited_ones_are_kept()
    {
        AppPaths.SeedUserConfig(Source, Target);
        Assert.Equal("v1", User("languages.json"));

        File.WriteAllText(Path.Combine(Target, "themes", "dark.json"), "my dark");   // user edit
        File.WriteAllText(Path.Combine(Source, "languages.json"), "v2");             // new defaults
        File.WriteAllText(Path.Combine(Source, "themes", "dark.json"), "dark v2");
        File.WriteAllText(Path.Combine(Source, "new.json"), "new");

        var result = AppPaths.SeedUserConfig(Source, Target);

        Assert.Equal("v2", User("languages.json"));
        Assert.Equal("my dark", User(Path.Combine("themes", "dark.json")));
        Assert.Equal("new", User("new.json"));
        Assert.Equal(["languages.json"], result.Updated);
        Assert.Equal(["themes/dark.json"], result.KeptEdited);

        // Still recognised as edited next time (no repeated update, no data loss)
        File.WriteAllText(Path.Combine(Source, "themes", "dark.json"), "dark v3");
        AppPaths.SeedUserConfig(Source, Target);
        Assert.Equal("my dark", User(Path.Combine("themes", "dark.json")));
    }

    [Fact]
    public void Copies_from_before_the_record_are_backed_up_and_replaced()
    {
        Directory.CreateDirectory(Target);
        File.WriteAllText(Path.Combine(Target, "languages.json"), "old copy");

        var result = AppPaths.SeedUserConfig(Source, Target);

        Assert.Equal("v1", User("languages.json"));
        Assert.Equal("old copy", User("languages.json.bak"));
        Assert.Equal(["languages.json"], result.BackedUp);
    }
}
