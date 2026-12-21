using Excise.Core.Document;
using Excise.Core.Primitives;

namespace Excise.Redaction;

/// <summary>
/// #2413: excise has no OCR, so text painted into an image (a scan, a photo, a
/// screenshot) is never searched, redacted by term or audited. Every report on
/// a file that holds an image says so, in these words, rather than reading as
/// covering the pixels; a file with no image has no such blind spot to claim.
/// </summary>
public static class ImageTextCoverage
{
    /// <summary>The note a term redaction adds when the file holds an image.</summary>
    public const string RedactionNote =
        "IMAGE TEXT NOT CHECKED: excise searches the PDF's text, not the pixels of images. " +
        "A term inside a scanned page, photo or screenshot was not looked for and may still be " +
        "visible; redact that area by hand.";

    /// <summary>The line a hidden-text audit adds when the file holds an image.</summary>
    public const string AuditNote =
        "Text inside images was not checked: excise has no OCR, so a word painted into a " +
        "scanned or pictured page under an overlay is not detected.";

    /// <summary>
    /// Whether any image in <paramref name="document"/> could hold text that
    /// excise cannot read (#2413). Errs toward yes: an image XObject anywhere in
    /// the file, an inline image on a page or in a form XObject, or a stream that
    /// will not decode.
    /// </summary>
    public static bool MayHoldImageText(PdfDocument document)
    {
        foreach (var (_, _, obj) in document.GetAllObjects())
        {
            if (obj is not PdfStream stream) continue;
            var subtype = stream.GetNameOrNull("Subtype");
            if (subtype == "Image") return true;
            if (subtype == "Form" && HasInlineImage(() => stream.DecodedData)) return true;
        }

        for (var i = 1; i <= document.PageCount; i++)
        {
            var page = document.GetPage(i);
            if (HasInlineImage(page.GetContentStreamBytes)) return true;
        }

        return false;
    }

    /// <summary>A <c>BI</c> token in content bytes (§8.9.7); true when the bytes will not decode.</summary>
    private static bool HasInlineImage(Func<byte[]> read)
    {
        byte[] content;
        try { content = read(); }
        catch (Exception ex) when (Excise.Core.ExceptionPolicy.IsRecoverable(ex)) { return true; }

        for (var i = 0; i + 1 < content.Length; i++)
        {
            if (content[i] != (byte)'B' || content[i + 1] != (byte)'I') continue;
            var before = i == 0 || IsDelimiter(content[i - 1]);
            var after = i + 2 == content.Length || IsDelimiter(content[i + 2]);
            if (before && after) return true;
        }

        return false;

        // §7.2.3: white-space and delimiter characters end a token.
        static bool IsDelimiter(byte b) => b is 0 or 9 or 10 or 12 or 13 or 32
            or (byte)'(' or (byte)')' or (byte)'<' or (byte)'>' or (byte)'[' or (byte)']'
            or (byte)'{' or (byte)'}' or (byte)'/' or (byte)'%';
    }
}
