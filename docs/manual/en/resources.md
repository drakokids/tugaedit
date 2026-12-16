# Resource files (.res) and Apple icons (.icns)

These binary files open in the app's own editor, like text files: a **single click** shows them in the preview tab,
a **double click** (or **Edit**) opens a normal tab. The first change turns the preview tab into a normal one.
**Save** (Ctrl/Cmd+S), **Save as** and the question on close work as for text files; *Run/Build* also saves these
tabs before running.

The kind of `.res` is recognised from its content:

| Content | Editor |
|---|---|
| Compiled Windows resources (rc.exe, windres, Delphi, Lazarus/Free Pascal, Go's `rsrc`…) | Editable |
| Godot 3/4 binary resource (`RSRC`) | Read only |
| Anything else | Binary file preview, as before |

## Windows resources (.res)
On the left, resources grouped by type (`GROUP_ICON`, `VERSIONINFO`, `MANIFEST`, `STRINGTABLE`, `BITMAP`, `RCDATA`,
named types…), each with its **name** (`MAINICON` or a number `#1`) and **language** (`1033 en-US`, `0 neutral`).
On the right, the selected resource:

- **Icons and cursors** (`GROUP_ICON`, `GROUP_CURSOR`): every image of the group with size, colour depth, format
  (BMP or PNG) and, for cursors, the hotspot. The `ICON`/`CURSOR` images of a group are not listed separately.
- **Bitmaps** and pictures stored in `RCDATA` (PNG, JPEG, GIF, BMP, ICO — common in Lazarus and Delphi): the image.
- **String table** (`STRINGTABLE`): one table per language with *ID* and *Text*, editable in the grid; *Add text*
  takes the first free id. An invalid or repeated id is shown below and not applied until fixed. (The file stores
  strings in blocks of 16; the app rebuilds the blocks itself.)
- **Version info** (`VERSIONINFO`): file and product versions (up to four numbers, `1.2.0.15`), the table's
  language/code page (`040904B0` = English, Unicode) and the fields (`CompanyName`, `FileDescription`,
  `ProductName`, `LegalCopyright`…), with *Add field* / *Remove field*.
- **Manifest**, HTML and text `RCDATA`: a text editor (keeps UTF-8/UTF-16 and the BOM, if there was one).
- **Others** (`DIALOG`, `MENU`, binary `RCDATA`…): hex view (first 64 KB).

### Actions
- **Add ▾**
  - *Icon*: an `.ico` (all its images) or any picture (PNG, JPEG, BMP, GIF, WebP), converted to 16, 24, 32, 48, 64,
    128 and 256 pixels. Asks for the name (the first icon suggests `MAINICON`, which Windows and Lazarus/Delphi use
    as the application icon).
  - *Cursor*: a `.cur` (with hotspot) or a picture.
  - *Bitmap*: a `.bmp` (stored as it is) or another picture (stored as a 32-bit bitmap).
  - *Version info* and *Manifest*: created with defaults (manifest with `asInvoker` and DPI awareness).
  - *String table*: asks for the language.
  - *Any file*: added as `RCDATA` with the name you choose.
- **Replace…**: takes the content from a file (in an icon/cursor group the old images go and the new ones get free
  ids; images shared with another group stay).
- **Export…**: icons → `.ico`, cursors → `.cur`, bitmaps → `.bmp`, manifest → `.manifest`, pictures → their own
  format, string table → an `.rc` `STRINGTABLE` block, anything else → `.bin`.
- **Rename…**: name and language. The language accepts a number (`1033`), hex (`0x0816`) or a culture name
  (`pt-PT`). An icon group's images follow its language.
- **Remove**: deletes the resource (for a group, also the images no other group uses).

New resources get the language most used in the file. Nothing is written to disk until you save.

## Godot resources (binary .res)
Read only: type, Godot and format versions, `uid://`, external resources (type, path, uid) and each sub-resource
with its properties as a tree (vectors, colours, arrays, dictionaries, `SubResource`/`ExtResource` references;
long arrays show their first 256 items). `Image` resources stored uncompressed (`RGBA8`, `RGB8`, `L8`, `LA8`) are
shown on the right. Compressed files (`RSCC`) only say they are compressed. To edit, use the text format `.tres`,
which the text editor already highlights.

## Apple icons (.icns)
A gallery of every size in the file, largest first: label (`128×128@2x`), element code (`ic13`), format (PNG, RGB,
ARGB, JPEG 2000) and size in bytes. Masks (`s8mk`…) and other data (version, dark-mode icon…) come last and are
kept as they are.

- **Generate from picture…**: replaces every image with the standard set (16 to 1024 pixels, what `iconutil` makes)
  from a single picture — ideally 1024×1024; a smaller one gets a warning.
- **Add size ▾**: lists the missing sizes; pick one, then the picture (it is resized).
- **Replace…**: swaps the selected size for another picture (resized to that size; the old RGB + mask and ARGB
  formats are written in the same format).
- **Export PNG…**: saves the selected size as PNG.
- **Remove**: deletes the size (an RGB image takes its mask with it).

On save the table of contents (`TOC`) is rewritten. JPEG 2000 images (very old files) have no preview but are kept.
