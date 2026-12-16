using Avalonia.Input.Platform;
using Avalonia.Controls;
using Avalonia.Platform.Storage;
using TugaEdit.App.ViewModels;
using TugaEdit.App.Views;

namespace TugaEdit.App.Services;

/// <summary>Native file dialogs (via Avalonia's StorageProvider) and the app's modal windows.</summary>
public sealed class DialogService : IDialogService
{
    private Window? _owner;

    public void Attach(Window owner) => _owner = owner;

    private Window Owner => _owner ?? throw new InvalidOperationException("DialogService not attached to a window.");

    private IStorageProvider Storage => Owner.StorageProvider;

    public async Task<string?> PickFileToOpenAsync(string title)
    {
        var files = await Storage.OpenFilePickerAsync(new FilePickerOpenOptions { Title = title, AllowMultiple = false });
        return files.Count > 0 ? files[0].TryGetLocalPath() : null;
    }

    public async Task<string?> PickFolderAsync(string title)
    {
        var folders = await Storage.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = title, AllowMultiple = false });
        return folders.Count > 0 ? folders[0].TryGetLocalPath() : null;
    }

    public async Task<string?> PickFileToSaveAsync(string title, string suggestedName)
    {
        var file = await Storage.SaveFilePickerAsync(new FilePickerSaveOptions { Title = title, SuggestedFileName = suggestedName });
        return file?.TryGetLocalPath();
    }

    public async Task<string?> PickApplicationAsync(string title)
    {
        var startDir = OperatingSystem.IsMacOS() ? "/Applications"
            : OperatingSystem.IsWindows() ? Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles)
            : "/usr/bin";

        var files = await Storage.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = title,
            AllowMultiple = false,
            SuggestedStartLocation = await Storage.TryGetFolderFromPathAsync(startDir),
        });
        return files.Count > 0 ? files[0].TryGetLocalPath()?.TrimEnd('/') : null;
    }

    public async Task ShowSettingsAsync(SettingsViewModel viewModel)
    {
        var window = new SettingsWindow { DataContext = viewModel };
        viewModel.Close = result => window.Close(result);
        await window.ShowDialog<bool>(Owner);
    }

    public Task ShowAboutAsync() => new AboutWindow().ShowDialog(Owner);

    public async Task<SaveChoice> AskSaveChangesAsync(string fileName) =>
        await new ConfirmSaveWindow(fileName).ShowDialog<SaveChoice?>(Owner) ?? SaveChoice.Cancel;

    public async Task<bool> ConfirmAsync(string title, string message, string? confirmText = null) =>
        await new ConfirmWindow(title, message, confirmText).ShowDialog<bool?>(Owner) ?? false;

    public Task<string?> AskTextAsync(string title, string prompt, string initial = "") =>
        new InputWindow(title, prompt, initial).ShowDialog<string?>(Owner);

    public async Task<bool> ShowRunConfigAsync(RunConfigViewModel viewModel) =>
        await new RunConfigWindow { DataContext = viewModel }.ShowDialog<bool?>(Owner) ?? false;

    public Task ShowMessageAsync(string title, string message) =>
        new ConfirmWindow(title, message, null, showCancel: false).ShowDialog<bool?>(Owner);

    public async Task<bool> EditLinkAsync(LinkEditViewModel viewModel) =>
        await new LinkWindow { DataContext = viewModel }.ShowDialog<bool?>(Owner) ?? false;

    public async Task<bool> EditDbConnectionAsync(DbConnectionEditViewModel viewModel) =>
        await new DbConnectionWindow { DataContext = viewModel }.ShowDialog<bool?>(Owner) ?? false;

    public Task<PasswordAnswer?> AskPasswordAsync(string title, string prompt) =>
        new PasswordWindow(title, prompt).ShowDialog<PasswordAnswer?>(Owner);

    public async Task SetClipboardTextAsync(string text)
    {
        if (Owner.Clipboard is { } clipboard) await clipboard.SetTextAsync(text);
    }

    public void OpenWithSystem(string target) => TugaEdit.Core.Services.ExternalLauncher.Open(target);

    private FindInFilesWindow? _findInFiles;

    public void ShowFindInFiles(FindInFilesViewModel viewModel)
    {
        if (_findInFiles is null)
        {
            _findInFiles = new FindInFilesWindow();
            _findInFiles.Closed += (_, _) => _findInFiles = null;
        }
        _findInFiles.DataContext = viewModel;
        if (!_findInFiles.IsVisible) _findInFiles.Show(Owner);
        _findInFiles.Activate();
        _findInFiles.FocusSearch();
    }

    public async Task<OpenFolderChoice> AskOpenFolderModeAsync(string currentProject, string newFolder) =>
        await new OpenFolderWindow(currentProject, newFolder).ShowDialog<OpenFolderChoice?>(Owner) ?? OpenFolderChoice.Cancel;
}
