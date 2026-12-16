using System.Text.RegularExpressions;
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

    [AvaloniaFact]
    public async Task A_task_runs_its_command_with_the_environment_and_can_be_restarted_and_stopped()
    {
        if (OperatingSystem.IsWindows()) return;

        var vm = new ConsoleViewModel(Path.GetTempPath);
        var panel = new ConsolePanel { DataContext = vm };
        var window = new Window { Content = panel, Width = 900, Height = 400 };
        window.Show();
        var folder = Directory.CreateTempSubdirectory("tugaedit-task").FullName;
        try
        {
            // A long-running "server" that prints the profile's variable and the folder it runs in.
            var command = "echo port-$TUGA_PORT in-$(basename \"$PWD\"); sleep 30";
            var session = vm.RunTask("run:dev", "▶ dev", command, folder, new Dictionary<string, string> { ["TUGA_PORT"] = "8042" });
            var terminal = panel.GetLogicalDescendants().OfType<TerminalControl>().Single();
            var output = new StringBuilder();
            terminal.DataReceived += (_, e) => { lock (output) output.Append(Encoding.UTF8.GetString(e.DataSpan)); };
            string Output() { lock (output) return output.ToString(); }

            await WaitUntil(() => Output().Contains($"port-8042 in-{Path.GetFileName(folder)}"), "task output");

            // Running again interrupts the sleep and types the command again (same tab).
            var count = Regex.Matches(Output(), "port-8042 in-").Count;
            Assert.Same(session, vm.RunTask("run:dev", "▶ dev", command, folder, new Dictionary<string, string> { ["TUGA_PORT"] = "8042" }));
            await WaitUntil(() => Regex.Matches(Output(), "port-8042 in-").Count > count, "task restarted");

            // Stop: Ctrl+C ends the sleep, the shell is back (it still answers).
            Assert.Equal(1, vm.StopTasks());
            await Task.Delay(500);
            terminal.SendInput("echo back-$((1+1))\r");
            await WaitUntil(() => Output().Contains("back-2"), "shell after stop");
            Assert.Single(vm.Sessions);
        }
        finally
        {
            window.Close();
            Directory.Delete(folder, recursive: true);
        }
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
