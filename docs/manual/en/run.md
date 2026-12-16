# Run, build and Make

## Toolbar and Run menu
Top right: the active **profile**, ▶ **Run** (F5), 🔨 **Build** (Ctrl/Cmd+Shift+B), ■ **Stop** (Shift+F5) and
⚙ **Configure commands…**. The *Run* menu has the same actions plus the profile choice.

- Modified project files are saved before running.
- Each command runs in its own console tab (`▶ dev`, `⚒ dev`, `make`). Running again reuses that tab: it sends
  Ctrl+C to whatever is running and types the command again.
- **Stop** sends Ctrl+C to every task tab. The shell stays open, with its history.
- The chosen profile is remembered per project.

## Profiles (`.tugaedit/project.json`)
Without the file, profiles are suggested from what the folder contains:

| File | Build | Run |
|---|---|---|
| `go.mod` | `go build ./...` | `go run .` |
| `package.json` (npm/pnpm/yarn/bun from the lockfile) | `build` script | `dev`/`start`/`serve` script |
| application `*.csproj` | `dotnet build` | `dotnet run --project …` |
| `artisan` / `bin/console` / `composer.json` / `index.php` | `composer install` | `php artisan serve` / `php -S localhost:8000 -t public` |
| `Cargo.toml` | `cargo build` | `cargo run` |
| `manage.py` / `main.py` | — | `python manage.py runserver` / `python main.py` |
| `Makefile` | `make build`/`all` | `make run`/`dev`/`start`/`serve` |

*Run → Configure commands…* edits the list: name, build command, run command, working folder (relative to the
project) and environment variables (`NAME=value`, one per line; `#` comments).

Saving writes:
- `.tugaedit/project.json` — the real configuration (variables may hold passwords);
- `.tugaedit/project.example.json` — the same without variable values, to commit as a template;
- in a git repository, the app offers to add `.tugaedit/project.json` to `.gitignore`.

The file can be edited by hand (`//` comments allowed); the app reloads it when it changes.

```json
{
  "profiles": [
    { "name": "dev", "build": "go build ./...", "run": "go run ./cmd/server",
      "workingDirectory": "", "env": { "PORT": "8080" } }
  ]
}
```

## Make menu
Shown when the project has a `Makefile`, `makefile`, `GNUmakefile` or `*.mk`. Lists the targets (not variables,
`.PHONY` or `%` pattern rules), described by a `## …` comment on the same or the previous line. Targets sharing a
prefix (`docker-build`, `docker-push`) go into a `docker-*` submenu; with several files there is one submenu per
file. Clicking runs `make <target>` (or `make -f file.mk <target>`) in the `make` tab. The menu refreshes by itself
when a Makefile changes (e.g. after `git pull`).
