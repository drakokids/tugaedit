using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using TugaEdit.App.Services;
using TugaEdit.App.ViewModels;
using TugaEdit.Core;
using TugaEdit.Core.Services;
using TugaEdit.Core.Settings;
using TugaEdit.Data;

namespace TugaEdit.App.Tests;

/// <summary>Single click = preview tab (first, replaced each time); Edit / double click = editable tab.</summary>
public sealed class PreviewTabTests : IDisposable
{
    private readonly TestEnvironment _env = new();
    private readonly FakeDialogs _dialogs;

    public PreviewTabTests() => _dialogs = _env.Dialogs;

    public void Dispose() => _env.Dispose();

    private Task<MainWindowViewModel> CreateViewModelAsync() => _env.CreateViewModelAsync();

    private string CreateFile(string name, string content = "x") => _env.CreateFile(name, content);

    [AvaloniaFact]
    public async Task Single_click_previews_in_one_first_tab_that_gets_replaced()
    {
        var vm = await CreateViewModelAsync();
        var a = CreateFile("a.go", "package main");
        var b = CreateFile("b.pas", "begin end.");
        var c = CreateFile("c.css");

        await vm.OpenPathAsync(c);           // a normal tab already open
        await vm.PreviewPathAsync(a);
        await vm.PreviewPathAsync(b);

        Assert.Equal(2, vm.Tabs.Count);
        var preview = Assert.IsType<EditorTabViewModel>(vm.Tabs[0]);
        Assert.True(preview.IsPreview);
        Assert.Equal(b, preview.FilePath);
        Assert.Same(preview, vm.ActiveTab);
        Assert.False(vm.SaveCommand.CanExecute(null)); // preview is read-only
    }

    [AvaloniaFact]
    public async Task Edit_button_and_double_click_turn_the_preview_into_an_editable_tab()
    {
        var vm = await CreateViewModelAsync();
        var a = CreateFile("a.go");
        var b = CreateFile("b.php");

        await vm.PreviewPathAsync(a);
        vm.EditPreviewCommand.Execute(vm.Tabs[0]);
        Assert.False(vm.Tabs[0].IsPreview);
        Assert.True(vm.SaveCommand.CanExecute(null));

        await vm.PreviewPathAsync(b);       // new preview goes first, the edited tab stays
        await vm.OpenPathAsync(b);          // double click on the previewed file
        Assert.Equal(2, vm.Tabs.Count);
        Assert.All(vm.Tabs, t => Assert.False(t.IsPreview));
    }

    [AvaloniaFact]
    public async Task Non_text_files_preview_as_media_tabs()
    {
        var vm = await CreateViewModelAsync();
        var png = Path.Combine(_env.Dir.FullName, "img.png");
        File.WriteAllBytes(png, [0x89, 0x50, 0x4E, 0x47, 0, 0, 0, 0]);

        await vm.PreviewPathAsync(png);

        var media = Assert.IsType<MediaTabViewModel>(Assert.Single(vm.Tabs));
        Assert.Equal(Core.Models.FileCategory.Image, media.Category);
        Assert.True(media.IsPreview);
    }

    [AvaloniaFact]
    public async Task Closing_a_tab_with_unsaved_changes_asks_first()
    {
        var vm = await CreateViewModelAsync();
        var file = CreateFile("main.go", "package main");
        await vm.OpenPathAsync(file);
        var tab = Assert.IsType<EditorTabViewModel>(vm.ActiveTab);
        tab.Document.Insert(0, "// hi\n");

        _dialogs.Answer = SaveChoice.Cancel;
        await vm.CloseTabCommand.ExecuteAsync(tab);
        Assert.Single(vm.Tabs);
        Assert.Equal(1, _dialogs.Asked);

        _dialogs.Answer = SaveChoice.Save;
        await vm.CloseTabCommand.ExecuteAsync(tab);
        Assert.Empty(vm.Tabs);
        Assert.StartsWith("// hi", File.ReadAllText(file));

        await vm.OpenPathAsync(file);
        var again = Assert.IsType<EditorTabViewModel>(vm.ActiveTab);
        again.Document.Insert(0, "lost ");
        _dialogs.Answer = SaveChoice.DontSave;
        await vm.CloseTabCommand.ExecuteAsync(again);
        Assert.Empty(vm.Tabs);
        Assert.DoesNotContain("lost", File.ReadAllText(file));

        await vm.OpenPathAsync(file);       // unchanged tab: closes without asking
        var asked = _dialogs.Asked;
        await vm.CloseTabCommand.ExecuteAsync(vm.ActiveTab);
        Assert.Equal(asked, _dialogs.Asked);
    }
}
