using System.Net;
using Avalonia.Headless.XUnit;
using TugaEdit.App.ViewModels;
using TugaEdit.Core.Api;
using TugaEdit.Core.Projects;
using TugaEdit.Data;

namespace TugaEdit.App.Tests;

/// <summary>The API page in the app: environments, request tabs, sending, saving, personal values, import.</summary>
public sealed class ApiAppTests
{
    private static async Task<(TestEnvironment Env, string Root, MainWindowViewModel Vm)> OpenAsync()
    {
        var env = new TestEnvironment();
        var root = env.CreateFolder("shop");
        var vm = await env.CreateViewModelAsync();
        await vm.OpenFolderAsync(root);
        await vm.ActiveProject.RunConfigLoading;
        vm.SidebarMode = SidebarMode.Api;
        return (env, root, vm);
    }

    private static async Task<ApiRequestTabViewModel> NewRequestAsync(MainWindowViewModel vm)
    {
        await vm.NewApiRequestCommand.ExecuteAsync(null);
        await vm.ActiveProject.RunConfigLoading;
        return Assert.IsType<ApiRequestTabViewModel>(vm.ActiveTab);
    }

    /// <summary>Changes the "api" section as the settings tab would.</summary>
    private static async Task EditSettingsAsync(MainWindowViewModel vm, string root, Action<ApiSettings> change)
    {
        var settings = vm.ActiveProject.Config!.Api!.Clone();
        change(settings);
        await vm.SaveApiSettingsAsync(root, settings);
        await vm.ActiveProject.RunConfigLoading;
    }

    [AvaloniaFact]
    public async Task A_new_request_creates_three_environments_and_sends_with_their_variables()
    {
        var (env, root, vm) = await OpenAsync();
        using var _ = env;
        Assert.True(vm.IsApiMode);
        Assert.True(vm.ShowApiEmpty);

        var tab = await NewRequestAsync(vm);
        var config = ProjectConfig.Load(root)!;
        Assert.Equal(3, config.Api!.Environments.Count);
        Assert.True(config.Api.Environments[2].Protected);
        Assert.Equal(config.Api.Environments.Select(e => e.Name), vm.ApiEnvironmentNames);
        Assert.Equal(config.Api.Environments[0].Name, vm.SelectedApiEnvironment);

        await EditSettingsAsync(vm, root, s => s.Environments[0].Variables.Add(new ApiVariable { Name = "api", Value = "https://local.test" }));
        env.Http.Handler = _ => FakeHttp.Json("{\"name\":\"Ana\",\"id\":3}");
        tab.Url = "{{api}}/users?id=3";
        await tab.SendCommand.ExecuteAsync(null);

        Assert.Equal("https://local.test/users?id=3", env.Http.Requests.Single().Url);
        Assert.Equal("id", Assert.Single(tab.Query).Key); // the query string moved to the parameters
        Assert.Equal("{{api}}/users", tab.Url);
        Assert.True(tab.HasResponse);
        Assert.Equal("200 OK", tab.StatusText);
        Assert.Contains("\"name\": \"Ana\"", tab.ResponseText);
        Assert.Contains("https://local.test/users?id=3", tab.SentText);
    }

    [AvaloniaFact]
    public async Task A_protected_environment_asks_before_changing_data()
    {
        var (env, root, vm) = await OpenAsync();
        using var _ = env;
        var tab = await NewRequestAsync(vm);
        var production = vm.ApiEnvironmentNames[2];
        vm.SelectedApiEnvironment = production;
        Assert.Equal(production, tab.Environment);
        Assert.True(tab.IsProtectedEnvironment);

        tab.Method = "DELETE";
        tab.Url = "https://prod.test/items/1";
        env.Dialogs.ConfirmAnswer = false;
        await tab.SendCommand.ExecuteAsync(null);
        Assert.Single(env.Dialogs.Confirmations);
        Assert.Empty(env.Http.Requests);

        env.Dialogs.ConfirmAnswer = true;
        await tab.SendCommand.ExecuteAsync(null);
        Assert.Single(env.Http.Requests);

        tab.Method = "GET"; // reading needs no confirmation
        await tab.SendCommand.ExecuteAsync(null);
        Assert.Equal(2, env.Dialogs.Confirmations.Count);
        Assert.Equal(2, env.Http.Requests.Count);
    }

    [AvaloniaFact]
    public async Task Saving_puts_the_request_in_a_collection_shown_on_the_page()
    {
        var (env, root, vm) = await OpenAsync();
        using var _ = env;
        var tab = await NewRequestAsync(vm);
        tab.Url = "https://x.test/items";
        Assert.True(tab.IsDirty);

        // A new request asks where (the panel), with a new collection named after the project.
        Assert.False(await tab.SaveAsync());
        Assert.True(tab.IsSavePanelOpen);
        Assert.True(tab.IsNewCollectionTarget);
        Assert.Equal("shop", tab.NewCollectionName);
        tab.SaveName = "List items";
        await tab.ConfirmSaveCommand.ExecuteAsync(null);

        Assert.False(tab.IsSavePanelOpen);
        Assert.False(tab.IsDirty);
        Assert.Equal("List items", tab.Title);
        var file = Path.Combine(root, ".tugaedit", "api", "shop.postman_collection.json");
        Assert.Equal(file, tab.CollectionFile);
        var collection = Assert.Single(vm.ApiTree);
        Assert.Equal("List items", Assert.Single(collection.Children).Name);

        // Editing and File > Save update the same item.
        tab.Method = "POST";
        Assert.True(tab.IsDirty);
        await vm.SaveCommand.ExecuteAsync(null);
        Assert.False(tab.IsDirty);
        var saved = Assert.Single(PostmanCollections.LoadFolder(Path.GetDirectoryName(file)!).Single().Endpoints);
        Assert.Equal("POST", saved.Request.Method);

        // Opening from the page goes to the open tab; after closing, it opens a new one.
        vm.OpenApiRequestCommand.Execute(vm.ApiTree[0].Children[0]);
        Assert.Same(tab, vm.ActiveTab);
        await vm.CloseTabCommand.ExecuteAsync(tab);
        vm.OpenApiRequestCommand.Execute(vm.ApiTree[0].Children[0]);
        var reopened = Assert.IsType<ApiRequestTabViewModel>(vm.ActiveTab);
        Assert.Equal("POST", reopened.Method);
        Assert.False(reopened.IsDirty);

        // The filter; then deleting the request.
        vm.ApiFilter = "nothing";
        Assert.Empty(vm.ApiTree);
        vm.ApiFilter = "list";
        Assert.Single(vm.ApiTree);
        env.Dialogs.ConfirmAnswer = true;
        await reopened.DeleteCommand.ExecuteAsync(null);
        Assert.True(reopened.IsNew);
        Assert.Empty(PostmanCollections.LoadFolder(Path.GetDirectoryName(file)!).Single().Endpoints);
    }

    [AvaloniaFact]
    public async Task Closing_a_changed_request_asks_to_save()
    {
        var (env, root, vm) = await OpenAsync();
        using var _ = env;
        var tab = await NewRequestAsync(vm);
        tab.Url = "https://x.test/";
        env.Dialogs.Answer = TugaEdit.App.Services.SaveChoice.Save;
        await vm.CloseTabCommand.ExecuteAsync(tab);
        Assert.Equal(1, env.Dialogs.Asked);
        Assert.Contains(tab, vm.Tabs); // a new request needs the save panel first
        Assert.True(tab.IsSavePanelOpen);
    }

    [AvaloniaFact]
    public async Task Secrets_stay_out_of_project_json_and_follow_a_renamed_environment()
    {
        var (env, root, vm) = await OpenAsync();
        using var _ = env;
        await NewRequestAsync(vm);
        await vm.OpenApiSettingsCommand.ExecuteAsync(null);
        var settings = Assert.IsType<ApiSettingsTabViewModel>(vm.ActiveTab);
        Assert.False(settings.IsDirty);

        var local = settings.Environments[0];
        local.Variables.Add(new ApiVarRow { Name = "api", Value = "https://local.test" });
        local.Variables.Add(new ApiVarRow { Name = "key", Value = "k-123", Secret = true });
        local.LoginUrl = "{{api}}/login";
        local.LoginUser = "me@x.pt";
        local.LoginPassword = "pa55";
        local.HmacSecret = "h-sec";
        local.Name = "Dev";
        Assert.True(settings.IsDirty);
        Assert.True(await settings.SaveAsync());
        await vm.ActiveProject.RunConfigLoading;
        Assert.False(settings.IsDirty);

        var json = File.ReadAllText(ProjectConfig.PathFor(root));
        Assert.DoesNotContain("k-123", json);
        Assert.DoesNotContain("pa55", json);
        Assert.DoesNotContain("h-sec", json);
        Assert.Equal("Dev", vm.SelectedApiEnvironment);

        var store = new ApiStore(new SqliteDatabase(Path.Combine(env.Dir.FullName, "test.db")));
        Assert.Equal("k-123", await store.GetSecretAsync(root, "Dev", "var:key"));
        Assert.Equal("pa55", await store.GetSecretAsync(root, "Dev", "login"));

        // Rename again: the secrets move; a variable that stops being secret drops its stored value.
        settings.Environments[0].Name = "Local";
        settings.Environments[0].Variables[1].Secret = false;
        Assert.True(await settings.SaveAsync());
        Assert.Null(await store.GetSecretAsync(root, "Dev", "login"));
        Assert.Equal("pa55", await store.GetSecretAsync(root, "Local", "login"));
        Assert.Null(await store.GetSecretAsync(root, "Local", "var:key"));
        Assert.Contains("k-123", File.ReadAllText(ProjectConfig.PathFor(root)));

        // Two environments with one name are refused.
        settings.Environments[1].Name = "Local";
        Assert.False(await settings.SaveAsync());
        Assert.NotNull(settings.Message);
    }

    [AvaloniaFact]
    public async Task Requests_with_a_token_log_in_with_the_stored_password_and_sign_with_hmac()
    {
        var (env, root, vm) = await OpenAsync();
        using var _ = env;
        var tab = await NewRequestAsync(vm);
        await vm.OpenApiSettingsCommand.ExecuteAsync(null);
        var settings = (ApiSettingsTabViewModel)vm.ActiveTab!;
        var local = settings.Environments[0];
        local.Variables.Add(new ApiVarRow { Name = "api", Value = "https://local.test" });
        local.LoginUrl = "{{api}}/auth";
        local.LoginUser = "me@x.pt";
        local.LoginPassword = "pa55";
        local.LoginBody = "{\"login\":\"{{user}}\",\"pass\":\"{{password}}\"}";
        local.TokenField = "data.jwt";
        local.HmacSecret = "h-sec";
        await settings.SaveAsync();
        await vm.ActiveProject.RunConfigLoading;

        env.Http.Handler = r => r.Url.EndsWith("/auth")
            ? FakeHttp.Json("{\"data\":{\"jwt\":\"eyJtoken\"}}")
            : FakeHttp.Json("{\"ok\":true}");
        vm.ActiveTab = tab;
        tab.Method = "POST";
        tab.Url = "{{api}}/orders";
        tab.Body = "{\"n\":1}";
        tab.Bearer = true;
        tab.Headers.Add(new ApiKvRow { Key = "X-Signature" });
        await tab.SendCommand.ExecuteAsync(null);

        Assert.Equal("{\"login\":\"me@x.pt\",\"pass\":\"pa55\"}", env.Http.Requests[0].Body);
        var order = env.Http.Requests[1];
        Assert.Equal("Bearer eyJtoken", order.Headers["Authorization"]);
        Assert.Equal(ApiSender.Sign("h-sec", "{\"n\":1}"), order.Headers["X-Signature"]);
        Assert.True(tab.HasToken);
        Assert.NotNull(tab.Note);
        Assert.DoesNotContain("eyJtoken", tab.SentText); // hidden until asked
        tab.ShowSecrets = true;
        Assert.Contains("eyJtoken", tab.SentText);

        tab.ForgetTokenCommand.Execute(null);
        Assert.False(tab.HasToken);
    }

    [AvaloniaFact]
    public async Task Personal_values_are_kept_per_environment()
    {
        var (env, root, vm) = await OpenAsync();
        using var _ = env;
        var tab = await NewRequestAsync(vm);
        tab.Url = "https://x.test/search";
        tab.Body = "{\"q\":\"shared\"}";
        await tab.SaveAsync();
        await tab.ConfirmSaveCommand.ExecuteAsync(null);
        Assert.True(tab.CanSavePersonalValues);

        tab.Body = "{\"q\":\"mine\"}";
        Assert.True(tab.IsDirty);
        await tab.SavePersonalValuesCommand.ExecuteAsync(null);
        Assert.False(tab.IsDirty);
        Assert.True(tab.UsesPersonalValues);
        Assert.Contains("shared", File.ReadAllText(tab.CollectionFile!)); // the collection is untouched

        // Reopened: the values come back; another environment has none.
        await vm.CloseTabCommand.ExecuteAsync(tab);
        vm.OpenApiRequestCommand.Execute(vm.ApiTree[0].Children[0]);
        var again = (ApiRequestTabViewModel)vm.ActiveTab!;
        await again.Loading;
        Assert.True(again.UsesPersonalValues);
        Assert.Equal("{\"q\":\"mine\"}", again.Body);
        Assert.False(again.IsDirty);

        vm.SelectedApiEnvironment = vm.ApiEnvironmentNames[1];
        await again.Loading;
        Assert.False(again.UsesPersonalValues);
        Assert.Equal("{\"q\":\"shared\"}", again.Body);

        vm.SelectedApiEnvironment = vm.ApiEnvironmentNames[0];
        await again.Loading;
        Assert.Equal("{\"q\":\"mine\"}", again.Body);
        await again.ClearPersonalValuesCommand.ExecuteAsync(null);
        Assert.False(again.UsesPersonalValues);
        Assert.Equal("{\"q\":\"shared\"}", again.Body);
    }

    [AvaloniaFact]
    public async Task A_swagger_file_becomes_a_collection_and_its_server_a_variable()
    {
        var (env, root, vm) = await OpenAsync();
        using var _ = env;
        var spec = env.CreateFile("spec.json", """
            { "openapi": "3.0.0", "info": { "title": "Billing" },
              "paths": { "/invoices": { "get": { "summary": "List invoices" } } } }
            """);
        env.Dialogs.OpenFileAnswer = spec;
        env.Dialogs.TextAnswers.Enqueue("{{billing}}");
        await vm.ImportSwaggerFileCommand.ExecuteAsync(null);
        await vm.ActiveProject.RunConfigLoading;

        var collection = Assert.Single(vm.ApiTree);
        Assert.Equal("Billing", collection.Name);
        Assert.Equal("{{billing}}/invoices", collection.Children.Single().Endpoint!.Request.Url);
        Assert.All(vm.ActiveProject.Config!.Api!.Environments, e => Assert.Contains(e.Variables, v => v.Name == "billing"));
    }

    [AvaloniaFact]
    public async Task A_swagger_url_also_gives_the_server_to_the_active_environment()
    {
        var (env, root, vm) = await OpenAsync();
        using var _ = env;
        env.Http.Handler = r => FakeHttp.Json("""{ "swagger": "2.0", "paths": { "/ping": { "get": {} } } }""");
        env.Dialogs.TextAnswers.Enqueue("https://svc.test:8443/docs/swagger.json");
        env.Dialogs.TextAnswers.Enqueue("svc");
        await vm.ImportSwaggerUrlCommand.ExecuteAsync(null);
        await vm.ActiveProject.RunConfigLoading;

        var envs = vm.ActiveProject.Config!.Api!.Environments;
        Assert.Equal("https://svc.test:8443", envs[0].Variables.Single(v => v.Name == "svc").Value);
        Assert.Equal("", envs[1].Variables.Single(v => v.Name == "svc").Value);
        Assert.Equal("GET /ping", vm.ApiTree.Single().Children.Single().Name);
    }

    [AvaloniaFact]
    public async Task Network_errors_show_in_the_tab()
    {
        var (env, root, vm) = await OpenAsync();
        using var _ = env;
        var tab = await NewRequestAsync(vm);
        env.Http.Handler = _ => throw new HttpRequestException("no route to host");
        tab.Url = "https://down.test/";
        await tab.SendCommand.ExecuteAsync(null);
        Assert.True(tab.HasNoResponse);
        Assert.Contains("no route to host", tab.ErrorText);

        env.Http.Handler = _ => new HttpResponseMessage(HttpStatusCode.NotFound);
        await tab.SendCommand.ExecuteAsync(null);
        Assert.Equal("404 Not Found", tab.StatusText);

        tab.Url = "{{missing}}/x";
        await tab.SendCommand.ExecuteAsync(null);
        Assert.True(tab.MessageIsError);
        Assert.Contains("{{missing}}", tab.Message);
        Assert.Equal(2, env.Http.Requests.Count);
    }
}
