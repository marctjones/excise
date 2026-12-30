using Excise.Objects;
using Excise.Objects.Primitives;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Excise.Content.Layers;

/// <summary>
/// Resolves the default-configuration visibility of optional content referenced
/// from a marked-content <c>/OC</c> span (BDC). Handles Optional Content Groups
/// (<c>/Type /OCG</c>) and Optional Content Membership Dictionaries
/// (<c>/Type /OCMD</c>, including <c>/P</c> visibility policy and <c>/VE</c>
/// And/Or/Not visibility expressions), per ISO 32000-2 §8.11.
///
/// OCG membership is matched by object reference against the catalog
/// <c>/OCProperties /D</c> default configuration (<c>/OFF</c>, <c>/ON</c>,
/// <c>/BaseState</c>), so two OCGs that share a <c>/Name</c> are distinguished.
///
/// This is the single source of truth shared by text extraction (which sets
/// <see cref="Excise.Content.Text.Letter.IsInHiddenOptionalContent"/>), redaction, the
/// renderer and any other consumer that must agree with a compliant viewer on which layers
/// are hidden by default (#336, #2865). The renderer differs in two things only, both in
/// <see cref="IsDrawn"/>.
/// </summary>
internal sealed class OptionalContentVisibility
{
    private readonly IPdfObjectSource _document;
    private readonly bool _isDrawing;
    private readonly bool _isPrinting;
    private readonly OptionalContentWalkGuard _guard = new();

    private OptionalContentVisibility(IPdfObjectSource document, bool isDrawing, bool isPrinting)
    {
        _document = document;
        _isDrawing = isDrawing;
        _isPrinting = isPrinting;
    }

    /// <summary>
    /// Returns <c>true</c> if content marked with the given optional-content
    /// property object is visible in the document's default configuration.
    /// Non-optional-content objects (and anything that cannot be resolved) are
    /// treated as visible.
    /// </summary>
    /// <param name="document">The owning document (for reference resolution).</param>
    /// <param name="ocPropertyObject">
    /// The property object named by the <c>/OC</c> span, taken from the active
    /// <c>/Properties</c> resource. Pass it <b>un-resolved</b> (typically a
    /// <see cref="PdfReference"/>) so reference-identity matching against the
    /// default configuration's <c>/OFF</c>/<c>/ON</c> arrays works.
    /// </param>
    public static bool IsVisibleByDefault(IPdfObjectSource document, PdfObject? ocPropertyObject)
        => new OptionalContentVisibility(document, isDrawing: false, isPrinting: false).IsVisible(ocPropertyObject);

    /// <summary>
    /// The same rule for a page being drawn: a visibility expression that cannot be read counts
    /// as visible instead of stopping the page, and on paper (<paramref name="isPrinting"/>)
    /// the usage settings for printing come first.
    /// </summary>
    public static bool IsDrawn(IPdfObjectSource document, PdfObject? ocPropertyObject, bool isPrinting)
        => new OptionalContentVisibility(document, isDrawing: true, isPrinting).IsVisible(ocPropertyObject);

    private bool IsVisible(PdfObject? ocPropertyObject)
    {
        if (ocPropertyObject == null)
            return true;

        // A self-referencing OCMD / VE / wrapper is malformed (#2262): treat the
        // cycle like an unresolvable reference, which is visible.
        if (!_guard.TryEnter(ocPropertyObject))
            return true;

        try
        {
            return EvaluateProperty(ocPropertyObject);
        }
        finally
        {
            _guard.Exit();
        }
    }

    private bool EvaluateProperty(PdfObject ocPropertyObject)
    {
        PdfObject resolved;
        try { resolved = _document.Resolve(ocPropertyObject); }
        catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex)) { return true; }

        // Rare: a /Properties entry that is a bare name rather than an OCG dict.
        // Preserve the historical name-based lookup for this edge case.
        if (resolved is PdfName directName)
            return !PdfOcgParser.ParseOptionalContentGroups(_document).config.OffByDefault.Contains(directName.Value);

        if (resolved is not PdfDictionary dict)
            return true;

        return dict.ResolveName(_document, "Type") switch
        {
            "OCG" => IsOptionalContentGroupVisible(ocPropertyObject, dict),
            "OCMD" => IsMembershipVisible(dict),
            // Some producers point /OC at a wrapper dict carrying a nested /OC.
            _ => dict.GetOptional("OC") is { } nested
                ? IsVisible(nested)
                : true,
        };
    }

    private bool IsOptionalContentGroupVisible(PdfObject ocgObject, PdfDictionary ocg)
    {
        var defaultConfig = GetDefaultConfig();
        if (defaultConfig == null)
            return true;

        if (_isPrinting && PrintStateFromUsage(defaultConfig, ocgObject, ocg) is { } prints)
            return prints;

        if (IsOcgListed(defaultConfig.GetOptional("OFF"), ocgObject, ocg))
            return false;

        if (IsOcgListed(defaultConfig.GetOptional("ON"), ocgObject, ocg))
            return true;

        // OCGs not named in ON or OFF follow BaseState (default ON).
        return !string.Equals(defaultConfig.ResolveName(_document, "BaseState"), "OFF", StringComparison.Ordinal);
    }

    /// <summary>
    /// Whether a layer prints, from the usage settings the configuration applies when printing
    /// (<c>/AS</c>, §8.11.4.4 and §8.11.4.5). Null when they say nothing about this layer, whose normal
    /// state then holds. One OFF outweighs any ON.
    /// </summary>
    private bool? PrintStateFromUsage(PdfDictionary config, PdfObject ocgObject, PdfDictionary ocg)
    {
        if (Resolved(config, "AS") is not PdfArray applications ||
            Resolved(ocg, "Usage") is not PdfDictionary usage)
        {
            return null;
        }

        bool? prints = null;
        foreach (var item in applications)
        {
            if (_document.Resolve(item) is not PdfDictionary application ||
                application.ResolveName(_document, "Event") != "Print" ||
                !IsOcgListed(application.GetOptional("OCGs"), ocgObject, ocg) ||
                Resolved(application, "Category") is not PdfArray categories)
            {
                continue;
            }

            foreach (var category in categories)
            {
                var state = (category as PdfName)?.Value switch
                {
                    "Print" => (Resolved(usage, "Print") as PdfDictionary)?.ResolveName(_document, "PrintState"),
                    "View" => (Resolved(usage, "View") as PdfDictionary)?.ResolveName(_document, "ViewState"),
                    "Export" => (Resolved(usage, "Export") as PdfDictionary)?.ResolveName(_document, "ExportState"),
                    _ => null,
                };
                if (state == "OFF")
                    return false;
                if (state == "ON")
                    prints = true;
            }
        }
        return prints;

        PdfObject Resolved(PdfDictionary owner, string key) =>
            _document.Resolve(owner.GetOptional(key) ?? PdfNull.Instance);
    }

    private bool IsMembershipVisible(PdfDictionary membership)
    {
        // A visibility expression, when present, takes precedence over /P (§8.11.2.3).
        if (membership.GetOptional("VE") is { } visibilityExpression)
            return EvaluateVisibilityExpression(visibilityExpression);

        var ocgsObj = membership.GetOptional("OCGs");
        if (ocgsObj == null)
            return true;

        var visibilities = new List<bool>();
        var resolvedOcgs = _document.Resolve(ocgsObj);
        if (resolvedOcgs is PdfArray ocgArray)
        {
            foreach (var ocg in ocgArray)
                visibilities.Add(IsVisible(ocg));
        }
        else
        {
            visibilities.Add(IsVisible(ocgsObj));
        }

        if (visibilities.Count == 0)
            return true;

        var policy = membership.ResolveName(_document, "P") ?? "AnyOn";
        return policy switch
        {
            "AllOn" => visibilities.All(v => v),
            "AnyOff" => visibilities.Any(v => !v),
            "AllOff" => visibilities.All(v => !v),
            _ => visibilities.Any(v => v),  // AnyOn (default)
        };
    }

    private bool EvaluateVisibilityExpression(PdfObject expressionObject)
    {
        PdfObject resolved;
        try { resolved = _document.Resolve(expressionObject); }
        catch (Exception ex) when (_isDrawing && ExceptionPolicy.IsRecoverable(ex)) { return true; }

        // A leaf of the expression tree is an OCG (or OCMD) dictionary. Pass the
        // reference, not the resolved dictionary, so OCG identity and the cycle
        // guard both see the object the file named.
        if (resolved is PdfDictionary)
            return IsVisible(expressionObject);

        if (resolved is not PdfArray expression || expression.Count == 0)
            return true;

        if (expression[0] is not PdfName op)
            return true;

        if (!_guard.TryEnter(expressionObject))
            return true;

        try
        {
            return op.Value switch
            {
                "And" => VisibilityOperands(expression).All(v => v),
                "Or" => VisibilityOperands(expression).Any(v => v),
                "Not" => expression.Count < 2 || !EvaluateVisibilityExpression(expression[1]),
                _ => true,
            };
        }
        finally
        {
            _guard.Exit();
        }
    }

    private IEnumerable<bool> VisibilityOperands(PdfArray expression)
    {
        for (var i = 1; i < expression.Count; i++)
            yield return EvaluateVisibilityExpression(expression[i]);
    }

    private PdfDictionary? GetDefaultConfig()
    {
        var ocPropsObj = _document.Catalog.GetOptional("OCProperties");
        if (_document.Resolve(ocPropsObj ?? PdfNull.Instance) is not PdfDictionary ocProps)
            return null;

        return ocProps.ResolveDictionary(_document, "D");
    }

    private bool IsOcgListed(PdfObject? listObject, PdfObject ocgObject, PdfDictionary ocg)
    {
        if (_document.Resolve(listObject ?? PdfNull.Instance) is not PdfArray list)
            return false;

        foreach (var item in list)
        {
            if (ReferencesSameObject(item, ocgObject, ocg))
                return true;
        }

        return false;
    }

    private bool ReferencesSameObject(PdfObject item, PdfObject ocgObject, PdfDictionary ocg)
    {
        if (item is PdfReference itemRef && ocgObject is PdfReference ocgRef)
            return itemRef == ocgRef;

        if (item is PdfReference refItem &&
            ocg.ObjectNumber == refItem.ObjectNum &&
            ocg.GenerationNumber == refItem.Generation)
            return true;

        var resolvedItem = _document.Resolve(item);
        if (resolvedItem is PdfDictionary itemDict)
        {
            if (itemDict.ObjectNumber.HasValue && ocg.ObjectNumber.HasValue)
                return itemDict.ObjectNumber == ocg.ObjectNumber &&
                       itemDict.GenerationNumber == ocg.GenerationNumber;

            return ReferenceEquals(itemDict, ocg);
        }

        return false;
    }
}
