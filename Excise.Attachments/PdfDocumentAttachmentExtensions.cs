using Excise.Core.Document;

namespace Excise.Attachments;

/// <summary>Lists and removes the files that are attached to a document.</summary>
public static class PdfDocumentAttachmentExtensions
{
    extension(PdfDocument document)
    {
        /// <summary>
        /// Check whether this document has embedded files (PDF 2.0 portfolios /
        /// associated files, INCLUDING a /FileAttachment annotation's own /FS —
        /// #1428: this used to check /Catalog/Names/EmbeddedFiles and /Catalog/AF
        /// directly and disagreed with <see cref="GetEmbeddedFiles"/>, which is the
        /// one place that also walks annotation-level attachments; a document with
        /// ONLY an annotation-owned attachment read as having none). Delegates to
        /// <see cref="GetEmbeddedFiles"/> (cached after first call) so there is one
        /// source of truth instead of two detection paths that can drift apart.
        /// </summary>
        public bool HasEmbeddedFiles => PdfDocumentAttachments.Of(document).HasEmbeddedFiles;
    }

    /// <summary>
    /// Get the list of embedded files in this document.
    /// Returns an empty list if the document has no embedded files.
    /// Walks /Catalog/Names/EmbeddedFiles (PDF 2.0 name tree) and falls back to
    /// legacy /Catalog/Names/AF and /Catalog/AF arrays per PDF 2.0 §7.7.4.
    /// Cached after first call.
    /// </summary>
    public static IReadOnlyList<PdfEmbeddedFile> GetEmbeddedFiles(this PdfDocument document) => PdfDocumentAttachments.Of(document).List();

    /// <summary>
    /// Remove every embedded file from this document (#467, #1572). Idempotent.
    /// </summary>
    /// <remarks>
    /// <para>Covers every route an embedded file reaches a reader by: the
    /// <c>/Catalog/Names/EmbeddedFiles</c> name tree, the catalog's and each
    /// page's and annotation's <c>/AF</c> arrays, <c>/FileAttachment</c>,
    /// RichMedia and Sound annotations (removed from the page), Screen and
    /// Movie annotations whose media is embedded, and any other file
    /// specification with an <c>/EF</c> entry (actions, form XObjects,
    /// structure elements), whose embedded stream is detached in place.</para>
    /// <para>Until #1572 this removed only the two catalog entries, so a file
    /// attached through a page annotation survived a redacted copy that
    /// reported "attachments scrubbed".</para>
    /// <para>The change is applied to the in-memory document; call Save
    /// afterwards to persist. The writer saves only objects reachable from the
    /// catalog, so the detached streams are not written.</para>
    /// </remarks>
    public static void ScrubEmbeddedFiles(this PdfDocument document) => document.RemoveAllAttachments();

    /// <summary>
    /// <see cref="ScrubEmbeddedFiles"/>, returning each file it removed with
    /// its name, size and where it was attached (#1572).
    /// </summary>
    public static IReadOnlyList<AttachmentRedactionResult> RemoveAllAttachments(this PdfDocument document)
        => PdfAttachmentGraph.RemoveAll(document);

    /// <summary>
    /// <see cref="ScrubEmbeddedFiles"/>, returning what it removed and an
    /// action that puts back exactly what it changed — the GUI's undo for
    /// "Remove All Attachments" (#1563).
    /// </summary>
    /// <remarks>
    /// The restore re-attaches the same in-memory objects the scrub detached,
    /// so it is only valid on this document instance and before anything else
    /// rewrites the dictionaries and arrays it touched; the GUI clears its undo
    /// history on every save, open and close, which keeps it inside that window.
    /// </remarks>
    internal static (IReadOnlyList<AttachmentRedactionResult> Removed, Action Restore) ScrubEmbeddedFilesReversibly(this PdfDocument document)
        => PdfDocumentAttachments.Of(document).ScrubReversibly();

    /// <summary>
    /// Remove all document-level metadata and optionally embedded files.
    /// Clears the Info dictionary keys (/Title /Author /Subject /Keywords /Creator
    /// /Producer /CreationDate /ModDate), removes the Catalog's /Metadata stream,
    /// and optionally scrubs embedded files (portfolios, associated files).
    ///
    /// This is critical for redaction: even after content-level redaction
    /// removes glyphs from the page body, the title, author, and attachments
    /// of the document still surface the redacted data to anyone viewing the
    /// file's properties, running pdfinfo, or extracting attachments.
    ///
    /// The change is applied to the in-memory document; call Save afterwards
    /// to persist.
    ///
    /// <param name="scrubAttachments">If true (default), also calls ScrubEmbeddedFiles
    /// to remove every embedded file (#1572). For backwards compatibility, defaults to true.</param>
    /// </summary>
    public static void ScrubMetadata(this PdfDocument document, bool scrubAttachments = true)
    {
        document.RemoveMetadata();
        if (scrubAttachments)
            document.ScrubEmbeddedFiles();
    }
}
