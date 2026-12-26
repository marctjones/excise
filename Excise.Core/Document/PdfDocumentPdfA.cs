namespace Excise.Core.Document;

/// <summary>
/// Whether this document is meant to be PDF/A. Lifetime of the open stays on
/// <see cref="PdfDocument"/>; the claim is read from the XMP packet or from
/// an up-front declaration while the document is still being authored.
/// </summary>
internal sealed class PdfDocumentPdfA(PdfDocument document)
{
    private readonly PdfDocument _document = document;
    private bool _declared;

    /// <summary>
    /// Whether this document is meant to be PDF/A (#1498, #1499). Consulted
    /// before emitting a construct PDF/A forbids — notably
    /// <c>/NeedAppearances</c> (ISO 19005-2 6.4.1#3, ISO 19005-1 6.9#1), which
    /// the redaction field
    /// scrub used to set unconditionally and which silently turned a redacted
    /// PDF/A form into a non-conformant file (#1499).
    ///
    /// <para>Two sources, because neither alone covers the cases that matter:
    /// <see cref="Authoring.PdfDocumentBuilder.PdfA"/> declares the intent up
    /// front but the XMP that records it is only written at save time, so a
    /// document still being authored has no <c>pdfaid</c> to read; a document
    /// opened from bytes conversely carries the intent ONLY in its XMP, since
    /// nothing in this session declared it.</para>
    ///
    /// <para>Read from the XMP on every call rather than memoized: XMP is the
    /// one metadata projection this class deliberately does not cache (see the
    /// remarks on <see cref="PdfDocument.InvalidateDerivedState"/>), and a stale "not
    /// PDF/A" answer here would quietly re-introduce #1499.</para>
    /// </summary>
    internal bool TargetsPdfA
    {
        get
        {
            if (_declared) return true;
            var xmp = _document.GetXmpMetadata();
            if (xmp == null || xmp.Length == 0) return false;
            // pdfaid:part is the identifier ISO 19005 §6.7.11 requires of every
            // conforming file, and this is the PRESENCE question: a claim whose
            // VALUE excise cannot validate must still count as a claim, because
            // this decides not to EMIT something PDF/A forbids and reading
            // "pdfaid:part 9" as "not PDF/A" would put it back (#1526).
            // DeclaresAnyIdentification is that semantic, named, on the one
            // pdfaid parser (#1524) — it matches the property name, so it
            // covers both the element (<pdfaid:part>2</pdfaid:part>) and
            // attribute (pdfaid:part="2") serialisations XMP permits.
            return PdfAIdentityXmp.DeclaresAnyIdentification(
                System.Text.Encoding.UTF8.GetString(xmp));
        }
    }

    /// <summary>
    /// Record that this document is being authored as PDF/A, before the XMP
    /// that says so exists (#1498, #1499). Idempotent.
    /// </summary>
    internal void Declare() => _declared = true;
}
