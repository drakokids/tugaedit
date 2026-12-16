using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Text;
using System.Text.Json;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using TugaEdit.App.Localization;
using TugaEdit.App.Services;
using TugaEdit.Core.Abstractions;
using TugaEdit.Core.Api;

namespace TugaEdit.App.ViewModels;

/// <summary>A tab that is saved by itself, not as a file (API request, API settings): File > Save calls it.</summary>
public interface ISelfSavingTab
{
    bool IsDirty { get; }

    /// <summary>True when saved; false when not (an error, or more is needed from the user first).</summary>
    Task<bool> SaveAsync();
}

/// <summary>What API tabs need from the window.</summary>
public interface IApiHost
{
    IDialogService Dialogs { get; }
    ApiSender Sender { get; }
    IApiStore? Store { get; }
    ApiSettings? SettingsFor(string root);

    /// <summary>The environment chosen for the project.</summary>
    ApiEnvironment? EnvironmentFor(string root);

    void SetEnvironment(string root, string name);
    IReadOnlyList<ApiCollection> CollectionsFor(string root);
    void ReloadApiCollections(string root);
    Task<bool> SaveApiSettingsAsync(string root, ApiSettings settings);
    Task DeleteApiItemAsync(string root, string file, IReadOnlyList<int> path, string name, string collection);
    void SetStatus(string text);
}

/// <summary>A row of the Headers / Params tables.</summary>
public sealed partial class ApiKvRow : ObservableObject
{
    [ObservableProperty] private bool _enabled = true;
    [ObservableProperty] private string _key = "";
    [ObservableProperty] private string _value = "";
    [ObservableProperty] private string _description = "";

    public static ApiKvRow From(ApiKV kv) => new() { Enabled = kv.Enabled, Key = kv.Key, Value = kv.Value, Description = kv.Description };

    public ApiKV ToKv() => new(Key, Value, Description, Enabled);

    public bool IsEmpty => Key.Trim().Length == 0 && Value.Length == 0;
}

/// <summary>A line of the response's (or the sent request's) headers.</summary>
public sealed record ApiHeaderLine(string Name, string Value);

/// <summary>
/// A request of the API page: method, URL, parameters, headers, body; Send with the project's chosen environment
/// (variables, login token, HMAC signature); the response. Saved into its Postman collection, or only as the
/// user's own values (kept in the app's database, per environment).
/// </summary>
public sealed partial class ApiRequestTabViewModel : TabViewModel, ISelfSavingTab
{
    public const int SectionParams = 0, SectionHeaders = 1, SectionBody = 2, SectionPreview = 3;

    private readonly IApiHost _host;
    private ApiRequest _loaded;
    private string? _savedKey;
    private bool _loading;
    private CancellationTokenSource? _cancel;

    private ApiRequestTabViewModel(IApiHost host, string root, ApiRequest request) : base(null, false)
    {
        _host = host;
        ProjectRoot = root;
        _loaded = request.Clone();
        Headers.CollectionChanged += OnRowsChanged;
        Query.CollectionChanged += OnRowsChanged;
        Load(request);
    }

    public static ApiRequestTabViewModel CreateNew(IApiHost host, string root, ApiCollection? collection)
    {
        var tab = new ApiRequestTabViewModel(host, root, new ApiRequest { Name = Loc.Instance.Plain("Api_NewRequestName") });
        tab._preferredCollection = collection?.File;
        return tab;
    }

    public static ApiRequestTabViewModel Open(IApiHost host, string root, ApiCollection collection, ApiEndpoint endpoint)
    {
        var tab = new ApiRequestTabViewModel(host, root, endpoint.Request)
        {
            CollectionFile = collection.File, CollectionName = collection.Name, ItemPath = endpoint.ItemPath,
        };
        tab._savedKey = PostmanCollections.SavedValuesKey(collection.Name, endpoint.Request);
        tab.Loading = tab.ApplyPersonalValuesAsync();
        return tab;
    }

    private string? _preferredCollection;

    public string ProjectRoot { get; }

    /// <summary>The collection file; null for a request not saved yet.</summary>
    public string? CollectionFile { get; private set; }

    public string? CollectionName { get; private set; }
    public IReadOnlyList<int> ItemPath { get; private set; } = [];

    /// <summary>Completes when the personal values are applied (tests wait on it).</summary>
    public Task Loading { get; private set; } = Task.CompletedTask;

    /// <summary>Completes when the last send is done (tests wait on it).</summary>
    public Task Sending { get; private set; } = Task.CompletedTask;

    public bool Represents(string file, IReadOnlyList<int> path) => CollectionFile == file && ItemPath.SequenceEqual(path);

    public override string Title => Name.Trim().Length > 0 ? Name.Trim() : Loc.Instance.Plain("Api_NewRequestName");

    public override string Header => IsDirty ? $"{Title} ●" : Title;

    public bool IsNew => CollectionFile is null;

    public string LocationText => CollectionName is null
        ? Loc.Instance.Plain("Api_NotSaved")
        : Loc.Instance.Format("Api_InCollection", CollectionName);

    // ---- the request

    [ObservableProperty] private string _name = "";
    [ObservableProperty] private string _method = "GET";
    [ObservableProperty] private string _url = "";
    [ObservableProperty] private string _body = "";
    [ObservableProperty] private bool _bearer;

    public ObservableCollection<ApiKvRow> Headers { get; } = [];
    public ObservableCollection<ApiKvRow> Query { get; } = [];

    public IReadOnlyList<string> Methods => ApiRequest.Methods;

    public IBrush MethodBrush => ApiColors.Method(Method);

    [ObservableProperty] private bool _isDirty;

    /// <summary>Body, headers and parameters come from the user's own values for this environment.</summary>
    [ObservableProperty] private bool _usesPersonalValues;

    public bool CanSavePersonalValues => _savedKey is not null && _host.Store is not null;

    [ObservableProperty] private int _selectedSection;

    public string ParamsTabText => Count(Loc.Instance.Plain("Api_Params"), Query);
    public string HeadersTabText => Count(Loc.Instance.Plain("Api_Headers"), Headers);

    private static string Count(string label, IEnumerable<ApiKvRow> rows)
    {
        var n = rows.Count(r => r.Enabled && !r.IsEmpty);
        return n == 0 ? label : $"{label} ({n})";
    }

    /// <summary>A short note under the URL (status of the last action or a problem).</summary>
    [ObservableProperty] private string? _message;

    [ObservableProperty] private bool _messageIsError;

    private void Say(string text, bool error = false)
    {
        Message = text;
        MessageIsError = error;
    }

    private void Load(ApiRequest r)
    {
        _loading = true;
        Name = r.Name;
        Method = r.Method;
        Url = r.Url;
        Body = r.Body;
        Bearer = r.Bearer;
        SetRows(Headers, r.Headers);
        SetRows(Query, r.Query);
        _loading = false;
        Recompute();
    }

    private void SetRows(ObservableCollection<ApiKvRow> rows, IEnumerable<ApiKV> list)
    {
        foreach (var row in rows) row.PropertyChanged -= OnRowChanged;
        rows.Clear();
        foreach (var kv in list) rows.Add(ApiKvRow.From(kv));
    }

    public ApiRequest ToRequest() => new()
    {
        Name = Name.Trim(), Method = Method, Url = Url.Trim(), Body = Body, Bearer = Bearer,
        Headers = Headers.Where(r => !r.IsEmpty).Select(r => r.ToKv()).ToList(),
        Query = Query.Where(r => !r.IsEmpty).Select(r => r.ToKv()).ToList(),
    };

    private void Recompute()
    {
        if (_loading) return;
        IsDirty = !ToRequest().SameAs(_loaded);
        OnPropertyChanged(nameof(ParamsTabText));
        OnPropertyChanged(nameof(HeadersTabText));
        if (SelectedSection == SectionPreview) _ = RefreshPreviewAsync();
    }

    partial void OnNameChanged(string value)
    {
        OnPropertyChanged(nameof(Title));
        OnPropertyChanged(nameof(Header));
        Recompute();
    }

    partial void OnMethodChanged(string value)
    {
        OnPropertyChanged(nameof(MethodBrush));
        Recompute();
    }

    partial void OnUrlChanged(string value) => Recompute();
    partial void OnBodyChanged(string value) => Recompute();
    partial void OnBearerChanged(bool value) => Recompute();
    partial void OnIsDirtyChanged(bool value) => OnPropertyChanged(nameof(Header));

    partial void OnSelectedSectionChanged(int value)
    {
        if (value == SectionPreview) _ = RefreshPreviewAsync();
    }

    private void OnRowsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        foreach (var row in e.OldItems?.OfType<ApiKvRow>() ?? []) row.PropertyChanged -= OnRowChanged;
        foreach (var row in e.NewItems?.OfType<ApiKvRow>() ?? []) row.PropertyChanged += OnRowChanged;
        Recompute();
    }

    private void OnRowChanged(object? sender, PropertyChangedEventArgs e) => Recompute();

    [RelayCommand]
    private void AddHeader() => Headers.Add(new ApiKvRow());

    [RelayCommand]
    private void AddParam() => Query.Add(new ApiKvRow());

    [RelayCommand]
    private void RemoveRow(ApiKvRow? row)
    {
        if (row is null) return;
        if (!Headers.Remove(row)) Query.Remove(row);
    }

    /// <summary>"?a=1&amp;b=2" typed in the URL goes to the parameters (when the URL box loses focus, and before sending).</summary>
    public void SplitUrlQuery()
    {
        if (!Url.Contains('?')) return;
        var list = Query.Select(r => r.ToKv()).ToList();
        var url = ApiText.SplitQuery(Url, list);
        _loading = true;
        SetRows(Query, list);
        Url = url;
        _loading = false;
        Recompute();
        Say(Loc.Instance.Plain("Api_QueryMoved"));
    }

    [RelayCommand]
    private void FormatBody()
    {
        if (Body.Trim().Length == 0) return;
        if (ApiText.FormatJson(Body, indent: true, out var error) is { } formatted) Body = formatted;
        else Say(Loc.Instance.Format("Api_NotJson", error ?? ""), error: true);
    }

    // ---- environment

    public IReadOnlyList<string> Environments => _host.SettingsFor(ProjectRoot)?.Environments.Select(e => e.Name).ToList() ?? [];

    public string? Environment
    {
        get => _host.EnvironmentFor(ProjectRoot)?.Name;
        set
        {
            if (value is not null && value != Environment) _host.SetEnvironment(ProjectRoot, value);
        }
    }

    public IBrush EnvironmentBrush => ApiColors.Environment(_host.EnvironmentFor(ProjectRoot)?.Color);

    public bool IsProtectedEnvironment => _host.EnvironmentFor(ProjectRoot)?.Protected ?? false;

    private string? TokenKey => _host.EnvironmentFor(ProjectRoot) is { } env ? MainWindowViewModel.TokenKey(ProjectRoot, env.Name) : null;

    /// <summary>A login token is kept in memory for this environment.</summary>
    public bool HasToken => TokenKey is { } key && _host.Sender.Token(key) is not null;

    [RelayCommand]
    private void ForgetToken()
    {
        if (TokenKey is not { } key) return;
        _host.Sender.ForgetToken(key);
        OnPropertyChanged(nameof(HasToken));
        Say(Loc.Instance.Format("Api_TokenForgotten", Environment ?? ""));
    }

    /// <summary>Another environment was chosen (or the environments changed).</summary>
    public void OnEnvironmentChanged()
    {
        OnPropertyChanged(nameof(Environments));
        OnPropertyChanged(nameof(Environment));
        OnPropertyChanged(nameof(EnvironmentBrush));
        OnPropertyChanged(nameof(IsProtectedEnvironment));
        OnPropertyChanged(nameof(HasToken));
        // Personal values are per environment: an unchanged request shows the ones of the new environment.
        if (!IsDirty && CollectionFile is not null) Loading = RestoreFromCollectionAsync(quiet: true);
        else if (SelectedSection == SectionPreview) _ = RefreshPreviewAsync();
    }

    /// <summary>
    /// Values of the environment's variables (secret ones from the app's database), then the automatic ones.
    /// An empty value counts as missing (it is reported instead of silently sent as nothing).
    /// </summary>
    private async Task<Func<string, string?>> LookupAsync(ApiEnvironment env)
    {
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var v in env.Variables.Where(v => v.Name.Length > 0))
            values[v.Name] = v.Secret && _host.Store is { } store
                ? await store.GetSecretAsync(ProjectRoot, env.Name, "var:" + v.Name) ?? ""
                : v.Value;
        var now = DateTimeOffset.Now;
        return name => values.TryGetValue(name, out var value) && value.Length > 0 ? value : ApiText.Automatic(name, now);
    }

    // ---- send

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SendCommand), nameof(CancelCommand))]
    private bool _isSending;

    private bool CanSend => !IsSending;

    [RelayCommand(CanExecute = nameof(CanSend))]
    private Task Send()
    {
        Sending = SendCoreAsync();
        return Sending;
    }

    [RelayCommand(CanExecute = nameof(IsSending))]
    private void Cancel() => _cancel?.Cancel();

    private async Task SendCoreAsync()
    {
        var settings = _host.SettingsFor(ProjectRoot);
        if (settings is null || _host.EnvironmentFor(ProjectRoot) is not { } env)
        {
            Say(Loc.Instance.Plain("Api_NoEnvironment"), error: true);
            return;
        }
        SplitUrlQuery();
        var request = ToRequest();
        if (env.Protected && !ApiRequest.IsSafeMethod(request.Method)
            && !await _host.Dialogs.ConfirmAsync(Loc.Instance.Plain("Api_ConfirmTitle"),
                Loc.Instance.Format("Api_ConfirmProtected", request.Method, env.Name), Loc.Instance.Plain("Api_Send")))
            return;

        var lookup = await LookupAsync(env);
        var prepared = ApiSender.Prepare(request, env, lookup, settings.EffectiveSignatureHeader);
        if (prepared.Url.Trim().Length == 0)
        {
            Say(Loc.Instance.Plain("Api_NoUrl"), error: true);
            return;
        }
        if (!prepared.HasScheme)
        {
            Say(prepared.Unresolved.Count > 0
                ? Loc.Instance.Format("Api_UnresolvedInUrl", env.Name, "{{" + prepared.Unresolved[0] + "}}")
                : Loc.Instance.Plain("Api_NeedScheme"), error: true);
            return;
        }
        string? hmac = null;
        if (prepared.Sign)
        {
            hmac = _host.Store is { } store ? await store.GetSecretAsync(ProjectRoot, env.Name, "hmac") : null;
            if (string.IsNullOrEmpty(hmac))
            {
                Say(Loc.Instance.Format("Api_NoHmacSecret", env.Name), error: true);
                return;
            }
        }
        ApiLoginTarget? login = null;
        if (prepared.NeedsLogin)
        {
            var password = _host.Store is { } store ? await store.GetSecretAsync(ProjectRoot, env.Name, "login") ?? "" : "";
            var user = ApiText.Substitute(env.Login.User, lookup);
            login = new ApiLoginTarget(ApiText.Substitute(env.Login.Url, lookup), user,
                ApiText.LoginBody(env.Login, user, password, lookup), env.Login.TokenField);
        }
        if (prepared.Unresolved.Count > 0)
            Say(Loc.Instance.Format("Api_Unresolved", env.Name, string.Join(", ", prepared.Unresolved.Select(n => "{{" + n + "}}"))), error: true);
        else
            Message = null;

        IsSending = true;
        _cancel = new CancellationTokenSource();
        try
        {
            var result = await _host.Sender.SendAsync(prepared, MainWindowViewModel.TokenKey(ProjectRoot, env.Name), login, hmac,
                settings.EffectiveSignatureHeader, env.Insecure, TimeSpan.FromSeconds(settings.EffectiveTimeout), _cancel.Token);
            ShowResult(result, env.Name);
        }
        finally
        {
            IsSending = false;
            _cancel.Dispose();
            _cancel = null;
            OnPropertyChanged(nameof(HasToken));
        }
    }

    // ---- response

    [ObservableProperty] private ApiResult? _result;

    /// <summary>Formatted JSON (true) or the body as it came.</summary>
    [ObservableProperty] private bool _showFormatted = true;

    [ObservableProperty] private bool _showSecrets;

    [ObservableProperty] private int _selectedResponseSection;

    [ObservableProperty] private string? _note;

    public bool HasResult => Result is not null;
    public bool HasResponse => Result is { Ok: true };
    public bool HasNoResponse => Result is { Ok: false };
    public bool CanFormat => Result?.PrettyJson is not null;

    public string StatusText => Result is { Ok: true } r ? $"{r.Status} {(r.Reason.Length > 0 ? r.Reason : "")}".Trim()
        : Result is { Cancelled: true } ? Loc.Instance.Plain("Api_Cancelled")
        : Result is { TimedOut: true } ? Loc.Instance.Plain("Api_Timeout")
        : Result is not null ? Loc.Instance.Plain("Api_NoAnswer") : "";

    public IBrush StatusBrush => Result is { Ok: true } r ? ApiColors.Status(r.Status) : ApiColors.Status(599);

    public string TimeText => Result is null ? "" : Result.Milliseconds < 1000
        ? $"{Result.Milliseconds:0} ms"
        : $"{Result.Milliseconds / 1000:0.00} s";

    public string SizeText => Result is { Ok: true } r ? MediaTabViewModel.FormatSize(r.Body.Length) : "";

    public string ErrorText => Result is { Ok: false, Error: { } e } ? Loc.Instance.Format("Api_SendError", e) : "";

    /// <summary>The body as shown: formatted JSON, text, or a note for binary / empty answers.</summary>
    public string ResponseText
    {
        get
        {
            if (Result is not { Ok: true } r) return "";
            if (r.Body.Length == 0) return Loc.Instance.Plain("Api_EmptyBody");
            if (r.IsBinary) return Loc.Instance.Format("Api_BinaryBody", r.ContentType, MediaTabViewModel.FormatSize(r.Body.Length));
            var text = ShowFormatted && r.PrettyJson is { } pretty ? pretty : r.BodyText;
            const int max = 4 << 20;
            return text.Length > max ? text[..max] + "\n\n" + Loc.Instance.Plain("Api_LongBody") : text;
        }
    }

    public bool ResponseIsJson => Result?.PrettyJson is not null;

    public IReadOnlyList<ApiHeaderLine> ResponseHeaders =>
        Result?.Headers.Select(h => new ApiHeaderLine(h.Key, h.Value)).ToList() ?? [];

    public string ResponseHeadersTabText => Result is { Ok: true } r
        ? $"{Loc.Instance.Plain("Api_Headers")} ({r.Headers.Count})"
        : Loc.Instance.Plain("Api_Headers");

    /// <summary>What was sent (secret header values hidden unless <see cref="ShowSecrets"/>).</summary>
    public string SentText
    {
        get
        {
            if (Result is not { } r) return "";
            var sb = new StringBuilder();
            sb.Append(r.SentMethod).Append(' ').AppendLine(r.SentUrl);
            if (r.FinalUrl is { } final && final != r.SentUrl) sb.AppendLine(Loc.Instance.Format("Api_Redirected", final));
            foreach (var (k, v) in r.SentHeaders) sb.Append(k).Append(": ").AppendLine(ShowSecrets || !ApiText.IsSensitiveHeader(k) ? v : ApiText.Mask(v));
            if (r.SentBody.Length > 0) sb.AppendLine().Append(r.SentBody.Length > 65536 ? r.SentBody[..65536] + "\n…" : r.SentBody);
            return sb.ToString();
        }
    }

    private void ShowResult(ApiResult result, string environment)
    {
        Note = result.TokenNote switch
        {
            ApiTokenNote.FromLogin => Loc.Instance.Plain("Api_NoteLogin"),
            ApiTokenNote.Renewed => Loc.Instance.Plain("Api_NoteRenewed"),
            ApiTokenNote.Failed when result.LoginError is { } e => Loc.Instance.Format("Api_NoteNoToken", LoginProblemText(e, environment)),
            _ => null,
        };
        Result = result;
        if (result.Ok) SelectedResponseSection = 0;
        else if (!result.Cancelled) SelectedResponseSection = 2; // what was sent
    }

    internal static string LoginProblemText(ApiLoginException e, string environment) => e.Problem switch
    {
        ApiLoginProblem.MissingUrl => Loc.Instance.Format("Api_LoginMissingUrl", environment),
        ApiLoginProblem.MissingUser => Loc.Instance.Format("Api_LoginMissingUser", environment),
        ApiLoginProblem.Status => Loc.Instance.Format("Api_LoginStatus", e.Status, e.Detail),
        ApiLoginProblem.NoToken => Loc.Instance.Plain("Api_LoginNoToken"),
        _ => Loc.Instance.Format("Api_LoginNetwork", e.Detail),
    };

    partial void OnResultChanged(ApiResult? value)
    {
        foreach (var name in new[]
                 {
                     nameof(HasResult), nameof(HasResponse), nameof(HasNoResponse), nameof(CanFormat), nameof(StatusText),
                     nameof(StatusBrush), nameof(TimeText), nameof(SizeText), nameof(ErrorText), nameof(ResponseText),
                     nameof(ResponseIsJson), nameof(ResponseHeaders), nameof(ResponseHeadersTabText), nameof(SentText),
                 })
            OnPropertyChanged(name);
    }

    partial void OnShowFormattedChanged(bool value) => OnPropertyChanged(nameof(ResponseText));

    partial void OnShowSecretsChanged(bool value)
    {
        OnPropertyChanged(nameof(SentText));
        if (SelectedSection == SectionPreview) _ = RefreshPreviewAsync();
    }

    [RelayCommand]
    private async Task CopyResponse()
    {
        if (Result is { Ok: true } r && !r.IsBinary)
            await _host.Dialogs.SetClipboardTextAsync(ShowFormatted && r.PrettyJson is { } p ? p : r.BodyText);
    }

    [RelayCommand]
    private async Task SaveResponse()
    {
        if (Result is not { Ok: true } r) return;
        var ext = r.ContentType.Contains("json", StringComparison.OrdinalIgnoreCase) ? ".json"
            : r.ContentType.Contains("html", StringComparison.OrdinalIgnoreCase) ? ".html"
            : r.ContentType.Contains("xml", StringComparison.OrdinalIgnoreCase) ? ".xml"
            : r.IsBinary ? ".bin" : ".txt";
        var path = await _host.Dialogs.PickFileToSaveAsync(Loc.Instance.Plain("Dialog_SaveAs"), SafeFileName(Title) + ext);
        if (path is null) return;
        try
        {
            await File.WriteAllBytesAsync(path, r.Body);
            Say(Loc.Instance.Format("Status_Saved", path));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Say(Loc.Instance.Format("Status_SaveError", e.Message), error: true);
        }
    }

    private static string SafeFileName(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var safe = new string(name.Select(c => invalid.Contains(c) || c is '/' or '\\' or ':' ? '_' : c).ToArray()).Trim();
        return safe.Length == 0 ? "response" : safe;
    }

    /// <summary>The request as a curl command (the environment's variables applied; the token stays {{token}}).</summary>
    [RelayCommand]
    private async Task CopyCurl()
    {
        if (await PrepareForViewAsync() is not { } p) return;
        static string Q(string s) => "'" + s.Replace("'", "'\\''") + "'";
        var sb = new StringBuilder("curl");
        if (p.Prepared.Method != "GET") sb.Append(" -X ").Append(p.Prepared.Method);
        sb.Append(' ').Append(Q(p.Prepared.Url));
        foreach (var (k, v) in p.Headers) sb.Append(" \\\n  -H ").Append(Q(k + ": " + v));
        if (p.Prepared.Body.Length > 0) sb.Append(" \\\n  --data-raw ").Append(Q(p.Prepared.Body));
        await _host.Dialogs.SetClipboardTextAsync(sb.ToString());
        Say(Loc.Instance.Plain("Api_CurlCopied"));
    }

    // ---- preview

    [ObservableProperty] private string _previewText = "";
    [ObservableProperty] private string? _previewWarning;

    private sealed record PreviewData(ApiPrepared Prepared, List<KeyValuePair<string, string>> Headers, string Environment);

    private async Task<PreviewData?> PrepareForViewAsync()
    {
        var settings = _host.SettingsFor(ProjectRoot);
        if (settings is null || _host.EnvironmentFor(ProjectRoot) is not { } env) return null;
        var p = ApiSender.Prepare(ToRequest(), env, await LookupAsync(env), settings.EffectiveSignatureHeader);
        var headers = p.Headers.ToList();
        if (p.Sign) headers.Add(new(settings.EffectiveSignatureHeader, Loc.Instance.Plain("Api_PreviewSignature")));
        if (p.Bearer && !headers.Any(h => ApiSender.IsHeader(h.Key, "Authorization")))
            headers.Add(new("Authorization", p.PresetToken is { } t ? ApiText.AuthorizationValue(t) : Loc.Instance.Plain("Api_PreviewToken")));
        return new PreviewData(p, headers, env.Name);
    }

    public async Task RefreshPreviewAsync()
    {
        if (await PrepareForViewAsync() is not { } data)
        {
            PreviewText = "";
            PreviewWarning = Loc.Instance.Plain("Api_NoEnvironment");
            return;
        }
        var p = data.Prepared;
        var sb = new StringBuilder();
        sb.Append(p.Method).Append(' ').AppendLine(p.Url);
        foreach (var (k, v) in data.Headers)
            sb.Append(k).Append(": ").AppendLine(ShowSecrets || !ApiText.IsSensitiveHeader(k) || v.StartsWith('«') ? v : ApiText.Mask(v));
        if (p.Body.Length > 0) sb.AppendLine().Append(p.Body.Length > 65536 ? p.Body[..65536] + "\n…" : p.Body);
        PreviewText = sb.ToString();
        PreviewWarning = p.Unresolved.Count == 0 ? null
            : Loc.Instance.Format("Api_Unresolved", data.Environment, string.Join(", ", p.Unresolved.Select(n => "{{" + n + "}}")));
    }

    // ---- personal values

    private sealed class PersonalValues
    {
        public string Body { get; set; } = "";
        public List<ApiKV> Headers { get; set; } = [];
        public List<ApiKV> Query { get; set; } = [];
    }

    private async Task<bool> ApplyPersonalValuesAsync()
    {
        if (_savedKey is null || _host.Store is not { } store || _host.EnvironmentFor(ProjectRoot) is not { } env)
        {
            UsesPersonalValues = false;
            return false;
        }
        var json = await store.GetValuesAsync(ProjectRoot, env.Name, _savedKey);
        PersonalValues? values = null;
        try
        {
            if (json is not null) values = JsonSerializer.Deserialize<PersonalValues>(json);
        }
        catch (JsonException)
        {
        }
        UsesPersonalValues = values is not null;
        if (values is null) return false;
        _loading = true;
        Body = values.Body;
        SetRows(Headers, values.Headers);
        SetRows(Query, values.Query);
        _loading = false;
        _loaded = ToRequest();
        Recompute();
        return true;
    }

    [RelayCommand]
    private async Task SavePersonalValues()
    {
        if (_savedKey is null || _host.Store is not { } store || _host.EnvironmentFor(ProjectRoot) is not { } env) return;
        var values = new PersonalValues
        {
            Body = Body,
            Headers = Headers.Where(r => !r.IsEmpty && !ApiSender.IsHeader(r.Key, "Authorization")).Select(r => r.ToKv()).ToList(),
            Query = Query.Where(r => !r.IsEmpty).Select(r => r.ToKv()).ToList(),
        };
        await store.SetValuesAsync(ProjectRoot, env.Name, _savedKey, JsonSerializer.Serialize(values));
        UsesPersonalValues = true;
        // What the values don't hold (name, method, URL, bearer) still has to be saved in the collection.
        var baseline = _loaded.Clone();
        baseline.Body = Body;
        baseline.Headers = Headers.Where(r => !r.IsEmpty).Select(r => r.ToKv()).ToList();
        baseline.Query = values.Query;
        _loaded = baseline;
        Recompute();
        Say(Loc.Instance.Format("Api_ValuesSaved", env.Name));
    }

    [RelayCommand]
    private async Task ClearPersonalValues()
    {
        if (_savedKey is null || _host.Store is not { } store || _host.EnvironmentFor(ProjectRoot) is not { } env) return;
        await store.SetValuesAsync(ProjectRoot, env.Name, _savedKey, null);
        await RestoreFromCollectionAsync(quiet: true);
        Say(Loc.Instance.Plain("Api_ValuesCleared"));
    }

    /// <summary>Back to what the collection has (then the personal values of the environment, if any).</summary>
    [RelayCommand]
    private Task Revert() => RestoreFromCollectionAsync(quiet: false);

    private async Task RestoreFromCollectionAsync(bool quiet)
    {
        if (CollectionFile is null) return;
        var endpoint = _host.CollectionsFor(ProjectRoot).FirstOrDefault(c => c.File == CollectionFile)?
            .Endpoints.FirstOrDefault(e => e.ItemPath.SequenceEqual(ItemPath));
        if (endpoint is not null)
        {
            _loaded = endpoint.Request.Clone();
            Load(endpoint.Request);
        }
        await ApplyPersonalValuesAsync();
        if (!quiet) Say(Loc.Instance.Plain("Api_Reverted"));
    }

    // ---- save

    [ObservableProperty] private bool _isSavePanelOpen;
    [ObservableProperty] private string _saveName = "";
    [ObservableProperty] private int _saveTargetIndex;
    [ObservableProperty] private string _newCollectionName = "";

    /// <summary>The collections, then "New collection…".</summary>
    public IReadOnlyList<string> SaveTargets =>
        [.. _host.CollectionsFor(ProjectRoot).Select(c => c.Name), Loc.Instance.Plain("Api_NewCollection")];

    public bool IsNewCollectionTarget => SaveTargetIndex >= _host.CollectionsFor(ProjectRoot).Count;

    partial void OnSaveTargetIndexChanged(int value) => OnPropertyChanged(nameof(IsNewCollectionTarget));

    public async Task<bool> SaveAsync()
    {
        if (CollectionFile is null)
        {
            OpenSavePanel();
            return false;
        }
        return await SaveToAsync(CollectionFile, CollectionName!, ItemPath);
    }

    [RelayCommand]
    private Task Save() => SaveAsync();

    [RelayCommand]
    private void SaveAs() => OpenSavePanel();

    private void OpenSavePanel()
    {
        var collections = _host.CollectionsFor(ProjectRoot);
        OnPropertyChanged(nameof(SaveTargets));
        SaveName = Title;
        var file = CollectionFile ?? _preferredCollection;
        var index = collections.ToList().FindIndex(c => c.File == file);
        SaveTargetIndex = index >= 0 ? index : collections.Count == 0 ? 0 : 0;
        NewCollectionName = collections.Count == 0 ? System.IO.Path.GetFileName(ProjectRoot.TrimEnd('/', '\\')) : "";
        OnPropertyChanged(nameof(IsNewCollectionTarget));
        IsSavePanelOpen = true;
    }

    [RelayCommand]
    private void CloseSavePanel() => IsSavePanelOpen = false;

    /// <summary>Save as: a new request in the chosen (or a new) collection.</summary>
    [RelayCommand]
    private async Task ConfirmSave()
    {
        var collections = _host.CollectionsFor(ProjectRoot);
        string file, collection;
        if (SaveTargetIndex >= 0 && SaveTargetIndex < collections.Count)
        {
            file = collections[SaveTargetIndex].File;
            collection = collections[SaveTargetIndex].Name;
        }
        else
        {
            collection = NewCollectionName.Trim();
            if (collection.Length == 0)
            {
                Say(Loc.Instance.Plain("Api_NeedCollectionName"), error: true);
                return;
            }
            if (collections.Any(c => c.Name == collection))
            {
                Say(Loc.Instance.Format("Api_CollectionExists", collection), error: true);
                return;
            }
            var folder = (_host.SettingsFor(ProjectRoot) ?? new ApiSettings()).ResolveFolder(ProjectRoot);
            file = PostmanCollections.NewCollectionFile(folder, collection);
        }
        if (SaveName.Trim().Length > 0) Name = SaveName.Trim();
        if (await SaveToAsync(file, collection, [])) IsSavePanelOpen = false;
    }

    private async Task<bool> SaveToAsync(string file, string collection, IReadOnlyList<int> path)
    {
        var request = ToRequest();
        IReadOnlyList<int> newPath;
        try
        {
            newPath = PostmanCollections.SaveRequest(file, collection, path, request);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            Say(Loc.Instance.Format("Api_SaveError", e.Message), error: true);
            return false;
        }
        var newKey = PostmanCollections.SavedValuesKey(collection, request);
        if (path.Count > 0 && _savedKey is not null && _savedKey != newKey && _host.Store is { } store)
            await store.RenameValuesAsync(ProjectRoot, _savedKey, newKey); // the values follow the request
        CollectionFile = file;
        CollectionName = collection;
        ItemPath = newPath;
        _savedKey = newKey;
        _loaded = request;
        Recompute();
        OnPropertyChanged(nameof(LocationText));
        OnPropertyChanged(nameof(IsNew));
        OnPropertyChanged(nameof(CanSavePersonalValues));
        _host.ReloadApiCollections(ProjectRoot);
        var text = Loc.Instance.Format("Api_Saved", collection, System.IO.Path.GetFileName(file));
        Say(text);
        _host.SetStatus(text);
        return true;
    }

    [RelayCommand]
    private async Task Delete()
    {
        if (CollectionFile is null) return;
        await _host.DeleteApiItemAsync(ProjectRoot, CollectionFile, ItemPath, Title, CollectionName ?? "");
    }

    /// <summary>A request of the same file was deleted: this one is gone or its index moved.</summary>
    internal void OnItemDeleted(IReadOnlyList<int> deleted)
    {
        if (ItemPath.SequenceEqual(deleted))
        {
            CollectionFile = null;
            CollectionName = null;
            ItemPath = [];
            _savedKey = null;
            _loaded = new ApiRequest();
            UsesPersonalValues = false;
            Recompute();
            OnPropertyChanged(nameof(LocationText));
            OnPropertyChanged(nameof(IsNew));
            OnPropertyChanged(nameof(CanSavePersonalValues));
            return;
        }
        var level = deleted.Count - 1;
        if (ItemPath.Count > level && ItemPath.Take(level).SequenceEqual(deleted.Take(level)) && ItemPath[level] > deleted[level])
        {
            var moved = ItemPath.ToArray();
            moved[level]--;
            ItemPath = moved;
        }
    }

    protected override void RefreshTexts()
    {
        base.RefreshTexts();
        OnPropertyChanged(nameof(LocationText));
        OnPropertyChanged(nameof(ParamsTabText));
        OnPropertyChanged(nameof(HeadersTabText));
        OnResultChanged(Result);
    }

    public override void Dispose()
    {
        _cancel?.Cancel();
        base.Dispose();
    }
}
