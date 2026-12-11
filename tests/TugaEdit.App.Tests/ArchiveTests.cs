using System.Diagnostics;
using System.IO.Compression;
using System.Text;
using Avalonia.Headless.XUnit;
using SharpCompress.Archives.SevenZip;
using SharpCompress.Readers;
using TugaEdit.App.ViewModels;
using TugaEdit.Core.Archives;

namespace TugaEdit.App.Tests;

public sealed class ArchiveTests : IDisposable
{
    private readonly DirectoryInfo _dir = Directory.CreateTempSubdirectory("tugaedit-archive");

    public void Dispose() => _dir.Delete(recursive: true);

    private string P(string name) => Path.Combine(_dir.FullName, name);

    private string CreateZip()
    {
        var path = P("site.zip");
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        void Add(string name, string text, int? unixMode = null)
        {
            var e = zip.CreateEntry(name);
            if (unixMode is { } mode) e.ExternalAttributes = mode << 16;
            using var w = new StreamWriter(e.Open());
            w.Write(text);
        }
        zip.CreateEntry("css/");
        Add("css/main.css", "body { color: red; }");
        Add("index.html", "<h1>Olá</h1>");
        Add("tools/run.sh", "#!/bin/sh\necho hi\n", unixMode: Convert.ToInt32("100755", 8));
        return path;
    }

    private static readonly SevenZipItem[] SampleItems =
    [
        new("docs", true, []),
        new("docs/readme.md", false, Encoding.UTF8.GetBytes("# Olá, mundo — ação!\n")),
        new("empty.txt", false, []),
        new("src/main.go", false, Encoding.UTF8.GetBytes("package main\n\nfunc main() {}\n")),
        new("big.txt", false, Encoding.UTF8.GetBytes(string.Concat(Enumerable.Repeat("linha de texto repetida\n", 5000)))),
    ];

    private string Create7z(string name = "pack.7z")
    {
        var path = P(name);
        using var output = File.Create(path);
        SevenZipWriter.Write(output, SampleItems);
        return path;
    }

    private static Dictionary<string, string> Read7zWithSharpCompress(string path)
    {
        using var archive = SevenZipArchive.Open(path, new ReaderOptions());
        var result = new Dictionary<string, string>();
        foreach (var e in archive.Entries)
        {
            if (e.IsDirectory) { result[e.Key! + "/"] = ""; continue; }
            using var reader = new StreamReader(e.OpenEntryStream());
            result[e.Key!] = reader.ReadToEnd();
        }
        return result;
    }

    // --- bsdtar (libarchive) as an independent 7z implementation, when present (macOS, BSDs, Windows tar.exe)

    private static string? Bsdtar()
    {
        foreach (var candidate in new[] { "/usr/bin/tar", "bsdtar", "tar" })
        {
            try
            {
                var psi = new ProcessStartInfo(candidate, "--version") { RedirectStandardOutput = true, UseShellExecute = false };
                using var p = Process.Start(psi)!;
                var version = p.StandardOutput.ReadToEnd();
                p.WaitForExit();
                if (version.Contains("libarchive")) return candidate;
            }
            catch (Exception) { }
        }
        return null;
    }

    private static string Tar(string tar, string args, string? cwd = null)
    {
        var psi = new ProcessStartInfo(tar, args)
        {
            RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false,
            WorkingDirectory = cwd ?? Environment.CurrentDirectory,
        };
        using var p = Process.Start(psi)!;
        var output = p.StandardOutput.ReadToEnd();
        var error = p.StandardError.ReadToEnd();
        p.WaitForExit();
        Assert.True(p.ExitCode == 0, $"tar {args} failed: {error}");
        return output;
    }

    // ------------------------------------------------------------------ tests

    [Fact]
    public void Virtual_paths_split_into_archive_and_entry()
    {
        Assert.True(FileStore.TrySplit("/x/site.zip!/css/main.css", out var archive, out var entry));
        Assert.Equal("/x/site.zip", archive);
        Assert.Equal("css/main.css", entry);
        Assert.True(FileStore.TrySplit(@"C:\x\Pack.7Z!\a\b.txt", out archive, out entry));
        Assert.Equal(@"C:\x\Pack.7Z", archive);
        Assert.Equal("a/b.txt", entry);
        Assert.False(FileStore.IsInArchive("/x/site.zip"));
        Assert.True(FileStore.IsArchive("/x/site.zip"));
        Assert.False(FileStore.IsArchive("/x/site.zip!/inner.zip")); // nested archives are plain files
    }

    [Fact]
    public void Zip_lists_like_a_folder_and_reads_entries()
    {
        var zip = CreateZip();

        var root = FileStore.ListChildren(zip);
        Assert.Equal(new[] { ("css", true), ("tools", true), ("index.html", false) }, root.Select(e => (e.Name, e.IsDirectory)));
        Assert.Equal(FileStore.Combine(zip, "css"), root[0].FullPath);

        var css = Assert.Single(FileStore.ListChildren(root[0].FullPath));
        Assert.Equal("main.css", css.Name);
        Assert.Equal("body { color: red; }", FileStore.ReadAllText(css.FullPath));
        Assert.Equal("<h1>Olá</h1>", FileStore.ReadAllText(FileStore.Combine(zip, "index.html")));
        Assert.True(FileStore.Exists(css.FullPath));
        Assert.False(FileStore.Exists(FileStore.Combine(zip, "nope.txt")));
        Assert.False(FileStore.Exists(FileStore.Combine(zip, "css"))); // a folder isn't a file
    }

    [Fact]
    public void Saving_into_a_zip_changes_only_that_entry()
    {
        var zip = CreateZip();
        FileStore.WriteAllText(FileStore.Combine(zip, "css/main.css"), "body { color: blue; }");
        FileStore.WriteAllText(FileStore.Combine(zip, "tools/run.sh"), "#!/bin/sh\necho bye\n");

        using var archive = ZipFile.OpenRead(zip);
        string Text(string n) { using var r = new StreamReader(archive.GetEntry(n)!.Open()); return r.ReadToEnd(); }
        Assert.Equal("body { color: blue; }", Text("css/main.css"));
        Assert.Equal("<h1>Olá</h1>", Text("index.html"));
        Assert.Equal("#!/bin/sh\necho bye\n", Text("tools/run.sh"));
        Assert.Equal(Convert.ToInt32("100755", 8), (int)((uint)archive.GetEntry("tools/run.sh")!.ExternalAttributes >> 16)); // still executable
        Assert.Equal(4, archive.Entries.Count);
        Assert.Empty(Directory.GetFiles(_dir.FullName, "*.tugaedit-*")); // no temp files left behind
    }

    [Fact]
    public void Written_7z_reads_back_with_SharpCompress()
    {
        var files = Read7zWithSharpCompress(Create7z());

        Assert.Equal("# Olá, mundo — ação!\n", files["docs/readme.md"]);
        Assert.Equal("", files["empty.txt"]);
        Assert.Equal("package main\n\nfunc main() {}\n", files["src/main.go"]);
        Assert.Equal(24 * 5000, files["big.txt"].Length);
        Assert.Contains("docs/", files.Keys);
    }

    [Fact]
    public void Written_7z_reads_back_with_libarchive()
    {
        if (Bsdtar() is not { } tar) { Assert.Skip("bsdtar (libarchive) not available"); return; }
        var path = Create7z();

        var listing = Tar(tar, $"-tf \"{path}\"");
        foreach (var name in new[] { "docs/readme.md", "empty.txt", "src/main.go", "big.txt" })
            Assert.Contains(name, listing);

        // -O extracts to stdout; libarchive checks the CRCs
        Assert.Equal("package main\n\nfunc main() {}\n", Tar(tar, $"-xOf \"{path}\" src/main.go"));
        Assert.Equal("# Olá, mundo — ação!\n", Tar(tar, $"-xOf \"{path}\" docs/readme.md"));
    }

    [Fact]
    public void Editing_a_7z_made_by_another_tool_keeps_the_rest()
    {
        if (Bsdtar() is not { } tar) { Assert.Skip("bsdtar (libarchive) not available"); return; }

        var src = Directory.CreateDirectory(P("src"));
        Directory.CreateDirectory(Path.Combine(src.FullName, "conf"));
        File.WriteAllText(Path.Combine(src.FullName, "conf", "app.ini"), "[main]\nname = tuga\n");
        File.WriteAllText(Path.Combine(src.FullName, "notes.txt"), "keep me");
        var archive = P("other.7z");
        Tar(tar, $"--format 7zip -cf \"{archive}\" conf notes.txt", src.FullName);

        Assert.Equal(new[] { "conf", "notes.txt" }, FileStore.ListChildren(archive).Select(e => e.Name));
        var ini = FileStore.Combine(archive, "conf/app.ini");
        Assert.Equal("[main]\nname = tuga\n", FileStore.ReadAllText(ini));

        FileStore.WriteAllText(ini, "[main]\nname = tuga edit\n");

        Assert.Equal("[main]\nname = tuga edit\n", FileStore.ReadAllText(ini));
        Assert.Equal("keep me", FileStore.ReadAllText(FileStore.Combine(archive, "notes.txt")));
        Assert.Equal("[main]\nname = tuga edit\n", Tar(tar, $"-xOf \"{archive}\" conf/app.ini"));
        Assert.Equal("keep me", Tar(tar, $"-xOf \"{archive}\" notes.txt"));
        Assert.Contains("conf/", Tar(tar, $"-tf \"{archive}\""));
    }

    [Fact]
    public void A_broken_archive_shows_as_an_empty_folder()
    {
        File.WriteAllText(P("broken.zip"), "this is not a zip");
        var node = new FileNodeViewModel(P("broken.zip"), isDirectory: true);
        Assert.True(node.IsArchive);
        Assert.Empty(node.Children);
    }

    [AvaloniaFact]
    public async Task Preview_edit_and_save_a_file_inside_a_zip()
    {
        using var env = new TestEnvironment();
        var zip = Path.Combine(env.Dir.FullName, "site.zip");
        File.Copy(CreateZip(), zip);
        var vm = await env.CreateViewModelAsync();
        await vm.OpenFolderAsync(env.Dir.FullName);

        // The zip shows as a folder in the explorer
        var zipNode = vm.ExplorerRoots[0].Children.Single(n => n.Name == "site.zip");
        Assert.True(zipNode.IsDirectory);
        var cssNode = zipNode.Children.Single(n => n.Name == "css").Children.Single();

        vm.SelectedNode = cssNode;                         // single click: preview
        await WaitFor(() => vm.ActiveTab is not null);
        var tab = Assert.IsType<EditorTabViewModel>(vm.ActiveTab);
        Assert.True(tab.IsPreview);
        Assert.Equal("main.css", tab.Title);
        Assert.Equal("body { color: red; }", tab.Document.Text);

        vm.EditPreviewCommand.Execute(tab);                // Edit button
        tab.Document.Insert(0, "/* tuga */ ");
        await vm.SaveCommand.ExecuteAsync(null);

        Assert.False(tab.IsDirty);
        Assert.Equal("/* tuga */ body { color: red; }", FileStore.ReadAllText(cssNode.FullPath));
        Assert.Equal("<h1>Olá</h1>", FileStore.ReadAllText(FileStore.Combine(zip, "index.html")));
    }

    private static async Task WaitFor(Func<bool> condition)
    {
        for (var i = 0; i < 100 && !condition(); i++) await Task.Delay(10);
        Assert.True(condition());
    }
}
