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

    // ---- tasks (Run / Build / make): a shell tab that runs a command; running it again reuses the tab

    /// <summary>
    /// Runs <paramref name="command"/> in the task's own tab (created the first time). If the tab is still
    /// there, whatever runs in it is interrupted (Ctrl+C) and the command is typed again.
    /// </summary>
    public ConsoleSessionViewModel RunTask(string key, string title, string command, string workingDirectory,
        IReadOnlyDictionary<string, string>? environment = null)
    {
        var existing = Sessions.FirstOrDefault(s => s.TaskKey == key && !s.HasExited
                                                    && s.WorkingDirectory == workingDirectory
                                                    && SameEnvironment(s.Environment, environment));
        if (existing is not null)
        {
            ActiveSession = existing;
            InputRequested?.Invoke(this, new ConsoleInputEventArgs(existing, command + "\r", Interrupt: true));
            return existing;
        }

        // Same task with another folder/environment: replace its tab.
        if (Sessions.FirstOrDefault(s => s.TaskKey == key) is { } stale) CloseSession(stale);

        var session = new ConsoleSessionViewModel(++_counter, workingDirectory)
        {
            TaskKey = key,
            Title = title,
            Environment = environment,
            PendingCommand = command,
        };
        Sessions.Add(session);
        ActiveSession = session;
        return session;
    }

    /// <summary>Interrupts (Ctrl+C) every running task tab. Returns how many were interrupted.</summary>
    public int StopTasks()
    {
        var running = Sessions.Where(s => s.IsTask && !s.HasExited).ToList();
        foreach (var session in running)
            InputRequested?.Invoke(this, new ConsoleInputEventArgs(session, "", Interrupt: true));
        return running.Count;
    }

    public bool HasTasks => Sessions.Any(s => s.IsTask && !s.HasExited);

    /// <summary>Asks the view to type into a session's terminal.</summary>
    public event EventHandler<ConsoleInputEventArgs>? InputRequested;

    private static bool SameEnvironment(IReadOnlyDictionary<string, string>? a, IReadOnlyDictionary<string, string>? b)
    {
        if ((a?.Count ?? 0) != (b?.Count ?? 0)) return false;
        return a is null || b is null || a.All(kv => b.TryGetValue(kv.Key, out var v) && v == kv.Value);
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

    /// <summary>Set for Run / Build / make tabs (e.g. "run:dev"); null for plain shells.</summary>
    public string? TaskKey { get; init; }

    public bool IsTask => TaskKey is not null;

    /// <summary>Extra environment variables for the shell (on top of the app's own).</summary>
    public IReadOnlyDictionary<string, string>? Environment { get; init; }

    /// <summary>Command to type once the shell has started (taken by the view).</summary>
    public string? PendingCommand { get; set; }
}

/// <param name="Interrupt">Send Ctrl+C first (stops what is running) and wait a moment before typing.</param>
public sealed record ConsoleInputEventArgs(ConsoleSessionViewModel Session, string Text, bool Interrupt);
