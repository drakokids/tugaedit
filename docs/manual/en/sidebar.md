# Sidebar and Docs

## Activity bar
The narrow column on the left picks what the sidebar shows:

| Icon | Page |
|---|---|
| Folder | File explorer and recent files |
| Branch | Commit (Git) — see [git.md](git.md) |
| Book | Docs — the project's links |
| Cylinder | Database — see [database.md](database.md) |
| API | API requests — see [api.md](api.md) |

Each project remembers its page, also after reopening the app.

## Docs
A list of useful project links, saved in `.tugaedit/project.json` (`links` section), in groups.
Press **+** to add one. Each link has:

- **URL or folder** — the kind is guessed as you type (`http://localhost…`, `*.test`, `*.local` → app under test;
  other URLs → documentation; anything else → folder). It can be changed by hand.
- **Name** (optional; shows the URL otherwise) and **group** (optional; links of a group are shown together).

What you can do (buttons on the right on hover, right-click menu, double click):

| Kind | Double click | Other actions |
|---|---|---|
| Documentation | preview in the right-hand panel | open in browser, copy |
| App under test | preview (the full-screen button is handy to show someone) | open in browser, copy |
| Folder | show in the explorer (inside the project; outside, it is opened as a folder) | open in Finder / Explorer / file manager, copy the path |

All of them also have *Edit…*, *Move up/down* (within the group) and *Remove* (asks first).
The preview panel shows the link until another file is chosen.

Folders may be relative to the project (`docs/api`, `../specs`) or absolute (`~/Documents/specs`).

```json
{
  "links": [
    { "title": "net/http", "target": "https://pkg.go.dev/net/http", "kind": "docs", "group": "Go" },
    { "title": "Backoffice", "target": "http://localhost:8080/admin", "kind": "app" },
    { "title": "Specs", "target": "docs/api", "kind": "folder" }
  ]
}
```

As with the run commands, saving also writes `project.example.json` and, in a git repository, offers to add
`project.json` to `.gitignore`.
