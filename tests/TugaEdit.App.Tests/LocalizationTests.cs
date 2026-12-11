using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using TugaEdit.App.Localization;

namespace TugaEdit.App.Tests;

public sealed class LocalizationTests
{
    private static Dictionary<string, string> Load(string code)
    {
        var asm = typeof(Loc).Assembly;
        using var stream = asm.GetManifestResourceStream($"i18n.{code}.json")
                           ?? throw new InvalidOperationException($"missing i18n.{code}.json");
        return JsonSerializer.Deserialize<Dictionary<string, string>>(stream)!;
    }

    public static TheoryData<string> Codes => new()
    {
        "pt", "es", "it", "de", "fr",
        "tuga.pt", "tuga.en", "tuga.es", "tuga.it", "tuga.de", "tuga.fr",
    };

    [Theory]
    [MemberData(nameof(Codes))]
    public void Every_language_has_the_same_keys_and_placeholders_as_english(string code)
    {
        var en = Load("en");
        var other = Load(code);

        Assert.Equal(en.Keys.Order(), other.Keys.Order());
        foreach (var (key, value) in en)
        {
            var expected = Regex.Matches(value, @"\{\d\}").Select(m => m.Value).Order();
            var actual = Regex.Matches(other[key], @"\{\d\}").Select(m => m.Value).Order();
            Assert.True(expected.SequenceEqual(actual), $"{code}.{key}: placeholders differ");
        }
    }

    // Loc.Apply notifies live UI bindings (from other headless tests), so it must run on the UI thread.
    [AvaloniaFact]
    public void Tuga_mode_uses_the_rebel_texts_of_the_chosen_language()
    {
        try
        {
            Loc.Instance.Apply("pt", tugaMode: true);
            Assert.Equal("Abre lá isso...", Loc.Instance.Plain("Menu_OpenFile"));
            Assert.Equal("Que cena é esta?", Loc.Instance.Plain("Menu_About"));

            Loc.Instance.Apply("en", tugaMode: true);
            Assert.Equal("What even is this?", Loc.Instance.Plain("Menu_About"));

            Loc.Instance.Apply("de", tugaMode: false);
            Assert.Equal("Datei öffnen...", Loc.Instance.Plain("Menu_OpenFile"));
        }
        finally
        {
            Loc.Instance.Apply("pt", false);
        }
    }

    [AvaloniaFact]
    public void Bound_texts_update_when_language_changes()
    {
        Loc.Instance.Apply("pt", false);
        var block = new TextBlock();
        block.Bind(TextBlock.TextProperty, (Avalonia.Data.BindingBase)new TExtension("Menu_About") { Plain = true }.ProvideValue(null!));
        var window = new Window { Content = block };
        window.Show();

        Assert.Equal("Acerca de", block.Text);

        Loc.Instance.Apply("fr", false);
        Assert.Equal("À propos", block.Text);

        Loc.Instance.Apply("fr", true);
        Assert.Equal("C'est quoi ce truc ?", block.Text);

        Loc.Instance.Apply("pt", false);
        window.Close();
    }
}
