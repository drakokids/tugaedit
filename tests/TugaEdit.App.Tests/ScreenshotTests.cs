using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using TugaEdit.App.ViewModels;
using TugaEdit.App.Views;

namespace TugaEdit.App.Tests;

/// <summary>
/// Pictures of the main screens for a visual check. Only runs with TUGAEDIT_TEST_SCREENSHOTS=&lt;folder&gt;
/// (the normal run draws nothing).
/// </summary>
public sealed class ScreenshotTests
{
    [AvaloniaFact]
    public async Task Git_screens()
    {
        if (TestAppBuilder.ScreenshotDir is not { } dir) return;
        Directory.CreateDirectory(dir);

        var env = new TestEnvironment();
        using var _ = env;
        var repo = new GitRepo(env.CreateFolder("shop"));
        repo.Commit("Initial commit", ("main.go", "package main\n\nimport \"fmt\"\n\nfunc main() {\n\tfmt.Println(\"hello\")\n}\n"), ("README.md", "# Shop\n"));
        repo.Git("checkout", "-q", "-b", "feature/cart");
        repo.Commit("Add cart", ("cart.go", "package main\n\ntype Cart struct{}\n"));
        repo.Commit("Cart total", ("cart.go", "package main\n\ntype Cart struct{ Total int }\n"));
        repo.Git("checkout", "-q", "main");
        repo.Commit("Docs", ("README.md", "# Shop\n\nA small shop.\n"));
        repo.Git("merge", "-q", "--no-edit", "feature/cart");
        repo.Git("tag", "v0.1");
        repo.File("main.go", "package main\n\nimport \"fmt\"\n\nfunc main() {\n\tfmt.Println(\"hello, shop\")\n\tfmt.Println(\"bye\")\n}\n");
        repo.File("notes.txt", "todo\n");

        var vm = await env.CreateViewModelAsync();
        await vm.OpenFolderAsync(repo.Root);
        vm.SidebarMode = SidebarMode.Commit;
        await vm.ActiveGit!.RefreshAsync();
        var window = new MainWindow { DataContext = vm, Width = 1400, Height = 850 };
        window.Show();

        void Shot(string name)
        {
            Dispatcher.UIThread.RunJobs();
            window.CaptureRenderedFrame()?.Save(Path.Combine(dir, name));
        }

        await vm.ActiveGit.OpenChangeCommand.ExecuteAsync(vm.ActiveGit.Changes.First(c => c.Change.Path == "main.go"));
        await Task.Delay(200);
        Shot("commit-and-diff.png");

        await vm.ActiveGit.OpenHistoryCommand.ExecuteAsync(null);
        await ((GitHistoryTabViewModel)vm.ActiveTab!).Loading;
        await Task.Delay(300);
        Shot("history.png");
        window.Close();
    }

    [AvaloniaFact]
    public async Task Database_screens()
    {
        if (TestAppBuilder.ScreenshotDir is not { } dir) return;
        Directory.CreateDirectory(dir);

        var env = new TestEnvironment();
        using var _ = env;
        var root = env.CreateFolder("shop");
        DatabaseCoreTests.CreateShop(root);
        var vm = await env.CreateViewModelAsync();
        await vm.OpenFolderAsync(root);
        vm.SidebarMode = SidebarMode.Database;
        env.Dialogs.DbConnectionAnswer = e => { e.Name = "local"; e.EngineIndex = 0; e.File = "shop.db"; return true; };
        await vm.AddDbConnectionCommand.ExecuteAsync(null);
        await vm.ActiveProject.RunConfigLoading;
        var window = new MainWindow { DataContext = vm, Width = 1400, Height = 850 };
        window.Show();

        var connection = vm.DbConnections[0];
        connection.IsExpanded = true;
        await connection.Loading;
        var customers = connection.Children[0];
        customers.IsExpanded = true;
        await customers.Loading;
        customers.Children[0].IsExpanded = true;
        await customers.Children[0].Loading;
        var tab = vm.OpenQueryTab(connection.Connection!, "SELECT c.name, o.total, o.paid\nFROM orders o\nJOIN customers c ON c.id = o.customer_id\nORDER BY o.total DESC;");
        await tab.RunAllCommand.ExecuteAsync(null);
        await Task.Delay(200);
        Dispatcher.UIThread.RunJobs();
        window.CaptureRenderedFrame()?.Save(Path.Combine(dir, "database.png"));
        window.Close();
    }

    [AvaloniaFact]
    public async Task View_mode_screens()
    {
        if (TestAppBuilder.ScreenshotDir is not { } dir) return;
        Directory.CreateDirectory(dir);

        var env = new TestEnvironment();
        using var _ = env;
        var path = env.CreateFile("appsettings.json",
            "{\n  // production\n  \"name\": \"shop\",\n  \"port\": 8080,\n  \"debug\": false,\n  \"db\": {\n    \"host\": \"localhost\",\n    \"pool\": 10\n  },\n  \"tags\": [\"web\", \"api\"],\n  \"owner\": null\n}\n");
        var vm = await env.CreateViewModelAsync();
        await vm.OpenPathAsync(path);
        var window = new MainWindow { DataContext = vm, Width = 1400, Height = 850 };
        window.Show();
        var tab = vm.ActiveEditor!;
        tab.SetViewModeCommand.Execute("Gui");
        foreach (var child in tab.Tree!.Roots[0].Children) child.IsExpanded = true;
        tab.Tree.Selected = tab.Tree.Roots[0].Children[1];
        await Task.Delay(100);
        Dispatcher.UIThread.RunJobs();
        window.CaptureRenderedFrame()?.Save(Path.Combine(dir, "tree-editor.png"));

        var md = env.CreateFile("README.md", "# Shop\n\nA *small* shop.\n");
        await vm.OpenPathAsync(md);
        vm.ActiveEditor!.SetViewModeCommand.Execute("TextPreview");
        await Task.Delay(300);
        Dispatcher.UIThread.RunJobs();
        window.CaptureRenderedFrame()?.Save(Path.Combine(dir, "text-preview.png"));
        window.Close();
    }

    [AvaloniaFact]
    public async Task Code_intelligence_screens()
    {
        if (TestAppBuilder.ScreenshotDir is not { } dir) return;
        Directory.CreateDirectory(dir);

        var env = new TestEnvironment();
        using var _ = env;
        using var lsp = new TugaEdit.Core.Lsp.LspManager((_, root) => FakeLspServer.Create(root).Transport);
        env.Lsp = lsp;
        var root = env.CreateFolder("demo");
        File.WriteAllText(Path.Combine(root, "lib.go"), "package demo\n\n// helper does it.\nfunc helper() {}\n");
        var main = Path.Combine(root, "main.go");
        File.WriteAllText(main, "package demo\n\nimport \"fmt\"\n\nfunc main() {\n\thelper() // bad\n\t// TODO: say hello\n\tfmt.Println(\"olá\")\n}\n");
        var vm = await env.CreateViewModelAsync();
        await vm.OpenFolderAsync(root);
        await vm.OpenPathAsync(main);
        var window = new MainWindow { DataContext = vm, Width = 1400, Height = 850 };
        window.Show();
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (vm.Problems.Count < 2 && DateTime.UtcNow < deadline)
        {
            Dispatcher.UIThread.RunJobs();
            await Task.Delay(20);
        }
        vm.ToggleProblemsCommand.Execute(null);
        await Task.Delay(200);
        Dispatcher.UIThread.RunJobs();
        window.CaptureRenderedFrame()?.Save(Path.Combine(dir, "problems.png"));
        window.Close();
    }

    [AvaloniaFact]
    public async Task Resource_screens()
    {
        if (TestAppBuilder.ScreenshotDir is not { } dir) return;
        Directory.CreateDirectory(dir);

        var env = new TestEnvironment();
        using var _ = env;
        var root = env.CreateFolder("app");
        var res = new TugaEdit.Core.Resources.Win32ResFile();
        res.ImportGroup(TugaEdit.Core.Resources.ResId.Parse("MAINICON"), 1033,
            TugaEdit.Core.Imaging.IcoFile.FromPicture(ResourceCoreTests.Gradient(256, 256)), cursor: false);
        TugaEdit.Core.Resources.Win32StringTable.Write(res, 1033, new Dictionary<ushort, string> { [1] = "Hello", [2] = "World", [100] = "Bye" });
        res.Resources.Add(new TugaEdit.Core.Resources.Win32Resource
        {
            Type = TugaEdit.Core.Resources.ResId.Of(TugaEdit.Core.Resources.ResType.Version), Name = TugaEdit.Core.Resources.ResId.Of(1),
            Language = 1033, Data = TugaEdit.Core.Resources.Win32VersionInfo.CreateDefault(1033).Serialize(),
        });
        var resPath = Path.Combine(root, "app.res");
        File.WriteAllBytes(resPath, res.Serialize());
        var icns = new TugaEdit.Core.Resources.IcnsFile();
        icns.GenerateFrom(ResourceCoreTests.Gradient(1024, 1024));
        var icnsPath = Path.Combine(root, "app.icns");
        File.WriteAllBytes(icnsPath, icns.Serialize());
        var godotPath = Path.Combine(root, "thing.res");
        File.WriteAllBytes(godotPath, ResourceCoreTests.GodotSample());

        var vm = await env.CreateViewModelAsync();
        await vm.OpenFolderAsync(root);
        var window = new MainWindow { DataContext = vm, Width = 1400, Height = 850 };
        window.Show();

        void Shot(string name)
        {
            Dispatcher.UIThread.RunJobs();
            window.CaptureRenderedFrame()?.Save(Path.Combine(dir, name));
        }

        await vm.OpenPathAsync(resPath);
        await Task.Delay(200);
        Shot("res-icons.png");
        var tab = (Win32ResTabViewModel)vm.ActiveTab!;
        tab.SelectedNode = tab.Types.Single(t => t.Name == "STRINGTABLE").Entries[0];
        await Task.Delay(200);
        Shot("res-strings.png");
        tab.SelectedNode = tab.Types.Single(t => t.Name == "VERSIONINFO").Entries[0];
        await Task.Delay(200);
        Shot("res-version.png");

        await vm.PreviewPathAsync(icnsPath);
        await Task.Delay(200);
        Shot("icns.png");

        await vm.PreviewPathAsync(godotPath);
        await Task.Delay(200);
        Shot("godot.png");
        window.Close();
    }

    [AvaloniaFact]
    public async Task Api_screens()
    {
        if (TestAppBuilder.ScreenshotDir is not { } dir) return;
        Directory.CreateDirectory(dir);

        var env = new TestEnvironment();
        using var _ = env;
        var root = env.CreateFolder("shop");
        var vm = await env.CreateViewModelAsync();
        await vm.OpenFolderAsync(root);
        await vm.ActiveProject.RunConfigLoading;
        vm.SidebarMode = SidebarMode.Api;
        var window = new MainWindow { DataContext = vm, Width = 1400, Height = 850 };
        window.Show();

        void Shot(string name)
        {
            Dispatcher.UIThread.RunJobs();
            window.CaptureRenderedFrame()?.Save(Path.Combine(dir, name));
        }

        env.Dialogs.OpenFileAnswer = env.CreateFile("spec.json", """
            { "openapi": "3.0.0", "info": { "title": "Shop API" },
              "components": { "securitySchemes": { "jwt": { "type": "http", "scheme": "bearer" } } },
              "security": [ { "jwt": [] } ],
              "paths": {
                "/products": { "get": { "tags": ["products"], "summary": "List products", "parameters": [ { "name": "page", "in": "query" } ] },
                               "post": { "tags": ["products"], "summary": "Create product",
                                         "requestBody": { "content": { "application/json": { "schema": { "type": "object",
                                           "properties": { "name": { "type": "string" }, "price": { "type": "number" } } } } } } } },
                "/products/{id}": { "delete": { "tags": ["products"], "summary": "Delete product" } },
                "/orders": { "get": { "tags": ["orders"], "summary": "List orders" } } } }
            """);
        env.Dialogs.TextAnswers.Enqueue("shop");
        await vm.ImportSwaggerFileCommand.ExecuteAsync(null);
        await vm.ActiveProject.RunConfigLoading;
        await Task.Delay(100);
        Shot("api-empty.png");
        var settingsCopy = vm.ActiveProject.Config!.Api!.Clone();
        settingsCopy.Environments[0].Variables.Single(v => v.Name == "shop").Value = "https://shop.local.test";
        await vm.SaveApiSettingsAsync(root, settingsCopy);
        await vm.ActiveProject.RunConfigLoading;

        env.Http.Handler = _ =>
        {
            var r = FakeHttp.Json("{\"id\":42,\"name\":\"Chair\",\"price\":49.9,\"tags\":[\"wood\",\"home\"]}", System.Net.HttpStatusCode.Created);
            r.Headers.Add("X-Request-Id", "abc-123");
            return r;
        };
        vm.ApiTree[0].IsExpanded = true;
        vm.OpenApiRequestCommand.Execute(vm.ApiTree[0].Children.First(c => c.Method == "POST"));
        var tab = (ApiRequestTabViewModel)vm.ActiveTab!;
        tab.Bearer = false;
        tab.SelectedSection = ApiRequestTabViewModel.SectionBody;
        await tab.SendCommand.ExecuteAsync(null);
        await Task.Delay(200);
        Shot("api-request.png");

        tab.SelectedSection = ApiRequestTabViewModel.SectionPreview;
        tab.SelectedResponseSection = 1;
        await tab.RefreshPreviewAsync();
        await Task.Delay(200);
        Shot("api-preview.png");

        await vm.OpenApiSettingsCommand.ExecuteAsync(null);
        var settings = (ApiSettingsTabViewModel)vm.ActiveTab!;
        settings.Environments[0].Variables.Add(new ApiVarRow { Name = "key", Value = "secret", Secret = true });
        settings.Environments[0].LoginUrl = "{{shop}}/login";
        await Task.Delay(200);
        Shot("api-settings.png");
        window.Close();
    }
}
