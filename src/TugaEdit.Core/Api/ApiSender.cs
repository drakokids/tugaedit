using System.Diagnostics;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;

namespace TugaEdit.Core.Api;

/// <summary>A request with the environment's variables applied, ready to send ({{token}} is filled in when sending).</summary>
public sealed class ApiPrepared
{
    public string Method { get; init; } = "GET";
    public string Url { get; init; } = "";
    public List<KeyValuePair<string, string>> Headers { get; init; } = [];
    public string Body { get; init; } = "";

    /// <summary>Variables without a value in this environment ("token" excluded: it comes from the login).</summary>
    public List<string> Unresolved { get; init; } = [];

    /// <summary>The signature header is in the request: its value becomes the HMAC of the body.</summary>
    public bool Sign { get; init; }

    public bool Bearer { get; init; }

    /// <summary>A token is needed and none is defined in the environment: it comes from the login.</summary>
    public bool NeedsLogin { get; init; }

    /// <summary>The environment's "token" variable, for Bearer (no login then).</summary>
    public string? PresetToken { get; init; }

    public bool HasScheme => Url.Contains("://", StringComparison.Ordinal);
}

/// <summary>Why a login gave no token (the app turns it into a message).</summary>
public enum ApiLoginProblem { MissingUrl, MissingUser, Network, Status, NoToken }

public sealed class ApiLoginException(ApiLoginProblem problem, string detail = "", int status = 0) : Exception(problem + ": " + detail)
{
    public ApiLoginProblem Problem { get; } = problem;
    public string Detail { get; } = detail;
    public int Status { get; } = status;
}

/// <summary>What the token was about, for the note under the response.</summary>
public enum ApiTokenNote { None, FromLogin, Renewed, Failed }

/// <summary>The answer (or the failure) of a request, and what was really sent.</summary>
public sealed class ApiResult
{
    /// <summary>The server answered (any status). False: <see cref="Error"/> says why (network, timeout, cancelled).</summary>
    public bool Ok { get; init; }

    public string? Error { get; init; }
    public bool Cancelled { get; init; }
    public bool TimedOut { get; init; }
    public int Status { get; init; }
    public string Reason { get; init; } = "";
    public List<KeyValuePair<string, string>> Headers { get; init; } = [];
    public byte[] Body { get; init; } = [];
    public string ContentType { get; init; } = "";
    public string? FinalUrl { get; init; }
    public double Milliseconds { get; init; }

    public string SentMethod { get; init; } = "";
    public string SentUrl { get; init; } = "";
    public List<KeyValuePair<string, string>> SentHeaders { get; init; } = [];
    public string SentBody { get; init; } = "";

    public ApiTokenNote TokenNote { get; init; }
    public ApiLoginException? LoginError { get; init; }

    /// <summary>NUL bytes at the start: not shown as text.</summary>
    public bool IsBinary => Body.AsSpan(0, Math.Min(Body.Length, 4096)).IndexOf((byte)0) >= 0;

    public string BodyText => _text ??= Decode();
    private string? _text;

    /// <summary>The body indented when it is JSON; null otherwise.</summary>
    public string? PrettyJson
    {
        get
        {
            if (!_prettyDone)
            {
                _prettyDone = true;
                _pretty = IsBinary || Body.Length > 16 << 20 ? null : ApiText.PrettyJson(BodyText);
            }
            return _pretty;
        }
    }

    private string? _pretty;
    private bool _prettyDone;

    private string Decode()
    {
        try
        {
            var charset = MediaTypeHeaderValue.TryParse(ContentType, out var mt) ? mt.CharSet?.Trim('"') : null;
            var encoding = charset is null ? Encoding.UTF8 : Encoding.GetEncoding(charset);
            return encoding.GetString(Body);
        }
        catch (ArgumentException)
        {
            return Encoding.UTF8.GetString(Body);
        }
    }
}

/// <summary>Where the login is and what to send to it (variables already applied).</summary>
public sealed record ApiLoginTarget(string Url, string User, string Body, string TokenField);

/// <summary>
/// Sends requests. Tokens from logins are kept in memory per environment key (lost when the app closes); a 401
/// with a kept token gets a new login and the request is sent once more.
/// </summary>
public sealed class ApiSender
{
    private readonly Func<bool, HttpClient> _clients;
    private readonly Dictionary<string, string> _tokens = [];
    private readonly object _lock = new();

    /// <param name="clients">An HttpClient for normal (false) or insecure (true, invalid certificates accepted) requests.</param>
    public ApiSender(Func<bool, HttpClient> clients) => _clients = clients;

    public string? Token(string key)
    {
        lock (_lock) return _tokens.GetValueOrDefault(key);
    }

    public void ForgetToken(string key)
    {
        lock (_lock) _tokens.Remove(key);
    }

    /// <summary>Keeps a token (e.g. from "Test login") for the next requests of that environment.</summary>
    public void KeepToken(string key, string token)
    {
        lock (_lock) _tokens[key] = token;
    }

    /// <summary>Applies the environment to a request (variables, automatic Content-Type, what the token needs).</summary>
    public static ApiPrepared Prepare(ApiRequest r, ApiEnvironment env, Func<string, string?> lookup, string signatureHeader)
    {
        var unresolved = new List<string>();
        string Sub(string s) => ApiText.Substitute(s, lookup, unresolved);
        var query = r.Query.Select(q => new ApiKV(Sub(q.Key), Sub(q.Value), "", q.Enabled)).ToList();
        var url = ApiText.BuildUrl(Sub(r.Url.Trim()), query);
        var headers = new List<KeyValuePair<string, string>>();
        foreach (var h in r.Headers)
        {
            if (!h.Enabled || h.Key.Trim().Length == 0 || IsHeader(h.Key, signatureHeader)) continue;
            headers.Add(new(Sub(h.Key.Trim()), Sub(h.Value)));
        }
        var body = Sub(r.Body);
        var tb = body.TrimStart();
        if (tb.Length > 0 && tb[0] is '{' or '[' && !headers.Any(h => IsHeader(h.Key, "Content-Type")))
            headers.Add(new("Content-Type", "application/json"));

        var tokenVar = env.Variables.Any(v => v.Name == "token");
        bool Mentions(string s) => ApiText.FindVariables(s).Contains("token");
        var mentionsToken = Mentions(r.Url) || Mentions(r.Body)
                            || r.Headers.Any(h => h.Enabled && (Mentions(h.Key) || Mentions(h.Value)))
                            || r.Query.Any(q => q.Enabled && Mentions(q.Value));
        unresolved.Remove("token");
        return new ApiPrepared
        {
            Method = r.Method.Trim().Length == 0 ? "GET" : r.Method.Trim().ToUpperInvariant(),
            Url = url, Headers = headers, Body = body, Unresolved = unresolved,
            Sign = r.Headers.Any(h => h.Enabled && IsHeader(h.Key, signatureHeader)),
            Bearer = r.Bearer,
            NeedsLogin = !tokenVar && (r.Bearer || mentionsToken),
            PresetToken = tokenVar && r.Bearer ? lookup("token") : null,
        };
    }

    public static bool IsHeader(string a, string b) => string.Equals(a.Trim(), b.Trim(), StringComparison.OrdinalIgnoreCase);

    /// <summary>HMAC-SHA256 of the body with the secret, lower-case hex.</summary>
    public static string Sign(string secret, string body) =>
        Convert.ToHexStringLower(HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), Encoding.UTF8.GetBytes(body)));

    /// <summary>POSTs the login and returns the token; throws <see cref="ApiLoginException"/>.</summary>
    public async Task<string> LoginAsync(ApiLoginTarget login, bool insecure, TimeSpan timeout, CancellationToken cancel)
    {
        if (login.Url.Trim().Length == 0) throw new ApiLoginException(ApiLoginProblem.MissingUrl);
        if (login.User.Trim().Length == 0) throw new ApiLoginException(ApiLoginProblem.MissingUser);
        using var msg = new HttpRequestMessage(HttpMethod.Post, login.Url.Trim());
        msg.Content = new StringContent(login.Body, Encoding.UTF8, "application/json");
        msg.Headers.Accept.ParseAdd("application/json");
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        cts.CancelAfter(timeout);
        HttpResponseMessage resp;
        string text;
        try
        {
            resp = await _clients(insecure).SendAsync(msg, cts.Token);
            text = await resp.Content.ReadAsStringAsync(cts.Token);
        }
        catch (Exception e) when (e is HttpRequestException or OperationCanceledException or InvalidOperationException or UriFormatException)
        {
            if (cancel.IsCancellationRequested) throw new OperationCanceledException(cancel);
            throw new ApiLoginException(ApiLoginProblem.Network, e is OperationCanceledException ? "timeout" : Inner(e));
        }
        using (resp)
        {
            if (!resp.IsSuccessStatusCode)
                throw new ApiLoginException(ApiLoginProblem.Status, text.Length > 200 ? text[..200] : text, (int)resp.StatusCode);
        }
        var token = ApiText.TokenFromLoginResponse(text, login.TokenField);
        if (token.Trim().Length == 0) throw new ApiLoginException(ApiLoginProblem.NoToken);
        return token.Trim();
    }

    /// <summary>
    /// Sends a prepared request. <paramref name="tokenKey"/> names the environment's token in memory;
    /// <paramref name="login"/> is how to get one (when the request needs it).
    /// </summary>
    public async Task<ApiResult> SendAsync(ApiPrepared p, string tokenKey, ApiLoginTarget? login, string? hmacSecret,
        string signatureHeader, bool insecure, TimeSpan timeout, CancellationToken cancel)
    {
        var watch = Stopwatch.StartNew();
        var token = p.PresetToken ?? "";
        var fetched = false;
        ApiLoginException? loginError = null;

        async Task<bool> GetToken(bool force)
        {
            if (!force && Token(tokenKey) is { Length: > 0 } kept)
            {
                token = kept;
                return true;
            }
            if (login is null) return false;
            try
            {
                token = await LoginAsync(login, insecure, timeout, cancel);
                fetched = true;
                loginError = null;
                KeepToken(tokenKey, token);
                return true;
            }
            catch (ApiLoginException e)
            {
                loginError = e;
                return false;
            }
        }

        (string Url, List<KeyValuePair<string, string>> Headers, string Body) Build()
        {
            string Fill(string s) => token.Length > 0 ? s.Replace("{{token}}", token) : s;
            var headers = p.Headers.Select(h => new KeyValuePair<string, string>(h.Key, Fill(h.Value))).ToList();
            var body = Fill(p.Body);
            if (p.Sign && hmacSecret is not null)
                Set(headers, signatureHeader, Sign(hmacSecret, body));
            if (p.Bearer && token.Length > 0) Set(headers, "Authorization", ApiText.AuthorizationValue(token));
            return (Fill(p.Url), headers, body);
        }

        try
        {
            if (p.NeedsLogin) await GetToken(force: false);
            var sent = Build();
            var (resp, error, timedOut) = await SendOnceAsync(p.Method, sent, insecure, timeout, cancel);
            var note = fetched ? ApiTokenNote.FromLogin : ApiTokenNote.None;
            if (resp is { StatusCode: System.Net.HttpStatusCode.Unauthorized } && p.NeedsLogin && !fetched && login is not null)
            {
                // the kept token expired
                if (await GetToken(force: true))
                {
                    resp.Dispose();
                    sent = Build();
                    (resp, error, timedOut) = await SendOnceAsync(p.Method, sent, insecure, timeout, cancel);
                    note = ApiTokenNote.Renewed;
                }
            }
            if (loginError is not null) note = ApiTokenNote.Failed;
            if (resp is null)
                return new ApiResult
                {
                    Error = error, TimedOut = timedOut, Milliseconds = watch.Elapsed.TotalMilliseconds,
                    SentMethod = p.Method, SentUrl = sent.Url, SentHeaders = sent.Headers, SentBody = sent.Body,
                    TokenNote = note, LoginError = loginError,
                };
            using (resp)
            {
                var bytes = await resp.Content.ReadAsByteArrayAsync(cancel);
                var headers = resp.Headers.Concat(resp.Content.Headers)
                    .SelectMany(h => h.Value.Select(v => new KeyValuePair<string, string>(h.Key, v))).ToList();
                return new ApiResult
                {
                    Ok = true, Status = (int)resp.StatusCode, Reason = resp.ReasonPhrase ?? "", Headers = headers, Body = bytes,
                    ContentType = resp.Content.Headers.ContentType?.ToString() ?? "",
                    FinalUrl = resp.RequestMessage?.RequestUri?.ToString(),
                    Milliseconds = watch.Elapsed.TotalMilliseconds,
                    SentMethod = p.Method, SentUrl = sent.Url, SentHeaders = sent.Headers, SentBody = sent.Body,
                    TokenNote = note, LoginError = loginError,
                };
            }
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested)
        {
            return new ApiResult { Cancelled = true, Error = "cancelled", SentMethod = p.Method, SentUrl = p.Url, Milliseconds = watch.Elapsed.TotalMilliseconds };
        }
    }

    private async Task<(HttpResponseMessage? Response, string? Error, bool TimedOut)> SendOnceAsync(string method,
        (string Url, List<KeyValuePair<string, string>> Headers, string Body) r, bool insecure, TimeSpan timeout, CancellationToken cancel)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        cts.CancelAfter(timeout);
        try
        {
            using var msg = new HttpRequestMessage(new HttpMethod(method), r.Url);
            string? contentType = null;
            foreach (var (key, value) in r.Headers)
            {
                if (IsHeader(key, "Content-Type"))
                {
                    contentType = value;
                    continue;
                }
                if (!msg.Headers.TryAddWithoutValidation(key, value) && r.Body.Length > 0)
                    (msg.Content ??= new ByteArrayContent([])).Headers.TryAddWithoutValidation(key, value);
            }
            if (r.Body.Length > 0 || contentType is not null && method is not ("GET" or "HEAD"))
            {
                var content = new ByteArrayContent(Encoding.UTF8.GetBytes(r.Body));
                if (msg.Content is { } extra)
                    foreach (var h in extra.Headers) content.Headers.TryAddWithoutValidation(h.Key, h.Value);
                if (contentType is not null) content.Headers.TryAddWithoutValidation("Content-Type", contentType);
                msg.Content = content;
            }
            var resp = await _clients(insecure).SendAsync(msg, HttpCompletionOption.ResponseContentRead, cts.Token);
            return (resp, null, false);
        }
        catch (OperationCanceledException) when (!cancel.IsCancellationRequested)
        {
            return (null, "timeout", true);
        }
        catch (Exception e) when (e is HttpRequestException or InvalidOperationException or UriFormatException or NotSupportedException or FormatException)
        {
            return (null, Inner(e), false);
        }
    }

    private static string Inner(Exception e)
    {
        var message = e.Message;
        for (var inner = e.InnerException; inner is not null; inner = inner.InnerException)
            if (!message.Contains(inner.Message, StringComparison.Ordinal)) message += " — " + inner.Message;
        return message;
    }

    private static void Set(List<KeyValuePair<string, string>> headers, string key, string value)
    {
        var i = headers.FindIndex(h => IsHeader(h.Key, key));
        if (i >= 0) headers[i] = new(headers[i].Key, value);
        else headers.Add(new(key, value));
    }

    /// <summary>Clients for <see cref="ApiSender"/>: one normal, one that accepts any certificate.</summary>
    public static Func<bool, HttpClient> DefaultClients()
    {
        HttpClient Make(bool insecure)
        {
            var handler = new SocketsHttpHandler
            {
                AutomaticDecompression = System.Net.DecompressionMethods.All,
                AllowAutoRedirect = true,
                UseCookies = false,
            };
            if (insecure) handler.SslOptions.RemoteCertificateValidationCallback = (_, _, _, _) => true;
            var client = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
            client.DefaultRequestHeaders.UserAgent.ParseAdd("TugaEdit");
            return client;
        }
        var normal = new Lazy<HttpClient>(() => Make(false));
        var insecureClient = new Lazy<HttpClient>(() => Make(true));
        return insecure => insecure ? insecureClient.Value : normal.Value;
    }
}
