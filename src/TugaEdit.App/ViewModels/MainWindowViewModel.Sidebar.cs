using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.Input;
using TugaEdit.App.Localization;
using TugaEdit.Core.Projects;

namespace TugaEdit.App.ViewModels;

/// <summary>Sidebar pages (activity bar: Folder, Commit, Docs, Database, API) and the Docs page's links.</summary>
public sealed partial class MainWindowViewModel
{
    // ---- activity bar

    public SidebarMode SidebarMode
    {
        get => ActiveProject.SidebarMode;
        set
        {
            if (value == ActiveProject.SidebarMode) return;
            ActiveProject.SidebarMode = value;
            NotifySidebarMode();
            SchedulePersist();
            if (value == SidebarMode.Commit) _ = ActiveGit?.RefreshAsync();
        }
    }

    public bool IsFolderMode => SidebarMode == SidebarMode.Folder;
    public bool IsCommitMode => SidebarMode == SidebarMode.Commit;
    public bool IsDocsMode => SidebarMode == SidebarMode.Docs;
    public bool IsDatabaseMode => SidebarMode == SidebarMode.Database;
    public bool IsApiMode => SidebarMode == SidebarMode.Api;

    private void NotifySidebarMode()
    {
        OnPropertyChanged(nameof(SidebarMode));
        OnPropertyChanged(nameof(IsFolderMode));
        OnPropertyChanged(nameof(IsCommitMode));
        OnPropertyChanged(nameof(IsDocsMode));
        OnPropertyChanged(nameof(IsDatabaseMode));
        OnPropertyChanged(nameof(IsApiMode));
        OnGitFolderChanged();
    }

    [RelayCommand]
    private void ShowSidebar(string? mode)
    {
        if (Enum.TryParse<SidebarMode>(mode, ignoreCase: true, out var value)) SidebarMode = value;
    }

    // ---- Docs page

    /// <summary>The active project's links, grouped (in the order they first appear).</summary>
    public ObservableCollection<DocLinkGroup> DocGroups { get; } = [];

    public bool HasDocLinks => ActiveProject.Links.Count > 0;

    private void RebuildDocs()
    {
        DocGroups.Clear();
        foreach (var group in ActiveProject.Links.GroupBy(l => l.Group.Trim()))
            DocGroups.Add(new DocLinkGroup(group.Key, group.Select(l => new DocLinkViewModel(l, this)).ToList()));
        OnPropertyChanged(nameof(HasDocLinks));
    }

    /// <summary>A URL shown in the preview panel instead of the active file (until another file is chosen).</summary>
    private Uri? _pinnedPreview;

    [RelayCommand]
    private async Task AddLink()
    {
        if (RootFolder is null)
        {
            StatusText = Loc.Instance.Plain("Docs_NoFolder");
            return;
        }
        var editor = new LinkEditViewModel(new ProjectLink(), Groups(), isNew: true);
        if (!await _dialogs.EditLinkAsync(editor)) return;
        var links = CloneLinks();
        links.Add(editor.ToLink());
        await SaveLinksAsync(links);
    }

    [RelayCommand]
    private async Task EditLink(DocLinkViewModel? item)
    {
        if (item is null || IndexOf(item) is not (var index and >= 0)) return;
        var editor = new LinkEditViewModel(item.Link, Groups(), isNew: false);
        if (!await _dialogs.EditLinkAsync(editor)) return;
        var links = CloneLinks();
        links[index] = editor.ToLink();
        await SaveLinksAsync(links);
    }

    [RelayCommand]
    private async Task RemoveLink(DocLinkViewModel? item)
    {
        if (item is null || IndexOf(item) is not (var index and >= 0)) return;
        if (!await _dialogs.ConfirmAsync(Loc.Instance.Plain("Docs_RemoveTitle"),
                Loc.Instance.Format("Docs_RemoveQuestion", item.Title), Loc.Instance.Plain("Docs_Remove")))
            return;
        var links = CloneLinks();
        links.RemoveAt(index);
        await SaveLinksAsync(links);
    }

    [RelayCommand]
    private Task MoveLinkUp(DocLinkViewModel? item) => MoveLinkAsync(item, -1);

    [RelayCommand]
    private Task MoveLinkDown(DocLinkViewModel? item) => MoveLinkAsync(item, +1);

    /// <summary>Swaps with the previous/next link of the same group.</summary>
    private async Task MoveLinkAsync(DocLinkViewModel? item, int direction)
    {
        if (item is null || IndexOf(item) is not (var index and >= 0)) return;
        var links = CloneLinks();
        var group = links[index].Group.Trim();
        var other = index + direction;
        while (other >= 0 && other < links.Count && links[other].Group.Trim() != group) other += direction;
        if (other < 0 || other >= links.Count) return;
        (links[index], links[other]) = (links[other], links[index]);
        await SaveLinksAsync(links);
    }

    [RelayCommand]
    private async Task CopyLink(DocLinkViewModel? item)
    {
        if (item is null || RootFolder is not { } root) return;
        var text = item.IsFolder ? item.Link.ResolveFolder(root) : item.Link.ResolveUrl()?.ToString() ?? item.Link.Target;
        await _dialogs.SetClipboardTextAsync(text);
        StatusText = Loc.Instance.Format("Docs_Copied", text);
    }

    /// <summary>Shows a Docs/App link in the preview panel (which can then go full screen).</summary>
    [RelayCommand]
    private void PreviewLink(DocLinkViewModel? item)
    {
        if (item?.Link.ResolveUrl() is not { } url || item.IsFolder) return;
        _pinnedPreview = url;
        WebPreviewUri = null; // navigate again even when it is the same page
        if (ShowWebPreview) RefreshWebPreview();
        else ShowWebPreview = true;
        StatusText = url.ToString();
    }

    /// <summary>URL → default browser; folder → the system's file manager (Finder, Explorer, …).</summary>
    [RelayCommand]
    private void OpenLink(DocLinkViewModel? item)
    {
        if (item is null || RootFolder is not { } root) return;
        string target;
        if (item.IsFolder)
        {
            target = item.Link.ResolveFolder(root);
            if (!Directory.Exists(target))
            {
                StatusText = Loc.Instance.Format("Docs_FolderMissing", target);
                return;
            }
        }
        else if (item.Link.ResolveUrl() is { } url) target = url.ToString();
        else return;

        try
        {
            _dialogs.OpenWithSystem(target);
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            StatusText = e.Message;
        }
    }

    /// <summary>
    /// Folder link: inside the project it is selected in the explorer (Folder page); outside it is opened as a
    /// folder (asking whether to replace the project or add one).
    /// </summary>
    [RelayCommand]
    private async Task RevealLink(DocLinkViewModel? item)
    {
        if (item is not { IsFolder: true } || RootFolder is not { } root) return;
        var folder = item.Link.ResolveFolder(root);
        if (!Directory.Exists(folder))
        {
            StatusText = Loc.Instance.Format("Docs_FolderMissing", folder);
            return;
        }
        if (IsInside(root, folder))
        {
            SidebarMode = SidebarMode.Folder;
            RevealInExplorer(folder);
        }
        else
        {
            await OpenFolderAsync(folder);
        }
    }

    /// <summary>The default action (double click): preview a URL, reveal a folder.</summary>
    [RelayCommand]
    private Task ActivateLink(DocLinkViewModel? item)
    {
        if (item is { IsFolder: true }) return RevealLink(item);
        PreviewLink(item);
        return Task.CompletedTask;
    }

    /// <summary>Expands the explorer down to <paramref name="path"/> and selects it.</summary>
    public void RevealInExplorer(string path)
    {
        if (ExplorerRoots.FirstOrDefault() is not { } node || RootFolder is not { } root) return;
        var relative = Path.GetRelativePath(root, path);
        if (relative != ".")
        {
            foreach (var part in relative.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar,
                         StringSplitOptions.RemoveEmptyEntries))
            {
                node.IsExpanded = true;
                if (node.Children.FirstOrDefault(c => c.IsDirectory && string.Equals(c.Name, part,
                        OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase)) is not { } child)
                    break; // hidden folder (".git") or not listed: stop at the closest one
                node = child;
            }
        }
        node.IsExpanded = true;
        SelectedNode = node;
    }

    private static bool IsInside(string root, string path)
    {
        var relative = Path.GetRelativePath(root, path);
        return relative == "." || (!relative.StartsWith("..") && !Path.IsPathRooted(relative));
    }

    private int IndexOf(DocLinkViewModel item)
    {
        for (var i = 0; i < ActiveProject.Links.Count; i++)
            if (ReferenceEquals(ActiveProject.Links[i], item.Link)) return i;
        return -1;
    }

    private List<ProjectLink> CloneLinks() => ActiveProject.Links.Select(l => l.Clone()).ToList();

    private List<string> Groups() =>
        ActiveProject.Links.Select(l => l.Group.Trim()).Where(g => g.Length > 0).Distinct().ToList();

    private async Task SaveLinksAsync(List<ProjectLink> links)
    {
        if (RootFolder is not { } root) return;
        var config = ActiveProject.Config ?? new ProjectConfig();
        config.Links = links;
        try
        {
            config.Save(root);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            StatusText = Loc.Instance.Format("Status_SaveError", e.Message);
            return;
        }
        await OfferGitIgnoreAsync(root);
        await ActiveProject.ReloadRunConfigAsync();
    }
}

/// <summary>Links sharing a group name (empty = no header).</summary>
public sealed record DocLinkGroup(string Title, IReadOnlyList<DocLinkViewModel> Links)
{
    public bool HasTitle => Title.Length > 0;
}

/// <summary>One row of the Docs page. Carries the window's view model so its context menu can reach the commands.</summary>
public sealed class DocLinkViewModel(ProjectLink link, MainWindowViewModel owner)
{
    public ProjectLink Link { get; } = link;
    public MainWindowViewModel Owner { get; } = owner;

    public string Title => Link.Title.Trim().Length > 0 ? Link.Title.Trim() : Link.Target;
    public string Target => Link.Target;

    public bool IsFolder => Link.Kind == LinkKind.Folder;
    public bool IsDocs => Link.Kind == LinkKind.Docs;
    public bool IsApp => Link.Kind == LinkKind.App;
    public bool IsUrl => !IsFolder;
}
