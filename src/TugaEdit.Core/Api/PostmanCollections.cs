using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace TugaEdit.Core.Api;

/// <summary>
/// Reads and writes Postman collections (v2.0 / v2.1 JSON). Saving changes only what the editor knows about
/// (name, method, headers, raw body, URL, bearer auth): scripts, examples and the rest of the file are kept.
/// </summary>
public static class PostmanCollections
{
    public const string Schema = "https://schema.getpostman.com/json/collection/v2.1.0/collection.json";
    public const string FileSuffix = ".postman_collection.json";

    private static readonly JsonDocumentOptions ReadOptions = new() { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip };

    private static readonly JsonSerializerOptions WriteOptions = new()
    {
        WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private static string Str(JsonNode? n) => n switch
    {
        null => "",
        JsonValue v when v.TryGetValue<string>(out var s) => s,
        JsonValue v => v.ToJsonString(),
        _ => n.ToJsonString(),
    };

    private static List<ApiKV> KvList(JsonNode? arr)
    {
        var list = new List<ApiKV>();
        if (arr is not JsonArray a) return list;
        foreach (var h in a.OfType<JsonObject>())
        {
            var kv = new ApiKV(Str(h["key"]), Str(h["value"]), Str(h["description"] is JsonObject d ? d["content"] : h["description"]),
                !(h["disabled"] is JsonValue dv && dv.TryGetValue<bool>(out var dis) && dis));
            if (kv.Key.Length > 0 || kv.Value.Length > 0) list.Add(kv);
        }
        return list;
    }

    private static JsonArray KvJson(IEnumerable<ApiKV> list)
    {
        var arr = new JsonArray();
        foreach (var kv in list)
        {
            var o = new JsonObject { ["key"] = kv.Key, ["value"] = kv.Value, ["type"] = "text" };
            if (kv.Description.Length > 0) o["description"] = kv.Description;
            if (!kv.Enabled) o["disabled"] = true;
            arr.Add(o);
        }
        return arr;
    }

    /// <summary>The request of a collection item.</summary>
    public static ApiRequest FromItem(JsonObject item)
    {
        var r = new ApiRequest { Name = Str(item["name"]) };
        switch (item["request"])
        {
            case JsonValue v when v.TryGetValue<string>(out var url):
                r.Url = ApiText.SplitQuery(url, r.Query);
                return r;
            case JsonObject rq:
                r.Method = Str(rq["method"]).ToUpperInvariant() is { Length: > 0 } m ? m : "GET";
                r.Headers = KvList(rq["header"]);
                if (rq["body"] is JsonObject b)
                {
                    var mode = Str(b["mode"]) is { Length: > 0 } md ? md : "raw";
                    if (mode == "raw") r.Body = Str(b["raw"]);
                    else if (mode == "urlencoded")
                        r.Body = string.Join("&", KvList(b["urlencoded"]).Where(kv => kv.Enabled)
                            .Select(kv => ApiText.UrlEncode(kv.Key) + "=" + ApiText.UrlEncode(kv.Value)));
                    else if (mode == "graphql" && b["graphql"] is { } gql) r.Body = gql.ToJsonString(WriteOptions);
                }
                ReadUrl(rq["url"], r);
                r.Bearer = rq["auth"] is JsonObject auth && Str(auth["type"]) == "bearer";
                return r;
            default:
                return r;
        }
    }

    private static void ReadUrl(JsonNode? u, ApiRequest r)
    {
        if (u is JsonValue v && v.TryGetValue<string>(out var s))
        {
            r.Url = ApiText.SplitQuery(s, r.Query);
            return;
        }
        if (u is not JsonObject o) return;
        var raw = Str(o["raw"]);
        if (raw.Length == 0)
        {
            var sb = new StringBuilder();
            if (o["protocol"] is { } p) sb.Append(Str(p)).Append("://");
            if (o["host"] is JsonArray ha) sb.Append(string.Join(".", ha.Select(Str)));
            else if (o["host"] is { } h) sb.Append(Str(h));
            if (o["port"] is { } port) sb.Append(':').Append(Str(port));
            if (o["path"] is JsonArray pa) foreach (var part in pa) sb.Append('/').Append(Str(part is JsonObject po ? po["value"] : part));
            raw = sb.ToString();
        }
        if (o["query"] is JsonArray q)
        {
            r.Query = KvList(q);
            var qm = raw.IndexOf('?');
            r.Url = qm < 0 ? raw : raw[..qm];
        }
        else
        {
            r.Url = ApiText.SplitQuery(raw, r.Query);
        }
    }

    /// <summary>Writes the request into a collection item, keeping what the editor does not know about.</summary>
    public static void ToItem(ApiRequest r, JsonObject item)
    {
        item["name"] = r.Name;
        if (item["request"] is not JsonObject rq)
        {
            rq = new JsonObject();
            item["request"] = rq;
        }
        rq["method"] = r.Method;
        rq["header"] = KvJson(r.Headers);
        if (r.Body.Length == 0)
        {
            rq.Remove("body");
        }
        else
        {
            if (rq["body"] is not JsonObject b)
            {
                b = new JsonObject();
                rq["body"] = b;
            }
            var wasRaw = (Str(b["mode"]) is { Length: > 0 } m ? m : "raw") == "raw";
            b["mode"] = "raw";
            b["raw"] = r.Body;
            if (!wasRaw)
            {
                b.Remove("urlencoded");
                b.Remove("formdata");
                b.Remove("graphql");
            }
        }
        rq["url"] = UrlJson(r);

        var isBearer = rq["auth"] is JsonObject auth && Str(auth["type"]) == "bearer";
        if (r.Bearer && !isBearer)
            rq["auth"] = new JsonObject
            {
                ["type"] = "bearer",
                ["bearer"] = new JsonArray(new JsonObject { ["key"] = "token", ["value"] = "{{token}}", ["type"] = "string" }),
            };
        else if (!r.Bearer && isBearer)
            rq.Remove("auth");
    }

    /// <summary>The URL as Postman writes it: raw (with the enabled parameters) and its parts.</summary>
    private static JsonObject UrlJson(ApiRequest r)
    {
        var u = new JsonObject();
        var qs = string.Join("&", r.Query.Where(p => p.Enabled && p.Key.Length > 0).Select(p => p.Key + "=" + p.Value));
        u["raw"] = qs.Length == 0 ? r.Url : r.Url + (r.Url.Contains('?') ? "&" : "?") + qs;
        var rest = r.Url;
        var scheme = rest.IndexOf("://", StringComparison.Ordinal);
        if (scheme >= 0)
        {
            u["protocol"] = rest[..scheme];
            rest = rest[(scheme + 3)..];
        }
        var hostEnd = 0; // the server may be a variable ({{api}}) whose value has a "/"
        if (rest.StartsWith("{{", StringComparison.Ordinal) && rest.IndexOf("}}", StringComparison.Ordinal) is var close and >= 0)
            hostEnd = close + 2;
        var slash = rest.IndexOf('/', Math.Min(hostEnd, rest.Length));
        var hostPort = slash < 0 ? rest : rest[..slash];
        var path = slash < 0 ? "" : rest[(slash + 1)..];
        var colon = hostPort.LastIndexOf(':');
        if (colon >= 0 && !hostPort.Contains("}}"))
        {
            u["port"] = hostPort[(colon + 1)..];
            hostPort = hostPort[..colon];
        }
        if (hostPort.Length > 0)
            u["host"] = hostPort.Contains("{{")
                ? new JsonArray(hostPort)
                : new JsonArray(hostPort.Split('.').Select(p => (JsonNode)p).ToArray());
        if (path.Length > 0) u["path"] = new JsonArray(path.Split('/').Select(p => (JsonNode)p).ToArray());
        if (r.Query.Count > 0) u["query"] = KvJson(r.Query);
        return u;
    }

    private static void Collect(JsonNode? items, List<int> path, string folder, List<ApiEndpoint> output)
    {
        if (items is not JsonArray arr) return;
        for (var i = 0; i < arr.Count; i++)
        {
            if (arr[i] is not JsonObject it) continue;
            path.Add(i);
            if (it["item"] is JsonArray)
            {
                var name = Str(it["name"]) is { Length: > 0 } n ? n : "…";
                Collect(it["item"], path, folder.Length == 0 ? name : folder + " / " + name, output);
            }
            else if (it.ContainsKey("request"))
            {
                output.Add(new ApiEndpoint { Request = FromItem(it), ItemPath = path.ToArray(), Folder = folder });
            }
            path.RemoveAt(path.Count - 1);
        }
    }

    /// <summary>A parsed collection document; null when the text is not a collection.</summary>
    public static JsonObject? ParseDocument(string text)
    {
        try
        {
            return JsonNode.Parse(text, documentOptions: ReadOptions) is JsonObject o && o["item"] is JsonArray ? o : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public static ApiCollection FromDocument(JsonObject doc, string file)
    {
        var name = doc["info"] is JsonObject info ? Str(info["name"]) : "";
        if (name.Length == 0) name = CollectionNameFromFile(file);
        var endpoints = new List<ApiEndpoint>();
        Collect(doc["item"], [], "", endpoints);
        return new ApiCollection { Name = name, File = file, Endpoints = endpoints };
    }

    private static string CollectionNameFromFile(string file)
    {
        var name = Path.GetFileName(file);
        if (name.EndsWith(FileSuffix, StringComparison.OrdinalIgnoreCase)) return name[..^FileSuffix.Length];
        return Path.GetFileNameWithoutExtension(name);
    }

    /// <summary>
    /// Every collection (*.json with an "item" array) in a folder, sorted by name. When two files have the same
    /// collection name the most recent wins; <paramref name="warnings"/> gets the file name of what was skipped.
    /// </summary>
    public static List<ApiCollection> LoadFolder(string folder, List<string>? warnings = null)
    {
        if (!Directory.Exists(folder)) return [];
        var byName = new Dictionary<string, (ApiCollection Col, DateTime Time)>(StringComparer.Ordinal);
        foreach (var file in Directory.EnumerateFiles(folder, "*.json").Order(StringComparer.Ordinal))
        {
            var fileName = Path.GetFileName(file);
            if (fileName.StartsWith('.')) continue;
            JsonObject? doc;
            try
            {
                doc = ParseDocument(File.ReadAllText(file));
            }
            catch (IOException e)
            {
                warnings?.Add(fileName + ": " + e.Message);
                continue;
            }
            if (doc is null) continue; // not a collection (or invalid JSON)
            var col = FromDocument(doc, file);
            var time = File.GetLastWriteTimeUtc(file);
            if (byName.TryGetValue(col.Name, out var found))
            {
                var newer = time > found.Time;
                warnings?.Add(Path.GetFileName(newer ? found.Col.File : file));
                if (newer) byName[col.Name] = (col, time);
            }
            else
            {
                byName[col.Name] = (col, time);
            }
        }
        return byName.Values.Select(v => v.Col).OrderBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    public static JsonObject NewDocument(string name) => new()
    {
        ["info"] = new JsonObject { ["name"] = name, ["schema"] = Schema },
        ["item"] = new JsonArray(),
    };

    private static JsonObject? ItemAt(JsonObject root, IReadOnlyList<int> path)
    {
        JsonObject? cur = root;
        foreach (var idx in path)
        {
            if (cur?["item"] is not JsonArray arr || idx < 0 || idx >= arr.Count) return null;
            cur = arr[idx] as JsonObject;
        }
        return cur;
    }

    private static JsonObject LoadForWrite(string file)
    {
        var text = File.ReadAllText(file);
        return ParseDocument(text) ?? throw new InvalidDataException("not a Postman collection");
    }

    /// <summary>
    /// Saves a request: replaces the item at <paramref name="itemPath"/>, or (empty path) adds it at the end,
    /// creating the file when it does not exist. Returns the item's path.
    /// </summary>
    public static IReadOnlyList<int> SaveRequest(string file, string collectionName, IReadOnlyList<int> itemPath, ApiRequest r)
    {
        var doc = File.Exists(file) ? LoadForWrite(file) : NewDocument(collectionName);
        IReadOnlyList<int> newPath;
        if (itemPath.Count == 0)
        {
            var item = new JsonObject();
            ToItem(r, item);
            item["response"] = new JsonArray();
            var items = (JsonArray)doc["item"]!;
            items.Add(item);
            newPath = [items.Count - 1];
        }
        else
        {
            if (ItemAt(doc, itemPath) is not { } item || !item.ContainsKey("request"))
                throw new InvalidDataException("the request is no longer in the file");
            ToItem(r, item);
            newPath = itemPath;
        }
        WriteDocument(file, doc);
        return newPath;
    }

    public static void DeleteRequest(string file, IReadOnlyList<int> itemPath)
    {
        if (itemPath.Count == 0) throw new ArgumentException("empty path", nameof(itemPath));
        var doc = LoadForWrite(file);
        var parent = ItemAt(doc, itemPath.Take(itemPath.Count - 1).ToList());
        var idx = itemPath[^1];
        if (parent?["item"] is not JsonArray arr || idx < 0 || idx >= arr.Count)
            throw new InvalidDataException("the request is no longer in the file");
        arr.RemoveAt(idx);
        WriteDocument(file, doc);
    }

    /// <summary>Writes through a temporary file, so a failed write never leaves half a collection.</summary>
    public static void WriteDocument(string file, JsonObject doc)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(file))!);
        var tmp = file + ".tugaedit-tmp";
        File.WriteAllText(tmp, doc.ToJsonString(WriteOptions) + "\n");
        File.Move(tmp, file, overwrite: true);
    }

    /// <summary>A free file name for a new collection ("Name.postman_collection.json", "Name (2)…").</summary>
    public static string NewCollectionFile(string folder, string name)
    {
        var invalid = Path.GetInvalidFileNameChars().Concat("/\\:*?\"<>|").ToHashSet();
        var safe = new string(name.Select(c => c < 32 || invalid.Contains(c) ? '_' : c).ToArray()).Trim();
        if (safe.Length == 0 || safe[0] == '.') safe = "collection" + safe;
        for (var i = 1; i < 1000; i++)
        {
            var candidate = Path.Combine(folder, safe + (i == 1 ? "" : $" ({i})") + FileSuffix);
            if (!File.Exists(candidate)) return candidate;
        }
        return Path.Combine(folder, safe + "-" + DateTimeOffset.UtcNow.ToUnixTimeSeconds() + FileSuffix);
    }

    /// <summary>The key of a request's personal values: collection + method + URL (stays when it is renamed).</summary>
    public static string SavedValuesKey(string collection, ApiRequest r) => collection + "|" + r.Method + " " + r.Url;
}
