using System.Net;
using System.Text.Json.Nodes;
using TugaEdit.Core.Api;

namespace TugaEdit.App.Tests;

/// <summary>The API page's core: variables, URLs, Postman collections, Swagger import, sending.</summary>
public sealed class ApiCoreTests : IDisposable
{
    private readonly DirectoryInfo _dir = Directory.CreateTempSubdirectory("tugaedit-api");

    public void Dispose() => _dir.Delete(recursive: true);

    // ---- variables and URLs

    [Fact]
    public void Variables_are_replaced_and_unknown_ones_are_kept_and_reported()
    {
        var vars = new Dictionary<string, string> { ["host"] = "https://api.test", ["id"] = "7" };
        var missing = new List<string>();
        var text = ApiText.Substitute("{{host}}/users/{{ id }}?x={{nope}}&y={{nope}}", n => vars.GetValueOrDefault(n), missing);
        Assert.Equal("https://api.test/users/7?x={{nope}}&y={{nope}}", text);
        Assert.Equal(["nope"], missing);
        Assert.Equal(["a", "b"], ApiText.FindVariables("{{a}} {{b}} {{a}} {{"));
    }

    [Fact]
    public void Automatic_variables_exist_in_every_environment()
    {
        var now = new DateTimeOffset(2026, 3, 4, 5, 6, 7, TimeSpan.Zero);
        Assert.Equal("1772600767", ApiText.Automatic("unixTime", now));
        Assert.Equal("1772600767", ApiText.Automatic("$timestamp", now));
        Assert.Equal("2026-03-04T05:06:07Z", ApiText.Automatic("isoTime", now));
        Assert.True(Guid.TryParse(ApiText.Automatic("uuid", now), out _));
        Assert.Null(ApiText.Automatic("server", now));
    }

    [Fact]
    public void The_query_string_moves_to_parameters_and_comes_back_encoded()
    {
        var query = new List<ApiKV> { new("page", "1") };
        var url = ApiText.SplitQuery("https://h/x?page=2&q=a%20b&flag", query);
        Assert.Equal("https://h/x", url);
        Assert.Equal(["page=2", "q=a b", "flag="], query.Select(q => q.Key + "=" + q.Value));

        query.Add(new ApiKV("off", "1", enabled: false));
        Assert.Equal("https://h/x?page=2&q=a%20b&flag=", ApiText.BuildUrl(url, query));
        Assert.Equal("/api/v1/x", ApiText.DisplayPath("{{api}}/api/v1/x"));
        Assert.Equal("/v1", ApiText.DisplayPath("https://h:8080/v1"));
    }

    [Theory]
    [InlineData("{\"token\":\"abc\"}", "", "abc")]
    [InlineData("{\"data\":{\"access_token\":\"xyz\"}}", "", "xyz")]
    [InlineData("{\"result\":{\"jwt\":\"deep\"}}", "result.jwt", "deep")]
    [InlineData("\"quoted\"", "", "quoted")]
    [InlineData("plain-token\n", "", "plain-token")]
    public void The_token_is_found_in_the_login_answer(string body, string field, string expected) =>
        Assert.Equal(expected, ApiText.TokenFromLoginResponse(body, field));

    [Fact]
    public void A_jwt_gets_bearer_and_other_tokens_go_as_they_are()
    {
        Assert.Equal("Bearer eyJabc", ApiText.AuthorizationValue("eyJabc"));
        Assert.Equal("Bearer x", ApiText.AuthorizationValue("Bearer x"));
        Assert.Equal("opaque", ApiText.AuthorizationValue("\"opaque\""));
    }

    [Fact]
    public void The_login_body_escapes_user_and_password()
    {
        var body = ApiText.LoginBody(new ApiLogin(), "a\"b", "p\\w", _ => null);
        var json = JsonNode.Parse(body)!;
        Assert.Equal("a\"b", (string)json["email"]!);
        Assert.Equal("p\\w", (string)json["password"]!);
    }

    [Fact]
    public void Json_with_bare_variables_can_be_formatted()
    {
        var formatted = ApiText.FormatJson("{\"id\":{{id}},\"name\":\"{{name}}\"}", indent: true, out var error);
        Assert.Null(error);
        Assert.Equal("{\n  \"id\": {{id}},\n  \"name\": \"{{name}}\"\n}", formatted!.ReplaceLineEndings("\n"));
        Assert.Null(ApiText.FormatJson("{oops", true, out error));
        Assert.NotNull(error);
    }

    // ---- Postman

    private const string Collection = """
        {
          "info": { "name": "Shop", "schema": "https://schema.getpostman.com/json/collection/v2.1.0/collection.json" },
          "event": [ { "listen": "prerequest", "script": { "exec": ["console.log(1)"] } } ],
          "item": [
            { "name": "List", "request": { "method": "GET", "header": [],
                "url": { "raw": "{{api}}/items?page=1", "host": ["{{api}}"], "path": ["items"],
                         "query": [ { "key": "page", "value": "1" }, { "key": "size", "value": "9", "disabled": true } ] } } },
            { "name": "Admin", "item": [
              { "name": "Create", "request": { "method": "post", "auth": { "type": "bearer" },
                  "header": [ { "key": "X-Signature", "value": "" } ],
                  "body": { "mode": "raw", "raw": "{\"a\":1}" }, "url": "{{api}}/items" },
                "response": [ { "name": "example" } ] }
            ] }
          ]
        }
        """;

    private string WriteCollection(string name = "shop.postman_collection.json", string text = Collection)
    {
        var path = Path.Combine(_dir.FullName, name);
        File.WriteAllText(path, text);
        return path;
    }

    [Fact]
    public void A_collection_lists_requests_of_folders_with_their_paths()
    {
        var file = WriteCollection();
        var col = PostmanCollections.FromDocument(PostmanCollections.ParseDocument(File.ReadAllText(file))!, file);
        Assert.Equal("Shop", col.Name);
        Assert.Equal(2, col.Endpoints.Count);
        var list = col.Endpoints[0];
        Assert.Equal("{{api}}/items", list.Request.Url);
        Assert.Equal(["page", "size"], list.Request.Query.Select(q => q.Key));
        Assert.False(list.Request.Query[1].Enabled);
        var create = col.Endpoints[1];
        Assert.Equal("Admin", create.Folder);
        Assert.Equal([1, 0], create.ItemPath);
        Assert.Equal("POST", create.Request.Method);
        Assert.True(create.Request.Bearer);
        Assert.Equal("{\"a\":1}", create.Request.Body);
    }

    [Fact]
    public void Saving_a_request_keeps_scripts_examples_and_the_rest_of_the_file()
    {
        var file = WriteCollection();
        var col = PostmanCollections.LoadFolder(_dir.FullName).Single();
        var r = col.Endpoints[1].Request.Clone();
        r.Name = "Create item";
        r.Bearer = false;
        r.Query.Add(new ApiKV("dry", "true"));
        PostmanCollections.SaveRequest(file, col.Name, col.Endpoints[1].ItemPath, r);

        var doc = JsonNode.Parse(File.ReadAllText(file))!;
        Assert.NotNull(doc["event"]);
        var item = doc["item"]![1]!["item"]![0]!;
        Assert.Equal("Create item", (string)item["name"]!);
        Assert.Equal("example", (string)item["response"]![0]!["name"]!);
        Assert.Null(item["request"]!["auth"]);
        Assert.Equal("{{api}}/items?dry=true", (string)item["request"]!["url"]!["raw"]!);

        var again = PostmanCollections.LoadFolder(_dir.FullName).Single().Endpoints[1].Request;
        Assert.True(again.SameAs(r));
    }

    [Fact]
    public void New_requests_go_to_the_end_and_can_be_deleted()
    {
        var file = Path.Combine(_dir.FullName, "new.postman_collection.json");
        var path = PostmanCollections.SaveRequest(file, "New", [], new ApiRequest { Name = "A", Url = "https://x/a" });
        Assert.Equal([0], path);
        path = PostmanCollections.SaveRequest(file, "New", [], new ApiRequest { Name = "B", Url = "https://x/b" });
        Assert.Equal([1], path);
        PostmanCollections.DeleteRequest(file, [0]);
        var col = PostmanCollections.LoadFolder(_dir.FullName).Single();
        Assert.Equal("New", col.Name);
        Assert.Equal("B", Assert.Single(col.Endpoints).Request.Name);
        Assert.Throws<InvalidDataException>(() => PostmanCollections.DeleteRequest(file, [5]));
    }

    [Fact]
    public void Two_files_with_the_same_collection_keep_the_newest()
    {
        var old = WriteCollection("a.json");
        File.SetLastWriteTimeUtc(old, DateTime.UtcNow.AddDays(-1));
        WriteCollection("b.json", Collection.Replace("\"List\"", "\"List v2\""));
        File.WriteAllText(Path.Combine(_dir.FullName, "notes.json"), "{\"x\":1}");
        var warnings = new List<string>();
        var col = PostmanCollections.LoadFolder(_dir.FullName, warnings).Single();
        Assert.Equal("List v2", col.Endpoints[0].Request.Name);
        Assert.Equal(["a.json"], warnings);

        Assert.Equal(Path.Combine(_dir.FullName, "Shop.postman_collection.json"), PostmanCollections.NewCollectionFile(_dir.FullName, "Shop"));
        WriteCollection("Shop.postman_collection.json");
        Assert.Equal(Path.Combine(_dir.FullName, "Shop (2).postman_collection.json"), PostmanCollections.NewCollectionFile(_dir.FullName, "Shop"));
        Assert.Equal(Path.Combine(_dir.FullName, "a_b.postman_collection.json"), PostmanCollections.NewCollectionFile(_dir.FullName, "a/b"));
    }

    // ---- Swagger / OpenAPI

    [Fact]
    public void OpenApi_yaml_becomes_a_collection_with_examples_auth_and_folders()
    {
        const string yaml = """
            openapi: 3.0.1
            info:
              title: Pets
            servers:
              - url: https://pets.example.com/v2/
            components:
              securitySchemes:
                jwt: { type: http, scheme: bearer }
                key: { type: apiKey, in: header, name: X-Api-Key }
              schemas:
                Pet:
                  type: object
                  properties:
                    name: { type: string }
                    age: { type: integer }
                    tags: { type: array, items: { type: string } }
            security:
              - jwt: []
            paths:
              /pets/{id}:
                get:
                  tags: [pets]
                  summary: Get a pet
                  parameters:
                    - { name: id, in: path, required: true }
                    - { name: full, in: query }
                put:
                  tags: [pets]
                  operationId: updatePet
                  security:
                    - key: []
                  requestBody:
                    content:
                      application/json:
                        schema: { $ref: '#/components/schemas/Pet' }
            """;
        var doc = SwaggerImport.ToCollection(yaml, "pets");
        var col = PostmanCollections.FromDocument(doc, "pets.json");
        Assert.Equal("Pets", col.Name);
        var get = col.Endpoints.Single(e => e.Request.Method == "GET");
        Assert.Equal("pets", get.Folder);
        Assert.Equal("Get a pet", get.Request.Name);
        Assert.Equal("{{pets}}/v2/pets/{{id}}", get.Request.Url);
        Assert.Equal("full", Assert.Single(get.Request.Query).Key);
        Assert.True(get.Request.Bearer);
        var put = col.Endpoints.Single(e => e.Request.Method == "PUT");
        Assert.Equal("updatePet", put.Request.Name);
        Assert.False(put.Request.Bearer);
        Assert.Contains(put.Request.Headers, h => h.Key == "X-Api-Key" && h.Value == "{{X-Api-Key}}");
        var body = JsonNode.Parse(put.Request.Body)!;
        Assert.Equal("string", (string)body["name"]!);
        Assert.Equal(0, (int)body["age"]!);
    }

    [Fact]
    public void Swagger_2_json_uses_base_path_and_body_parameters()
    {
        const string json = """
            { "swagger": "2.0", "basePath": "/api", "info": { "title": "Old" },
              "paths": { "/login": { "post": { "summary": "Login",
                "parameters": [ { "in": "body", "name": "b", "schema": { "type": "object", "properties": { "email": { "type": "string", "format": "email" } } } } ] } } } }
            """;
        var col = PostmanCollections.FromDocument(SwaggerImport.ToCollection(json, "old"), "x.json");
        var login = Assert.Single(col.Endpoints).Request;
        Assert.Equal("{{old}}/api/login", login.Url);
        Assert.Equal("user@example.com", (string)JsonNode.Parse(login.Body)!["email"]!);
        Assert.Throws<InvalidDataException>(() => SwaggerImport.ToCollection("{\"a\":1}", "x"));
    }

    // ---- sending

    private static ApiEnvironment Env(params (string Name, string Value)[] vars) => new()
    {
        Name = "Local",
        Variables = vars.Select(v => new ApiVariable { Name = v.Name, Value = v.Value }).ToList(),
        Login = new ApiLogin { Url = "https://auth.test/login", User = "me@x.pt" },
    };

    private static Func<string, string?> Lookup(ApiEnvironment env) =>
        n => env.Variables.FirstOrDefault(v => v.Name == n)?.Value;

    [Fact]
    public void Prepare_applies_variables_and_says_what_the_token_needs()
    {
        var env = Env(("api", "https://api.test"));
        var r = new ApiRequest
        {
            Method = "post", Url = "{{api}}/items", Body = "{\"at\":\"{{when}}\"}", Bearer = true,
            Headers = [new("X-Signature", ""), new("X-Off", "1", enabled: false)],
            Query = [new("q", "{{api}}")],
        };
        var p = ApiSender.Prepare(r, env, Lookup(env), "X-Signature");
        Assert.Equal("POST", p.Method);
        Assert.Equal("https://api.test/items?q=https%3A%2F%2Fapi.test", p.Url);
        Assert.Equal(["Content-Type"], p.Headers.Select(h => h.Key));
        Assert.True(p.Sign);
        Assert.True(p.NeedsLogin);
        Assert.Equal(["when"], p.Unresolved);

        env.Variables.Add(new ApiVariable { Name = "token", Value = "fixed" });
        p = ApiSender.Prepare(r, env, Lookup(env), "X-Signature");
        Assert.False(p.NeedsLogin);
        Assert.Equal("fixed", p.PresetToken);
    }

    [Fact]
    public async Task Sending_logs_in_signs_and_renews_an_expired_token()
    {
        var http = new FakeHttp();
        var logins = 0;
        http.Handler = r =>
        {
            if (r.Url.EndsWith("/login")) return FakeHttp.Json($"{{\"token\":\"eyJ{++logins}\"}}");
            return r.Headers.GetValueOrDefault("Authorization") == "Bearer eyJ1"
                ? FakeHttp.Json("{\"items\":[1,2]}")
                : new HttpResponseMessage(HttpStatusCode.Unauthorized);
        };
        var sender = new ApiSender(_ => new HttpClient(http, false));
        var env = Env(("api", "https://api.test"));
        var r = new ApiRequest { Method = "POST", Url = "{{api}}/items", Body = "{\"a\":1}", Bearer = true, Headers = [new("X-Signature", "")] };
        var p = ApiSender.Prepare(r, env, Lookup(env), "X-Signature");
        var login = new ApiLoginTarget(env.Login.Url, "me", ApiText.LoginBody(env.Login, "me", "pw", _ => null), "");
        Task<ApiResult> Send() => sender.SendAsync(p, "k", login, "s3cret", "X-Signature", false, TimeSpan.FromSeconds(5), CancellationToken.None);

        // The kept token is refused (401): one login, the request again.
        sender.KeepToken("k", "eyJold");
        var result = await Send();
        Assert.Equal(200, result.Status);
        Assert.Equal(ApiTokenNote.Renewed, result.TokenNote);
        Assert.Equal(1, logins);
        Assert.Equal("eyJ1", sender.Token("k"));
        Assert.Equal("{\n  \"items\": [\n    1,\n    2\n  ]\n}", result.PrettyJson!.ReplaceLineEndings("\n"));
        var sent = http.Requests.Last();
        Assert.Equal(ApiSender.Sign("s3cret", "{\"a\":1}"), sent.Headers["X-Signature"]);
        Assert.Equal(64, sent.Headers["X-Signature"].Length);
        Assert.StartsWith("application/json", sent.Headers["Content-Type"]);
        Assert.Equal("{\"email\": \"me\", \"password\": \"pw\"}", http.Requests.First(x => x.Url.EndsWith("/login")).Body);

        // The kept token works: no login.
        result = await Send();
        Assert.Equal(ApiTokenNote.None, result.TokenNote);
        Assert.Equal(1, logins);

        // A fresh token that is refused is not renewed again (no loop).
        sender.ForgetToken("k");
        result = await Send();
        Assert.Equal(401, result.Status);
        Assert.Equal(ApiTokenNote.FromLogin, result.TokenNote);
        Assert.Equal(2, logins);
    }

    [Fact]
    public async Task A_failed_login_still_sends_and_says_why()
    {
        var http = new FakeHttp { Handler = r => r.Url.EndsWith("/login") ? new HttpResponseMessage(HttpStatusCode.Forbidden) : FakeHttp.Json("{}") };
        var sender = new ApiSender(_ => new HttpClient(http, false));
        var env = Env(("api", "https://api.test"));
        var p = ApiSender.Prepare(new ApiRequest { Url = "{{api}}/me", Bearer = true }, env, Lookup(env), "X-Signature");
        var result = await sender.SendAsync(p, "k", new ApiLoginTarget("https://auth.test/login", "me", "{}", ""), null, "X-Signature",
            false, TimeSpan.FromSeconds(5), CancellationToken.None);
        Assert.True(result.Ok);
        Assert.Equal(ApiTokenNote.Failed, result.TokenNote);
        Assert.Equal(ApiLoginProblem.Status, result.LoginError!.Problem);
        Assert.Equal(403, result.LoginError.Status);
        Assert.False(http.Requests.Last().Headers.ContainsKey("Authorization"));

        var missing = await Assert.ThrowsAsync<ApiLoginException>(() =>
            sender.LoginAsync(new ApiLoginTarget("", "me", "{}", ""), false, TimeSpan.FromSeconds(1), CancellationToken.None));
        Assert.Equal(ApiLoginProblem.MissingUrl, missing.Problem);
    }

    [Fact]
    public async Task Network_errors_and_cancellation_are_results_not_exceptions()
    {
        var http = new FakeHttp { Handler = _ => throw new HttpRequestException("connection refused") };
        var sender = new ApiSender(_ => new HttpClient(http, false));
        var p = ApiSender.Prepare(new ApiRequest { Url = "https://down.test/" }, Env(), _ => null, "X-Signature");
        var result = await sender.SendAsync(p, "k", null, null, "X-Signature", false, TimeSpan.FromSeconds(5), CancellationToken.None);
        Assert.False(result.Ok);
        Assert.Contains("connection refused", result.Error);

        using var cancel = new CancellationTokenSource();
        cancel.Cancel();
        result = await sender.SendAsync(p, "k", null, null, "X-Signature", false, TimeSpan.FromSeconds(5), cancel.Token);
        Assert.True(result.Cancelled);
    }
}
