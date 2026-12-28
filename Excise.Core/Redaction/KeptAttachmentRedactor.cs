using System.Text;
using Excise.Core.Document;
using Excise.Core.Text;
using static Excise.Core.Document.PdfAttachmentGraph;

namespace Excise.Core.Redaction;

/// <summary>What a redaction decided for one attachment it keeps, and what is still to be written for it.</summary>
/// <param name="File">The attachment.</param>
/// <param name="Result">What the report says of it.</param>
/// <param name="NewContent">Its content without the terms, or null when the content stays.</param>
/// <param name="Unlist">#1582: the file goes, because the name it is listed under holds a term.</param>
internal sealed record KeptAttachment(
    Found File, AttachmentRedactionResult Result, byte[]? NewContent = null, bool Unlist = false);

/// <summary>
/// Decides what a redaction does with each attachment it keeps, by the kind of file: a text file has the terms cut
/// out, a nested PDF is redacted, and any other file is reported as not checked. It changes nothing in the document,
/// so a file it refuses leaves the document as it was.
/// </summary>
/// <param name="document">The document the files are attached to.</param>
/// <param name="terms">The terms to remove.</param>
/// <param name="caseSensitive">See <see cref="RedactionOptions.CaseSensitive"/>.</param>
/// <param name="wholeWord">See <see cref="RedactionOptions.WholeWord"/>.</param>
/// <param name="separators">The separator, accent and word-form rules.</param>
/// <param name="depth">How many PDFs <paramref name="document"/> is nested in.</param>
/// <param name="redactNested">Redacts one nested document for one term and returns its report.</param>
internal sealed class KeptAttachmentRedactor(
    PdfDocument document,
    IReadOnlyList<string> terms,
    bool caseSensitive,
    bool wholeWord,
    SeparatorMatching separators,
    int depth,
    Func<PdfDocument, string, RedactionReport> redactNested)
{
    /// <summary>How deep nested PDF attachments are redacted before excise refuses.</summary>
    internal const int MaxNestedPdfDepth = 3;

    /// <summary>The shortest term cut from a kept attachment (the carrier-scrub floor).</summary>
    private const int MinTermLength = 3;

    private static readonly HashSet<string> TextExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".txt", ".csv", ".xml", ".html", ".htm", ".json", ".md",
    };

    // The document-carrier scrub's floor (#999): cutting one- and
    // two-character fragments out of a file corrupts it for no security
    // benefit, so such a term is reported rather than applied.
    private readonly List<string> _terms = terms.Where(t => t.Length >= MinTermLength).ToList();

    /// <exception cref="AttachmentRedactionRefusedException">The file is a PDF that cannot be redacted.</exception>
    public KeptAttachment Redact(Found file)
    {
        if (_terms.Count == 0)
            return Unchanged(file, AttachmentDisposition.KeptNotChecked, terms.Count == 0
                ? "there was no term to look for (area redaction); the file may contain the redacted text"
                : $"the term is shorter than {MinTermLength} characters, so attachments were not searched");

        // #1582: the name-tree key is a second name the file is listed
        // under, and a reader shows it. When it holds the term the file
        // goes, as it does when /F or /UF holds it (#1151).
        if (file is { NameTreeKey: { } treeKey, FileSpec: not null } && Holds(treeKey))
            return Unchanged(file, AttachmentDisposition.Removed,
                "removed: its name in the document's attachment list held the term") with { Unlist = true };

        var bytes = DecodedBytes(file.Payload);
        if (bytes == null)
            return Unchanged(file, AttachmentDisposition.KeptNotChecked,
                file.Payload == null ? "the file's content is not embedded" : "the file's content could not be decoded");

        return Classify(file, bytes) switch
        {
            FileKind.Text => RedactTextFile(file, bytes),
            FileKind.Pdf => RedactNestedPdf(file, bytes),
            _ => Unchanged(file, AttachmentDisposition.KeptNotChecked,
                $"excise does not inspect {DescribeType(file)}; it may contain the redacted text"),
        };
    }

    private KeptAttachment Unchanged(Found file, AttachmentDisposition disposition, string? detail) =>
        new(file, new(file.Name, SizeOf(document, file), file.Location, disposition, detail));

    /// <summary>A rewritten file reports the size it is saved with, not the original's.</summary>
    private static KeptAttachment Rewritten(
        Found file, byte[] content, AttachmentDisposition disposition, string? detail) =>
        new(file, new(file.Name, content.Length, file.Location, disposition, detail), content);

    private KeptAttachment RedactTextFile(Found file, byte[] bytes)
    {
        var (encoding, preamble, outcome) = CutText(file, bytes);
        if (outcome.Text is not { } redacted)
        {
            if (ContainsTerm(bytes))
                return Unchanged(file, AttachmentDisposition.KeptNotClean,
                    "the term can be read in it in another text encoding than the file's own, so it was not cut out");
            return outcome.Doubt != null
                ? Unchanged(file, AttachmentDisposition.KeptNotClean, outcome.Doubt)
                : Unchanged(file, AttachmentDisposition.KeptTermNotFound,
                    "only this text was looked for, and its amounts and dates in other common forms");
        }

        byte[] content = [.. preamble, .. encoding.GetBytes(redacted)];
        if (ContainsTerm(content))
            return Rewritten(file, content, AttachmentDisposition.KeptNotClean,
                "the term was cut out but can still be read in another encoding of the file");
        if (outcome.Doubt != null)
            return Rewritten(file, content, AttachmentDisposition.KeptNotClean, $"text was cut out of it, but {outcome.Doubt}");
        return Rewritten(file, content, AttachmentDisposition.KeptTermRemoved, outcome.CutValues
            ? "the term was cut out of the text, amounts and dates also where they are written another way"
            : "the term was cut out of the text");
    }

    /// <summary>The file's text without the terms, with the encoding and byte order mark to write it back in.</summary>
    private (Encoding Encoding, byte[] Preamble, AttachedText.Result Outcome) CutText(Found file, byte[] bytes)
    {
        var (encoding, preamble, text) = DecodeText(bytes);
        var outcome = Cut(file, text);
        if (outcome is not { Text: null, Doubt: null }) return (encoding, preamble, outcome);

        // #2660: UTF-16 without its marker is also valid UTF-8 or Latin-1, with the term unreadable in it.
        foreach (var utf16 in new[] { new UnicodeEncoding(false, false), new UnicodeEncoding(true, false) })
        {
            var wide = utf16.GetString(bytes);
            if (utf16.GetBytes(wide).AsSpan().SequenceEqual(bytes) && Cut(file, wide) is { Text: not null } cut)
                return (utf16, [], cut);
        }
        return (encoding, preamble, outcome);
    }

    private KeptAttachment RedactNestedPdf(Found file, byte[] bytes)
    {
        if (depth >= MaxNestedPdfDepth)
            throw new AttachmentRedactionRefusedException(file.Name,
                $"it is a PDF nested more than {MaxNestedPdfDepth} levels deep");

        using var nested = OpenNested(file, bytes);
        var reports = _terms.Select(term => redactNested(nested, term)).ToList();
        using var output = new MemoryStream();
        // #643: an encrypted member stays encrypted.
        nested.Save(output, nested.GetReEncryptionOptions(userPassword: null));
        var content = output.ToArray();

        if (reports.FirstOrDefault(r => !r.IsCleanSuccess) is { } unclean)
            return Rewritten(file, content, AttachmentDisposition.KeptNotClean,
                $"nested PDF redacted, but not cleanly: {unclean}");
        var removed = reports.Sum(r => r.VerifiedRemovals);
        return removed > 0
            ? Rewritten(file, content, AttachmentDisposition.KeptTermRemoved,
                $"nested PDF redacted with the same options ({removed} removed)")
            : Rewritten(file, content, AttachmentDisposition.KeptTermNotFound,
                "nested PDF redacted with the same options; no occurrence on its pages");
    }

    private static PdfDocument OpenNested(Found file, byte[] bytes)
    {
        try
        {
            // An encrypted member opens only if its user password is
            // empty; anything else throws and is refused below.
            return PdfDocument.Open(bytes);
        }
        catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex))
        {
            throw new AttachmentRedactionRefusedException(file.Name,
                $"it is a PDF excise could not open, or one protected by a password ({ex.Message})");
        }
    }

    private enum FileKind { Text, Pdf, Other }

    private static FileKind Classify(Found file, byte[] bytes)
    {
        var extension = Path.GetExtension(file.Name);
        var mime = file.Payload?.GetNameOrNull("Subtype")?.ToLowerInvariant();

        if (string.Equals(extension, ".pdf", StringComparison.OrdinalIgnoreCase)
            || mime == "application/pdf"
            || StartsWithPdfHeader(bytes))
            return FileKind.Pdf;

        if (TextExtensions.Contains(extension)
            || (mime != null && (mime.StartsWith("text/", StringComparison.Ordinal)
                                 || mime is "application/json" or "application/xml")))
            return FileKind.Text;

        return FileKind.Other;
    }

    private static AttachedText.Syntax SyntaxOf(Found file, string text)
    {
        var mime = file.Payload?.GetNameOrNull("Subtype") ?? "";
        return Path.GetExtension(file.Name).ToLowerInvariant() switch
        {
            ".json" => AttachedText.Syntax.Json,
            ".xml" or ".html" or ".htm" or ".md" => AttachedText.Syntax.Markup,
            _ when mime.Contains("json", StringComparison.OrdinalIgnoreCase) => AttachedText.Syntax.Json,
            _ when mime.Contains("xml", StringComparison.OrdinalIgnoreCase)
                || mime.Contains("html", StringComparison.OrdinalIgnoreCase)
                || text.AsSpan().TrimStart().StartsWith("<", StringComparison.Ordinal) => AttachedText.Syntax.Markup,
            _ => AttachedText.Syntax.Plain,
        };
    }

    private static string DescribeType(Found file)
    {
        var extension = Path.GetExtension(file.Name);
        if (extension.Length > 0) return $"{extension} files";
        return file.Payload?.GetNameOrNull("Subtype") is { } mime ? $"{mime} files" : "files of this type";
    }

    private static bool StartsWithPdfHeader(byte[] bytes)
    {
        // §7.5.2 lets the header sit anywhere in the first 1024 bytes.
        var window = Math.Min(bytes.Length, 1024);
        var header = "%PDF-"u8;
        return bytes.AsSpan(0, window).IndexOf(header) >= 0;
    }

    private static (Encoding Encoding, byte[] Preamble, string Text) DecodeText(byte[] bytes)
    {
        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
            return (new UTF8Encoding(false), bytes[..3], Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3));
        if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE)
            return (new UnicodeEncoding(false, false), bytes[..2], Encoding.Unicode.GetString(bytes, 2, bytes.Length - 2));
        if (bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF)
            return (new UnicodeEncoding(true, false), bytes[..2], Encoding.BigEndianUnicode.GetString(bytes, 2, bytes.Length - 2));

        var strictUtf8 = new UTF8Encoding(false, throwOnInvalidBytes: true);
        try
        {
            return (new UTF8Encoding(false), Array.Empty<byte>(), strictUtf8.GetString(bytes));
        }
        catch (DecoderFallbackException)
        {
            // Latin-1 maps every byte to one char and back, so a file in a
            // legacy single-byte encoding round-trips unchanged outside the cut.
            return (Encoding.Latin1, Array.Empty<byte>(), Encoding.Latin1.GetString(bytes));
        }
    }

    private bool ContainsTerm(byte[] bytes) =>
        new Encoding[] { Encoding.Latin1, Encoding.UTF8, Encoding.Unicode, Encoding.BigEndianUnicode }
            .Any(encoding => Holds(encoding.GetString(bytes)));

    private bool Holds(string value) => TermMatch.Holds(value, _terms, caseSensitive, wholeWord, separators);

    private AttachedText.Result Cut(Found file, string text) =>
        AttachedText.Redact(text, SyntaxOf(file, text), _terms, caseSensitive, wholeWord, separators);
}
