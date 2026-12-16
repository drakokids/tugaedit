using System.Text.Json;
using System.Text.Json.Nodes;

namespace TugaEdit.Core.Api;

/// <summary>Swagger 2.0 / OpenAPI 3 (JSON or YAML) → a Postman collection, with example bodies from the schemas.</summary>
public static class SwaggerImport
{
    private static readonly string[] Verbs = ["get", "post", "put", "patch", "delete", "head", "options"];

    /// <summary>
    /// The collection for a specification. The server becomes the variable {{<paramref name="serverVariable"/>}}
    /// (with the base path after it), so each environment says where the service is.
    /// </summary>
    public static JsonObject ToCollection(string text, string serverVariable)
    {
        var doc = Parse(text) as JsonObject;
        if (doc?["paths"] is not JsonObject paths) throw new InvalidDataException("not a Swagger/OpenAPI specification (no \"paths\")");
        var spec = new Spec(doc, doc.ContainsKey("openapi"));
        var host = "{{" + serverVariable + "}}" + spec.BasePath();
        var title = doc["info"] is JsonObject info && info["title"] is JsonValue tv && tv.TryGetValue<string>(out var t) && t.Length > 0
            ? t : serverVariable;
        var collection = PostmanCollections.NewDocument(title);
        var items = (JsonArray)collection["item"]!;
        var folders = new Dictionary<string, JsonArray>(StringComparer.Ordinal);

        void Add(string? tag, ApiRequest r)
        {
            var item = new JsonObject();
            PostmanCollections.ToItem(r, item);
            item["response"] = new JsonArray();
            if (string.IsNullOrEmpty(tag))
            {
                items.Add(item);
                return;
            }
            if (!folders.TryGetValue(tag, out var folder))
            {
                folder = new JsonArray();
                folders[tag] = folder;
                items.Add(new JsonObject { ["name"] = tag, ["item"] = folder });
            }
            folder.Add(item);
        }

        var schemes = spec.SecuritySchemes();
        var rootSecurity = doc["security"];
        foreach (var (path, opsNode) in paths)
        {
            if (opsNode is not JsonObject ops) continue;
            var pathParams = ops["parameters"];
            foreach (var verb in Verbs)
            {
                if (spec.Resolve(ops[verb]) is not JsonObject op) continue;
                var headers = new List<ApiKV> { new("Content-Type", "application/json") };
                var query = new List<ApiKV>();
                var body = "";
                var bearer = false;

                if ((op["security"] ?? rootSecurity) is JsonArray security && schemes is not null)
                {
                    foreach (var req in security.OfType<JsonObject>())
                    foreach (var (secName, _) in req)
                    {
                        if (spec.Resolve(schemes[secName]) is not JsonObject def) continue;
                        var type = S(def["type"]);
                        if (type == "http" && S(def["scheme"]).Equals("bearer", StringComparison.OrdinalIgnoreCase) || type == "oauth2")
                        {
                            bearer = true;
                        }
                        else if (type == "apiKey" && S(def["in"]) == "header" && S(def["name"]) is { Length: > 0 } hname
                                 && !headers.Any(h => h.Key.Equals(hname, StringComparison.OrdinalIgnoreCase)))
                        {
                            headers.Add(new ApiKV(hname, "{{" + hname + "}}", S(def["description"])));
                        }
                    }
                }

                void Params(JsonNode? list)
                {
                    if (list is not JsonArray arr) return;
                    foreach (var pNode in arr)
                    {
                        if (spec.Resolve(pNode) is not JsonObject p) continue;
                        var name = S(p["name"]);
                        switch (S(p["in"]))
                        {
                            case "query" when name.Length > 0 && query.All(q => q.Key != name):
                                query.Add(new ApiKV(name, "", S(p["description"]), p["required"] is JsonValue rv && rv.TryGetValue<bool>(out var req) && req));
                                break;
                            case "header" when name.Length > 0 && headers.All(h => !h.Key.Equals(name, StringComparison.OrdinalIgnoreCase)):
                                headers.Add(new ApiKV(name, "", S(p["description"]), p["required"] is JsonValue hv && hv.TryGetValue<bool>(out var hreq) && hreq));
                                break;
                            case "body" when body.Length == 0 && p["schema"] is { } schema:
                                body = spec.Example(schema, 0)?.ToJsonString(ApiText.Indented) ?? "";
                                break;
                        }
                    }
                }
                Params(op["parameters"]);
                Params(pathParams);

                if (spec.V3 && spec.Resolve(op["requestBody"]) is JsonObject rb && rb["content"] is JsonObject content && content.Count > 0)
                {
                    var media = content["application/json"] ?? content.First().Value;
                    if (media is JsonObject m && m["schema"] is { } schema)
                        body = spec.Example(schema, 0)?.ToJsonString(ApiText.Indented) ?? body;
                }

                var name = S(op["summary"]) is { Length: > 0 } summary ? summary
                    : S(op["operationId"]) is { Length: > 0 } opId ? opId
                    : verb.ToUpperInvariant() + " " + path;
                var tag = op["tags"] is JsonArray tags && tags.Count > 0 ? S(tags[0]) : null;
                // {id} in the path becomes {{id}}: a variable of the environment or typed in the URL
                var url = host + (path.StartsWith('/') ? path : "/" + path);
                url = System.Text.RegularExpressions.Regex.Replace(url, @"(?<!\{)\{([A-Za-z0-9_.\-]+)\}(?!\})", "{{$1}}");
                Add(tag, new ApiRequest
                {
                    Name = name, Method = verb.ToUpperInvariant(), Url = url, Headers = headers, Query = query,
                    Body = verb is "get" or "head" or "delete" or "options" && body.Length == 0 ? "" : body, Bearer = bearer,
                });
            }
        }
        return collection;
    }

    /// <summary>JSON or YAML text as a JSON tree.</summary>
    public static JsonNode? Parse(string text)
    {
        var t = text.TrimStart('﻿', ' ', '\t', '\r', '\n');
        if (t.StartsWith('{'))
        {
            try { return JsonNode.Parse(t); }
            catch (JsonException e) { throw new InvalidDataException(e.Message, e); }
        }
        try
        {
            var yaml = new YamlDotNet.Serialization.DeserializerBuilder().Build().Deserialize<object?>(new StringReader(t));
            return ToNode(yaml);
        }
        catch (YamlDotNet.Core.YamlException e)
        {
            throw new InvalidDataException(e.Message, e);
        }
    }

    private static JsonNode? ToNode(object? value) => value switch
    {
        null => null,
        IDictionary<object, object?> map => new JsonObject(map.Select(kv => KeyValuePair.Create(kv.Key.ToString() ?? "", ToNode(kv.Value)))),
        IList<object?> list => new JsonArray(list.Select(ToNode).ToArray()),
        string s => Scalar(s),
        _ => JsonValue.Create(value.ToString()),
    };

    /// <summary>YAML scalars come as strings: numbers and booleans become JSON numbers and booleans.</summary>
    private static JsonNode? Scalar(string s)
    {
        if (s is "true" or "True") return JsonValue.Create(true);
        if (s is "false" or "False") return JsonValue.Create(false);
        if (s is "null" or "~") return null;
        if (long.TryParse(s, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var l)) return JsonValue.Create(l);
        if (double.TryParse(s, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var d) && s.Contains('.'))
            return JsonValue.Create(d);
        return JsonValue.Create(s);
    }

    private static string S(JsonNode? n) => n is JsonValue v && v.TryGetValue<string>(out var s) ? s : "";

    private sealed record Spec(JsonObject Doc, bool V3)
    {
        public JsonNode? Resolve(JsonNode? v, int depth = 0)
        {
            if (depth > 8 || v is not JsonObject o || o["$ref"] is not JsonValue rv || !rv.TryGetValue<string>(out var reference)) return v;
            if (!reference.StartsWith("#/", StringComparison.Ordinal)) return null;
            JsonNode? cur = Doc;
            foreach (var raw in reference[2..].Split('/'))
            {
                var part = raw.Replace("~1", "/").Replace("~0", "~");
                cur = cur is JsonObject co ? co[part] : null;
                if (cur is null) return null;
            }
            return Resolve(cur, depth + 1);
        }

        public JsonNode? Example(JsonNode schemaIn, int depth)
        {
            if (depth > 6 || Resolve(schemaIn) is not JsonObject s) return null;
            if (s["example"] is { } ex) return ex.DeepClone();
            if (s["allOf"] is JsonArray all)
            {
                var merged = new JsonObject();
                foreach (var part in all)
                    if (part is not null && Example(part, depth + 1) is JsonObject e)
                        foreach (var (k, v) in e) merged[k] = v?.DeepClone();
                return merged;
            }
            if ((s["oneOf"] ?? s["anyOf"]) is JsonArray { Count: > 0 } one && one[0] is { } first) return Example(first, depth + 1);
            if (s["enum"] is JsonArray { Count: > 0 } en) return en[0]?.DeepClone();
            var type = S(s["type"]);
            if (type.Length == 0 && s.ContainsKey("properties")) type = "object";
            switch (type)
            {
                case "string":
                    return S(s["format"]) switch
                    {
                        "date" => "2026-01-31",
                        "date-time" => "2026-01-31T12:00:00Z",
                        "email" => "user@example.com",
                        "uuid" => "00000000-0000-0000-0000-000000000000",
                        _ => "string",
                    };
                case "integer" or "number":
                    return 0;
                case "boolean":
                    return false;
                case "array":
                    var arr = new JsonArray();
                    if (s["items"] is { } items && Example(items, depth + 1) is { } item) arr.Add(item);
                    return arr;
                case "object":
                    var o = new JsonObject();
                    if (s["properties"] is JsonObject props)
                        foreach (var (k, v) in props)
                            if (v is not null) o[k] = Example(v, depth + 1);
                    return o;
                default:
                    return null;
            }
        }

        public JsonObject? SecuritySchemes() =>
            V3 ? (Doc["components"] as JsonObject)?["securitySchemes"] as JsonObject : Doc["securityDefinitions"] as JsonObject;

        /// <summary>The path part of the first server (OpenAPI 3) or basePath (Swagger 2), without a trailing "/".</summary>
        public string BasePath()
        {
            var b = "";
            if (V3)
            {
                if (Doc["servers"] is JsonArray { Count: > 0 } servers && servers[0] is JsonObject first) b = S(first["url"]);
                var scheme = b.IndexOf("://", StringComparison.Ordinal);
                if (scheme >= 0)
                {
                    var slash = b.IndexOf('/', scheme + 3);
                    b = slash < 0 ? "" : b[slash..];
                }
            }
            else
            {
                b = S(Doc["basePath"]);
            }
            return b.TrimEnd('/');
        }
    }
}
