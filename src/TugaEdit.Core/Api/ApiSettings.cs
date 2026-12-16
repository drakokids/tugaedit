namespace TugaEdit.Core.Api;

/// <summary>A variable of an environment ({{name}} in requests). Secret ones keep their value in the app's database.</summary>
public sealed class ApiVariable
{
    public string Name { get; set; } = "";

    /// <summary>Empty for secret variables (the value is not written to project.json).</summary>
    public string Value { get; set; } = "";

    public bool Secret { get; set; }

    public ApiVariable Clone() => new() { Name = Name, Value = Value, Secret = Secret };
}

/// <summary>How to get a token: a POST to <see cref="Url"/> with <see cref="Body"/> ({{user}} and {{password}} filled in).</summary>
public sealed class ApiLogin
{
    public const string DefaultBody = "{\"email\": \"{{user}}\", \"password\": \"{{password}}\"}";

    public string Url { get; set; } = "";
    public string User { get; set; } = "";

    /// <summary>JSON sent to the login URL; empty = <see cref="DefaultBody"/>.</summary>
    public string Body { get; set; } = "";

    /// <summary>Where the token is in the answer ("data.jwt"); empty = token, access_token, … found automatically.</summary>
    public string TokenField { get; set; } = "";

    public ApiLogin Clone() => new() { Url = Url, User = User, Body = Body, TokenField = TokenField };
}

/// <summary>An environment of the API page (Local, Testes, Produção…): variables, login, signing secret.</summary>
public sealed class ApiEnvironment
{
    public string Name { get; set; } = "";

    /// <summary>"#RRGGBB" for the selector and the Send button.</summary>
    public string Color { get; set; } = "";

    /// <summary>Requests that change data (not GET/HEAD/OPTIONS) ask for confirmation first.</summary>
    public bool Protected { get; set; }

    /// <summary>Accept invalid TLS certificates (development servers only).</summary>
    public bool Insecure { get; set; }

    public List<ApiVariable> Variables { get; set; } = [];

    public ApiLogin Login { get; set; } = new();

    public ApiEnvironment Clone() => new()
    {
        Name = Name, Color = Color, Protected = Protected, Insecure = Insecure,
        Variables = Variables.Select(v => v.Clone()).ToList(), Login = Login.Clone(),
    };
}

/// <summary>The "api" section of project.json.</summary>
public sealed class ApiSettings
{
    public const string DefaultFolder = ".tugaedit/api";
    public const string DefaultSignatureHeader = "X-Signature";

    /// <summary>Folder of the Postman collections, relative to the project (or absolute); empty = <see cref="DefaultFolder"/>.</summary>
    public string CollectionsFolder { get; set; } = "";

    /// <summary>A request with this header is signed: its value becomes the HMAC-SHA256 (hex) of the body.</summary>
    public string SignatureHeader { get; set; } = "";

    public int TimeoutSeconds { get; set; } = 30;

    public List<ApiEnvironment> Environments { get; set; } = [];

    public string EffectiveSignatureHeader => SignatureHeader.Trim().Length > 0 ? SignatureHeader.Trim() : DefaultSignatureHeader;

    public int EffectiveTimeout => TimeoutSeconds is > 0 and <= 3600 ? TimeoutSeconds : 30;

    public string ResolveFolder(string projectRoot)
    {
        var folder = CollectionsFolder.Trim().Length > 0 ? CollectionsFolder.Trim() : DefaultFolder;
        if (folder == "~" || folder.StartsWith("~/") || folder.StartsWith("~\\"))
            folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), folder.Length > 2 ? folder[2..] : "");
        return Path.GetFullPath(Path.Combine(projectRoot, folder));
    }

    public ApiSettings Clone() => new()
    {
        CollectionsFolder = CollectionsFolder, SignatureHeader = SignatureHeader, TimeoutSeconds = TimeoutSeconds,
        Environments = Environments.Select(e => e.Clone()).ToList(),
    };

    /// <summary>The three environments a project starts with (names in the UI language).</summary>
    public static ApiSettings CreateDefault(string local, string testing, string production) => new()
    {
        Environments =
        [
            new ApiEnvironment { Name = local, Color = "#2EA043", Insecure = true },
            new ApiEnvironment { Name = testing, Color = "#D29922" },
            new ApiEnvironment { Name = production, Color = "#D13438", Protected = true },
        ],
    };
}
