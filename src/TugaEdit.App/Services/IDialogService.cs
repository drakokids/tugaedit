using Avalonia.Controls;
using TugaEdit.App.ViewModels;

namespace TugaEdit.App.Services;

public enum SaveChoice { Save, DontSave, Cancel }

/// <summary>Opening a folder while a project is open: replace it, or open one more project.</summary>
public enum OpenFolderChoice { Replace, NewProject, Cancel }

public interface IDialogService
{
    void Attach(Window owner);
    Task<string?> PickFileToOpenAsync(string title);
    Task<string?> PickFolderAsync(string title);
    Task<string?> PickFileToSaveAsync(string title, string suggestedName);

    /// <summary>An application: a .app bundle on macOS, an executable elsewhere.</summary>
    Task<string?> PickApplicationAsync(string title);

    Task ShowSettingsAsync(SettingsViewModel viewModel);
    Task ShowAboutAsync();

    /// <summary>"Save changes to X?" with Save / Don't save / Cancel.</summary>
    Task<SaveChoice> AskSaveChangesAsync(string fileName);

    /// <summary>"Replace project X or open Y as a new project?"</summary>
    Task<OpenFolderChoice> AskOpenFolderModeAsync(string currentProject, string newFolder);

    /// <summary>A yes/no question; true when <paramref name="confirmText"/> (default "OK") is pressed.</summary>
    Task<bool> ConfirmAsync(string title, string message, string? confirmText = null);

    /// <summary>One line of text (e.g. "Go to line"); null when cancelled.</summary>
    Task<string?> AskTextAsync(string title, string prompt, string initial = "");

    /// <summary>A message with only OK (e.g. git's error output, shown as git wrote it).</summary>
    Task ShowMessageAsync(string title, string message);

    /// <summary>Adds or edits a Docs link; true when saved.</summary>
    Task<bool> EditLinkAsync(LinkEditViewModel viewModel);

    /// <summary>Adds or edits a database connection; true when saved.</summary>
    Task<bool> EditDbConnectionAsync(DbConnectionEditViewModel viewModel);

    /// <summary>A database password; null when cancelled.</summary>
    Task<PasswordAnswer?> AskPasswordAsync(string title, string prompt);

    Task SetClipboardTextAsync(string text);

    /// <summary>Opens a URL in the default browser or a folder in the system's file manager.</summary>
    void OpenWithSystem(string target);

    /// <summary>Run > Configure: edits the build/run profiles; true when saved.</summary>
    Task<bool> ShowRunConfigAsync(RunConfigViewModel viewModel);

    /// <summary>Shows the find-in-files window (not modal; one window, brought to front).</summary>
    void ShowFindInFiles(FindInFilesViewModel viewModel);
}

/// <summary>A password typed by the user, and whether to keep it in the app's database.</summary>
public sealed record PasswordAnswer(string Password, bool Remember);
