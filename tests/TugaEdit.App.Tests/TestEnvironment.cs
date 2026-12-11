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
            Settings, fileTypes, EditorConfig, Server);
        await vm.Initialization;
        return vm;
    }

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
            Settings, fileTypes, EditorConfig, Server);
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
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        Dir.Delete(recursive: true);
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

    public void Attach(Window owner) { }
    public Task<string?> PickFileToOpenAsync(string title) => Task.FromResult<string?>(null);
    public Task<string?> PickFolderAsync(string title) => Task.FromResult<string?>(null);
    public Task<string?> PickFileToSaveAsync(string title, string suggestedName) => Task.FromResult<string?>(null);
    public Task<string?> PickApplicationAsync(string title) => Task.FromResult<string?>(null);
    public Task ShowSettingsAsync(SettingsViewModel viewModel) => Task.CompletedTask;
    public Task ShowAboutAsync() => Task.CompletedTask;
}
