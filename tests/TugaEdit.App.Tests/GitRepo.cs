using System.Diagnostics;

namespace TugaEdit.App.Tests;

/// <summary>A throwaway git repository for tests (isolated from the user's git config).</summary>
public sealed class GitRepo : IDisposable
{
    static GitRepo()
    {
        // The user's ~/.gitconfig (signing, hooks, aliases…) must not change test results.
        var empty = Path.Combine(Path.GetTempPath(), "tugaedit-empty-gitconfig");
        System.IO.File.WriteAllText(empty, "");
        Environment.SetEnvironmentVariable("GIT_CONFIG_GLOBAL", empty);
        Environment.SetEnvironmentVariable("GIT_CONFIG_NOSYSTEM", "1");
    }

    public GitRepo(string? path = null)
    {
        Root = path ?? Directory.CreateTempSubdirectory("tugaedit-git").FullName;
        _owned = path is null;
        Git("init", "-q", "-b", "main");
        Git("config", "user.name", "Tuga Tester");
        Git("config", "user.email", "tester@example.com");
        Git("config", "commit.gpgsign", "false");
    }

    private readonly bool _owned;

    public string Root { get; }

    public string File(string name, string content)
    {
        var path = Path.Combine(Root, name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        System.IO.File.WriteAllText(path, content);
        return path;
    }

    public string Commit(string message, params (string Name, string Content)[] files)
    {
        foreach (var (name, content) in files) File(name, content);
        Git("add", "-A");
        Git("commit", "-q", "-m", message);
        return Git("rev-parse", "HEAD").Trim();
    }

    public string Git(params string[] args)
    {
        var psi = new ProcessStartInfo("git") { WorkingDirectory = Root, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!;
        var output = p.StandardOutput.ReadToEnd();
        var error = p.StandardError.ReadToEnd();
        p.WaitForExit();
        if (p.ExitCode != 0) throw new InvalidOperationException($"git {string.Join(' ', args)}: {error}");
        return output;
    }

    public void Dispose()
    {
        if (!_owned) return;
        try
        {
            foreach (var f in Directory.EnumerateFiles(Root, "*", SearchOption.AllDirectories))
                System.IO.File.SetAttributes(f, FileAttributes.Normal); // git objects are read-only (Windows)
            Directory.Delete(Root, recursive: true);
        }
        catch (IOException) { }
    }
}
