using System;
using System.Collections.Generic;
using System.Linq;
using Excise.Core.Document;
using Excise.Objects;
using Excise.Objects.Primitives;

namespace Excise.Unredact;

/// <summary>
/// #1608 — images that are still in the file but not shown: the original
/// object left behind by a replace-rather-than-remove edit, and an original
/// hidden behind a fully transparent soft mask.
///
/// <para><b>Why the covered-image channel does not see these.</b> That one
/// finds an image that IS drawn, with something painted over it. Neither of
/// these is drawn at all — one is unreferenced, the other is drawn and then
/// masked to nothing — so nothing in the content stream reveals them. Both are
/// recovered whole by <c>mutool extract</c>, <c>qpdf --qdf</c>, or any object
/// walker.</para>
///
/// <para><b>Gating, because both shapes occur innocently.</b> Unreferenced
/// objects accumulate benignly in incrementally-updated files, and transparent
/// images are a real design idiom. So an orphan is reported only when it is
/// non-trivial in size AND a same-dimensions image IS referenced — the
/// signature of an edit that swapped one image for another rather than
/// removing it. Without that second condition this would fire on every
/// incremental update in existence, which is the prior-revision channel's
/// subject, not this one.</para>
///
/// <para>Both are <see cref="RecoveryConfidence.PresentOnly"/>: the channel
/// establishes that image data survives and which object holds it. It does not
/// decode it.</para>
/// </summary>
internal static class ImageLayerRecovery
{
    /// <summary>Smaller than this in either dimension is an icon or a rule, not content.</summary>
    private const int MinPixelDimension = 16;

    /// <param name="Kind">"orphaned-image" or "masked-image".</param>
    /// <param name="ObjectNumber">The object still holding the pixels.</param>
    public readonly record struct ImageLayerLeak(
        string Kind, int ObjectNumber, int Width, int Height, string Description);

    /// <param name="onIncomplete">
    /// Called when the object graph would not walk, with why. An empty result
    /// after that is "not scanned", not "nothing found", so the caller reports it.
    /// </param>
    public static IReadOnlyList<ImageLayerLeak> Scan(PdfDocument document, Action<string>? onIncomplete = null)
    {
        ArgumentNullException.ThrowIfNull(document);
        var found = new List<ImageLayerLeak>();
        try
        {
            ScanOrphans(document, found);
            ScanFullyMasked(document, found, onIncomplete);
        }
        catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex))
        {
            onIncomplete?.Invoke($"the object graph would not walk ({ex.GetType().Name}); orphaned and fully-masked images were not looked for");
        }
        return found;
    }

    private static void ScanOrphans(PdfDocument document, List<ImageLayerLeak> found)
    {
        // #2365: no catch here. A graph that will not walk goes to Scan's
        // catch, which reports the channel incomplete; returning quietly here
        // read as "no orphaned images".
        var reachable = document.ComputeReachableObjects();
        var images = document.GetAllObjects()
            .Where(o => o.Object is PdfStream s && s.ResolveName(document, "Subtype") == "Image")
            .Select(o => (Number: o.ObjectNumber, Image: (PdfStream)o.Object))
            .ToList();

        var referenced = images.Where(i => reachable.Contains(i.Number)).ToList();
        if (referenced.Count == 0) return;   // nothing to have been swapped FOR

        foreach (var (number, image) in images)
        {
            if (reachable.Contains(number)) continue;

            var (width, height) = Dimensions(document, image);
            if (width < MinPixelDimension || height < MinPixelDimension) continue;

            // The swap signature: a referenced image of the same pixel size.
            // Without it, an orphan is ordinary incremental-update debris and
            // belongs to the prior-revision channel, not here.
            if (!referenced.Any(r => Dimensions(document, r.Image) == (width, height))) continue;

            found.Add(new ImageLayerLeak(
                "orphaned-image", number, width, height,
                $"image object {number} ({width}x{height}) is in the file but referenced by " +
                "no page — the shape of an edit that swapped an image rather than removing it"));
        }
    }

    private static void ScanFullyMasked(PdfDocument document, List<ImageLayerLeak> found, Action<string>? onIncomplete)
    {
        foreach (var (number, _, obj) in document.GetAllObjects())
        {
            if (obj is not PdfStream image || image.ResolveName(document, "Subtype") != "Image") continue;

            if (image.ResolveStream(document, "SMask") is not { } mask)
                continue;
            if (IsFullyTransparent(document, mask) is not { } transparent)
            {
                onIncomplete?.Invoke($"the mask of image object {number} could not be read, so excise couldn't check whether it hides the picture");
                continue;
            }
            if (!transparent) continue;

            var (width, height) = Dimensions(document, image);
            if (width < MinPixelDimension || height < MinPixelDimension) continue;

            found.Add(new ImageLayerLeak(
                "masked-image", number, width, height,
                $"image object {number} ({width}x{height}) is drawn under a fully transparent " +
                "/SMask — invisible, and recovered whole by removing the mask"));
        }
    }

    /// <summary>
    /// A soft mask whose every sample is zero makes its image completely
    /// transparent (§11.6.5.3). Null when the mask can't be decoded: neither yes nor no.
    /// </summary>
    private static bool? IsFullyTransparent(PdfDocument document, PdfStream mask)
    {
        byte[] data;
        try { data = mask.DecodedData; }
        catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex)) { return null; }
        if (data.Length == 0) return false;

        // Only the simple 8-bit grey case is judged; anything else is left
        // alone rather than approximated.
        if (mask.ResolveInt(document, "BitsPerComponent", 0) != 8) return false;
        return data.All(b => b == 0);
    }

    private static (int Width, int Height) Dimensions(PdfDocument document, PdfStream image)
    {
        var w = image.ResolveInt(document, "Width", 0);
        var h = image.ResolveInt(document, "Height", 0);
        return (w, h);
    }
}
