using Avalonia.Headless.XUnit;
using TugaEdit.App.ViewModels;
using TugaEdit.Core.Imaging;
using TugaEdit.Core.Resources;

namespace TugaEdit.App.Tests;

/// <summary>.res / .icns files open in the resource editors, are edited and saved like text tabs.</summary>
public sealed class ResourceTabTests : IDisposable
{
    private readonly TestEnvironment _env = new();

    public void Dispose() => _env.Dispose();

    private string Write(string name, byte[] data)
    {
        var path = Path.Combine(_env.Dir.FullName, name);
        File.WriteAllBytes(path, data);
        return path;
    }

    private string SampleRes()
    {
        var file = new Win32ResFile();
        file.ImportGroup(ResId.Parse("MAINICON"), 1033, IcoFile.FromPicture(ResourceCoreTests.Gradient(48, 48)), cursor: false);
        Win32StringTable.Write(file, 1033, new Dictionary<ushort, string> { [1] = "Olá" });
        file.Resources.Add(new Win32Resource
        {
            Type = ResId.Of(ResType.Version), Name = ResId.Of(1), Language = 1033,
            Data = Win32VersionInfo.CreateDefault(1033).Serialize(),
        });
        file.Resources.Add(new Win32Resource
        {
            Type = ResId.Of(ResType.Manifest), Name = ResId.Of(1), Language = 1033, Data = "<assembly/>"u8.ToArray(),
        });
        return Write("app.res", file.Serialize());
    }

    private static ResEntryViewModel Entry(Win32ResTabViewModel tab, string type) =>
        tab.Types.Single(t => t.Name == type).Entries[0];

    [AvaloniaFact]
    public async Task Single_click_previews_a_res_file_and_a_change_makes_it_a_normal_tab()
    {
        var vm = await _env.CreateViewModelAsync();
        var path = SampleRes();

        await vm.PreviewPathAsync(path);
        var tab = Assert.IsType<Win32ResTabViewModel>(vm.ActiveTab);
        Assert.True(tab.IsPreview);
        Assert.Equal(["GROUP_ICON", "VERSIONINFO", "MANIFEST", "STRINGTABLE"], tab.Types.Select(t => t.Name));
        Assert.IsType<ResImagesDetail>(tab.Detail); // first entry selected: the icon group
        Assert.Equal(4, ((ResImagesDetail)tab.Detail!).Images.Count); // 16, 24, 32, 48

        tab.SelectedNode = Entry(tab, "STRINGTABLE");
        var strings = Assert.IsType<ResStringsDetail>(tab.Detail);
        strings.Rows[0].Text = "Adeus";
        Assert.True(tab.IsDirty);
        Assert.False(tab.IsPreview);
        Assert.EndsWith("●", tab.Header);

        Assert.True(vm.SaveCommand.CanExecute(null));
        await vm.SaveCommand.ExecuteAsync(null);
        Assert.False(tab.IsDirty);
        Assert.Equal("Adeus", Win32StringTable.Read(Win32ResFile.Parse(File.ReadAllBytes(path)), 1033)[1]);
    }

    [AvaloniaFact]
    public async Task Version_manifest_and_removal_are_saved()
    {
        var vm = await _env.CreateViewModelAsync();
        var path = SampleRes();
        await vm.OpenPathAsync(path); // double click: a normal tab, not the external app
        var tab = Assert.IsType<Win32ResTabViewModel>(vm.ActiveTab);
        Assert.False(tab.IsPreview);

        tab.SelectedNode = Entry(tab, "VERSIONINFO");
        var version = Assert.IsType<ResVersionDetail>(tab.Detail);
        version.FileVersion = "x";
        Assert.NotEmpty(version.Error);
        version.FileVersion = "2.1";
        Assert.Empty(version.Error);
        version.Values.Single(v => v.Key == "CompanyName").Value = "Tuga Lda.";

        tab.SelectedNode = Entry(tab, "MANIFEST");
        Assert.IsType<ResTextDetail>(tab.Detail).Text = "<assembly manifestVersion=\"1.0\"/>";

        tab.SelectedNode = Entry(tab, "GROUP_ICON");
        tab.RemoveSelectedCommand.Execute(null);
        Assert.DoesNotContain(tab.Types, t => t.Name == "GROUP_ICON");

        await vm.SaveCommand.ExecuteAsync(null);
        var saved = Win32ResFile.Parse(File.ReadAllBytes(path));
        var info = Win32VersionInfo.Parse(saved.Find(ResType.Version, ResId.Of(1))!.Data);
        Assert.Equal([2, 1, 0, 0], info.FileVersion);
        Assert.Contains(new KeyValuePair<string, string>("CompanyName", "Tuga Lda."), info.StringTables[0].Values);
        Assert.Equal("<assembly manifestVersion=\"1.0\"/>", System.Text.Encoding.UTF8.GetString(saved.Find(ResType.Manifest, ResId.Of(1))!.Data));
        Assert.DoesNotContain(saved.Resources, r => r.Is(ResType.Icon) || r.Is(ResType.GroupIcon));
    }

    [AvaloniaFact]
    public async Task Icons_are_added_from_a_picture_and_exported()
    {
        var vm = await _env.CreateViewModelAsync();
        var path = Write("empty.res", new Win32ResFile().Serialize());
        await vm.OpenPathAsync(path);
        var tab = Assert.IsType<Win32ResTabViewModel>(vm.ActiveTab);
        Assert.Empty(tab.Types);

        _env.Dialogs.OpenFileAnswer = Write("logo.png", PngCodec.Encode(ResourceCoreTests.Gradient(300, 200)));
        _env.Dialogs.TextAnswer = "MAINICON";
        await tab.AddCommand.ExecuteAsync("icon");
        Assert.Equal("MAINICON", Assert.IsType<ResEntryViewModel>(tab.SelectedNode).Name);
        Assert.Equal(IcoFile.StandardSizes.Length, Assert.IsType<ResImagesDetail>(tab.Detail).Images.Count);

        _env.Dialogs.SaveFileAnswer = Path.Combine(_env.Dir.FullName, "out.ico");
        await tab.ExportSelectedCommand.ExecuteAsync(null);
        Assert.Equal(IcoFile.StandardSizes, IcoFile.Parse(File.ReadAllBytes(_env.Dialogs.SaveFileAnswer), out _).Select(i => i.Width));

        // Not a picture: an error in the bar, nothing added.
        _env.Dialogs.OpenFileAnswer = _env.CreateFile("notes.txt", "hello");
        await tab.AddCommand.ExecuteAsync("bitmap");
        Assert.NotEmpty(tab.Message);
        Assert.DoesNotContain(tab.Types, t => t.Name == "BITMAP");
    }

    [AvaloniaFact]
    public async Task Closing_a_changed_resource_tab_asks_to_save()
    {
        var vm = await _env.CreateViewModelAsync();
        var path = SampleRes();
        await vm.OpenPathAsync(path);
        var tab = Assert.IsType<Win32ResTabViewModel>(vm.ActiveTab);
        tab.SelectedNode = Entry(tab, "STRINGTABLE");
        ((ResStringsDetail)tab.Detail!).AddRowCommand.Execute(null);

        _env.Dialogs.Answer = TugaEdit.App.Services.SaveChoice.Cancel;
        await vm.CloseTabCommand.ExecuteAsync(tab);
        Assert.Equal(1, _env.Dialogs.Asked);
        Assert.Contains(tab, vm.Tabs);

        _env.Dialogs.Answer = TugaEdit.App.Services.SaveChoice.Save;
        await vm.CloseTabCommand.ExecuteAsync(tab);
        Assert.DoesNotContain(tab, vm.Tabs);
        Assert.Equal(2, Win32StringTable.Read(Win32ResFile.Parse(File.ReadAllBytes(path)), 1033).Count);
    }

    [AvaloniaFact]
    public async Task Icns_sizes_are_replaced_removed_and_saved()
    {
        var icns = new IcnsFile();
        icns.SetImage("ic07", ResourceCoreTests.Gradient(128, 128));
        icns.SetImage("is32", ResourceCoreTests.Gradient(16, 16));
        var path = Write("app.icns", icns.Serialize());

        var vm = await _env.CreateViewModelAsync();
        await vm.PreviewPathAsync(path);
        var tab = Assert.IsType<IcnsTabViewModel>(vm.ActiveTab);
        Assert.Equal(["ic07", "is32", "s8mk"], tab.Items.Select(i => i.Code));
        Assert.Contains(tab.MissingTypes, t => t.Code == "ic10");

        _env.Dialogs.OpenFileAnswer = Write("big.png", PngCodec.Encode(ResourceCoreTests.Gradient(1024, 1024)));
        await tab.AddSizeCommand.ExecuteAsync(IcnsType.Find("ic10"));
        Assert.Equal("ic10", tab.Selected!.Code);
        Assert.Equal(1024, tab.Selected.Image!.Width);
        Assert.False(tab.IsPreview);

        tab.Selected = tab.Items.Single(i => i.Code == "is32");
        tab.RemoveSelectedCommand.Execute(null);
        Assert.DoesNotContain(tab.Items, i => i.Code is "is32" or "s8mk");

        await vm.SaveCommand.ExecuteAsync(null);
        Assert.Equal(["ic07", "ic10"], IcnsFile.Parse(File.ReadAllBytes(path)).Elements.Select(e => e.Code).Order());

        await tab.GenerateAllCommand.ExecuteAsync(null);
        Assert.Equal(IcnsType.GeneratedCodes.Order(), tab.Items.Select(i => i.Code).Order());
    }

    [AvaloniaFact]
    public async Task Godot_resources_are_shown_read_only_and_damaged_res_files_fall_back_to_binary()
    {
        var vm = await _env.CreateViewModelAsync();
        await vm.PreviewPathAsync(Write("thing.res", ResourceCoreTests.GodotSample()));
        var tab = Assert.IsType<GodotResTabViewModel>(vm.ActiveTab);
        Assert.False(tab.CanEdit);
        Assert.False(vm.SaveCommand.CanExecute(null));
        Assert.True(tab.HasImages);
        Assert.Contains(tab.Nodes, n => n.Value == "res://main.res");

        await vm.PreviewPathAsync(Write("junk.res", [1, 2, 3, 4, 5]));
        Assert.IsType<MediaTabViewModel>(vm.ActiveTab);

        // Starts like a .res file but is cut short: status message, binary preview.
        var damaged = SampleResBytes()[..60];
        await vm.PreviewPathAsync(Write("cut.res", damaged));
        Assert.IsType<MediaTabViewModel>(vm.ActiveTab);
    }

    private byte[] SampleResBytes() => File.ReadAllBytes(SampleRes());
}
