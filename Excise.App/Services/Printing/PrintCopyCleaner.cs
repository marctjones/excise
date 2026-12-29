using System;
using System.Collections.Generic;
using System.Linq;
using Excise.Core.Document;
using Excise.Core.Primitives;
using Excise.Core.Redaction;
using Excise.Rendering;

namespace Excise.App.Services.Printing;

/// <summary>
/// Takes out of a print copy what does not appear on paper (#2685): scripts and actions, attachments,
/// metadata, bookmarks, tags, and the fields and comments that do not print. macOS and Linux hand the
/// copy itself to the print system.
/// </summary>
/// <remarks>
/// "Does not print" is the paper rule of §12.5.3 (<see cref="RenderOptions.PrintIntent"/>), not what the
/// screen hides: a print-only field stays. Two kinds of hidden content are still in the copy: layers
/// that do not print, and text or pictures that are covered, invisible or off the page.
/// </remarks>
internal static class PrintCopyCleaner
{
    /// <summary>What the catalog may keep. Everything else it can hold is for a reader, not for paper.</summary>
    private static readonly HashSet<string> CatalogKeys = new(StringComparer.Ordinal)
    {
        "Type", "Version", "Extensions", "Pages", "AcroForm",
        "OCProperties", // which layers print
        "OutputIntents", // colour
        "ViewerPreferences", // scaling, paper tray and two-sided printing
    };

    private static readonly HashSet<string> FormKeys = new(StringComparer.Ordinal)
    {
        "Fields", "DR", "DA", "Q", "NeedAppearances",
    };

    /// <summary>What an annotation that shows or plays a file keeps: how it looks.</summary>
    private static readonly HashSet<string> MediaAnnotationKeys = new(StringComparer.Ordinal)
    {
        "Type", "Subtype", "Rect", "P", "F", "AP", "AS", "C", "CA", "BS", "Border", "OC",
    };

    private static readonly RenderOptions OnPaper = new() { PrintIntent = true };

    /// <summary>
    /// Clean <paramref name="copy"/> in place. It must be a private copy, never the open document.
    /// Returns what could not be removed.
    /// </summary>
    public static IReadOnlyList<CarrierResult> Clean(PdfDocument copy)
    {
        ArgumentNullException.ThrowIfNull(copy);

        KeepOnly(copy.Catalog, CatalogKeys);

        var keptWidgets = new HashSet<PdfDictionary>(ReferenceEqualityComparer.Instance);
        for (var number = 1; number <= copy.PageCount; number++)
        {
            var page = copy.GetPage(number);
            foreach (var key in new[] { "AA", "B", "DPart", "VP" })
                page.Dictionary.Remove(key);
            CleanAnnotations(copy, page, keptWidgets);
        }
        CleanForm(copy, keptWidgets);
        RemoveActionsAndOtherFiles(copy);

        copy.ScrubMetadata(scrubAttachments: true);

        // The rest of what a redacted copy loses. What is hidden on screen is not: the paper rule above decided.
        var refusals = new List<CarrierResult>();
        RedactionFeatureStripper.Apply(copy, new RedactionOptions
        {
            RemoveScripts = false,
            RemoveExternalActions = false,
            RemoveVoidedCertification = false,
            RemoveHiddenAnnotationAppearances = false,
            RemoveHiddenLayerContent = false,
        }, refusals);
        return refusals;
    }

    private static void CleanAnnotations(PdfDocument copy, PdfPage page, HashSet<PdfDictionary> keptWidgets)
    {
        if (page.Dictionary.GetOptional("Annots") is not { } raw || copy.Resolve(raw) is not PdfArray annotations)
            return;

        var gone = page.GetAnnotations()
            .Where(a => a.Subtype == PdfAnnotationSubtype.Popup
                || !AnnotationAppearancePolicy.EvaluateVisibility(a, copy, OnPaper).ShouldRender)
            .Select(a => a.RawDictionary)
            .ToHashSet(ReferenceEqualityComparer.Instance);

        var kept = new List<PdfObject>();
        foreach (var item in annotations)
        {
            if (copy.Resolve(item) is not PdfDictionary annotation || gone.Contains(annotation))
                continue;
            kept.Add(item);
            CleanKeptAnnotation(copy, annotation);
            if (annotation.GetNameOrNull("Subtype") == "Widget")
                keptWidgets.Add(annotation);
        }
        page.Dictionary["Annots"] = new PdfArray(kept);
    }

    private static void CleanKeptAnnotation(PdfDocument copy, PdfDictionary annotation)
    {
        // Links to what is gone, and where a link leads.
        foreach (var key in new[] { "Popup", "IRT", "RT", "Dest", "PA", "Subj" })
            annotation.Remove(key);

        // The pictures for a pointer over it or a button held down.
        if (annotation.GetOptional("AP") is { } rawAppearance
            && copy.Resolve(rawAppearance) is PdfDictionary appearance && appearance.ContainsKey("N"))
        {
            appearance.Remove("R");
            appearance.Remove("D");
        }

        switch (annotation.GetNameOrNull("Subtype"))
        {
            case "Widget":
                break; // /T is the field's name, which the form needs
            case "FreeText" or "Line":
                annotation.Remove("T"); // /Contents is the text on the page
                break;
            case "FileAttachment" or "Sound" or "Movie" or "Screen" or "RichMedia" or "3D":
                KeepOnly(annotation, MediaAnnotationKeys);
                // The attachment removal takes these with their file. As a stamp, the picture on the page still prints.
                if (annotation.ContainsKey("AP"))
                    annotation.SetName("Subtype", "Stamp");
                break;
            default:
                foreach (var key in new[] { "T", "Contents", "RC" })
                    annotation.Remove(key);
                break;
        }
    }

    /// <summary>Keep the fields that still have a box on a page, and nothing they do not show.</summary>
    private static void CleanForm(PdfDocument copy, HashSet<PdfDictionary> keptWidgets)
    {
        if (copy.Catalog.GetOptional("AcroForm") is not { } raw || copy.Resolve(raw) is not PdfDictionary form)
            return;
        KeepOnly(form, FormKeys);

        // From each box up to the top of its field, so a deep or looping tree cannot run away.
        var kept = new HashSet<PdfDictionary>(ReferenceEqualityComparer.Instance);
        foreach (var widget in keptWidgets)
        {
            foreach (var node in FieldTree.SelfAndAbove(copy.Resolve, widget))
            {
                if (!kept.Add(node))
                    break;
            }
        }

        foreach (var node in kept)
        {
            KeepOnlyThese(copy, node, "Kids", kept);
            foreach (var key in new[] { "TU", "TM", "DV" })
                node.Remove(key);
        }
        KeepOnlyThese(copy, form, "Fields", kept);
    }

    private static void RemoveActionsAndOtherFiles(PdfDocument copy)
    {
        foreach (var dictionary in RedactionFeatureStripper.ReachableDictionaries(copy))
        {
            // Names in a resource dictionary are the producer's choice, so the key alone does not make an action.
            if (IsAction(copy, dictionary.GetOptional("A")))
                dictionary.Remove("A");
            if (dictionary.GetOptional("AA") is { } events && copy.Resolve(events) is PdfDictionary slots
                && slots is not PdfStream && slots.Values.Any(slot => IsAction(copy, slot)))
                dictionary.Remove("AA");

            if (dictionary is not PdfStream stream)
                continue;
            // Content, a picture or a page kept in another file. Excise draws the bytes in this one.
            foreach (var key in new[] { "F", "FFilter", "FDecodeParms", "OPI" })
                stream.Remove(key);
            if (stream.GetNameOrNull("Subtype") == "Form")
                stream.Remove("Ref");
        }
    }

    private static bool IsAction(PdfDocument copy, PdfObject? value) =>
        value != null && copy.Resolve(value) is PdfDictionary action
        && action is not PdfStream && action.GetNameOrNull("S") != null;

    private static void KeepOnly(PdfDictionary dictionary, HashSet<string> keys)
    {
        foreach (var key in dictionary.Keys.Select(k => k.Value).Where(k => !keys.Contains(k)).ToList())
            dictionary.Remove(key);
    }

    private static void KeepOnlyThese(PdfDocument copy, PdfDictionary owner, string key, HashSet<PdfDictionary> kept)
    {
        if (owner.GetOptional(key) is { } raw && copy.Resolve(raw) is PdfArray items)
            owner[key] = new PdfArray(items.Where(item => copy.Resolve(item) is PdfDictionary d && kept.Contains(d)).ToList());
    }
}
