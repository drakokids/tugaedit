using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using TugaEdit.App.Localization;
using TugaEdit.Core.Database;

namespace TugaEdit.App.ViewModels;

/// <summary>Add / edit a database connection of the project. The password goes to the app's database, never to project.json.</summary>
public sealed partial class DbConnectionEditViewModel : ViewModelBase
{
    private readonly IReadOnlyCollection<string> _otherNames;
    private readonly Func<DbConnectionInfo, string?, Task<string?>>? _tester;

    /// <param name="otherNames">Names of the project's other connections (must stay unique).</param>
    /// <param name="hasStoredPassword">A password is already remembered (empty field = keep it).</param>
    /// <param name="tester">Tries a connection; returns null when it works, else the error.</param>
    public DbConnectionEditViewModel(DbConnectionInfo info, bool isNew, IReadOnlyCollection<string> otherNames, bool hasStoredPassword,
        Func<DbConnectionInfo, string?, Task<string?>>? tester = null)
    {
        IsNew = isNew;
        _otherNames = otherNames;
        _tester = tester;
        HasStoredPassword = hasStoredPassword;
        _name = info.Name;
        _engineIndex = (int)info.Engine;
        _host = info.Host;
        _port = info.Port > 0 ? info.Port.ToString() : "";
        _database = info.Database;
        _user = info.User;
        _file = info.File;
        _options = info.Options;
        _rememberPassword = isNew || hasStoredPassword;
    }

    public bool IsNew { get; }
    public bool HasStoredPassword { get; }

    public IReadOnlyList<string> Engines { get; } =
        Enum.GetValues<DbEngine>().Select(DbConnectionInfo.EngineName).ToList();

    [ObservableProperty] private string _name;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Engine), nameof(IsSqlite), nameof(IsServer), nameof(PortHint))]
    private int _engineIndex;

    [ObservableProperty] private string _host;
    [ObservableProperty] private string _port;
    [ObservableProperty] private string _database;
    [ObservableProperty] private string _user;
    [ObservableProperty] private string _password = "";
    [ObservableProperty] private bool _rememberPassword;
    [ObservableProperty] private string _file;
    [ObservableProperty] private string _options;
    [ObservableProperty] private string? _error;
    [ObservableProperty] private string? _testResult;
    [ObservableProperty] private bool _testOk;
    [ObservableProperty] private bool _isTesting;

    public DbEngine Engine => (DbEngine)Math.Clamp(EngineIndex, 0, 3);
    public bool IsSqlite => Engine == DbEngine.Sqlite;
    public bool IsServer => !IsSqlite;
    public string PortHint => DbConnectionInfo.DefaultPort(Engine).ToString();

    public string PasswordHint => HasStoredPassword ? Loc.Instance.Plain("Db_PasswordKeep") : "";

    /// <summary>Set by the window: closes it with the result.</summary>
    public Action<bool>? Close { get; set; }

    public bool Validate()
    {
        var name = Name.Trim();
        Error = name.Length == 0 ? Loc.Instance.Plain("Db_NameRequired")
            : _otherNames.Contains(name, StringComparer.OrdinalIgnoreCase) ? Loc.Instance.Format("Db_NameTaken", name)
            : IsSqlite && File.Trim().Length == 0 ? Loc.Instance.Plain("Db_FileRequired")
            : Port.Trim().Length > 0 && !(int.TryParse(Port.Trim(), out var p) && p is > 0 and < 65536) ? Loc.Instance.Plain("Db_PortInvalid")
            : null;
        return Error is null;
    }

    [RelayCommand]
    private void Save()
    {
        if (Validate()) Close?.Invoke(true);
    }

    [RelayCommand]
    private void Cancel() => Close?.Invoke(false);

    [RelayCommand]
    private async Task Test()
    {
        if (_tester is null || !Validate()) return;
        IsTesting = true;
        TestResult = Loc.Instance.Plain("Db_Testing");
        TestOk = false;
        try
        {
            var error = await _tester(ToInfo(), PasswordForTest);
            TestOk = error is null;
            TestResult = error ?? Loc.Instance.Plain("Db_TestOk");
        }
        finally
        {
            IsTesting = false;
        }
    }

    /// <summary>The typed password, or null to use the one remembered.</summary>
    public string? PasswordForTest => Password.Length > 0 || !HasStoredPassword ? Password : null;

    public DbConnectionInfo ToInfo() => new()
    {
        Name = Name.Trim(),
        Engine = Engine,
        Host = IsSqlite ? "" : Host.Trim(),
        Port = IsSqlite || !int.TryParse(Port.Trim(), out var port) ? 0 : port,
        Database = IsSqlite ? "" : Database.Trim(),
        User = IsSqlite ? "" : User.Trim(),
        File = IsSqlite ? File.Trim() : "",
        Options = Options.Trim(),
    };
}
