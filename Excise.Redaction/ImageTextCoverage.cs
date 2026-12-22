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

    /// <summary>
    /// The 1-based pages that show an image, so may hold text excise cannot read (#2568). Errs toward yes,
    /// as <see cref="MayHoldImageText"/> does. An image the file holds and no page shows is not here.
    /// </summary>
    internal static IReadOnlyList<int> PagesThatMayHoldImageText(
        PdfDocument document, CancellationToken cancellationToken = default)
    {
        var pages = new List<int>();
        // A form drawn on many pages (a letterhead) is read once.
        var known = new Dictionary<PdfDictionary, bool>(ReferenceEqualityComparer.Instance);
        for (var i = 1; i <= document.PageCount; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                var page = document.GetPage(i);
                if (HasInlineImage(page.GetContentStreamBytes)
                    || HoldsImage(document, page.Resources, known)
                    || AppearancesOf(document, page).Any(form => IsOrHoldsImage(document, form, known)))
                    pages.Add(i);
            }
            catch (Exception ex) when (Excise.Core.ExceptionPolicy.IsRecoverable(ex)) { pages.Add(i); }
        }
        return pages;
    }

    private static bool HoldsImage(PdfDocument document, PdfDictionary? resources, Dictionary<PdfDictionary, bool> known)
    {
        if (resources == null) return false;
        foreach (var kind in new[] { "XObject", "Pattern" })
            if (document.Resolve(resources.GetOptional(kind) ?? PdfNull.Instance) is PdfDictionary entries)
                foreach (var (_, entry) in entries)
                    if (document.Resolve(entry) is PdfStream stream && IsOrHoldsImage(document, stream, known))
                        return true;
        return false;
    }

    private static bool IsOrHoldsImage(PdfDocument document, PdfStream stream, Dictionary<PdfDictionary, bool> known)
    {
        if (stream.GetNameOrNull("Subtype") == "Image") return true;
        if (known.TryGetValue(stream, out var answer)) return answer;
        known[stream] = false; // a form that draws itself
        return known[stream] = HasInlineImage(() => stream.DecodedData)
            || HoldsImage(document, document.Resolve(stream.GetOptional("Resources") ?? PdfNull.Instance) as PdfDictionary, known);
    }

    /// <summary>The normal appearances of a page's annotations: a stamp can be a picture.</summary>
    private static IEnumerable<PdfStream> AppearancesOf(PdfDocument document, PdfPage page)
    {
        if (document.Resolve(page.Dictionary.GetOptional("Annots") ?? PdfNull.Instance) is not PdfArray annotations)
            yield break;
        foreach (var item in annotations)
        {
            if (document.Resolve(item) is not PdfDictionary annotation
                || document.Resolve(annotation.GetOptional("AP") ?? PdfNull.Instance) is not PdfDictionary appearances)
                continue;
            var normal = document.Resolve(appearances.GetOptional("N") ?? PdfNull.Instance);
            if (normal is PdfStream form)
                yield return form;
            else if (normal is PdfDictionary states)
                foreach (var (_, state) in states)
                    if (document.Resolve(state) is PdfStream stateForm) yield return stateForm;
        }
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
