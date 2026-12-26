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
    private IReadOnlyList<PdfEmbeddedFile>? _cached;

    internal PdfDocumentAttachments(PdfDocument document) => _document = document;

    internal bool HasEmbeddedFiles => List().Count > 0;

    /// <summary>
    /// Get the list of embedded files in this document.
    /// Returns an empty list if the document has no embedded files.
    /// Cached after first call.
    /// </summary>
    internal IReadOnlyList<PdfEmbeddedFile> List()
    {
        _cached ??= PdfEmbeddedFileParser.ParseEmbeddedFiles(_document);
        return _cached;
    }

    internal void Invalidate() => _cached = null;
}
