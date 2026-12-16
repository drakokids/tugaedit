# Code: definitions, problems and fixes (LSP)

Tuga Edit talks to **language servers** (Language Server Protocol), the same ones other editors use. Each language
has its own in `languages.json`; when you open a file of that language the server starts by itself (one per
project) and is told everything you type, even before saving.

| Language | Configured server | Install |
|---|---|---|
| Go | `gopls` (formats on save) | `go install golang.org/x/tools/gopls@latest` |
| JavaScript / TypeScript | `typescript-language-server` | `npm i -g typescript typescript-language-server` |
| PHP | `intelephense` | `npm i -g intelephense` |
| Python | `pylsp` | `pip install python-lsp-server` |
| C / C++ | `clangd` | `clangd` / LLVM package |
| C# | `csharp-ls` | `dotnet tool install -g csharp-ls` |
| HTML, CSS, JSON | `vscode-html/css/json-language-server` | `npm i -g vscode-langservers-extracted` |
| YAML | `yaml-language-server` | `npm i -g yaml-language-server` |
| Shell | `bash-language-server` | `npm i -g bash-language-server` |

If a server isn't installed the language still works, just without these features. The program is looked up in
`PATH` and in the usual folders (`~/go/bin`, Homebrew, npm/nvm, `~/.local/bin`, `~/.cargo/bin`, `~/.dotnet/tools`…),
because apps started from the Dock / Start menu don't get the terminal's `PATH`.

## Navigating
- **Go to definition:** **F12** or **Ctrl+click** (**Cmd+click** on macOS) on a name. Opens the file with the
  caret on the definition. With several definitions they are listed in the bottom panel.
- **Back / Forward:** **Alt+←** / **Alt+→** (on macOS **Ctrl+-** / **Ctrl+Shift+-**) return to where you jumped from.
- **Find references:** **Shift+F12** lists every use in the bottom panel; click one to open it.
- **Hover:** rest the mouse on a name to see its signature and documentation, and the problems at that place.

They are also in the **Code** menu and in the editor's context menu (right click).

## Problems
The servers' errors and warnings are **underlined** in the text (red = error, orange = warning, blue =
information, dotted = hint) and listed in the **Problems** panel (**Ctrl/Cmd+Shift+M**, or click the ⛔ ⚠ ℹ counters
in the status bar). The panel shows the problems of every file the servers looked at (gopls, for instance, checks
the whole package); click a row to go there. **F8** / **Shift+F8** jump to the next / previous problem in the file.
The *Console* button brings the console back in the same place.

Linters with an LSP server add to the language's own: put them in the `languageServers` list (for instance
`golangci-lint-langserver` for Go, or the ESLint server for JavaScript).

## Quick fixes and formatting
- **Quick fixes** (**Ctrl+.** / **Cmd+.**): a menu with what the server offers for the caret or the selection —
  fix an error, organize imports, extract a function… The preferred one has a ★. Fixes in other files open them in
  a tab (changed, not saved).
- **Format document** (**Shift+Alt+F**) and **Format selection** use the server's formatter with the file's
  indentation. Each formatting is one undo step.
- **Format on save:** on for Go (`"formatOnSave": true`); you can turn it on for other languages.

## Configuration
In `languages.json` (in the config folder) each language can have `"languageServers"`:

```json
{ "id": "go", "name": "Go", "extensions": [".go"], "syntax": "go.xshd",
  "languageServers": [
    { "command": "gopls", "rootMarkers": ["go.work", "go.mod"], "formatOnSave": true,
      "settings": { "gopls": { "staticcheck": true } } },
    { "command": "golangci-lint-langserver",
      "initializationOptions": { "command": ["golangci-lint", "run", "--output.json.path=stdout", "--show-stats=false"] } }
  ] }
```

- `command`, `args`: the program (name or full path) and its arguments (many need `--stdio`).
- `rootMarkers`: files that mark the root; the server works on the nearest folder above the file that has one
  (else on the project folder).
- `settings`: what the server gets when it asks for configuration; `initializationOptions`: sent at start.
- `env`: environment variables; `languageIds`: extension → LSP id when the automatic one is wrong
  (`".vue": "vue"`); `name`: the name shown in Settings.

**Settings → Language servers** shows each server (language, folder, state, error message) with **Restart**; you
can also turn them all off. A server that dies is restarted by itself (up to 3 times in 3 minutes);
**Code → Restart language servers** restarts all of them (handy after installing one).
