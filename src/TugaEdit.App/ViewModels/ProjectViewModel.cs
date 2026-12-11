using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using TugaEdit.App.Localization;

namespace TugaEdit.App.ViewModels;

/// <summary>
/// One open project: a folder with its own explorer, open tabs and consoles. Switching project in
/// the window swaps all of them at once; the shells of background projects keep running.
/// </summary>
public sealed partial class ProjectViewModel : ViewModelBase, IDisposable
{
    public ProjectViewModel(string? rootFolder, double consoleFontSize)
    {
        Console = new ConsoleViewModel(() => RootFolder ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile))
        {
            FontSize = consoleFontSize,
        };
        if (rootFolder is not null) SetRoot(rootFolder);
        Loc.Instance.PropertyChanged += OnLanguageChanged;
    }

    /// <summary>Folder of the project; null for the initial "no folder" project.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Name))]
    private string? _rootFolder;

    /// <summary>Highlighted in the project switcher.</summary>
    [ObservableProperty]
    private bool _isActive;

    public string Name
    {
        get
        {
            if (RootFolder is null) return Loc.Instance.Plain("Project_NoFolder");
            var name = Path.GetFileName(RootFolder.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            return string.IsNullOrEmpty(name) ? RootFolder : name;
        }
    }

    public ObservableCollection<TabViewModel> Tabs { get; } = [];
    public ObservableCollection<FileNodeViewModel> ExplorerRoots { get; } = [];
    public ConsoleViewModel Console { get; }

    // Plain state, exposed to the window through MainWindowViewModel while the project is active.
    public TabViewModel? ActiveTab { get; set; }
    public FileNodeViewModel? SelectedNode { get; set; }

    public void SetRoot(string path)
    {
        RootFolder = path;
        SelectedNode = null;
        ExplorerRoots.Clear();
        ExplorerRoots.Add(new FileNodeViewModel(path, isDirectory: true) { IsExpanded = true });
    }

    public void ClearRoot()
    {
        RootFolder = null;
        SelectedNode = null;
        ExplorerRoots.Clear();
    }

    private void OnLanguageChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e) =>
        OnPropertyChanged(nameof(Name));

    public void Dispose() => Loc.Instance.PropertyChanged -= OnLanguageChanged;
}
