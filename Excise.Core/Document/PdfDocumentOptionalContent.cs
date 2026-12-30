using Excise.Content.Layers;

namespace Excise.Core.Document;

/// <summary>
/// Optional-content groups and their configuration. Open and page access stay
/// on <see cref="PdfDocument"/>; parsing stays on <see cref="PdfOcgParser"/>.
/// </summary>
internal sealed class PdfDocumentOptionalContent(PdfDocument document)
{
    private readonly PdfDocument _document = document;
    private IReadOnlyList<PdfOcg>? _ocgs;
    private PdfOcgConfig? _ocgConfig;

    internal void Invalidate()
    {
        _ocgs = null;
        _ocgConfig = null;
    }

    /// <summary>
    /// Get the list of Optional Content Groups (OCGs/layers) in this document.
    /// Returns an empty list if the document has no optional content.
    /// Cached after first call.
    /// </summary>
    internal IReadOnlyList<PdfOcg> Groups()
    {
        _ocgs ??= PdfOcgParser.ParseOptionalContentGroups(_document).ocgs;
        return _ocgs;
    }

    /// <summary>
    /// Get the Optional Content Groups configuration (visibility defaults, intent, etc).
    /// Returns a config with empty OCG list if the document has no optional content.
    /// Cached after first call.
    /// </summary>
    internal PdfOcgConfig Config()
    {
        if (_ocgConfig == null)
            (_ocgs, _ocgConfig) = PdfOcgParser.ParseOptionalContentGroups(_document);
        return _ocgConfig!;
    }
}
