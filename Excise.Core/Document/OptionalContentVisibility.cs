using Excise.Core.Primitives;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Excise.Core.Document;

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
/// <see cref="Excise.Core.Graphics.Letter.IsInHiddenOptionalContent"/>) and any other
/// consumer that must agree with a compliant viewer on which layers are hidden by
/// default. See issue #336. The SkiaSharp renderer carries an equivalent
/// resolver (Excise.Rendering/SkiaRenderer.cs); collapsing it onto this one is a
/// separate render-test-gated refactor.
/// </summary>
internal static class OptionalContentVisibility
{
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
    public static bool IsVisibleByDefault(PdfDocument document, PdfObject? ocPropertyObject)
        => IsVisibleByDefault(document, ocPropertyObject, new OptionalContentWalkGuard());

    private static bool IsVisibleByDefault(PdfDocument document, PdfObject? ocPropertyObject, OptionalContentWalkGuard guard)
    {
        if (ocPropertyObject == null)
            return true;

        // A self-referencing OCMD / VE / wrapper is malformed (#2262): treat the
        // cycle like an unresolvable reference, which is visible.
        if (!guard.TryEnter(ocPropertyObject))
            return true;

        try
        {
            return EvaluateProperty(document, ocPropertyObject, guard);
        }
        finally
        {
            guard.Exit();
        }
    }

    private static bool EvaluateProperty(PdfDocument document, PdfObject ocPropertyObject, OptionalContentWalkGuard guard)
    {

        PdfObject resolved;
        try { resolved = document.Resolve(ocPropertyObject); }
        catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex)) { return true; }

        // Rare: a /Properties entry that is a bare name rather than an OCG dict.
        // Preserve the historical name-based lookup for this edge case.
        if (resolved is PdfName directName)
            return !document.GetOptionalContentGroupConfig().OffByDefault.Contains(directName.Value);

        if (resolved is not PdfDictionary dict)
            return true;

        return dict.GetNameOrNull("Type") switch
        {
            "OCG" => IsOptionalContentGroupVisible(document, ocPropertyObject, dict),
            "OCMD" => IsMembershipVisible(document, dict, guard),
            // Some producers point /OC at a wrapper dict carrying a nested /OC.
            _ => dict.GetOptional("OC") is { } nested
                ? IsVisibleByDefault(document, nested, guard)
                : true,
        };
    }

    private static bool IsOptionalContentGroupVisible(PdfDocument document, PdfObject ocgObject, PdfDictionary ocg)
    {
        var defaultConfig = GetDefaultConfig(document);
        if (defaultConfig == null)
            return true;

        if (IsOcgListed(document, defaultConfig.GetOptional("OFF"), ocgObject, ocg))
            return false;

        if (IsOcgListed(document, defaultConfig.GetOptional("ON"), ocgObject, ocg))
            return true;

        // OCGs not named in ON or OFF follow BaseState (default ON).
        return !string.Equals(defaultConfig.GetNameOrNull("BaseState"), "OFF", StringComparison.Ordinal);
    }

    private static bool IsMembershipVisible(PdfDocument document, PdfDictionary membership, OptionalContentWalkGuard guard)
    {
        // A visibility expression, when present, takes precedence over /P (§8.11.2.3).
        if (membership.GetOptional("VE") is { } visibilityExpression)
            return EvaluateVisibilityExpression(document, visibilityExpression, guard);

        var ocgsObj = membership.GetOptional("OCGs");
        if (ocgsObj == null)
            return true;

        var visibilities = new List<bool>();
        var resolvedOcgs = document.Resolve(ocgsObj);
        if (resolvedOcgs is PdfArray ocgArray)
        {
            foreach (var ocg in ocgArray)
                visibilities.Add(IsVisibleByDefault(document, ocg, guard));
        }
        else
        {
            visibilities.Add(IsVisibleByDefault(document, ocgsObj, guard));
        }

        if (visibilities.Count == 0)
            return true;

        var policy = membership.GetNameOrNull("P") ?? "AnyOn";
        return policy switch
        {
            "AllOn" => visibilities.All(v => v),
            "AnyOff" => visibilities.Any(v => !v),
            "AllOff" => visibilities.All(v => !v),
            _ => visibilities.Any(v => v),  // AnyOn (default)
        };
    }

    private static bool EvaluateVisibilityExpression(PdfDocument document, PdfObject expressionObject, OptionalContentWalkGuard guard)
    {
        var resolved = document.Resolve(expressionObject);

        // A leaf of the expression tree is an OCG (or OCMD) dictionary. Pass the
        // reference, not the resolved dictionary, so OCG identity and the cycle
        // guard both see the object the file named.
        if (resolved is PdfDictionary)
            return IsVisibleByDefault(document, expressionObject, guard);

        if (resolved is not PdfArray expression || expression.Count == 0)
            return true;

        if (expression[0] is not PdfName op)
            return true;

        if (!guard.TryEnter(expressionObject))
            return true;

        try
        {
            return op.Value switch
            {
                "And" => VisibilityOperands(document, expression, guard).All(v => v),
                "Or" => VisibilityOperands(document, expression, guard).Any(v => v),
                "Not" => expression.Count < 2 || !EvaluateVisibilityExpression(document, expression[1], guard),
                _ => true,
            };
        }
        finally
        {
            guard.Exit();
        }
    }

    private static IEnumerable<bool> VisibilityOperands(PdfDocument document, PdfArray expression, OptionalContentWalkGuard guard)
    {
        for (var i = 1; i < expression.Count; i++)
            yield return EvaluateVisibilityExpression(document, expression[i], guard);
    }

    private static PdfDictionary? GetDefaultConfig(PdfDocument document)
    {
        var ocPropsObj = document.Catalog.GetOptional("OCProperties");
        if (document.Resolve(ocPropsObj ?? PdfNull.Instance) is not PdfDictionary ocProps)
            return null;

        return document.Resolve(ocProps.GetOptional("D") ?? PdfNull.Instance) as PdfDictionary;
    }

    private static bool IsOcgListed(PdfDocument document, PdfObject? listObject, PdfObject ocgObject, PdfDictionary ocg)
    {
        if (document.Resolve(listObject ?? PdfNull.Instance) is not PdfArray list)
            return false;

        foreach (var item in list)
        {
            if (ReferencesSameObject(document, item, ocgObject, ocg))
                return true;
        }

        return false;
    }

    private static bool ReferencesSameObject(PdfDocument document, PdfObject item, PdfObject ocgObject, PdfDictionary ocg)
    {
        if (item is PdfReference itemRef && ocgObject is PdfReference ocgRef)
            return itemRef == ocgRef;

        if (item is PdfReference refItem &&
            ocg.ObjectNumber == refItem.ObjectNum &&
            ocg.GenerationNumber == refItem.Generation)
            return true;

        var resolvedItem = document.Resolve(item);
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
