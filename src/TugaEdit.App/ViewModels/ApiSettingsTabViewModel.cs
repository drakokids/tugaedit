using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using TugaEdit.App.Localization;
using TugaEdit.Core.Api;

namespace TugaEdit.App.ViewModels;

/// <summary>A variable row of an environment.</summary>
public sealed partial class ApiVarRow : ObservableObject
{
    [ObservableProperty] private string _name = "";
    [ObservableProperty] private string _value = "";
    [ObservableProperty] private bool _secret;
}

/// <summary>An environment being edited (secrets included, read from the app's database).</summary>
public sealed partial class ApiEnvEditViewModel : ObservableObject
{
    public ApiEnvEditViewModel()
    {
        Variables.CollectionChanged += OnVariablesChanged;
    }

    /// <summary>Its name in the database before editing; null for a new environment.</summary>
    public string? OriginalName { get; set; }

    /// <summary>Secret variables it had (to remove the ones that are gone).</summary>
    public HashSet<string> OriginalSecretVariables { get; } = [];

    [ObservableProperty] private string _name = "";
    [ObservableProperty] private string _color = "";
    [ObservableProperty] private bool _protected;
    [ObservableProperty] private bool _insecure;
    [ObservableProperty] private string _loginUrl = "";
    [ObservableProperty] private string _loginUser = "";
    [ObservableProperty] private string _loginPassword = "";
    [ObservableProperty] private string _loginBody = "";
    [ObservableProperty] private string _tokenField = "";
    [ObservableProperty] private string _hmacSecret = "";

    public ObservableCollection<ApiVarRow> Variables { get; } = [];

    public IBrush Brush => ApiColors.Environment(Color);

    /// <summary>Something changed (the settings tab becomes dirty).</summary>
    public event EventHandler? Changed;

    protected override void OnPropertyChanged(PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.PropertyName == nameof(Color)) base.OnPropertyChanged(new PropertyChangedEventArgs(nameof(Brush)));
        if (e.PropertyName != nameof(Brush)) Changed?.Invoke(this, EventArgs.Empty);
    }

    private void OnVariablesChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        foreach (var row in e.OldItems?.OfType<ApiVarRow>() ?? []) row.PropertyChanged -= OnRowChanged;
        foreach (var row in e.NewItems?.OfType<ApiVarRow>() ?? []) row.PropertyChanged += OnRowChanged;
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private void OnRowChanged(object? sender, PropertyChangedEventArgs e) => Changed?.Invoke(this, EventArgs.Empty);

    public ApiEnvironment ToEnvironment() => new()
    {
        Name = Name.Trim(), Color = Color.Trim(), Protected = Protected, Insecure = Insecure,
        Variables = Variables.Where(v => v.Name.Trim().Length > 0)
            .Select(v => new ApiVariable { Name = v.Name.Trim(), Value = v.Secret ? "" : v.Value, Secret = v.Secret }).ToList(),
        Login = new ApiLogin { Url = LoginUrl.Trim(), User = LoginUser.Trim(), Body = LoginBody, TokenField = TokenField.Trim() },
    };

    /// <summary>The variables as typed here (secret values included), for "Test login".</summary>
    public Func<string, string?> Lookup()
    {
        var values = Variables.Where(v => v.Name.Trim().Length > 0).GroupBy(v => v.Name.Trim()).ToDictionary(g => g.Key, g => g.First().Value);
        var now = DateTimeOffset.Now;
        return name => values.TryGetValue(name, out var v) && v.Length > 0 ? v : ApiText.Automatic(name, now);
    }
}

/// <summary>
/// The API settings of a project (a tab): environments with their variables, login and signing secret; the
/// collections folder, the signature header and the timeout. Saved to project.json, secrets to the app's database.
/// </summary>
public sealed partial class ApiSettingsTabViewModel : TabViewModel, ISelfSavingTab
{
    private readonly IApiHost _host;
    private bool _loading = true;

    private ApiSettingsTabViewModel(IApiHost host, string root) : base(null, false)
    {
        _host = host;
        ProjectRoot = root;
        Environments.CollectionChanged += (_, e) =>
        {
            foreach (var env in e.OldItems?.OfType<ApiEnvEditViewModel>() ?? []) env.Changed -= OnChanged;
            foreach (var env in e.NewItems?.OfType<ApiEnvEditViewModel>() ?? []) env.Changed += OnChanged;
            OnChanged(this, EventArgs.Empty);
        };
    }

    public static async Task<ApiSettingsTabViewModel> CreateAsync(IApiHost host, string root, ApiSettings settings)
    {
        var tab = new ApiSettingsTabViewModel(host, root)
        {
            CollectionsFolder = settings.CollectionsFolder,
            SignatureHeader = settings.SignatureHeader,
            TimeoutSeconds = settings.EffectiveTimeout,
        };
        foreach (var env in settings.Environments)
        {
            var edit = new ApiEnvEditViewModel
            {
                OriginalName = env.Name, Name = env.Name, Color = env.Color, Protected = env.Protected, Insecure = env.Insecure,
                LoginUrl = env.Login.Url, LoginUser = env.Login.User, LoginBody = env.Login.Body, TokenField = env.Login.TokenField,
            };
            if (host.Store is { } store)
            {
                edit.LoginPassword = await store.GetSecretAsync(root, env.Name, "login") ?? "";
                edit.HmacSecret = await store.GetSecretAsync(root, env.Name, "hmac") ?? "";
            }
            foreach (var v in env.Variables)
            {
                var value = v.Value;
                if (v.Secret)
                {
                    edit.OriginalSecretVariables.Add(v.Name);
                    if (host.Store is { } s) value = await s.GetSecretAsync(root, env.Name, "var:" + v.Name) ?? "";
                }
                edit.Variables.Add(new ApiVarRow { Name = v.Name, Value = value, Secret = v.Secret });
            }
            tab.Environments.Add(edit);
        }
        tab.SelectedEnvironment = tab.Environments.FirstOrDefault(e => e.Name == host.EnvironmentFor(root)?.Name) ?? tab.Environments.FirstOrDefault();
        tab._loading = false;
        tab.IsDirty = false;
        return tab;
    }

    public string ProjectRoot { get; }

    public override string Title => Loc.Instance.Plain("Api_SettingsTitle");

    public override string Header => IsDirty ? $"{Title} ●" : Title;

    public ObservableCollection<ApiEnvEditViewModel> Environments { get; } = [];

    [ObservableProperty] private ApiEnvEditViewModel? _selectedEnvironment;
    [ObservableProperty] private string _collectionsFolder = "";
    [ObservableProperty] private string _signatureHeader = "";
    [ObservableProperty] private decimal? _timeoutSeconds = 30;
    [ObservableProperty] private bool _isDirty;
    [ObservableProperty] private string? _message;
    [ObservableProperty] private bool _messageIsError;

    public bool HasSelection => SelectedEnvironment is not null;

    public string SignaturePlaceholder => ApiSettings.DefaultSignatureHeader;
    public string FolderPlaceholder => ApiSettings.DefaultFolder;
    public string LoginBodyPlaceholder => ApiLogin.DefaultBody;

    /// <summary>Colours offered for environments.</summary>
    public IReadOnlyList<string> Palette { get; } = ["#2EA043", "#3B82F6", "#8E6CC9", "#D29922", "#E8743B", "#D13438", "#6E7681"];

    partial void OnSelectedEnvironmentChanged(ApiEnvEditViewModel? value) => OnPropertyChanged(nameof(HasSelection));
    partial void OnCollectionsFolderChanged(string value) => OnChanged(this, EventArgs.Empty);
    partial void OnSignatureHeaderChanged(string value) => OnChanged(this, EventArgs.Empty);
    partial void OnTimeoutSecondsChanged(decimal? value) => OnChanged(this, EventArgs.Empty);
    partial void OnIsDirtyChanged(bool value) => OnPropertyChanged(nameof(Header));

    private void OnChanged(object? sender, EventArgs e)
    {
        if (!_loading) IsDirty = true;
    }

    private void Say(string text, bool error = false)
    {
        Message = text;
        MessageIsError = error;
    }

    [RelayCommand]
    private void AddEnvironment()
    {
        var name = Loc.Instance.Plain("Api_NewEnvironment");
        var n = 2;
        var candidate = name;
        while (Environments.Any(e => e.Name == candidate)) candidate = $"{name} {n++}";
        var env = new ApiEnvEditViewModel { Name = candidate, Color = Palette[Environments.Count % Palette.Count] };
        // The same variable names as the selected one (empty values), so each environment fills them in.
        foreach (var v in SelectedEnvironment?.Variables ?? [])
            env.Variables.Add(new ApiVarRow { Name = v.Name, Secret = v.Secret });
        Environments.Add(env);
        SelectedEnvironment = env;
    }

    [RelayCommand]
    private async Task RemoveEnvironment()
    {
        if (SelectedEnvironment is not { } env) return;
        if (!await _host.Dialogs.ConfirmAsync(Loc.Instance.Plain("Api_RemoveEnvTitle"),
                Loc.Instance.Format("Api_RemoveEnvQuestion", env.Name), Loc.Instance.Plain("Api_Delete")))
            return;
        var index = Environments.IndexOf(env);
        Environments.Remove(env);
        SelectedEnvironment = Environments.Count == 0 ? null : Environments[Math.Clamp(index, 0, Environments.Count - 1)];
    }

    [RelayCommand]
    private void MoveEnvironmentUp()
    {
        if (SelectedEnvironment is not { } env || Environments.IndexOf(env) is var i && i <= 0) return;
        Environments.Move(i, i - 1);
    }

    [RelayCommand]
    private void AddVariable() => SelectedEnvironment?.Variables.Add(new ApiVarRow());

    [RelayCommand]
    private void RemoveVariable(ApiVarRow? row)
    {
        if (row is not null) SelectedEnvironment?.Variables.Remove(row);
    }

    [RelayCommand]
    private void SetColor(string? color)
    {
        if (SelectedEnvironment is { } env && color is not null) env.Color = color;
    }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(TestLoginCommand))]
    private bool _isTesting;

    private bool CanTest => !IsTesting;

    /// <summary>Logs in with the selected environment as typed here; the token is kept for its requests.</summary>
    [RelayCommand(CanExecute = nameof(CanTest))]
    private async Task TestLogin()
    {
        if (SelectedEnvironment is not { } env) return;
        var lookup = env.Lookup();
        var login = env.ToEnvironment().Login;
        var user = ApiText.Substitute(login.User, lookup);
        var target = new ApiLoginTarget(ApiText.Substitute(login.Url, lookup), user,
            ApiText.LoginBody(login, user, env.LoginPassword, lookup), login.TokenField);
        IsTesting = true;
        Say(Loc.Instance.Plain("Api_LoginTesting"));
        try
        {
            var timeout = TimeSpan.FromSeconds(TimeoutSeconds is > 0 and <= 3600 ? (double)TimeoutSeconds.Value : 30);
            var token = await _host.Sender.LoginAsync(target, env.Insecure, timeout, CancellationToken.None);
            if (env.OriginalName is { } name && name == env.Name.Trim())
                _host.Sender.KeepToken(MainWindowViewModel.TokenKey(ProjectRoot, name), token);
            Say(Loc.Instance.Format("Api_LoginOk", ApiText.Mask(token)));
        }
        catch (ApiLoginException e)
        {
            Say(ApiRequestTabViewModel.LoginProblemText(e, env.Name), error: true);
        }
        catch (OperationCanceledException)
        {
            Say(Loc.Instance.Plain("Api_Timeout"), error: true);
        }
        finally
        {
            IsTesting = false;
        }
    }

    [RelayCommand]
    private Task Save() => SaveAsync();

    public async Task<bool> SaveAsync()
    {
        var names = Environments.Select(e => e.Name.Trim()).ToList();
        if (names.Any(n => n.Length == 0))
        {
            Say(Loc.Instance.Plain("Api_EnvNameEmpty"), error: true);
            return false;
        }
        if (names.GroupBy(n => n).FirstOrDefault(g => g.Count() > 1) is { } dup)
        {
            Say(Loc.Instance.Format("Api_EnvNameRepeated", dup.Key), error: true);
            return false;
        }
        foreach (var env in Environments)
        {
            var dupVar = env.Variables.Where(v => v.Name.Trim().Length > 0).GroupBy(v => v.Name.Trim()).FirstOrDefault(g => g.Count() > 1);
            if (dupVar is not null)
            {
                Say(Loc.Instance.Format("Api_VarRepeated", dupVar.Key, env.Name), error: true);
                return false;
            }
        }

        var settings = new ApiSettings
        {
            CollectionsFolder = CollectionsFolder.Trim(),
            SignatureHeader = SignatureHeader.Trim(),
            TimeoutSeconds = TimeoutSeconds is > 0 and <= 3600 ? (int)TimeoutSeconds.Value : 30,
            Environments = Environments.Select(e => e.ToEnvironment()).ToList(),
        };

        var activeBefore = _host.EnvironmentFor(ProjectRoot)?.Name;
        if (_host.Store is { } store)
        {
            var original = _host.SettingsFor(ProjectRoot)?.Environments.Select(e => e.Name).ToHashSet() ?? [];
            var kept = Environments.Where(e => e.OriginalName is not null).Select(e => e.OriginalName!).ToHashSet();
            foreach (var gone in original.Where(n => !kept.Contains(n)))
                await store.RenameEnvironmentAsync(ProjectRoot, gone, null);
            // Renames in two steps, so swapping two names doesn't lose either.
            var renamed = Environments.Where(e => e.OriginalName is not null && e.OriginalName != e.Name.Trim()).ToList();
            foreach (var env in renamed) await store.RenameEnvironmentAsync(ProjectRoot, env.OriginalName!, "\u0001" + env.OriginalName);
            foreach (var env in renamed) await store.RenameEnvironmentAsync(ProjectRoot, "\u0001" + env.OriginalName, env.Name.Trim());
            foreach (var env in Environments)
            {
                var name = env.Name.Trim();
                if (env.OriginalName is null) await store.RenameEnvironmentAsync(ProjectRoot, name, null); // leftovers of an old one
                await store.SetSecretAsync(ProjectRoot, name, "login", env.LoginPassword);
                await store.SetSecretAsync(ProjectRoot, name, "hmac", env.HmacSecret);
                var secrets = env.Variables.Where(v => v.Secret && v.Name.Trim().Length > 0).ToList();
                foreach (var v in secrets) await store.SetSecretAsync(ProjectRoot, name, "var:" + v.Name.Trim(), v.Value);
                foreach (var old in env.OriginalSecretVariables.Where(o => secrets.All(v => v.Name.Trim() != o)))
                    await store.SetSecretAsync(ProjectRoot, name, "var:" + old, "");
            }
        }
        if (!await _host.SaveApiSettingsAsync(ProjectRoot, settings)) return false;

        foreach (var env in Environments)
        {
            if (activeBefore is not null && env.OriginalName == activeBefore) _host.SetEnvironment(ProjectRoot, env.Name.Trim());
            env.OriginalName = env.Name.Trim();
            env.OriginalSecretVariables.Clear();
            foreach (var v in env.Variables.Where(v => v.Secret && v.Name.Trim().Length > 0)) env.OriginalSecretVariables.Add(v.Name.Trim());
        }
        IsDirty = false;
        Say(Loc.Instance.Plain("Api_SettingsSaved"));
        _host.SetStatus(Loc.Instance.Plain("Api_SettingsSaved"));
        return true;
    }

    protected override void RefreshTexts()
    {
        base.RefreshTexts();
        OnPropertyChanged(nameof(Header));
    }
}
