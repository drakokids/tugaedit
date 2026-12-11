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
}
