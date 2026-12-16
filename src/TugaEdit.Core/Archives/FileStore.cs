using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using SharpCompress.Archives.SevenZip;
using SharpCompress.Readers;

namespace TugaEdit.Core.Archives;

/// <summary>A child shown in the explorer: a file or folder on disk, or an entry inside an archive.</summary>
public sealed record StoreEntry(string Name, string FullPath, bool IsDirectory);

/// <summary>
/// Reads and writes files on disk <i>and inside .zip / .7z archives</i>, so archives can be browsed
/// like folders and their files previewed, edited and saved.
/// A file inside an archive has a virtual path: <c>/path/site.zip!/css/main.css</c>.
/// </summary>
public static partial class FileStore
{
    public static readonly IReadOnlyList<string> ArchiveExtensions = [".zip", ".7z"];

    [GeneratedRegex(@"^(?<archive>.+?\.(?:zip|7z))!(?:[\\/](?<entry>.*))?$", RegexOptions.IgnoreCase)]
    private static partial Regex VirtualPathRegex();

    private sealed record Item(string Key, string Path, bool IsDirectory, long Size, DateTime? Modified, int? Attributes);

    private static readonly Dictionary<string, (DateTime Stamp, long Length, List<Item> Items)> Cache = new();
    private static readonly object CacheLock = new();

    // ------------------------------------------------------------------ paths

    /// <summary>A .zip / .7z file on disk (it shows as a folder in the explorer).</summary>
    public static bool IsArchive(string path) =>
        !IsInArchive(path) && ArchiveExtensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase);

    public static bool IsInArchive(string path) => TrySplit(path, out _, out _);

    /// <summary>Splits <c>site.zip!/css/main.css</c> into the archive and the entry ("css/main.css").</summary>
    public static bool TrySplit(string path, out string archive, out string entry)
    {
        var match = VirtualPathRegex().Match(path);
        archive = match.Success ? match.Groups["archive"].Value : "";
        entry = match.Success ? Normalize(match.Groups["entry"].Value) : "";
        return match.Success;
    }

    public static string Combine(string archive, string entry) => archive + "!/" + Normalize(entry);

    private static string Normalize(string entry) => entry.Replace('\\', '/').Trim('/');

    // ------------------------------------------------------------------ reading

    public static bool Exists(string path)
    {
        if (!TrySplit(path, out var archive, out var entry)) return File.Exists(path);
        try
        {
            return File.Exists(archive) && Find(archive, entry) is { IsDirectory: false };
        }
        catch (Exception e) when (IsArchiveError(e))
        {
            return false;
        }
    }

    public static long Length(string path) =>
        TrySplit(path, out var archive, out var entry)
            ? (Find(archive, entry) ?? throw NotFound(path)).Size
            : new FileInfo(path).Length;

    public static byte[] ReadAllBytes(string path)
    {
        if (!TrySplit(path, out var archive, out var entry)) return File.ReadAllBytes(path);
        var item = Find(archive, entry) ?? throw NotFound(path);
        using var source = OpenEntry(archive, item);
        using var copy = new MemoryStream();
        source.CopyTo(copy);
        return copy.ToArray();
    }

    /// <summary>Up to <paramref name="max"/> bytes from the start (to tell text from binary).</summary>
    public static byte[] ReadPrefix(string path, int max)
    {
        using var stream = TrySplit(path, out var archive, out var entry)
            ? OpenEntry(archive, Find(archive, entry) ?? throw NotFound(path))
            : File.OpenRead(path);
        var buffer = new byte[max];
        var total = 0;
        int read;
        while (total < max && (read = stream.Read(buffer, total, max - total)) > 0) total += read;
        return buffer[..total];
    }

    /// <summary>Text with BOM detection (UTF-8 by default), like <see cref="File.ReadAllText(string)"/>.</summary>
    public static string ReadAllText(string path)
    {
        using var reader = new StreamReader(new MemoryStream(ReadAllBytes(path)), Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        return reader.ReadToEnd();
    }

    /// <summary>Text and the encoding it was stored with (BOM, else UTF-8 if valid, else Windows-1252).</summary>
    public static (string Text, Text.TextEncoding Encoding) ReadText(string path) => Text.TextCodec.Decode(ReadAllBytes(path));

    /// <summary>Read-only on disk. Entries of an archive follow the archive file.</summary>
    public static bool IsReadOnly(string path)
    {
        var file = TrySplit(path, out var archive, out _) ? archive : path;
        return File.Exists(file) && File.GetAttributes(file).HasFlag(FileAttributes.ReadOnly);
    }

    /// <summary>Sets or clears the read-only flag of a file on disk (on Unix: its write permission).</summary>
    public static void SetReadOnly(string path, bool readOnly)
    {
        if (IsInArchive(path)) throw new InvalidOperationException("Entries of an archive have no read-only flag.");
        var attributes = File.GetAttributes(path);
        File.SetAttributes(path, readOnly ? attributes | FileAttributes.ReadOnly : attributes & ~FileAttributes.ReadOnly);
    }

    /// <summary>Files and folders directly inside a folder, an archive, or a folder inside an archive.</summary>
    public static IReadOnlyList<StoreEntry> ListChildren(string path)
    {
        string archive, prefix;
        if (TrySplit(path, out archive, out prefix)) { }
        else if (IsArchive(path)) { archive = path; prefix = ""; }
        else return ListDirectory(path);

        if (prefix.Length > 0) prefix += "/";
        var children = new Dictionary<string, bool>(StringComparer.Ordinal); // name → is folder
        foreach (var item in Items(archive))
        {
            if (!item.Path.StartsWith(prefix, StringComparison.Ordinal) || item.Path.Length == prefix.Length) continue;
            var rest = item.Path[prefix.Length..];
            var slash = rest.IndexOf('/');
            var name = slash < 0 ? rest : rest[..slash];
            var isFolder = slash >= 0 || item.IsDirectory;
            children[name] = children.GetValueOrDefault(name) || isFolder;
        }

        return children
            .OrderBy(c => !c.Value).ThenBy(c => c.Key, StringComparer.OrdinalIgnoreCase)
            .Select(c => new StoreEntry(c.Key, Combine(archive, prefix + c.Key), c.Value))
            .ToList();
    }

    private static IReadOnlyList<StoreEntry> ListDirectory(string path)
    {
        var dir = new DirectoryInfo(path);
        static bool Visible(FileSystemInfo i) => !i.Name.StartsWith('.') && !i.Attributes.HasFlag(FileAttributes.Hidden);
        return dir.EnumerateDirectories().Where(Visible).OrderBy(d => d.Name, StringComparer.OrdinalIgnoreCase)
            .Select(d => new StoreEntry(d.Name, d.FullName, true))
            .Concat(dir.EnumerateFiles().Where(Visible).OrderBy(f => f.Name, StringComparer.OrdinalIgnoreCase)
                .Select(f => new StoreEntry(f.Name, f.FullName, IsArchive(f.FullName))))
            .ToList();
    }

    /// <summary>
    /// Copies a file from an archive to a temp folder, for apps that need a real file (image viewer, ...).
    /// Disk files are returned as they are.
    /// </summary>
    public static string MaterializeForExternalApp(string path)
    {
        if (!TrySplit(path, out var archive, out var entry)) return path;
        var folder = Path.Combine(Path.GetTempPath(), "TugaEdit", "archives",
            Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(archive)))[..16]);
        var target = Path.Combine(folder, entry.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        File.WriteAllBytes(target, ReadAllBytes(path));
        return target;
    }

    // ------------------------------------------------------------------ writing

    public static void WriteAllText(string path, string text) =>
        WriteAllBytes(path, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false).GetBytes(text));

    /// <summary>Writes text with the given encoding (and its BOM, if it has one).</summary>
    public static void WriteAllText(string path, string text, Text.TextEncoding encoding) =>
        WriteAllBytes(path, Text.TextCodec.Encode(text, encoding));

    /// <summary>
    /// Writes a file. Inside an archive the archive is rebuilt in a temp file and then swapped in,
    /// so a failure never leaves a half-written archive.
    /// </summary>
    public static void WriteAllBytes(string path, byte[] data)
    {
        if (!TrySplit(path, out var archive, out var entry))
        {
            File.WriteAllBytes(path, data);
            return;
        }

        var temp = archive + ".tugaedit-" + Guid.NewGuid().ToString("N")[..8];
        try
        {
            if (Path.GetExtension(archive).Equals(".zip", StringComparison.OrdinalIgnoreCase))
                WriteZipEntry(archive, temp, entry, data);
            else
                Write7zEntry(archive, temp, entry, data);
            File.Move(temp, archive, overwrite: true);
        }
        finally
        {
            if (File.Exists(temp)) File.Delete(temp);
            Invalidate(archive);
        }
    }

    private static void WriteZipEntry(string archive, string temp, string entry, byte[] data)
    {
        File.Copy(archive, temp);
        using var zip = ZipFile.Open(temp, ZipArchiveMode.Update);
        var old = zip.Entries.FirstOrDefault(e => Normalize(e.FullName) == entry && !e.FullName.EndsWith('/'));
        var created = zip.CreateEntry(old?.FullName ?? entry, CompressionLevel.Optimal);
        if (old is not null)
        {
            created.ExternalAttributes = old.ExternalAttributes; // keeps unix permissions
            created.Comment = old.Comment;
            old.Delete();
        }
        created.LastWriteTime = DateTimeOffset.Now;
        using var stream = created.Open();
        stream.Write(data);
    }

    private static void Write7zEntry(string archive, string temp, string entry, byte[] data)
    {
        var items = new List<SevenZipItem>();
        var replaced = false;
        using (var sevenZip = SevenZipArchive.Open(archive, new ReaderOptions()))
        {
            if (sevenZip.Entries.Any(e => e.IsEncrypted))
                throw new NotSupportedException("Password-protected .7z archives can't be saved.");

            // Sequential read: random access on a solid archive would decompress it again per file.
            using var reader = sevenZip.ExtractAllEntries();
            while (reader.MoveToNextEntry())
            {
                var e = reader.Entry;
                var name = Normalize(e.Key ?? "");
                byte[] bytes = [];
                if (!e.IsDirectory)
                {
                    if (name == entry)
                    {
                        bytes = data;
                        replaced = true;
                    }
                    else
                    {
                        using var copy = new MemoryStream();
                        reader.WriteEntryTo(copy);
                        bytes = copy.ToArray();
                    }
                }
                items.Add(new SevenZipItem(e.Key ?? name, e.IsDirectory, bytes,
                    name == entry ? DateTime.UtcNow : e.LastModifiedTime, e.Attrib));
            }
        }
        if (!replaced) items.Add(new SevenZipItem(entry, false, data, DateTime.UtcNow));

        using var output = File.Create(temp);
        SevenZipWriter.Write(output, items);
    }

    // ------------------------------------------------------------------ archive index

    private static Item? Find(string archive, string entry) =>
        Items(archive).FirstOrDefault(i => i.Path == entry && !i.IsDirectory)
        ?? Items(archive).FirstOrDefault(i => i.Path == entry);

    private static List<Item> Items(string archive)
    {
        var info = new FileInfo(archive);
        if (!info.Exists) throw new FileNotFoundException(archive);
        var key = info.FullName;
        lock (CacheLock)
        {
            if (Cache.TryGetValue(key, out var cached) && cached.Stamp == info.LastWriteTimeUtc && cached.Length == info.Length)
                return cached.Items;
        }

        var items = Path.GetExtension(archive).Equals(".zip", StringComparison.OrdinalIgnoreCase)
            ? ReadZipIndex(archive)
            : Read7zIndex(archive);
        lock (CacheLock) Cache[key] = (info.LastWriteTimeUtc, info.Length, items);
        return items;
    }

    private static List<Item> ReadZipIndex(string archive)
    {
        using var zip = ZipFile.OpenRead(archive);
        return zip.Entries
            .Select(e => new Item(e.FullName, Normalize(e.FullName), e.FullName.EndsWith('/') || e.FullName.EndsWith('\\'),
                e.Length, e.LastWriteTime.UtcDateTime, e.ExternalAttributes))
            .Where(i => i.Path.Length > 0)
            .ToList();
    }

    private static List<Item> Read7zIndex(string archive)
    {
        using var sevenZip = SevenZipArchive.Open(archive, new ReaderOptions());
        return sevenZip.Entries
            .Select(e => new Item(e.Key ?? "", Normalize(e.Key ?? ""), e.IsDirectory, e.Size, e.LastModifiedTime, e.Attrib))
            .Where(i => i.Path.Length > 0)
            .ToList();
    }

    private static Stream OpenEntry(string archive, Item item)
    {
        if (Path.GetExtension(archive).Equals(".zip", StringComparison.OrdinalIgnoreCase))
        {
            var zip = ZipFile.OpenRead(archive);
            var entry = zip.GetEntry(item.Key) ?? throw NotFound(Combine(archive, item.Path));
            return new OwningStream(entry.Open(), zip);
        }

        var sevenZip = SevenZipArchive.Open(archive, new ReaderOptions());
        var match = sevenZip.Entries.First(e => e.Key == item.Key);
        return new OwningStream(match.OpenEntryStream(), sevenZip);
    }

    private static void Invalidate(string archive)
    {
        lock (CacheLock) Cache.Remove(Path.GetFullPath(archive));
    }

    private static FileNotFoundException NotFound(string path) => new($"Not found: {path}", path);

    /// <summary>Errors that mean "this archive can't be read" (corrupt, unsupported, encrypted).</summary>
    public static bool IsArchiveError(Exception e) =>
        e is IOException or InvalidDataException or NotSupportedException or UnauthorizedAccessException
            or SharpCompress.Common.ArchiveException or InvalidOperationException;

    /// <summary>An entry stream that also disposes the archive it came from.</summary>
    private sealed class OwningStream(Stream inner, IDisposable owner) : Stream
    {
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => inner.Length;
        public override long Position { get => inner.Position; set => throw new NotSupportedException(); }
        public override int Read(byte[] buffer, int offset, int count) => inner.Read(buffer, offset, count);
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                inner.Dispose();
                owner.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
