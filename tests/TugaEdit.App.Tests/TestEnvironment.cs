using Avalonia.Controls;
using Microsoft.Extensions.DependencyInjection;
using TugaEdit.App.Services;
using TugaEdit.App.ViewModels;
using TugaEdit.Core;
using TugaEdit.Core.Services;
using TugaEdit.Core.Settings;
using TugaEdit.Data;

namespace TugaEdit.App.Tests;

/// <summary>A main view model wired to a throw-away DB and folder (no real dialogs).</summary>
public sealed class TestEnvironment : IDisposable
{
    public DirectoryInfo Dir { get; } = Directory.CreateTempSubdirectory("tugaedit-vm");
    public WebPreviewServer Server { get; } = new();
    public FakeDialogs Dialogs { get; } = new();
    public SettingsService Settings { get; private set; } = default!;
    public EditorConfigService EditorConfig { get; private set; } = default!;

    public async Task<MainWindowViewModel> CreateViewModelAsync()
    {
        var db = new SqliteDatabase(Path.Combine(Dir.FullName, "test.db"));
        await db.InitializeAsync();
        Settings = new SettingsService(new SettingsRepository(db));
        await Settings.UpdateAsync(s => s.ShowWebPreview = false);

        EditorConfig = new EditorConfigService(Settings);
        EditorConfig.Load();
        // Views (EditorView) resolve their services from App.Services.
        App.Services = new ServiceCollection()
            .AddSingleton(EditorConfig).AddSingleton(Settings)
            .BuildServiceProvider();
        var fileTypes = new FileTypeRegistry();
        fileTypes.Load(Path.Combine(AppPaths.DefaultConfigDirectory, "file-types.json"), EditorConfig.TextExtensions);

        var vm = new MainWindowViewModel(Dialogs, new RecentFilesRepository(db), new FileHistoryRepository(db),
            Settings, fileTypes, EditorConfig, Server, new DbSecretsRepository(db), Lsp, new ApiStore(db), _ => new HttpClient(Http, false));
        await vm.Initialization;
        _viewModels.Add(vm);
        return vm;
    }

    private readonly List<MainWindowViewModel> _viewModels = [];

    /// <summary>What the API page's requests reach (no network in tests).</summary>
    public FakeHttp Http { get; } = new();

    /// <summary>Language servers for the view model (tests give one with in-process fake servers); none by default.</summary>
    public TugaEdit.Core.Lsp.LspManager? Lsp { get; set; }

    /// <summary>A second view model over the same DB, as if the app were restarted.</summary>
    public async Task<MainWindowViewModel> RestartAsync()
    {
        var db = new SqliteDatabase(Path.Combine(Dir.FullName, "test.db"));
        Settings = new SettingsService(new SettingsRepository(db));
        await Settings.LoadAsync();
        EditorConfig = new EditorConfigService(Settings);
        EditorConfig.Load();
        var fileTypes = new FileTypeRegistry();
        fileTypes.Load(Path.Combine(AppPaths.DefaultConfigDirectory, "file-types.json"), EditorConfig.TextExtensions);
        var vm = new MainWindowViewModel(Dialogs, new RecentFilesRepository(db), new FileHistoryRepository(db),
            Settings, fileTypes, EditorConfig, Server, new DbSecretsRepository(db), null, new ApiStore(db), _ => new HttpClient(Http, false));
        await vm.Initialization;
        return vm;
    }

    public string CreateFolder(string name)
    {
        var path = Path.Combine(Dir.FullName, name);
        Directory.CreateDirectory(path);
        return path;
    }

    public string CreateFile(string name, string content = "x")
    {
        var path = Path.Combine(Dir.FullName, name);
        File.WriteAllText(path, content);
        return path;
    }

    public void Dispose()
    {
        Server.Dispose();
        // Tabs hold files open (query tabs keep their SQLite connection): Windows cannot delete those.
        foreach (var tab in _viewModels.SelectMany(v => v.Projects).SelectMany(p => p.Tabs).ToList()) tab.Dispose();
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        DeleteTree(Dir.FullName);
    }

    /// <summary>Windows: git leaves read-only object files, and SQLite may release its file a moment later.</summary>
    private static void DeleteTree(string path)
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                foreach (var file in Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories))
                    File.SetAttributes(file, FileAttributes.Normal);
                Directory.Delete(path, recursive: true);
                return;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException && attempt < 10)
            {
                Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
                GC.Collect();
                GC.WaitForPendingFinalizers();
                Thread.Sleep(100);
            }
        }
    }
}

public sealed class FakeDialogs : IDialogService
{
    public SaveChoice Answer { get; set; } = SaveChoice.Cancel;
    public int Asked { get; private set; }

    public Task<SaveChoice> AskSaveChangesAsync(string fileName)
    {
        Asked++;
        return Task.FromResult(Answer);
    }

    public OpenFolderChoice FolderAnswer { get; set; } = OpenFolderChoice.NewProject;
    public int FolderAsked { get; private set; }

    public Task<OpenFolderChoice> AskOpenFolderModeAsync(string currentProject, string newFolder)
    {
        FolderAsked++;
        return Task.FromResult(FolderAnswer);
    }

    public bool ConfirmAnswer { get; set; } = true;
    public List<string> Confirmations { get; } = [];

    public Task<bool> ConfirmAsync(string title, string message, string? confirmText = null)
    {
        Confirmations.Add(message);
        return Task.FromResult(ConfirmAnswer);
    }

    public string? TextAnswer { get; set; }

    /// <summary>Answers for questions asked one after the other (then <see cref="TextAnswer"/>).</summary>
    public Queue<string?> TextAnswers { get; } = new();

    public Task<string?> AskTextAsync(string title, string prompt, string initial = "") =>
        Task.FromResult(TextAnswers.Count > 0 ? TextAnswers.Dequeue() : TextAnswer);

    public FindInFilesViewModel? FindInFiles { get; private set; }
    public void ShowFindInFiles(FindInFilesViewModel viewModel) => FindInFiles = viewModel;

    /// <summary>Changes the run configuration as the user would, then answers Save (true) or Cancel.</summary>
    public Func<RunConfigViewModel, bool>? RunConfigAnswer { get; set; }
    public Task<bool> ShowRunConfigAsync(RunConfigViewModel viewModel) => Task.FromResult(RunConfigAnswer?.Invoke(viewModel) ?? false);

    /// <summary>Fills in the link dialog as the user would, then answers Save (true) or Cancel.</summary>
    public Func<LinkEditViewModel, bool>? LinkAnswer { get; set; }
    public Task<bool> EditLinkAsync(LinkEditViewModel viewModel) => Task.FromResult(LinkAnswer?.Invoke(viewModel) ?? false);

    public string? Clipboard { get; private set; }
    public Func<DbConnectionEditViewModel, bool>? DbConnectionAnswer { get; set; }
    public Task<bool> EditDbConnectionAsync(DbConnectionEditViewModel viewModel) => Task.FromResult(DbConnectionAnswer?.Invoke(viewModel) ?? false);

    public PasswordAnswer? PasswordAnswer { get; set; }
    public int PasswordQuestions { get; private set; }
    public Task<PasswordAnswer?> AskPasswordAsync(string title, string prompt)
    {
        PasswordQuestions++;
        return Task.FromResult(PasswordAnswer);
    }

    public Task SetClipboardTextAsync(string text) { Clipboard = text; return Task.CompletedTask; }

    public List<string> Opened { get; } = [];
    public void OpenWithSystem(string target) => Opened.Add(target);

    public List<string> Messages { get; } = [];
    public Task ShowMessageAsync(string title, string message) { Messages.Add(message); return Task.CompletedTask; }

    public void Attach(Window owner) { }
    /// <summary>What the open / save file pickers answer (null = cancelled).</summary>
    public string? OpenFileAnswer { get; set; }
    public string? SaveFileAnswer { get; set; }
    public Task<string?> PickFileToOpenAsync(string title) => Task.FromResult(OpenFileAnswer);
    public Task<string?> PickFolderAsync(string title) => Task.FromResult<string?>(null);
    public Task<string?> PickFileToSaveAsync(string title, string suggestedName) => Task.FromResult(SaveFileAnswer);
    public Task<string?> PickApplicationAsync(string title) => Task.FromResult<string?>(null);
    public Task ShowSettingsAsync(SettingsViewModel viewModel) => Task.CompletedTask;
    public Task ShowAboutAsync() => Task.CompletedTask;
}

/// <summary>An HTTP server in memory: answers with <see cref="Handler"/> and remembers what it got.</summary>
public sealed class FakeHttp : HttpMessageHandler
{
    public sealed record Received(string Method, string Url, Dictionary<string, string> Headers, string Body);

    public List<Received> Requests { get; } = [];

    /// <summary>The answer for a request (default: 200 with {"ok": true}).</summary>
    public Func<Received, HttpResponseMessage>? Handler { get; set; }

    public static HttpResponseMessage Json(string json, System.Net.HttpStatusCode status = System.Net.HttpStatusCode.OK) =>
        new(status) { Content = new StringContent(json, System.Text.Encoding.UTF8, "application/json") };

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var headers = request.Headers.Concat(request.Content?.Headers ?? Enumerable.Empty<KeyValuePair<string, IEnumerable<string>>>())
            .ToDictionary(h => h.Key, h => string.Join(", ", h.Value), StringComparer.OrdinalIgnoreCase);
        var body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellationToken);
        var received = new Received(request.Method.Method, request.RequestUri!.ToString(), headers, body);
        Requests.Add(received);
        var response = Handler?.Invoke(received) ?? Json("{\"ok\": true}");
        response.RequestMessage ??= request;
        return response;
    }
}
