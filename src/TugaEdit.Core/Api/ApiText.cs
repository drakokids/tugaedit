using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace TugaEdit.Core.Api;

/// <summary>Variables ({{name}}), URLs and query strings, tokens.</summary>
public static class ApiText
{
    // ---- variables

    /// <summary>
    /// Replaces every {{name}} that <paramref name="lookup"/> knows; the others stay as they are and are added
    /// to <paramref name="unresolved"/> (once each).
    /// </summary>
    public static string Substitute(string text, Func<string, string?> lookup, ICollection<string>? unresolved = null)
    {
        if (string.IsNullOrEmpty(text) || !text.Contains("{{")) return text;
        var sb = new StringBuilder(text.Length);
        var i = 0;
        while (i < text.Length)
        {
            var open = text.IndexOf("{{", i, StringComparison.Ordinal);
            if (open < 0) break;
            var close = text.IndexOf("}}", open + 2, StringComparison.Ordinal);
            if (close < 0) break;
            sb.Append(text, i, open - i);
            var name = text[(open + 2)..close].Trim();
            var value = name.Length == 0 ? null : lookup(name);
            if (value is null)
            {
                sb.Append(text, open, close + 2 - open);
                if (name.Length > 0 && unresolved is not null && !unresolved.Contains(name)) unresolved.Add(name);
            }
            else
            {
                sb.Append(value);
            }
            i = close + 2;
        }
        sb.Append(text, i, text.Length - i);
        return sb.ToString();
    }

    /// <summary>The names of the {{variables}} in a text, in order, without repeats.</summary>
    public static List<string> FindVariables(string text)
    {
        var names = new List<string>();
        Substitute(text, _ => null, names);
        return names;
    }

    /// <summary>Variables that always exist: unixTime, unixTimeMs, isoTime, date, uuid (also unix_time…, and with a $ in front as in Postman).</summary>
    public static string? Automatic(string name, DateTimeOffset now) => name.TrimStart('$') switch
    {
        "unix_time" or "unixTime" or "timestamp" => now.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture),
        "unix_time_ms" or "unixTimeMs" => now.ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture),
        "iso_time" or "isoTime" or "isoTimestamp" => now.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture),
        "date" => now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        "uuid" or "guid" or "randomUUID" => Guid.NewGuid().ToString(),
        _ => null,
    };

    // ---- URLs

    /// <summary>Percent-encoding of a query key or value (unreserved characters kept; {{ }} kept for variables).</summary>
    public static string UrlEncode(string text) => Uri.EscapeDataString(text);

    public static string UrlDecode(string text)
    {
        try { return Uri.UnescapeDataString(text.Replace('+', ' ')); }
        catch (UriFormatException) { return text; }
    }

    /// <summary>The URL with the enabled parameters (that have a key) appended.</summary>
    public static string BuildUrl(string url, IEnumerable<ApiKV> query)
    {
        var parts = query.Where(q => q.Enabled && q.Key.Length > 0)
            .Select(q => UrlEncode(q.Key) + "=" + UrlEncode(q.Value)).ToList();
        if (parts.Count == 0) return url;
        return url + (url.Contains('?') ? "&" : "?") + string.Join("&", parts);
    }

    /// <summary>Moves "?a=1&amp;b=2" from the URL to <paramref name="query"/> (an existing key gets the new value).</summary>
    public static string SplitQuery(string url, List<ApiKV> query)
    {
        var qm = url.IndexOf('?');
        if (qm < 0) return url;
        var qs = url[(qm + 1)..];
        var hash = qs.IndexOf('#');
        if (hash >= 0) qs = qs[..hash];
        foreach (var part in qs.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var eq = part.IndexOf('=');
            var key = UrlDecode(eq < 0 ? part : part[..eq]);
            var value = eq < 0 ? "" : UrlDecode(part[(eq + 1)..]);
            if (query.FirstOrDefault(q => q.Key == key) is { } existing)
            {
                existing.Value = value;
                existing.Enabled = true;
            }
            else
            {
                query.Add(new ApiKV(key, value));
            }
        }
        return url[..qm];
    }

    /// <summary>The path of a URL ("/api/v1/x"), for lists; the server may be a variable ({{api}}/x).</summary>
    public static string DisplayPath(string url)
    {
        var hostStart = url.IndexOf("://", StringComparison.Ordinal) is var s and >= 0 ? s + 3 : 0;
        var pos = hostStart;
        if (string.CompareOrdinal(url, hostStart, "{{", 0, 2) == 0)
        {
            var close = url.IndexOf("}}", hostStart, StringComparison.Ordinal);
            if (close >= 0) pos = close + 2;
        }
        var slash = url.IndexOf('/', Math.Min(pos, url.Length));
        return slash < 0 ? url : url[slash..];
    }

    // ---- tokens

    private static readonly string[] TokenFields = ["token", "access_token", "accessToken", "auth_token", "jwt", "id_token"];

    /// <summary>
    /// The token in a login answer: the field at <paramref name="field"/> ("data.jwt"), or token / access_token / …
    /// at the top or under "data"; a JSON string; otherwise the whole answer.
    /// </summary>
    public static string TokenFromLoginResponse(string body, string field = "")
    {
        try
        {
            var node = JsonNode.Parse(body);
            if (field.Trim().Length > 0)
            {
                JsonNode? cur = node;
                foreach (var part in field.Trim().Split('.', StringSplitOptions.RemoveEmptyEntries))
                    cur = cur is JsonObject o ? o[part] : cur is JsonArray a && int.TryParse(part, out var i) && i < a.Count ? a[i] : null;
                return cur is JsonValue v && v.TryGetValue<string>(out var s) ? s : cur?.ToJsonString() ?? "";
            }
            static string Pick(JsonNode? n)
            {
                if (n is not JsonObject o) return "";
                foreach (var k in TokenFields)
                    if (o[k] is JsonValue v && v.TryGetValue<string>(out var s) && s.Length > 0) return s;
                return "";
            }
            var t = Pick(node);
            if (t.Length == 0 && node is JsonObject root) t = Pick(root["data"]);
            if (t.Length > 0) return t;
            if (node is JsonValue str && str.TryGetValue<string>(out var whole)) return whole;
            return "";
        }
        catch (JsonException)
        {
            return field.Trim().Length > 0 ? "" : body.Trim();
        }
    }

    /// <summary>
    /// The Authorization value for a token: a JWT gets "Bearer ", "Bearer x" stays, anything else is sent as it is
    /// (some services give opaque tokens that go in Authorization without a scheme).
    /// </summary>
    public static string AuthorizationValue(string token)
    {
        var t = token.Trim();
        if (t.Length >= 2 && t[0] == '"' && t[^1] == '"') t = t[1..^1];
        if (t.StartsWith("bearer ", StringComparison.OrdinalIgnoreCase)) return t;
        return t.StartsWith("eyJ", StringComparison.Ordinal) ? "Bearer " + t : t;
    }

    /// <summary>The login body with {{user}} and {{password}} (JSON-escaped when inside quotes) and the environment's variables.</summary>
    public static string LoginBody(ApiLogin login, string user, string password, Func<string, string?> lookup)
    {
        var template = login.Body.Trim().Length > 0 ? login.Body : ApiLogin.DefaultBody;
        string Escape(string s) => JsonSerializer.Serialize(s)[1..^1];
        return Substitute(template, n => n switch
        {
            "user" => Escape(user),
            "password" => Escape(password),
            _ => lookup(n),
        });
    }

    /// <summary>Headers whose values are hidden unless asked (Authorization, cookies, keys, signatures…).</summary>
    public static bool IsSensitiveHeader(string name)
    {
        var n = name.ToLowerInvariant();
        return n is "authorization" or "cookie" or "set-cookie" or "proxy-authorization"
               || n.Contains("token") || n.Contains("secret") || n.Contains("api-key") || n.Contains("apikey")
               || n.Contains("signature") || n.Contains("password");
    }

    public static string Mask(string value) =>
        value.Length <= 8 ? new string('•', value.Length) : value[..4] + new string('•', 8) + value[^2..];

    /// <summary>Names that look like secrets (for variables imported from files).</summary>
    public static bool LooksSecret(string name)
    {
        var n = name.ToLowerInvariant();
        return new[] { "token", "secret", "password", "passwd", "pwd", "apikey", "api_key", "api-key", "private" }.Any(n.Contains);
    }

    // ---- JSON

    /// <summary>
    /// Indents (or compacts, <paramref name="indent"/> = false) JSON that may hold {{variables}} outside strings
    /// (e.g. "id": {{id}}). Null when the text is not JSON; <paramref name="error"/> says why.
    /// </summary>
    public static string? FormatJson(string text, bool indent, out string? error)
    {
        error = null;
        var tmp = new StringBuilder(text.Length);
        var vars = new List<(string Original, bool Bare)>();
        bool inStr = false, esc = false;
        for (var i = 0; i < text.Length;)
        {
            if (string.CompareOrdinal(text, i, "{{", 0, 2) == 0)
            {
                var close = text.IndexOf("}}", i + 2, StringComparison.Ordinal);
                var nl = text.IndexOf('\n', i);
                if (close >= 0 && (nl < 0 || nl > close))
                {
                    var marker = $"__tugavar{vars.Count}__";
                    vars.Add((text[i..(close + 2)], !inStr));
                    tmp.Append(inStr ? marker : "\"" + marker + "\"");
                    i = close + 2;
                    continue;
                }
            }
            var c = text[i++];
            tmp.Append(c);
            if (inStr)
            {
                if (esc) esc = false;
                else if (c == '\\') esc = true;
                else if (c == '"') inStr = false;
            }
            else if (c == '"')
            {
                inStr = true;
            }
        }
        try
        {
            var node = JsonNode.Parse(tmp.ToString(), documentOptions: new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
            var output = node?.ToJsonString(indent ? Indented : Compact) ?? "null";
            for (var k = vars.Count - 1; k >= 0; k--)
            {
                var marker = $"__tugavar{k}__";
                output = output.Replace(vars[k].Bare ? "\"" + marker + "\"" : marker, vars[k].Original);
            }
            return output;
        }
        catch (JsonException e)
        {
            error = e.Message;
            return null;
        }
    }

    /// <summary>Pretty JSON for a response; null when it is not JSON.</summary>
    public static string? PrettyJson(string text)
    {
        var t = text.TrimStart();
        if (t.Length == 0 || (t[0] != '{' && t[0] != '[')) return null;
        try { return JsonNode.Parse(text)?.ToJsonString(Indented); }
        catch (JsonException) { return null; }
    }

    internal static readonly JsonSerializerOptions Indented = new()
    {
        WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    internal static readonly JsonSerializerOptions Compact = new()
    {
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };
}
