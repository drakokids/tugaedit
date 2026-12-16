namespace TugaEdit.Core.Api;

/// <summary>A header, query parameter or variable row: key, value and whether it is sent.</summary>
public sealed class ApiKV
{
    public string Key { get; set; } = "";
    public string Value { get; set; } = "";
    public string Description { get; set; } = "";
    public bool Enabled { get; set; } = true;

    public ApiKV() { }

    public ApiKV(string key, string value, string description = "", bool enabled = true)
    {
        Key = key;
        Value = value;
        Description = description;
        Enabled = enabled;
    }

    public ApiKV Clone() => new(Key, Value, Description, Enabled);

    public bool SameAs(ApiKV o) => Key == o.Key && Value == o.Value && Description == o.Description && Enabled == o.Enabled;
}

/// <summary>An HTTP request as edited: the URL holds no query string (that lives in <see cref="Query"/>).</summary>
public sealed class ApiRequest
{
    public string Name { get; set; } = "";
    public string Method { get; set; } = "GET";
    public string Url { get; set; } = "";
    public List<ApiKV> Headers { get; set; } = [];
    public List<ApiKV> Query { get; set; } = [];
    public string Body { get; set; } = "";

    /// <summary>Send "Authorization: Bearer &lt;token&gt;" (token from the environment's login).</summary>
    public bool Bearer { get; set; }

    public ApiRequest Clone() => new()
    {
        Name = Name, Method = Method, Url = Url, Body = Body, Bearer = Bearer,
        Headers = Headers.Select(h => h.Clone()).ToList(),
        Query = Query.Select(q => q.Clone()).ToList(),
    };

    public bool SameAs(ApiRequest o) =>
        Name == o.Name && Method == o.Method && Url == o.Url && Body == o.Body && Bearer == o.Bearer
        && SameList(Headers, o.Headers) && SameList(Query, o.Query);

    internal static bool SameList(List<ApiKV> a, List<ApiKV> b) =>
        a.Count == b.Count && a.Zip(b).All(p => p.First.SameAs(p.Second));

    public static readonly string[] Methods = ["GET", "POST", "PUT", "PATCH", "DELETE", "HEAD", "OPTIONS"];

    /// <summary>Methods that don't change data (no confirmation in a protected environment).</summary>
    public static bool IsSafeMethod(string method) =>
        method.ToUpperInvariant() is "GET" or "HEAD" or "OPTIONS";
}

/// <summary>A request of a collection, and where it is in the file (indexes of "item" arrays).</summary>
public sealed class ApiEndpoint
{
    public required ApiRequest Request { get; init; }
    public required IReadOnlyList<int> ItemPath { get; init; }

    /// <summary>"Folder / Sub-folder" inside the collection; empty at the top.</summary>
    public string Folder { get; init; } = "";
}

/// <summary>A Postman (v2.x) collection file.</summary>
public sealed class ApiCollection
{
    public required string Name { get; init; }
    public required string File { get; init; }
    public List<ApiEndpoint> Endpoints { get; init; } = [];
}
