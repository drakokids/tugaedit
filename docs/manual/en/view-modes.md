# View modes and the tree editor

Above each editor there are **view mode** buttons. They only show for files that have more than one view, and only
the modes the file supports:

| Button | Mode | What for |
|---|---|---|
| 📄 | **Text** | The normal text editor. |
| 🌳 | **GUI** | The document as an editable tree (JSON, YAML, XML and relatives: `.jsonc`, `.yml`, `.svg`, `.csproj`, `.axaml`…). |
| 👁 | **Preview only** | The preview takes the editor's place (Markdown, HTML, PHP, SVG). |
| ▥ | **Text + preview** | Text on the left, preview in the right-hand panel. |
| ▥ | **GUI + preview** | Tree and preview (files that have both: `.svg`, `.xhtml`). |

The mode is **per tab**. *View → Preview* (and the panel's ✕) turns the active tab's preview on and off, keeping
Text or GUI. Your last choice becomes the default for the files you open next. Links opened from the *Docs* page
still use the panel as before.

## Tree editor (GUI)
Each row shows the **name** (key, `[index]` in a list, `@attribute` or XML element), the **value** coloured by type
and, on the right, the **type** (text, number, true/false, null, object, list, element, attribute).

- **Edit in place:** double click the name or the value (or **F2** for the name, **Enter** for the value). **Enter**
  saves, **Esc** cancels, **Shift+Enter** adds a line to the value. An invalid number or a duplicate name is refused
  with a message and the text stays as it was.
- **True/false:** the check box toggles the value (or **Enter**).
- **Context menu:** rename, edit value, *Change type ▸*, *Add inside ▸* / *Add after ▸* (you pick the type; the new
  node starts in edit mode), *Duplicate* (Ctrl/Cmd+D), *Move up / down* (Alt+↑ / Alt+↓), *Delete* (Delete) and
  *Show in text* (back to Text mode with the caret on the node).
- **Drag & drop:** drop on the top/bottom of a row to put it before/after, or on the middle of an object, list or
  element to put it inside. Only destinations that make sense are accepted (a named field doesn't go into a list;
  attributes stay with attributes).
- **Expand all / Collapse all** in the tree's bar.

### Text and tree are the same document
The tree doesn't rewrite the file: each change touches **only that node's characters**, so comments, order, quotes
and indentation stay as they were. Each change is **one undo step** — Ctrl/Cmd+Z undoes what you did in the text
and in the tree alike. What you type in Text mode shows up in the tree when you come back (or right away if it is
visible), keeping what was expanded and selected.

If the text has a syntax error, the tree shows the **last valid version**, dimmed and read-only, with the line and
the error. Fix it in Text mode and the tree becomes editable again. Read-only tabs show the tree without editing.

### Details
- **JSON:** comments and trailing commas are accepted (JSONC). New fields follow the spacing already used in the file.
- **YAML:** block and flow styles (`{a: 1}`, `[1, 2]`); multi-line texts are written as `|` blocks. Original
  quotes are kept. With several documents (`---`) the tree shows only the first; anchors and `*alias` show but
  aren't editable.
- **XML:** attributes come first (`@name`), then elements and text. An element with only text shows that text as
  its value. Names are validated and values escaped (`&lt;`, `&amp;`, …).
