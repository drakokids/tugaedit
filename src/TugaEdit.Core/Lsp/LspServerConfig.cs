using System.Diagnostics;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace TugaEdit.Core.Lsp;

/// <summary>
/// One language server of a language in languages.json:
/// <c>"languageServers": [{ "name": "gopls", "command": "gopls", "args": [], "settings": { … } }]</c>.
/// </summary>
public sealed class LspServerConfig
{
    /// <summary>Shown in Settings and in the Problems panel; default: the command.</summary>
    public string? Name { get; set; }

    public string Command { get; set; } = "";

    public string[] Args { get; set; } = [];

    /// <summary>Answer to workspace/configuration and sent with workspace/didChangeConfiguration.</summary>
    public JsonNode? Settings { get; set; }

    public JsonNode? InitializationOptions { get; set; }

    /// <summary>Files that mark the project root (e.g. go.mod); the nearest folder above the file that has one.</summary>
    public string[] RootMarkers { get; set; } = [];

    /// <summary>Extension → LSP language id when the default guess is wrong (".tsx": "typescriptreact").</summary>
    public Dictionary<string, string>? LanguageIds { get; set; }

    /// <summary>Extra environment variables for the server.</summary>
    public Dictionary<string, string>? Env { get; set; }

    /// <summary>Format the document with this server before saving.</summary>
    public bool FormatOnSave { get; set; }

    [JsonIgnore] public string DisplayName => string.IsNullOrWhiteSpace(Name) ? Command : Name!;

    /// <summary>Identifies the server among the configs (two languages may share one, e.g. JS and TS).</summary>
    [JsonIgnore] public string Key => Command + " " + string.Join(' ', Args);

    /// <summary>The LSP language id of a file.</summary>
    public string LanguageIdFor(string path, string fallback)
    {
        var name = Path.GetFileName(path);
        if (LanguageIds is not null)
            foreach (var (ext, id) in LanguageIds.OrderByDescending(p => p.Key.Length))
                if (name.EndsWith(ext, StringComparison.OrdinalIgnoreCase)) return id;
        return Path.GetExtension(path).ToLowerInvariant() switch
        {
            ".ts" or ".mts" or ".cts" => "typescript",
            ".tsx" => "typescriptreact",
            ".jsx" => "javascriptreact",
            ".js" or ".mjs" or ".cjs" => "javascript",
            ".kt" or ".kts" => "kotlin",
            ".h" => "c",
            ".hpp" or ".hh" or ".hxx" or ".cc" or ".cxx" or ".cpp" or ".ino" => "cpp",
            ".cs" or ".csx" => "csharp",
            ".py" or ".pyw" => "python",
            ".sh" or ".bash" or ".zsh" => "shellscript",
            ".yml" or ".yaml" => "yaml",
            ".jsonc" => "jsonc",
            ".scss" => "scss",
            ".less" => "less",
            ".vue" => "vue",
            ".htm" or ".html" or ".xhtml" => "html",
            ".md" or ".markdown" => "markdown",
            ".pas" or ".pp" or ".dpr" or ".lpr" => "pascal",
            _ => fallback,
        };
    }

    /// <summary>The folder the server works on for <paramref name="filePath"/>.</summary>
    public string RootFor(string filePath, string? projectRoot)
    {
        var dir = Path.GetDirectoryName(Path.GetFullPath(filePath))!;
        if (RootMarkers.Length > 0)
        {
            for (var d = new DirectoryInfo(dir); d is not null; d = d.Parent)
            {
                if (RootMarkers.Any(m => File.Exists(Path.Combine(d.FullName, m)) || Directory.Exists(Path.Combine(d.FullName, m))))
                    return d.FullName;
                if (projectRoot is not null && PathsEqual(d.FullName, projectRoot)) break; // not above the project
            }
        }
        if (projectRoot is not null && IsUnder(filePath, projectRoot)) return Path.GetFullPath(projectRoot).TrimEnd(Path.DirectorySeparatorChar);
        return dir;
    }

    internal static bool PathsEqual(string a, string b) => string.Equals(
        Path.GetFullPath(a).TrimEnd(Path.DirectorySeparatorChar), Path.GetFullPath(b).TrimEnd(Path.DirectorySeparatorChar),
        OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase);

    internal static bool IsUnder(string path, string folder)
    {
        var full = Path.GetFullPath(path);
        var root = Path.GetFullPath(folder).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        return full.StartsWith(root, OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase);
    }
}

/// <summary>
/// Finds a program by name. Apps started from the Dock / Start menu don't get the shell's PATH, so the usual
/// places where language servers get installed are searched too (Go, npm/nvm, Homebrew, pip, cargo, dotnet tools…).
/// </summary>
public static class CommandLocator
{
    public static string? Find(string command)
    {
        if (string.IsNullOrWhiteSpace(command)) return null;
        if (Path.IsPathRooted(command) || command.Contains(Path.DirectorySeparatorChar) || command.Contains('/'))
            return File.Exists(command) ? Path.GetFullPath(command) : null;

        var names = OperatingSystem.IsWindows() && !Path.HasExtension(command)
            ? (Environment.GetEnvironmentVariable("PATHEXT") ?? ".EXE;.CMD;.BAT").Split(';', StringSplitOptions.RemoveEmptyEntries)
                .Select(ext => command + ext.ToLowerInvariant()).Prepend(command)
            : [command];
        foreach (var dir in SearchFolders())
            foreach (var name in names)
            {
                var candidate = Path.Combine(dir, name);
                if (File.Exists(candidate)) return candidate;
            }
        return null;
    }

    public static IEnumerable<string> SearchFolders()
    {
        var seen = new HashSet<string>(OperatingSystem.IsLinux() ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase);
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var path = Environment.GetEnvironmentVariable("PATH") ?? "";
        var extra = new List<string>
        {
            Path.Combine(Environment.GetEnvironmentVariable("GOPATH") ?? Path.Combine(home, "go"), "bin"),
            Path.Combine(home, ".local", "bin"),
            Path.Combine(home, ".cargo", "bin"),
            Path.Combine(home, ".dotnet", "tools"),
            Path.Combine(home, ".composer", "vendor", "bin"),
            Path.Combine(home, ".config", "composer", "vendor", "bin"),
            Path.Combine(home, ".npm-global", "bin"),
            Path.Combine(home, ".bun", "bin"),
            Path.Combine(home, ".volta", "bin"),
            "/opt/homebrew/bin", "/usr/local/bin", "/usr/bin", "/bin", "/snap/bin",
        };
        if (OperatingSystem.IsWindows())
        {
            var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            extra.Add(Path.Combine(appData, "npm"));
            extra.Add(Path.Combine(home, "go", "bin"));
        }
        var nvm = Path.Combine(home, ".nvm", "versions", "node");
        if (Directory.Exists(nvm))
            extra.AddRange(Directory.GetDirectories(nvm).OrderByDescending(d => d, StringComparer.Ordinal).Select(d => Path.Combine(d, "bin")));

        foreach (var dir in path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries).Concat(extra))
            if (seen.Add(dir) && Directory.Exists(dir)) yield return dir;
    }

    /// <summary>PATH for a child process: the program's own folder (node next to an npm server), then the usual places.</summary>
    public static string ChildPath(string program) =>
        string.Join(Path.PathSeparator, SearchFolders().Prepend(Path.GetDirectoryName(program)!).Distinct());
}

/// <summary>The streams of a running server, and how to stop it.</summary>
public sealed class LspTransport(Stream input, Stream output, Action kill, Func<string>? errorOutput = null) : IDisposable
{
    /// <summary>What the server writes (its stdout).</summary>
    public Stream Input { get; } = input;

    /// <summary>What the server reads (its stdin).</summary>
    public Stream Output { get; } = output;

    /// <summary>The last lines the server wrote to stderr (for the error message when it dies).</summary>
    public string ErrorOutput => errorOutput?.Invoke() ?? "";

    public void Dispose() => kill();

    /// <summary>Starts the server as a process (stdio). Throws <see cref="FileNotFoundException"/> when it isn't installed.</summary>
    public static LspTransport Start(LspServerConfig config, string root)
    {
        var program = CommandLocator.Find(config.Command) ?? throw new FileNotFoundException(config.Command);
        var info = new ProcessStartInfo(program)
        {
            WorkingDirectory = root,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = null,
        };
        foreach (var arg in config.Args) info.ArgumentList.Add(arg);
        info.Environment["PATH"] = CommandLocator.ChildPath(program);
        if (config.Env is not null)
            foreach (var (name, value) in config.Env) info.Environment[name] = value;

        var process = Process.Start(info) ?? throw new IOException("Could not start " + program);
        var tail = new Queue<string>();
        process.ErrorDataReceived += (_, e) =>
        {
            if (e.Data is null) return;
            lock (tail)
            {
                tail.Enqueue(e.Data);
                while (tail.Count > 40) tail.Dequeue();
            }
        };
        process.BeginErrorReadLine();
        return new LspTransport(process.StandardOutput.BaseStream, process.StandardInput.BaseStream, () =>
        {
            try
            {
                if (!process.HasExited) process.Kill(entireProcessTree: true);
            }
            catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception)
            {
                // already gone
            }
            process.Dispose();
        }, () =>
        {
            lock (tail) return string.Join('\n', tail);
        });
    }
}
