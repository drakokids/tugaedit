using System.Text;

namespace TugaEdit.Core.Text;

/// <summary>An encoding a text file can be read and written with (shown in the editor's footer).</summary>
public sealed record TextEncoding(string Id, string Name, int CodePage, bool Bom)
{
    public static readonly TextEncoding Utf8 = new("utf-8", "UTF-8", 65001, false);
    public static readonly TextEncoding Utf8Bom = new("utf-8-bom", "UTF-8 BOM", 65001, true);
    public static readonly TextEncoding Utf16Le = new("utf-16le", "UTF-16 LE", 1200, true);
    public static readonly TextEncoding Utf16Be = new("utf-16be", "UTF-16 BE", 1201, true);
    public static readonly TextEncoding Latin1 = new("iso-8859-1", "ISO-8859-1", 28591, false);
    public static readonly TextEncoding Latin9 = new("iso-8859-15", "ISO-8859-15", 28605, false);
    public static readonly TextEncoding Windows1252 = new("windows-1252", "Windows-1252", 1252, false);

    public static IReadOnlyList<TextEncoding> All { get; } = [Utf8, Utf8Bom, Utf16Le, Utf16Be, Latin1, Latin9, Windows1252];

    public static TextEncoding? FromId(string? id) => All.FirstOrDefault(e => e.Id == id);

    /// <summary>The .NET encoding; never throws on bad bytes when decoding (they become U+FFFD).</summary>
    public Encoding GetEncoding() => CodePage switch
    {
        65001 => new UTF8Encoding(Bom),
        1200 => new UnicodeEncoding(bigEndian: false, byteOrderMark: true),
        1201 => new UnicodeEncoding(bigEndian: true, byteOrderMark: true),
        _ => TextCodec.CodePage(CodePage),
    };

    public override string ToString() => Name;
}

/// <summary>Line ending of a text file. <see cref="Mixed"/> is only ever detected, never written.</summary>
public enum LineEnding { LF, CRLF, CR, Mixed }

/// <summary>
/// Reads and writes text files keeping what they were: encoding (with or without BOM) is detected from
/// the bytes, and written back the same way.
/// </summary>
public static class TextCodec
{
    static TextCodec() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

    internal static Encoding CodePage(int codePage) => Encoding.GetEncoding(codePage);

    /// <summary>
    /// BOM → that encoding. No BOM: valid UTF-8 → UTF-8; otherwise Windows-1252 (a superset of
    /// ISO-8859-1 for printable text, the usual legacy encoding of Western files).
    /// </summary>
    public static TextEncoding Detect(ReadOnlySpan<byte> bytes)
    {
        if (bytes.StartsWith((ReadOnlySpan<byte>)[0xEF, 0xBB, 0xBF])) return TextEncoding.Utf8Bom;
        if (bytes.StartsWith((ReadOnlySpan<byte>)[0xFF, 0xFE])) return TextEncoding.Utf16Le;
        if (bytes.StartsWith((ReadOnlySpan<byte>)[0xFE, 0xFF])) return TextEncoding.Utf16Be;
        return IsValidUtf8(bytes) ? TextEncoding.Utf8 : TextEncoding.Windows1252;
    }

    private static bool IsValidUtf8(ReadOnlySpan<byte> bytes) => System.Text.Unicode.Utf8.IsValid(bytes);

    public static (string Text, TextEncoding Encoding) Decode(byte[] bytes)
    {
        var encoding = Detect(bytes);
        return (Decode(bytes, encoding), encoding);
    }

    /// <summary>Decodes with the given encoding (Reopen with…), skipping its BOM if present.</summary>
    public static string Decode(byte[] bytes, TextEncoding encoding)
    {
        var enc = encoding.GetEncoding();
        var span = bytes.AsSpan();
        var preamble = enc.GetPreamble();
        if (preamble.Length > 0 && span.StartsWith(preamble)) span = span[preamble.Length..];
        else if (encoding.CodePage == 65001 && span.StartsWith((ReadOnlySpan<byte>)[0xEF, 0xBB, 0xBF])) span = span[3..];
        return enc.GetString(span);
    }

    public static byte[] Encode(string text, TextEncoding encoding)
    {
        var enc = encoding.GetEncoding();
        var preamble = encoding.Bom ? enc.GetPreamble() : [];
        var body = enc.GetBytes(text);
        if (preamble.Length == 0) return body;
        var result = new byte[preamble.Length + body.Length];
        preamble.CopyTo(result, 0);
        body.CopyTo(result, preamble.Length);
        return result;
    }

    /// <summary>Characters the encoding can't represent (they would be saved as '?').</summary>
    public static bool CanEncode(string text, TextEncoding encoding)
    {
        if (encoding.CodePage is 65001 or 1200 or 1201) return true;
        var strict = Encoding.GetEncoding(encoding.CodePage, EncoderFallback.ExceptionFallback, DecoderFallback.ReplacementFallback);
        try { strict.GetByteCount(text); return true; }
        catch (EncoderFallbackException) { return false; }
    }

    // ---- line endings

    /// <summary>The line ending used by the text; null when there is a single line.</summary>
    public static LineEnding? DetectLineEnding(string text)
    {
        int lf = 0, crlf = 0, cr = 0;
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] == '\r')
            {
                if (i + 1 < text.Length && text[i + 1] == '\n') { crlf++; i++; }
                else cr++;
            }
            else if (text[i] == '\n') lf++;
        }
        var kinds = (lf > 0 ? 1 : 0) + (crlf > 0 ? 1 : 0) + (cr > 0 ? 1 : 0);
        return kinds switch
        {
            0 => null,
            > 1 => LineEnding.Mixed,
            _ => lf > 0 ? LineEnding.LF : crlf > 0 ? LineEnding.CRLF : LineEnding.CR,
        };
    }

    public static string Delimiter(LineEnding ending) => ending switch
    {
        LineEnding.CRLF => "\r\n",
        LineEnding.CR => "\r",
        _ => "\n",
    };

    public static LineEnding PlatformDefault => Environment.NewLine == "\r\n" ? LineEnding.CRLF : LineEnding.LF;

    public static string Label(LineEnding ending) => ending.ToString();

    // ---- indentation

    /// <summary>
    /// Guesses the indentation of the text: tabs when most indented lines start with a tab, otherwise
    /// the most common step between the space indents of consecutive lines (2, 3, 4 or 8).
    /// Null when there is not enough indented text to tell.
    /// </summary>
    public static (bool UseTabs, int Size)? DetectIndentation(string text)
    {
        int tabs = 0, spaces = 0, previous = 0;
        var steps = new Dictionary<int, int>();
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.TrimEnd('\r');
            if (line.Trim().Length == 0) continue;
            if (line[0] == '\t') { tabs++; previous = 0; continue; }

            var count = 0;
            while (count < line.Length && line[count] == ' ') count++;
            // Skip block-comment continuation lines (" * text") which are off by one.
            if (count > 0 && count < line.Length && line[count] == '*') continue;
            if (count > 0) spaces++;
            var step = Math.Abs(count - previous);
            if (step is 2 or 3 or 4 or 8) steps[step] = steps.GetValueOrDefault(step) + 1;
            previous = count;
        }

        if (tabs == 0 && spaces == 0) return null;
        if (tabs > spaces) return (true, 4);
        if (steps.Count == 0) return null;
        var best = steps.OrderByDescending(s => s.Value).ThenBy(s => s.Key).First().Key;
        return (false, best);
    }

    /// <summary>
    /// Rewrites leading whitespace from one indentation to another (tabs ↔ spaces, or 2 → 4 spaces).
    /// <paramref name="fromSize"/> is the current indent size (and tab width).
    /// Partial indents (e.g. 3 spaces with size 2) keep the leftover as spaces.
    /// </summary>
    public static string Reindent(string text, int fromSize, bool toTabs, int toSize)
    {
        fromSize = Math.Max(1, fromSize);
        toSize = Math.Max(1, toSize);
        var sb = new StringBuilder(text.Length);
        var start = 0;
        while (start <= text.Length)
        {
            var end = text.IndexOf('\n', start);
            var line = end < 0 ? text[start..] : text[start..(end + 1)];

            var columns = 0;
            var i = 0;
            for (; i < line.Length; i++)
            {
                if (line[i] == ' ') columns++;
                else if (line[i] == '\t') columns += fromSize - columns % fromSize;
                else break;
            }
            var levels = columns / fromSize; // a tab counts as reaching the next multiple of fromSize
            var rest = columns - levels * fromSize;
            if (i > 0)
            {
                sb.Append(toTabs ? new string('\t', levels) : new string(' ', levels * toSize));
                sb.Append(' ', rest);
                sb.Append(line, i, line.Length - i);
            }
            else sb.Append(line);

            if (end < 0) break;
            start = end + 1;
        }
        return sb.ToString();
    }
}
