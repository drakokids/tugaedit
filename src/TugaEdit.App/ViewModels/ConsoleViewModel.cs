using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace TugaEdit.App.ViewModels;

/// <summary>The bottom console panel: several shell sessions, one per tab.</summary>
public sealed partial class ConsoleViewModel(Func<string> workingDirectory) : ViewModelBase
{
    private int _counter;

    public ObservableCollection<ConsoleSessionViewModel> Sessions { get; } = [];

    [ObservableProperty]
    private ConsoleSessionViewModel? _activeSession;

    /// <summary>Terminal font size (from Settings).</summary>
    [ObservableProperty]
    private double _fontSize = 13;

    [RelayCommand]
    public void NewSession()
    {
        var session = new ConsoleSessionViewModel(++_counter, workingDirectory());
        Sessions.Add(session);
        ActiveSession = session;
    }

    /// <summary>Makes sure there is at least one session (first time the panel opens).</summary>
    public void EnsureSession()
    {
        if (Sessions.Count == 0) NewSession();
    }

    [RelayCommand]
    public void CloseSession(ConsoleSessionViewModel? session)
    {
        session ??= ActiveSession;
        if (session is null) return;

        var index = Sessions.IndexOf(session);
        if (index < 0) return;
        Sessions.RemoveAt(index);
        if (ReferenceEquals(ActiveSession, session) || ActiveSession is null)
            ActiveSession = Sessions.Count == 0 ? null : Sessions[Math.Clamp(index, 0, Sessions.Count - 1)];
    }

    /// <summary>Closes every session (their shells are stopped by the view).</summary>
    public void CloseAll()
    {
        while (Sessions.Count > 0) Sessions.RemoveAt(Sessions.Count - 1);
        ActiveSession = null;
    }

    /// <summary>Raised to ask the view to clear the active terminal.</summary>
    public event EventHandler? ClearRequested;

    [RelayCommand]
    private void Clear() => ClearRequested?.Invoke(this, EventArgs.Empty);
}

/// <summary>One shell running in a pseudo-terminal.</summary>
public sealed partial class ConsoleSessionViewModel(int number, string workingDirectory) : ViewModelBase
{
    public int Number { get; } = number;

    public string WorkingDirectory { get; } = workingDirectory;

    /// <summary>Tab header, e.g. "zsh 2".</summary>
    [ObservableProperty]
    private string _title = $"shell {number}";

    /// <summary>Title reported by the shell (usually user@host:dir), shown as tooltip.</summary>
    [ObservableProperty]
    private string? _shellTitle;

    [ObservableProperty]
    private bool _hasExited;
}
