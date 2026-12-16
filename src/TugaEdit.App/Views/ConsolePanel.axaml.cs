using System.Collections.Specialized;
using System.ComponentModel;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Styling;
using Avalonia.Threading;
using RoyalTerminal.Avalonia.Controls;
using RoyalTerminal.Terminal;
using RoyalTerminal.Terminal.Theming;
using TugaEdit.App.Localization;
using TugaEdit.App.ViewModels;

namespace TugaEdit.App.Views;

/// <summary>
/// Hosts one real terminal (PTY + VT emulator, via RoyalTerminal) per console session. Terminals are
/// kept alive while you switch tabs <i>and projects</i>: each project has its own
/// <see cref="ConsoleViewModel"/>, and switching project only changes which terminal is visible.
/// </summary>
public partial class ConsolePanel : UserControl
{
    private static readonly ShellProfile Shell = new DefaultShellProfileCatalog().GetDefaultProfile();

    private readonly Dictionary<ConsoleSessionViewModel, TerminalControl> _terminals = new();
    private readonly Dictionary<ConsoleSessionViewModel, ConsoleViewModel> _owners = new();
    private readonly HashSet<ConsoleViewModel> _watched = [];
    private ConsoleViewModel? _vm; // the active project's consoles

    public ConsolePanel()
    {
        InitializeComponent();
        ActualThemeVariantChanged += (_, _) =>
        {
            foreach (var terminal in _terminals.Values) terminal.ApplyTheme(CurrentTheme);
        };
    }

    private TerminalTheme CurrentTheme => ActualThemeVariant == ThemeVariant.Dark ? TerminalTheme.Dark : TerminalTheme.Light;

    private static string MonospaceFont =>
        OperatingSystem.IsMacOS() ? "Menlo" : OperatingSystem.IsWindows() ? "Consolas" : "DejaVu Sans Mono";

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        _vm = DataContext as ConsoleViewModel;
        if (_vm is not null && _watched.Add(_vm))
        {
            // Keep listening after the project goes to the background: its shells keep running
            // and must still be stopped when its sessions close.
            var vm = _vm;
            vm.Sessions.CollectionChanged += (_, args) => OnSessionsChanged(vm, args);
            vm.PropertyChanged += (_, args) => OnViewModelPropertyChanged(vm, args);
            vm.ClearRequested += OnClearRequested;
            vm.InputRequested += OnInputRequested;
            foreach (var session in vm.Sessions) AddTerminal(vm, session);
        }
        ShowActive();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        // Window closing: stop every shell.
        foreach (var terminal in _terminals.Values) StopQuietly(terminal);
        base.OnDetachedFromVisualTree(e);
    }

    private void OnSessionsChanged(ConsoleViewModel owner, NotifyCollectionChangedEventArgs e)
    {
        foreach (var removed in e.OldItems?.OfType<ConsoleSessionViewModel>() ?? [])
        {
            _owners.Remove(removed);
            if (!_terminals.Remove(removed, out var terminal)) continue;
            StopQuietly(terminal);
            TerminalHost.Children.Remove(terminal);
        }
        foreach (var added in e.NewItems?.OfType<ConsoleSessionViewModel>() ?? [])
            AddTerminal(owner, added);
        ShowActive();
    }

    private void OnViewModelPropertyChanged(ConsoleViewModel owner, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ConsoleViewModel.ActiveSession)) ShowActive();
        if (e.PropertyName == nameof(ConsoleViewModel.FontSize))
            foreach (var (session, terminal) in _terminals)
                if (ReferenceEquals(_owners.GetValueOrDefault(session), owner)) terminal.TerminalFontSize = owner.FontSize;
    }

    private void AddTerminal(ConsoleViewModel owner, ConsoleSessionViewModel session)
    {
        if (_terminals.ContainsKey(session)) return;

        var terminal = new TerminalControl
        {
            FontFamilyName = MonospaceFont,
            TerminalFontSize = owner.FontSize,
            ScrollbackLimit = 10_000,
            VtProcessorPreference = VtProcessorPreference.Auto,
            IsVisible = false,
        };
        terminal.ApplyTheme(CurrentTheme);
        terminal.TitleChanged += (_, title) => Dispatcher.UIThread.Post(() => session.ShellTitle = title);
        terminal.ProcessExited += (_, code) => Dispatcher.UIThread.Post(() => OnProcessExited(session, terminal, code));

        _terminals[session] = terminal;
        _owners[session] = owner;
        TerminalHost.Children.Add(terminal);
        _ = StartAsync(session, terminal);
    }

    private static async Task StartAsync(ConsoleSessionViewModel session, TerminalControl terminal)
    {
        if (!session.IsTask) session.Title = $"{Shell.DisplayName} {session.Number}";
        try
        {
            await terminal.StartSessionAsync(new PtyTransportOptions(
                Command: Shell.Command,
                WorkingDirectory: session.WorkingDirectory,
                Environment: MergedEnvironment(session.Environment),
                Dimensions: new TerminalSessionDimensions(120, 30, 1200, 600)));

            // Task tab: type the command (the shell reads it as soon as it is ready).
            if (session.PendingCommand is { } command)
            {
                session.PendingCommand = null;
                terminal.SendInput(command + "\r");
            }
        }
        catch (Exception e)
        {
            session.HasExited = true;
            Write(terminal, Loc.Instance.Format("Console_StartError", e.Message));
        }
    }

    /// <summary><c>exit</c> closes the tab; a failure keeps it open with the exit code.</summary>
    private void OnProcessExited(ConsoleSessionViewModel session, TerminalControl terminal, int code)
    {
        if (!_owners.TryGetValue(session, out var owner)) return; // already closed by the user
        if (code == 0)
        {
            owner.CloseSession(session);
            return;
        }
        session.HasExited = true;
        Write(terminal, Loc.Instance.Format("Console_Exited", code));
    }

    private void ShowActive()
    {
        var active = _vm?.ActiveSession;
        foreach (var (session, terminal) in _terminals)
            terminal.IsVisible = ReferenceEquals(session, active);

        if (active is not null && _terminals.TryGetValue(active, out var current))
            Dispatcher.UIThread.Post(() => current.Focus());
    }

    /// <summary>The app's environment plus the profile's variables (null = inherit as is).</summary>
    private static IReadOnlyDictionary<string, string>? MergedEnvironment(IReadOnlyDictionary<string, string>? extra)
    {
        if (extra is null || extra.Count == 0) return null;
        var env = new Dictionary<string, string>();
        foreach (System.Collections.DictionaryEntry entry in System.Environment.GetEnvironmentVariables())
            env[(string)entry.Key] = (string?)entry.Value ?? "";
        foreach (var (key, value) in extra) env[key] = value;
        return env;
    }

    private async void OnInputRequested(object? sender, ConsoleInputEventArgs e)
    {
        if (!_terminals.TryGetValue(e.Session, out var terminal)) return;
        try
        {
            if (e.Interrupt)
            {
                if (e.Text.Length == 0)
                {
                    terminal.SendInput("\u0003");           // Ctrl+C
                }
                else
                {
                    // Shells drop what was typed before they are back at the prompt: wait for the shell to
                    // answer the interrupt (it prints ^C and a new prompt), then a moment more.
                    var answered = new TaskCompletionSource();
                    void OnDataReceived(object? s, TerminalDataEventArgs _) => answered.TrySetResult();
                    terminal.DataReceived += OnDataReceived;
                    try
                    {
                        terminal.SendInput("\u0003");
                        await Task.WhenAny(answered.Task, Task.Delay(2000));
                        await Task.Delay(250);
                    }
                    finally
                    {
                        terminal.DataReceived -= OnDataReceived;
                    }
                }
            }
            if (e.Text.Length > 0) terminal.SendInput(e.Text);
            terminal.Focus();
        }
        catch (Exception)
        {
            // Shell already gone.
        }
    }

    private void OnClearRequested(object? sender, EventArgs e)
    {
        if ((sender as ConsoleViewModel)?.ActiveSession is { } s && _terminals.TryGetValue(s, out var terminal))
        {
            terminal.ClearScrollback();
            if (!s.HasExited) terminal.SendInput("\f"); // Ctrl+L: shell redraws a clean screen
            terminal.Focus();
        }
    }

    private static void Write(TerminalControl terminal, string message) =>
        terminal.WriteOutput(Encoding.UTF8.GetBytes($"\r\n\x1b[2m{message}\x1b[0m\r\n"));

    private static void StopQuietly(TerminalControl terminal)
    {
        try { terminal.StopPty(); }
        catch (Exception) { /* already gone */ }
    }
}
