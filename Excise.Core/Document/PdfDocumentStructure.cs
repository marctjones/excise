using Excise.Content;
using Excise.Objects.Primitives;

namespace Excise.Core.Document;

/// <summary>
/// The structure tree and the tagged-PDF flag. Open and page access stay on
/// <see cref="PdfDocument"/>; parsing stays on <see cref="PdfStructTreeParser"/>.
/// </summary>
internal sealed class PdfDocumentStructure(PdfDocument document)
{
    private readonly PdfDocument _document = document;
    private PdfStructElement? _structureTree;
    private bool? _isTaggedPdf;

    internal void InvalidateTree() => _structureTree = null;

    internal void InvalidateTagging()
    {
        _structureTree = null;
        _isTaggedPdf = null;
    }

    /// <summary>
    /// Get the root element of the document's structure tree (tagged PDF).
    /// Returns null if the document has no /StructTreeRoot.
    /// Cached after first call.
    /// </summary>
    internal PdfStructElement? Tree()
    {
        _structureTree ??= PdfStructTreeParser.ParseStructureTree(_document) ?? null;
        return _structureTree;
    }

    /// <summary>
    /// Check if this is a tagged PDF (has /MarkInfo/Marked = true).
    /// Tagged PDFs have a structure tree that associates content with semantic roles.
    /// </summary>
    internal bool IsTaggedPdf
    {
        get
        {
            if (!_isTaggedPdf.HasValue)
            {
                var markInfo = _document.Catalog.GetOptional("MarkInfo");
                var markInfoDict = markInfo != null ? (_document.Resolve(markInfo) as PdfDictionary) : null;
                var markedObj = markInfoDict?.GetOptional("Marked") is { } marked ? _document.Resolve(marked) : null;
                _isTaggedPdf = (markedObj is PdfName name && name.Value == "true") ||
                               (markedObj is PdfBoolean bool_ && bool_.Value);
            }
            return _isTaggedPdf.Value;
        }
    }
}
