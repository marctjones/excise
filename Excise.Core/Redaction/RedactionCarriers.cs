using System;

namespace Excise.Core.Operations;

/// <summary>
/// The document-level text carriers a term scrub may touch (#1188). A PDF
/// restates the same string in many places outside page content; each of these
/// is one of them. Used to give the caller per-carrier control over the
/// <see cref="PdfDocumentSanitizer.ScrubTerms(Excise.Core.Document.PdfDocument, System.Collections.Generic.IEnumerable{string}, bool, RedactionCarriers)"/>
/// pass — the default (<see cref="All"/>) reproduces the pre-#1188 behaviour.
/// </summary>
/// <remarks>
/// ⚠️ Disabling a carrier can LEAVE the redacted term in the document. Scoping
/// exists for the inverse case #1169 raises — a carrier where stripping the term
/// REVEALS it (a URL, a known filename) — but the safe default is to scrub
/// everything. Turn a carrier off deliberately, not casually.
/// </remarks>
[Flags]
public enum RedactionCarriers
{
    /// <summary>Scrub no document-level carriers.</summary>
    None = 0,

    /// <summary>The <c>/Info</c> dictionary (/Title, /Author, /Subject, …).</summary>
    Info = 1 << 0,

    /// <summary>The XMP <c>/Metadata</c> packet.</summary>
    Xmp = 1 << 1,

    /// <summary>The XFA form XML.</summary>
    Xfa = 1 << 2,

    /// <summary>Outline (bookmark) titles.</summary>
    Outlines = 1 << 3,

    /// <summary>Annotation <c>/Contents</c> and rich-text <c>/RC</c>.</summary>
    Annotations = 1 << 4,

    /// <summary>AcroForm field names.</summary>
    FormFields = 1 << 5,

    /// <summary>Structure-tree <c>/ActualText</c> / <c>/Alt</c> / <c>/E</c>.</summary>
    StructTree = 1 << 6,

    /// <summary>Document/annotation JavaScript.</summary>
    JavaScript = 1 << 7,

    /// <summary>Embedded-file names and descriptions.</summary>
    EmbeddedFiles = 1 << 8,

    /// <summary>Link/action <c>/URI</c> targets.</summary>
    ActionUris = 1 << 9,

    /// <summary>
    /// <c>/ActualText</c> / <c>/Alt</c> / <c>/E</c>, and any other string (#1892), in a
    /// marked-content property list, inline or named through <c>/Properties</c>, in every
    /// content stream (#1854).
    /// </summary>
    MarkedContent = 1 << 10,

    /// <summary>Page-label prefixes (<c>/PageLabels</c> <c>/P</c>), shown in a viewer's page-number box.</summary>
    PageLabels = 1 << 11,

    /// <summary>
    /// Keys of the catalog's name trees (named destinations, scripts, templates, …)
    /// and of the legacy <c>/Dests</c> dictionary. A renamed destination is renamed
    /// wherever it is referenced. <c>/EmbeddedFiles</c> keys belong to <see cref="EmbeddedFiles"/>.
    /// </summary>
    NameTreeKeys = 1 << 12,

    /// <summary>
    /// A signature dictionary's <c>/Name</c>, <c>/Reason</c>, <c>/Location</c> and
    /// <c>/ContactInfo</c>, and the certificates that name the signer (its
    /// <c>/Contents</c> and <c>/Cert</c>, and the catalog's <c>/DSS</c>) (#1861).
    /// A term in a certificate is reported, never cut: DER cannot lose a name and stay readable.
    /// </summary>
    Signatures = 1 << 13,

    /// <summary>
    /// Text strings in the optional-content tree: a layer's <c>/Name</c>, shown in a
    /// viewer's layers panel, and a configuration's <c>/Name</c>, <c>/Creator</c> and
    /// <c>/Order</c> labels (#1862).
    /// </summary>
    OptionalContent = 1 << 14,

    /// <summary>
    /// Strings in a content stream that no operator draws (#2256): an operand
    /// outside the operands its operator takes (<c>(x) 1 0 0 1 0 0 cm</c>), a
    /// string in an operator that takes none, one nested in a show's operand
    /// that the show does not draw, and operands that end at a keyword which is
    /// no operator, or at the end of the stream. No reader shows them; the
    /// file's bytes keep them.
    /// </summary>
    UnexecutedOperands = 1 << 15,

    /// <summary>Every carrier — the default and the safe choice.</summary>
    All = Info | Xmp | Xfa | Outlines | Annotations | FormFields
        | StructTree | JavaScript | EmbeddedFiles | ActionUris | MarkedContent | PageLabels | NameTreeKeys
        | Signatures | OptionalContent | UnexecutedOperands,
}
