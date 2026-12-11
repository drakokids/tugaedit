using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using TugaEdit.App.Localization;
using TugaEdit.App.Views;

namespace TugaEdit.App.Tests;

public sealed class MenuAndAppearanceTests : IDisposable
{
    private readonly TestEnvironment _env = new();

    public void Dispose()
    {
        Loc.Instance.Apply("pt", false);
        _env.Dispose();
    }

    private static MenuItem Item(Window window, string header) =>
        window.GetLogicalDescendants().OfType<MenuItem>().Single(m => m.Header as string == header);

    private static void Click(MenuItem item) => item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));

    private static List<string?> Headers(Window window) =>
        window.GetLogicalDescendants().OfType<MenuItem>().Select(m => m.Header as string).ToList();

    /// <summary>Regression: Avalonia 12 menu items don't toggle by themselves; clicking must change state.</summary>
    [AvaloniaFact]
    public async Task Clicking_tuga_mode_and_language_items_changes_the_ui()
    {
        var vm = await _env.CreateViewModelAsync();
        vm.ApplyLanguage();
        var window = new MainWindow { DataContext = vm };
        window.Show();

        Assert.Contains("_Ficheiro", Headers(window));

        Click(window.FindControl<MenuItem>("TugaModeMenuItem")!);
        Assert.True(vm.TugaMode);
        Assert.True(window.FindControl<MenuItem>("TugaModeMenuItem")!.IsChecked);
        Assert.Contains("_Ficheiro, pá", Headers(window));

        Click(Item(window, "EN — English"));
        Assert.Equal("en", vm.Language);
        Assert.True(Item(window, "EN — English").IsChecked);
        Assert.False(Item(window, "PT — Português").IsChecked);
        Assert.Contains("_File stuff", Headers(window));      // rebel English

        Click(window.FindControl<MenuItem>("TugaModeMenuItem")!);
        Assert.False(vm.TugaMode);
        Assert.Contains("_File", Headers(window));

        Click(window.FindControl<MenuItem>("ConsoleMenuItem")!);
        Assert.True(vm.ShowConsole);
        Click(window.FindControl<MenuItem>("WebPreviewMenuItem")!);
        Assert.True(vm.ShowWebPreview);

        // Persisted
        Assert.Equal("en", _env.Settings.Current.Language);
        Assert.False(_env.Settings.Current.TugaMode);

        vm.ShowConsole = false;
        window.Close();
    }

    [AvaloniaFact]
    public async Task Font_sizes_apply_separately_to_app_editor_and_console()
    {
        var vm = await _env.CreateViewModelAsync();
        var editorRestyled = 0;
        _env.EditorConfig.Reloaded += (_, _) => editorRestyled++;

        await _env.Settings.UpdateAsync(s =>
        {
            s.UiFontSize = 18;
            s.EditorFontSize = 21;
            s.ConsoleFontSize = 11;
        });

        Assert.Equal(18d, Application.Current!.Resources["UiFontSize"]);
        Assert.Equal(18d, Application.Current.Resources["ControlContentThemeFontSize"]);
        Assert.Equal(21d, _env.EditorConfig.GetStyle("main.go", dark: true).FontSize);
        Assert.Equal(11d, vm.Console.FontSize);
        Assert.True(editorRestyled > 0);

        await _env.Settings.UpdateAsync(s => s.UiFontSize = 14);
    }
}
