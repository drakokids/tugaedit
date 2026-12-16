using System.Text.Json;

namespace TugaEdit.Core.Projects;

/// <summary>
/// Suggests build/run profiles from what is in the project folder (go.mod, package.json, *.sln,
/// composer.json, Cargo.toml, manage.py, Makefile). Used until the project has its own project.json.
/// </summary>
public static class ProjectDetector
{
    public static List<RunProfile> Detect(string root)
    {
        var profiles = new List<RunProfile>();
        bool Has(string name) => File.Exists(Path.Combine(root, name));

        if (Has("go.mod"))
            profiles.Add(new RunProfile { Name = "Go", Build = "go build ./...", Run = "go run ." });

        if (Has("package.json") && Node(root) is { } node) profiles.Add(node);

        if (DotNet(root) is { } dotnet) profiles.Add(dotnet);

        if (Has("composer.json") || Has("index.php") || Has(Path.Combine("public", "index.php")))
            if (Php(root) is { } php) profiles.Add(php);

        if (Has("Cargo.toml"))
            profiles.Add(new RunProfile { Name = "Cargo", Build = "cargo build", Run = "cargo run" });

        if (Has("manage.py"))
            profiles.Add(new RunProfile { Name = "Django", Build = "", Run = "python manage.py runserver" });
        else if (Has("main.py"))
            profiles.Add(new RunProfile { Name = "Python", Build = "", Run = "python main.py" });

        var targets = MakefileParser.Scan(root).Select(t => t.Name).ToHashSet();
        if (targets.Count > 0)
        {
            var build = new[] { "build", "all" }.FirstOrDefault(targets.Contains);
            var run = new[] { "run", "dev", "start", "serve" }.FirstOrDefault(targets.Contains);
            if (build is not null || run is not null)
                profiles.Add(new RunProfile { Name = "make", Build = build is null ? "" : $"make {build}", Run = run is null ? "" : $"make {run}" });
        }
        return profiles;
    }

    private static RunProfile? Node(string root)
    {
        Dictionary<string, string> scripts;
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(root, "package.json")),
                new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
            scripts = doc.RootElement.TryGetProperty("scripts", out var s) && s.ValueKind == JsonValueKind.Object
                ? s.EnumerateObject().ToDictionary(p => p.Name, p => p.Value.ToString())
                : [];
        }
        catch (Exception e) when (e is JsonException or IOException)
        {
            return null;
        }

        var tool = File.Exists(Path.Combine(root, "pnpm-lock.yaml")) ? "pnpm"
            : File.Exists(Path.Combine(root, "yarn.lock")) ? "yarn"
            : File.Exists(Path.Combine(root, "bun.lockb")) || File.Exists(Path.Combine(root, "bun.lock")) ? "bun"
            : "npm";
        string Script(string name) => tool == "npm" && name == "start" ? "npm start" : $"{tool} run {name}";

        var run = new[] { "dev", "start", "serve" }.FirstOrDefault(scripts.ContainsKey);
        return new RunProfile
        {
            Name = tool,
            Build = scripts.ContainsKey("build") ? Script("build") : "",
            Run = run is null ? "" : Script(run),
        };
    }

    private static RunProfile? DotNet(string root)
    {
        string[] solutions, projects;
        try
        {
            solutions = [.. Directory.GetFiles(root, "*.sln"), .. Directory.GetFiles(root, "*.slnx")];
            projects = Directory.GetFiles(root, "*.csproj", SearchOption.AllDirectories)
                .Where(p => !p.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}")
                            && !p.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}"))
                .Order().ToArray();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
        if (solutions.Length == 0 && projects.Length == 0) return null;

        // Run the first executable project (OutputType Exe / WinExe).
        var exe = projects.FirstOrDefault(p =>
        {
            try { return File.ReadAllText(p).Contains("Exe</OutputType>", StringComparison.OrdinalIgnoreCase); }
            catch (IOException) { return false; }
        });
        var run = exe is null ? "dotnet run" : $"dotnet run --project \"{Path.GetRelativePath(root, exe)}\"";
        return new RunProfile { Name = ".NET", Build = "dotnet build", Run = run };
    }

    private static RunProfile? Php(string root)
    {
        if (File.Exists(Path.Combine(root, "artisan")))
            return new RunProfile { Name = "Laravel", Build = "composer install", Run = "php artisan serve" };
        if (File.Exists(Path.Combine(root, "bin", "console")))
            return new RunProfile { Name = "Symfony", Build = "composer install", Run = "php -S localhost:8000 -t public" };
        var docRoot = File.Exists(Path.Combine(root, "public", "index.php")) ? "public" : ".";
        return new RunProfile
        {
            Name = "PHP",
            Build = File.Exists(Path.Combine(root, "composer.json")) ? "composer install" : "",
            Run = $"php -S localhost:8000 -t {docRoot}",
        };
    }
}
