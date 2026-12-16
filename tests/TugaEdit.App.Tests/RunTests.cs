using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using TugaEdit.App.ViewModels;
using TugaEdit.App.Views;
using TugaEdit.Core.Projects;

namespace TugaEdit.App.Tests;

/// <summary>Phase 2: project.json, detected profiles, Run / Build / Stop, the Make menu.</summary>
public sealed class RunTests
{
    private const string Makefile = """
        # Variables are not targets
        BIN := app
        GO ?= go
        .PHONY: build run test docker-build docker-push

        ## Builds the app
        build:
        	$(GO) build -o $(BIN) .

        run: build ## Runs it
        	./$(BIN)

        test lint: ## Checks
        	$(GO) test ./...

        docker-build: ## Image
        	docker build .
        docker-push:
        	docker push
        %.o: %.c
        	cc -c $<
        $(BIN): main.go
        	go build
        """;

    [Fact]
    public void Makefile_targets_are_found_with_descriptions_and_grouped()
    {
        var targets = MakefileParser.Parse(Makefile.Replace("        ", ""), "/p/Makefile");
        Assert.Equal(["build", "run", "test", "lint", "docker-build", "docker-push"], targets.Select(t => t.Name));
        Assert.Equal("Builds the app", targets[0].Description);       // "## …" line above
        Assert.Equal("Runs it", targets[1].Description);               // "## …" after the rule
        Assert.Equal("Checks", targets.Single(t => t.Name == "lint").Description);
        Assert.Null(targets.Single(t => t.Name == "docker-push").Description);

        var groups = MakefileParser.Group(targets, out var single);
        var docker = Assert.Single(groups);
        Assert.Equal("docker-*", docker.Title);
        Assert.Equal(["docker-build", "docker-push"], docker.Targets.Select(t => t.Name));
        Assert.Equal(["build", "run", "test", "lint"], single.Select(t => t.Name));

        Assert.Empty(MakefileParser.Parse("X := 1\nY ::= 2\nexport Z=3\ninclude other.mk\n", "f"));
        Assert.Equal(["all"], MakefileParser.Parse("all:: one\n", "f").Select(t => t.Name)); // double-colon rule
    }

    [Fact]
    public void Profiles_are_detected_from_the_project_files()
    {
        var root = Directory.CreateTempSubdirectory("tugaedit-detect").FullName;
        try
        {
            File.WriteAllText(Path.Combine(root, "go.mod"), "module x\n");
            File.WriteAllText(Path.Combine(root, "package.json"), """{ "scripts": { "dev": "vite", "build": "vite build" } }""");
            File.WriteAllText(Path.Combine(root, "pnpm-lock.yaml"), "");
            Directory.CreateDirectory(Path.Combine(root, "src", "App"));
            File.WriteAllText(Path.Combine(root, "src", "App", "App.csproj"), "<Project><PropertyGroup><OutputType>Exe</OutputType></PropertyGroup></Project>");
            File.WriteAllText(Path.Combine(root, "Makefile"), "build:\n\tx\nserve:\n\ty\n");

            var profiles = ProjectDetector.Detect(root).ToDictionary(p => p.Name);
            Assert.Equal(("go build ./...", "go run ."), (profiles["Go"].Build, profiles["Go"].Run));
            Assert.Equal(("pnpm run build", "pnpm run dev"), (profiles["pnpm"].Build, profiles["pnpm"].Run));
            Assert.Equal($"dotnet run --project \"{Path.Combine("src", "App", "App.csproj")}\"", profiles[".NET"].Run);
            Assert.Equal(("make build", "make serve"), (profiles["make"].Build, profiles["make"].Run));

            File.WriteAllText(Path.Combine(root, "artisan"), "");
            File.WriteAllText(Path.Combine(root, "composer.json"), "{}");
            Assert.Equal("php artisan serve", ProjectDetector.Detect(root).Single(p => p.Name == "Laravel").Run);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void Project_config_round_trips_keeps_unknown_sections_and_writes_an_example()
    {
        var root = Directory.CreateTempSubdirectory("tugaedit-config").FullName;
        try
        {
            Directory.CreateDirectory(Path.Combine(root, ".tugaedit"));
            File.WriteAllText(ProjectConfig.PathFor(root), """
                {
                  // comments are fine
                  "profiles": [ { "name": "dev", "run": "go run .", "env": { "DB_PASSWORD": "secret" } } ],
                  "languageServers": [ { "name": "gopls" } ],
                }
                """);
            var config = ProjectConfig.Load(root)!;
            Assert.Equal("secret", config.Profiles[0].Env["DB_PASSWORD"]);

            config.Profiles.Add(new RunProfile { Name = "test", Run = "go test ./..." });
            config.Save(root);

            var saved = File.ReadAllText(ProjectConfig.PathFor(root));
            Assert.Contains("\"languageServers\"", saved);                          // later phases' sections survive
            Assert.Equal(2, ProjectConfig.Load(root)!.Profiles.Count);

            var example = File.ReadAllText(ProjectConfig.ExamplePathFor(root));
            Assert.Contains("\"DB_PASSWORD\": \"\"", example);           // no secrets in the template
            Assert.DoesNotContain("secret", example);
            Assert.Contains("_comment", example);

            Assert.False(ProjectConfig.IsGitIgnored(root));
            Assert.True(ProjectConfig.AddToGitIgnore(root));
            Assert.True(ProjectConfig.IsGitIgnored(root));
            Assert.False(ProjectConfig.AddToGitIgnore(root));             // only once
            Assert.Contains(".tugaedit/project.json", File.ReadAllText(Path.Combine(root, ".gitignore")));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private static async Task<(TestEnvironment Env, MainWindowViewModel Vm, string Folder)> OpenGoProjectAsync()
    {
        var env = new TestEnvironment();
        var folder = env.CreateFolder("goapp");
        File.WriteAllText(Path.Combine(folder, "go.mod"), "module goapp\n");
        File.WriteAllText(Path.Combine(folder, "Makefile"), "## Builds\nbuild:\n\tgo build\ndocker-up:\n\tx\ndocker-down:\n\ty\n");
        var vm = await env.CreateViewModelAsync();
        await vm.OpenFolderAsync(folder);
        await vm.ActiveProject.RunConfigLoading;
        return (env, vm, folder);
    }

    [AvaloniaFact]
    public async Task Run_and_build_use_a_task_console_that_is_reused_and_stopped()
    {
        var (env, vm, folder) = await OpenGoProjectAsync();
        using var _ = env;

        Assert.False(vm.ActiveProject.HasProjectConfig);                  // suggestions
        Assert.Equal(["Go", "make"], vm.RunProfiles.Select(p => p.Name));
        Assert.Equal("Go", vm.ActiveRunProfile?.Name);
        Assert.True(vm.RunCommand.CanExecute(null));
        Assert.False(vm.StopCommand.CanExecute(null));

        // An unsaved file is saved first.
        var main = env.CreateFile("goapp/main.go", "package main\n");
        await vm.OpenPathAsync(main);
        var tab = Assert.IsType<EditorTabViewModel>(vm.ActiveTab);
        tab.Document.Insert(tab.Document.TextLength, "func main() {}\n");

        var inputs = new List<ConsoleInputEventArgs>();
        vm.Console.InputRequested += (_, e) => inputs.Add(e);

        await vm.RunCommand.ExecuteAsync(null);
        Assert.False(tab.IsDirty);
        Assert.True(vm.ShowConsole);
        var session = Assert.Single(vm.Console.Sessions, s => s.IsTask);
        Assert.Equal(("run:Go", "▶ Go", "go run .", folder), (session.TaskKey, session.Title, session.PendingCommand, session.WorkingDirectory));
        Assert.True(vm.StopCommand.CanExecute(null));

        // Run again: same tab, interrupted and typed again.
        await vm.RunCommand.ExecuteAsync(null);
        Assert.Single(vm.Console.Sessions, s => s.IsTask);
        Assert.Equal(new ConsoleInputEventArgs(session, "go run .\r", true), inputs.Single());

        // Build has its own tab.
        await vm.BuildCommand.ExecuteAsync(null);
        Assert.Contains(vm.Console.Sessions, s => s is { TaskKey: "build:Go", PendingCommand: "go build ./..." });

        vm.StopCommand.Execute(null);
        Assert.Equal(2, inputs.Count(i => i is { Interrupt: true, Text: "" }));

        // Make target in its own "make" tab.
        var target = vm.MakeTargets.Single(t => t.Name == "build");
        Assert.Equal("Builds", target.Description);
        await vm.RunMakeTargetCommand.ExecuteAsync(target);
        Assert.Contains(vm.Console.Sessions, s => s is { TaskKey: "make", PendingCommand: "make build" });
    }

    [AvaloniaFact]
    public async Task Configure_saves_project_json_offers_gitignore_and_profile_is_remembered()
    {
        var (env, vm, folder) = await OpenGoProjectAsync();
        using var _ = env;
        Directory.CreateDirectory(Path.Combine(folder, ".git"));

        env.Dialogs.RunConfigAnswer = editor =>
        {
            Assert.Equal(2, editor.Profiles.Count);                       // starts from the suggestions
            editor.Add();
            editor.Selected!.Name = "dev";
            editor.Selected.Run = "go run ./cmd/server";
            editor.Selected.WorkingDirectory = "cmd";
            editor.Selected.EnvironmentText = "PORT=8080\n# comment\nDEBUG=1";
            editor.Profiles.Remove(editor.Profiles.Single(p => p.Name == "make"));
            return editor.Validate();
        };
        await vm.ConfigureRunCommand.ExecuteAsync(null);

        Assert.True(File.Exists(ProjectConfig.PathFor(folder)));
        Assert.True(File.Exists(ProjectConfig.ExamplePathFor(folder)));
        Assert.Single(env.Dialogs.Confirmations);                          // asked about .gitignore
        Assert.True(ProjectConfig.IsGitIgnored(folder));

        Assert.True(vm.ActiveProject.HasProjectConfig);
        Assert.Equal(["Go", "dev"], vm.RunProfiles.Select(p => p.Name));
        Assert.Equal("dev", vm.ActiveRunProfile?.Name);
        Assert.Equal(new Dictionary<string, string> { ["PORT"] = "8080", ["DEBUG"] = "1" }, vm.ActiveRunProfile!.Env);

        await vm.RunCommand.ExecuteAsync(null);
        var session = vm.Console.Sessions.Single(s => s.IsTask);
        Assert.Equal(Path.Combine(folder, "cmd"), session.WorkingDirectory);
        Assert.Equal("8080", session.Environment!["PORT"]);

        // Duplicate names are refused.
        var editor = new RunConfigViewModel([new RunProfile { Name = "a" }, new RunProfile { Name = "a" }], null);
        Assert.False(editor.Validate());
        Assert.NotNull(editor.Error);

        // The chosen profile comes back after a restart.
        await vm.PersistProjectsAsync();
        var again = await env.RestartAsync();
        await again.ActiveProject.RunConfigLoading;
        Assert.Equal("dev", again.ActiveRunProfile?.Name);
    }

    [AvaloniaFact]
    public async Task Make_menu_is_built_and_follows_Makefile_changes()
    {
        var (env, vm, folder) = await OpenGoProjectAsync();
        using var _ = env;
        var window = new MainWindow { DataContext = vm };
        window.Show();
        Dispatcher.UIThread.RunJobs();

        var make = window.FindControl<MenuItem>("MakeMenu")!;
        Assert.True(make.IsVisible);
        var headers = make.Items.OfType<MenuItem>().Select(Header).ToList();
        Assert.Contains("docker-*", headers);
        Assert.Contains(headers, h => h.StartsWith("build"));
        var profiles = window.FindControl<MenuItem>("ProfilesMenu")!;
        Assert.Equal(2, profiles.Items.Count);

        // Edited on disk (e.g. by git pull): the menu updates by itself.
        File.WriteAllText(Path.Combine(folder, "Makefile"), "deploy:\n\tx\n");
        for (var i = 0; i < 50 && !vm.MakeTargets.Any(t => t.Name == "deploy"); i++)
        {
            await Task.Delay(100);
            Dispatcher.UIThread.RunJobs();
            await vm.ActiveProject.RunConfigLoading;
        }
        Assert.Equal(["deploy"], vm.MakeTargets.Select(t => t.Name));
        Assert.Equal(["deploy"], make.Items.OfType<MenuItem>().Select(Header));
        window.Close();
    }

    private static string Header(MenuItem item) => item.Header switch
    {
        TextBlock t => t.Text ?? "",
        StackPanel p => p.Children.OfType<TextBlock>().First().Text ?? "",
        var other => other?.ToString() ?? "",
    };
}
