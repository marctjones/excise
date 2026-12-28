namespace Excise.Core.Document;

/// <summary>
/// Cached listing of embedded files. Parsing stays on
/// <see cref="PdfEmbeddedFileParser"/>; removal stays on
/// <see cref="PdfAttachmentGraph"/>. <see cref="PdfDocument"/> keeps the
/// public names and forwards here.
/// </summary>
internal sealed class PdfDocumentAttachments
{
    private readonly PdfDocument _document;
    private readonly Lock _gate = new();
    private IReadOnlyList<PdfEmbeddedFile>? _cached;
    private int _version;

    internal PdfDocumentAttachments(PdfDocument document) => _document = document;

    internal bool HasEmbeddedFiles => List().Count > 0;

    /// <summary>
    /// Get the list of embedded files in this document.
    /// Returns an empty list if the document has no embedded files.
    /// Cached after first call. Any thread: a list read while the attachments changed is not kept.
    /// </summary>
    internal IReadOnlyList<PdfEmbeddedFile> List()
    {
        int version;
        lock (_gate)
        {
            if (_cached is { } cached)
                return cached;
            version = _version;
        }

        // Outside the lock: reading the document takes the parser's own.
        var files = PdfEmbeddedFileParser.ParseEmbeddedFiles(_document);
        lock (_gate)
        {
            if (version == _version)
                _cached = files;
        }
        return files;
    }

    internal void Invalidate()
    {
        lock (_gate)
        {
            _version++;
            _cached = null;
        }
    }

    /// <summary>
    /// <see cref="PdfDocument.ScrubEmbeddedFiles"/>, returning what it removed and an
    /// action that puts back exactly what it changed — the GUI's undo for
    /// "Remove All Attachments" (#1563).
    /// </summary>
    /// <remarks>
    /// The restore re-attaches the same in-memory objects the scrub detached,
    /// so it is only valid on this document instance and before anything else
    /// rewrites the dictionaries and arrays it touched; the GUI clears its undo
    /// history on every save, open and close, which keeps it inside that window.
    /// </remarks>
    internal (IReadOnlyList<AttachmentRedactionResult> Removed, Action Restore) ScrubReversibly()
    {
        var undo = new List<Action>();
        var removed = PdfAttachmentGraph.RemoveAll(_document, undo);
        return (removed, () =>
        {
            for (var i = undo.Count - 1; i >= 0; i--)
                undo[i]();
            _document.InvalidateDerivedState(PdfDocumentDerivedStateScope.Attachments);
        });
    }
}
