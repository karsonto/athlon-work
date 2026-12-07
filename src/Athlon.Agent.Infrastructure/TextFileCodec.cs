using System.Text;

namespace Athlon.Agent.Infrastructure;

/// <summary>Encoding of a text file as found on disk, reused when the file is written back.</summary>
internal sealed record TextFileEncoding(Encoding Encoding, bool HasBom, string Name)
{
    public byte[] GetBytes(string text)
    {
        var body = Encoding.GetBytes(HasBom ? text.TrimStart('\uFEFF') : text);
        if (!HasBom)
        {
            return body;
        }

        var preamble = Encoding.GetPreamble();
        var bytes = new byte[preamble.Length + body.Length];
        preamble.CopyTo(bytes, 0);
        body.CopyTo(bytes, preamble.Length);
        return bytes;
    }
}

internal sealed record TextFileContent(string Text, TextFileEncoding Encoding, byte[] Bytes);

/// <summary>
/// Decodes workspace text files without silently corrupting them. UTF-8 (with or without BOM),
/// UTF-16/32 with BOM, and GB18030/GBK are accepted; a legacy decode is accepted only when it
/// round-trips to the exact original bytes, so untouched text is written back byte-for-byte.
/// Anything else (binary, unknown code page) is refused instead of being rewritten as mojibake.
/// </summary>
internal static class TextFileCodec
{
    private const int SniffBytes = 64 * 1024;

    public static readonly TextFileEncoding Utf8NoBom =
        new(new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true), HasBom: false, "utf-8");

    private static readonly Encoding? Gb18030;

    static TextFileCodec()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        Gb18030 = TryCreateStrict(54936);
    }

    public static bool TryDecode(byte[] bytes, out TextFileContent content, out string? error)
    {
        content = new TextFileContent(string.Empty, Utf8NoBom, bytes);
        if (TryDetectBom(bytes, out var bomEncoding, out var bomLength))
        {
            try
            {
                var text = bomEncoding.Encoding.GetString(bytes, bomLength, bytes.Length - bomLength);
                content = new TextFileContent(text, bomEncoding, bytes);
                error = null;
                return true;
            }
            catch (DecoderFallbackException)
            {
                error = $"File has a {bomEncoding.Name} byte-order mark but its bytes are not valid {bomEncoding.Name}.";
                return false;
            }
        }

        if (Array.IndexOf(bytes, (byte)0) >= 0)
        {
            error = "File looks binary (contains NUL bytes); text tools will not modify it.";
            return false;
        }

        if (TryDecodeExact(Utf8NoBom.Encoding, bytes, out var utf8Text))
        {
            content = new TextFileContent(utf8Text, Utf8NoBom, bytes);
            error = null;
            return true;
        }

        if (Gb18030 is not null && TryDecodeExact(Gb18030, bytes, out var gbText))
        {
            content = new TextFileContent(gbText, new TextFileEncoding(Gb18030, HasBom: false, "gb18030"), bytes);
            error = null;
            return true;
        }

        error = "File is not valid UTF-8, UTF-16/32 (with BOM), or GB18030/GBK text. "
            + "It was left untouched because rewriting it would corrupt characters. "
            + "Convert it to UTF-8 first, or edit it with a command that preserves its encoding.";
        return false;
    }

    public static async Task<(TextFileContent? Content, string? Error)> ReadAsync(
        string path,
        CancellationToken cancellationToken)
    {
        var bytes = await File.ReadAllBytesAsync(path, cancellationToken).ConfigureAwait(false);
        return TryDecode(bytes, out var content, out var error) ? (content, null) : (null, error);
    }

    /// <summary>
    /// Picks the reader encoding for a streamed read from the file's leading bytes. Returns null
    /// when the caller should keep its UTF-8 default (BOM files are detected by the reader itself).
    /// </summary>
    public static Encoding? DetectStreamEncoding(ReadOnlySpan<byte> prefix, bool isWholeFile)
    {
        if (prefix.IsEmpty || TryDetectBom(prefix, out _, out _))
        {
            return null;
        }

        if (DecodesWithTrailingSlack(Utf8NoBom.Encoding, prefix, isWholeFile ? 0 : 3))
        {
            return null;
        }

        return Gb18030 is not null && DecodesWithTrailingSlack(Gb18030, prefix, isWholeFile ? 0 : 3)
            ? Encoding.GetEncoding(54936)
            : null;
    }

    public static int StreamSniffLength => SniffBytes;

    private static bool TryDetectBom(ReadOnlySpan<byte> bytes, out TextFileEncoding encoding, out int length)
    {
        if (bytes.StartsWith((ReadOnlySpan<byte>)[0xEF, 0xBB, 0xBF]))
        {
            encoding = new TextFileEncoding(
                new UTF8Encoding(encoderShouldEmitUTF8Identifier: true, throwOnInvalidBytes: true),
                HasBom: true,
                "utf-8-bom");
            length = 3;
            return true;
        }

        if (bytes.StartsWith((ReadOnlySpan<byte>)[0xFF, 0xFE, 0x00, 0x00]))
        {
            encoding = new TextFileEncoding(new UTF32Encoding(false, true, true), HasBom: true, "utf-32le");
            length = 4;
            return true;
        }

        if (bytes.StartsWith((ReadOnlySpan<byte>)[0x00, 0x00, 0xFE, 0xFF]))
        {
            encoding = new TextFileEncoding(new UTF32Encoding(true, true, true), HasBom: true, "utf-32be");
            length = 4;
            return true;
        }

        if (bytes.StartsWith((ReadOnlySpan<byte>)[0xFF, 0xFE]))
        {
            encoding = new TextFileEncoding(new UnicodeEncoding(false, true, true), HasBom: true, "utf-16le");
            length = 2;
            return true;
        }

        if (bytes.StartsWith((ReadOnlySpan<byte>)[0xFE, 0xFF]))
        {
            encoding = new TextFileEncoding(new UnicodeEncoding(true, true, true), HasBom: true, "utf-16be");
            length = 2;
            return true;
        }

        encoding = Utf8NoBom;
        length = 0;
        return false;
    }

    private static bool TryDecodeExact(Encoding encoding, byte[] bytes, out string text)
    {
        try
        {
            text = encoding.GetString(bytes);
            return encoding.GetBytes(text).AsSpan().SequenceEqual(bytes);
        }
        catch (Exception ex) when (ex is DecoderFallbackException or EncoderFallbackException)
        {
            text = string.Empty;
            return false;
        }
    }

    private static bool DecodesWithTrailingSlack(Encoding encoding, ReadOnlySpan<byte> bytes, int slack)
    {
        for (var trim = 0; trim <= Math.Min(slack, bytes.Length - 1); trim++)
        {
            try
            {
                encoding.GetString(bytes[..^trim]);
                return true;
            }
            catch (DecoderFallbackException)
            {
            }
        }

        return false;
    }

    private static Encoding? TryCreateStrict(int codePage)
    {
        try
        {
            return Encoding.GetEncoding(codePage, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
        }
        catch (NotSupportedException)
        {
            return null;
        }
    }
}
