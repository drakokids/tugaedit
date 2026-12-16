using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using TugaEdit.App.Localization;
using TugaEdit.App.Services;
using TugaEdit.Core;
using TugaEdit.Core.Models;
using TugaEdit.Core.Settings;

namespace TugaEdit.App.ViewModels;

public sealed partial class SettingsViewModel : ViewModelBase
{
    private readonly SettingsService _settings;
    private readonly IDialogService _dialogs;

    public SettingsViewModel(SettingsService settings, IDialogService dialogs, Action openConfigFolder, Action reloadConfig)
    {
        _settings = settings;
        _dialogs = dialogs;
        OpenConfigFolderCommand = new RelayCommand(openConfigFolder);
        ReloadConfigCommand = new RelayCommand(reloadConfig);

        foreach (var category in Enum.GetValues<FileCategory>().Where(c => c != FileCategory.Text))
            ExternalApps.Add(new ExternalAppRow(category, settings.Current.GetExternalApp(category) ?? "", dialogs));

        _phpExecutable = settings.Current.PhpExecutable;
        _enableLanguageServers = settings.Current.EnableLanguageServers;
        _uiFontSize = (decimal)settings.Current.UiFontSize;
        _editorFontSize = (decimal)settings.Current.EditorFontSize;
        _consoleFontSize = (decimal)settings.Current.ConsoleFontSize;
    }

    public decimal MinFontSize => (decimal)AppSettings.MinFontSize;
    public decimal MaxFontSize => (decimal)AppSettings.MaxFontSize;

    // decimal? because that's what NumericUpDown binds to (null while the box is empty).
    [ObservableProperty]
    private decimal? _uiFontSize;

    [ObservableProperty]
    private decimal? _editorFontSize;

    [ObservableProperty]
    private decimal? _consoleFontSize;

    public ObservableCollection<ExternalAppRow> ExternalApps { get; } = [];

    [ObservableProperty]
    private string _phpExecutable;

    public string ConfigDirectory => AppPaths.ConfigDirectory;

    // ---- language servers (LSP)

    [ObservableProperty]
    private bool _enableLanguageServers;

    /// <summary>The servers started so far (from the main window); empty until a file that needs one is opened.</summary>
    public ObservableCollection<LspServerRowViewModel> LanguageServers { get; init; } = [];

    public bool HasLanguageServerRows => LanguageServers.Count > 0;

    /// <summary>Turns the servers on/off in the open window.</summary>
    public Func<bool, Task>? ApplyLanguageServers { get; init; }

    public IAsyncRelayCommand? RestartLanguageServersCommand { get; init; }

    public IRelayCommand OpenConfigFolderCommand { get; }
    public IRelayCommand ReloadConfigCommand { get; }

    /// <summary>Set by the window: closes it with the given result.</summary>
    public Action<bool>? Close { get; set; }

    [RelayCommand]
    private async Task BrowsePhp()
    {
        var path = await _dialogs.PickApplicationAsync(Loc.Instance.Plain("Dialog_ChooseApp"));
        if (path is not null) PhpExecutable = path;
    }

    [RelayCommand]
    private async Task Save()
    {
        await _settings.UpdateAsync(s =>
        {
            s.ExternalApps = ExternalApps
                .Where(r => !string.IsNullOrWhiteSpace(r.AppPath))
                .ToDictionary(r => r.Category, r => r.AppPath.Trim());
            s.PhpExecutable = string.IsNullOrWhiteSpace(PhpExecutable) ? "php" : PhpExecutable.Trim();
            s.UiFontSize = Size(UiFontSize, s.UiFontSize);
            s.EditorFontSize = Size(EditorFontSize, s.EditorFontSize);
            s.ConsoleFontSize = Size(ConsoleFontSize, s.ConsoleFontSize);
        });
        if (EnableLanguageServers != _settings.Current.EnableLanguageServers)
        {
            await _settings.UpdateAsync(s => s.EnableLanguageServers = EnableLanguageServers);
            if (ApplyLanguageServers is not null) await ApplyLanguageServers(EnableLanguageServers);
        }
        Close?.Invoke(true);
    }

    [RelayCommand]
    private void Cancel() => Close?.Invoke(false);

    private static double Size(decimal? value, double current) =>
        value is { } v ? AppSettings.ClampFontSize((double)v) : current;
}

/// <summary>One row of the "External applications" table.</summary>
public sealed partial class ExternalAppRow(FileCategory category, string appPath, IDialogService dialogs) : ViewModelBase
{
    public FileCategory Category { get; } = category;

    public string Label => Loc.Instance.Plain($"Category_{Category}");

    [ObservableProperty]
    private string _appPath = appPath;

    [RelayCommand]
    private async Task Browse()
    {
        var path = await dialogs.PickApplicationAsync(Loc.Instance.Plain("Dialog_ChooseApp"));
        if (path is not null) AppPath = path;
    }

    [RelayCommand]
    private void Clear() => AppPath = "";
}
