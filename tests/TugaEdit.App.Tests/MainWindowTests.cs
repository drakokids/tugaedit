using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.LogicalTree;
using TugaEdit.App.Localization;
using TugaEdit.App.Views;

namespace TugaEdit.App.Tests;

public sealed class MainWindowTests
{
    [AvaloniaFact]
    public void Main_window_loads_and_menus_follow_language_and_tuga_mode()
    {
        Loc.Instance.Apply("pt", false);
        var window = new MainWindow();
        window.Show();

        var headers = () => window.GetLogicalDescendants().OfType<MenuItem>()
            .Select(m => m.Header as string).Where(h => h is not null).ToList();

        Assert.Equal("Tuga Edit", window.Title);
        Assert.Contains("_Ficheiro", headers());
        Assert.Contains("_Interface", headers());

        Loc.Instance.Apply("pt", true);
        Assert.Contains("_Ficheiro, pá", headers());
        Assert.Contains("_Abre lá isso...", headers());
        Assert.Contains("_Que cena é esta?", headers());

        Loc.Instance.Apply("en", false);
        Assert.Contains("_File", headers());

        Loc.Instance.Apply("en", true);
        Assert.Contains("_File stuff", headers());
        Assert.Contains("_Tuga Mode", headers());

        Loc.Instance.Apply("pt", false);
        window.Close();
    }
}
