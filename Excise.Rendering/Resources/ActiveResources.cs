using Excise.Core.Document;
using Excise.Objects.ColorSpaces;
using Excise.Objects.Primitives;

namespace Excise.Rendering.Resources;

/// <summary>
/// Names looked up in the /Resources in force: the innermost form's own first, then those of the forms
/// around it and the page's (ISO 32000-2 §7.8.3's "inherit if not found").
/// </summary>
/// <param name="page">The page being drawn.</param>
/// <param name="active">The renderer's stack, which changes as forms, cells and glyphs are entered.</param>
internal sealed class ActiveResources(PdfPage page, Stack<PdfDictionary?> active)
{
    private readonly PdfDocument _document = page.Document;

    internal PdfDictionary? Font(string name) => Resolve(Find("Font", name)) as PdfDictionary;

    /// <summary>Usually a stream; the caller checks its /Subtype.</summary>
    internal PdfObject? XObject(string name) => Resolve(Find("XObject", name));

    internal PdfDictionary? ExtGState(string name) => Resolve(Find("ExtGState", name)) as PdfDictionary;

    internal PdfDictionary? Pattern(string name) => Resolve(Find("Pattern", name)) as PdfDictionary;

    /// <summary>
    /// A marked-content property list as the resources hold it, a reference left unresolved: the check of
    /// optional content resolves it itself, and shows the content when that fails.
    /// </summary>
    internal PdfObject? Property(string name) => Find("Properties", name);

    /// <summary>
    /// The page's own shading when no active resources have one. A name they do have, but that is no
    /// dictionary, does not fall back.
    /// </summary>
    internal PdfDictionary? Shading(string name)
        => Find("Shading", name) is { } found ? Resolve(found) as PdfDictionary : page.GetShading(name);

    /// <summary>
    /// The colour space as the resources hold it, a reference left unresolved, or else the page's own,
    /// which comes resolved.
    /// </summary>
    internal PdfObject? ColorSpaceObject(string name)
        => Find("ColorSpace", name) ?? page.GetColorSpaceObject(name);

    internal PdfColorSpace? ColorSpace(string name)
    {
        var source = ColorSpaceSource(name, out var builtIn);
        if (builtIn != null)
            return builtIn;

        return source != null ? PdfColorSpace.Parse(source, _document) : null;
    }

    /// <summary>
    /// The resource-stack object a colour-space NAME resolves through, in
    /// <see cref="ColorSpace"/>'s precedence order: a /DefaultGray|RGB|CMYK override
    /// first, then a built-in family name (returned via
    /// <paramref name="builtIn"/> with a null source — context-free), then a
    /// same-named /ColorSpace resource (null when absent). Split out so the
    /// #1404 gradient memo keys on exactly what ColorSpace reads.
    /// </summary>
    internal PdfObject? ColorSpaceSource(string name, out PdfColorSpace? builtIn)
    {
        builtIn = null;
        var defaultCsObj = DefaultColorSpaceObject(name);
        if (defaultCsObj != null)
            return defaultCsObj;

        var cs = PdfColorSpace.FromName(name, _document);
        if (cs.Type != PdfColorSpaceType.Unknown)
        {
            builtIn = cs;
            return null;
        }

        return ColorSpaceObject(name);
    }

    private PdfObject? DefaultColorSpaceObject(string deviceColorSpaceName)
    {
        var defaultName = deviceColorSpaceName switch
        {
            "DeviceGray" or "G" => "DefaultGray",
            "DeviceRGB" or "RGB" => "DefaultRGB",
            "DeviceCMYK" or "CMYK" => "DefaultCMYK",
            _ => null
        };

        return defaultName != null ? ColorSpaceObject(defaultName) : null;
    }

    // The first of the active resources that has the name, whatever it is there.
    private PdfObject? Find(string category, string name)
    {
        foreach (var resources in active)
        {
            if (Resolve(resources?.GetOptional(category)) is PdfDictionary entries
                && entries.GetOptional(name) is { } found)
            {
                return found;
            }
        }

        return null;
    }

    private PdfObject? Resolve(PdfObject? value) => value == null ? null : _document.Resolve(value);
}
