using Excise.Core.Document;
using Excise.Objects.Primitives;

namespace Excise.Rendering.PageContent;

/// <summary>
/// Lazily owns the document-level AcroForm default appearance and resource
/// resolution for one render context. Widget synthesis borrows these values;
/// page and annotation appearance streams keep their existing resource stack.
/// </summary>
internal sealed class AcroFormAppearanceDefaults
{
    private readonly PdfDocument _document;
    private bool _resolved;
    private PdfDictionary? _resources;
    private string? _defaultAppearance;
    private int _quadding;

    public AcroFormAppearanceDefaults(PdfDocument document)
    {
        _document = document;
    }

    public PdfDictionary? Resources
    {
        get
        {
            EnsureResolved();
            return _resources;
        }
    }

    public string? DefaultAppearance
    {
        get
        {
            EnsureResolved();
            return _defaultAppearance;
        }
    }

    /// <summary>The <c>/Q</c> of fields that have none (§12.7.3): 0 left, 1 centred, 2 right.</summary>
    public int Quadding
    {
        get
        {
            EnsureResolved();
            return _quadding;
        }
    }

    private void EnsureResolved()
    {
        if (_resolved)
            return;

        _resolved = true;
        var acroFormObject = _document.Catalog.GetOptional("AcroForm");
        if (acroFormObject == null
            || _document.Resolve(acroFormObject) is not PdfDictionary acroForm)
        {
            return;
        }

        _defaultAppearance = acroForm.ResolveString(_document, "DA");
        _quadding = acroForm.ResolveInt(_document, "Q", 0);
        var resourcesObject = acroForm.GetOptional("DR");
        if (resourcesObject != null)
            _resources = _document.Resolve(resourcesObject) as PdfDictionary;
    }
}
