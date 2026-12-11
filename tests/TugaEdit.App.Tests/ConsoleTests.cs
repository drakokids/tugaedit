using System.Text;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using RoyalTerminal.Avalonia.Controls;
using TugaEdit.App.ViewModels;
using TugaEdit.App.Views;

namespace TugaEdit.App.Tests;

public sealed class ConsoleTests
{
    [Fact]
    public void Sessions_open_and_close_like_tabs()
    {
        var vm = new ConsoleViewModel(() => "/tmp");
        vm.EnsureSession();
        vm.EnsureSession();
        Assert.Single(vm.Sessions);

        vm.NewSession();
        vm.NewSession();
        Assert.Equal([1, 2, 3], vm.Sessions.Select(s => s.Number));
        Assert.Equal(3, vm.ActiveSession!.Number);

        vm.ActiveSession = vm.Sessions[1];
        vm.CloseSession(null);                       // closes the active one (2)
        Assert.Equal([1, 3], vm.Sessions.Select(s => s.Number));
        Assert.Equal(3, vm.ActiveSession!.Number);   // neighbour becomes active
    }

    /// <summary>Real PTY + shell on this machine (Unix only: uses POSIX shell arithmetic).</summary>
    [AvaloniaFact]
    public async Task A_real_shell_runs_commands_and_exit_closes_the_tab()
    {
        if (OperatingSystem.IsWindows()) return;

        var vm = new ConsoleViewModel(Path.GetTempPath);
        var panel = new ConsolePanel { DataContext = vm };
        var window = new Window { Content = panel, Width = 900, Height = 400 };
        window.Show();

        vm.NewSession();
        var terminal = panel.GetLogicalDescendants().OfType<TerminalControl>().Single();
        var output = new StringBuilder();
        terminal.DataReceived += (_, e) => { lock (output) output.Append(Encoding.UTF8.GetString(e.DataSpan)); };
        string Output() { lock (output) return output.ToString(); }

        await WaitUntil(() => Output().Length > 0, "shell prompt");
        terminal.SendInput("echo tuga-$((40+2))\r");
        await WaitUntil(() => Output().Contains("tuga-42"), "command output");

        terminal.SendInput("exit\r");
        await WaitUntil(() => vm.Sessions.Count == 0, "tab closed after exit");
        window.Close();
    }

    private static async Task WaitUntil(Func<bool> condition, string what)
    {
        var deadline = DateTime.UtcNow.AddSeconds(20);
        while (!condition())
        {
            if (DateTime.UtcNow > deadline) Assert.Fail($"Timed out waiting for {what}");
            Dispatcher.UIThread.RunJobs();
            await Task.Delay(50);
        }
    }
}
