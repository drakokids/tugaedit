# Editor

Shortcuts: **Mod** is `Cmd` on macOS and `Ctrl` on Windows/Linux.

## Editor footer

Every editor has a footer with information about the file:

| Left | |
|---|---|
| `120 lines · 3400 characters · 15 empty` | statistics (characters exclude line endings; empty = whitespace only) |
| `Ln 12, Col 5 (8 selected)` | caret position and selection size |
| `COLUMN` | shown while column mode is on |

Right, clickable:

- **Indentation** (`Spaces: 4` / `Tabs (4)`): detected from the file's content; with no indentation, the language's
  (`tabSize` / `useSpaces` in `languages.json`). *Convert to 2/4/8 spaces* or *Convert to tabs* rewrites the
  indentation of every line (Mod+Z undoes it in one step) and becomes what the Tab key inserts.
- **Encoding** (`UTF-8`, `UTF-8 BOM`, `UTF-16 LE/BE`, `ISO-8859-1`, `ISO-8859-15`, `Windows-1252`):
  - detected on open: BOM → that encoding; no BOM: UTF-8 when valid, else Windows-1252;
  - *Save with encoding* — the next Save writes the file with it. If some characters don't exist in that encoding
    (e.g. `€` in ISO-8859-1) the app asks before writing;
  - *Reopen with encoding* — reads the file from disk again with another encoding. Fixes text like `aÃ§Ã£o`
    (a UTF-8 file read as Windows-1252) or the other way round.
- **Line ending** (`LF`, `CRLF`, `CR`, or `Mixed` when the file mixes them): picking one converts every line. New
  lines use the same ending as the existing ones.
- **Padlock (read-only)**: lit when the file is write-protected. Clicking changes the file's own flag on disk (on
  macOS/Linux, its write permission). Files inside `.zip`/`.7z` and new files are only locked in the editor. A
  read-only file can't be saved over — use *Save as* or unlock it.

Saving always writes the file with the encoding, BOM and line endings it had (or the ones you chose).

## Edit menu

| Command | Shortcut | What it does |
|---|---|---|
| Undo / Redo | Mod+Z / Mod+Shift+Z (macOS), Ctrl+Y | |
| Cut / Copy / Paste / Select all | Mod+X / C / V / A | |
| Find... | Mod+F | search bar in the editor (match case, whole word, regular expressions); starts with the selected text |
| Replace... | Mod+Alt+F (macOS), Ctrl+H | the same bar with replace |
| Find next / previous | F3 / Shift+F3 | |
| Find in files... | Mod+Shift+F | window searching every text file of the project (see below) |
| Go to line... | Ctrl+G | `12` or `12:5` (line:column) |
| Column mode | Alt+Shift+C | multi-line selections become rectangles: typing changes every line at once. Alt+drag with the mouse does the same without the mode |

**Lines** — work on the selected lines, or the caret's line:

| Command | Shortcut |
|---|---|
| Duplicate line / selection (a selection within one line duplicates just the text) | Mod+Shift+D |
| Delete line | Mod+Shift+K |
| Move up / down | Alt+↑ / Alt+↓ |
| Join lines (no selection: joins with the next line) | Mod+J |

These work on the selection or, **with nothing selected, on the whole file**: remove empty lines, trim trailing
spaces, sort A→Z / Z→A (case-insensitive, following the system language's rules), remove duplicate lines (keeps the
first).

**Text** — UPPERCASE (Mod+Shift+U), lowercase, Title Case (on the selection, or the word at the caret);
toggle comment (Mod+/) with the language's syntax (`lineComment` / `blockComment` in `languages.json`:
`//`, `#`, `--`, `<!-- -->`…); indent / outdent (Tab / Shift+Tab).

Each command is a single undo step.

## Find in files

*Edit → Find in files* (Mod+Shift+F) searches every text file in the project folder. Version control, dependency
and build folders (`.git`, `node_modules`, `bin`, `obj`, `dist`, `build`, `target`, `.venv`…) and files over 5 MB
are skipped; the search stops after 5000 matches.

- Options: match case, whole word, regular expression.
- Open files are searched with the text in the editor (even unsaved).
- Double click (or Enter) on a result opens the file with the caret on the match.
- **Replace all** asks first. Open files are changed in the editor, unsaved (you can undo); the others are written
  right away, each in its own encoding. Read-only files are skipped. With regular expressions, `$1`, `$2`… in the
  replacement insert the groups.

## Explorer icons

Each file shows a colored label (`GO`, `PHP`, `JS`, `{}`, `YML`, `PDF`…) and some folders have their own color
(`src`, `tests`, `docs`, `node_modules`…). It all comes from `"icons"` in `file-types.json`:

```jsonc
"icons": {
  "files":      { ".go": ["GO", "#00ADD8"], "Dockerfile": ["DKR", "#2496ED"] },  // exact name or extension
  "categories": { "Image": ["IMG", "#26A69A"] },                                 // when no extension matches
  "folders":    { "src": "#42A5F5" },
  "defaultFolder": "#C09553"
}
```

Lookup order: exact file name, then the longest extension, then the category; no match gives a plain file icon.
Labels on light colors use dark text.
