using System;
using System.Collections.Generic;
using System.Linq;
using Excise.Content;
using Excise.Core.Document;
using Excise.Objects.Filters;
using Excise.Objects.Primitives;

namespace Excise.Redaction.Pictures;

/// <summary>
/// Region-level image redaction (#1195): destroy only the samples under the
/// redaction rectangle instead of dropping the whole image <c>Do</c>. The old
/// behaviour deleted an entire full-page scan because a small term overlapped
/// it (the #942 collateral class on the image path).
/// </summary>
/// <remarks>
/// <para><b>Fail-secure by construction.</b> The one gate that decides whether
/// this path runs is the raw-length invariant: <c>DecodedData.Length</c> must
/// equal <c>ceil(Width·components·bpc/8)·Height</c>. The filter decoders
/// (CCITT/JBIG2/JPX) silently return the still-encoded codestream when they
/// cannot decode a stream, so length is the ONLY reliable signal that
/// <c>DecodedData</c> is actually pixels. A codestream never matches, so it
/// falls back to whole-<c>Do</c> removal. Anything unexpected — an unknown
/// colour space, a decode throw — also falls back.
/// The caller drops the whole image whenever this returns false, so a wrong
/// answer here can only OVER-redact, never leak. The gate is
/// <see cref="PictureSamples.Read"/>.</para>
/// <para>The blackout writes a uniform zero over the samples (rounded
/// OUTWARD to whole pixels — fail secure). A uniform overwrite carries no
/// information regardless of colour space, so it is security-sufficient; the
/// rendered colour of the patch is the drawn redaction box's job.</para>
/// <para>A JPEG (#1195) has another gate: it decodes without a warning to the size and number of colors that its
/// dictionary states, and reads back as written (<see cref="JpegArea"/>).</para>
/// <para>A mask (<c>/SMask</c>, or <c>/Mask</c> as a picture) can hold the secret as its shape, so the same area of it
/// is blanked too, in its own pixels. When that fails, the whole image goes.</para>
/// <para>The redacted image is written as a NEW XObject under a fresh name and
/// this page's <c>Do</c> is remapped to it; the original is left untouched so a
/// shared image on another (un-redacted) page is unaffected. The existing
/// <see cref="ImageRedactor.PruneUnusedImageXObjects"/> then drops the original
/// if this page was its only use.</para>
/// </remarks>
internal static class ImageRegionRedactor
{
    /// <summary>
    /// Attempt to redact only the regions of <paramref name="image"/> covered by
    /// <paramref name="areas"/>. On success adds a redacted clone to the page's
    /// <c>/XObject</c> resources and returns its name in
    /// <paramref name="newName"/>. Returns false (caller must drop the whole
    /// <c>Do</c>) on any condition it does not fully handle.
    /// </summary>
    public static bool TryRegionRedact(
        PdfPage page,
        PdfStream image,
        ContentTransform placed,
        IReadOnlyList<PdfRectangle> areas,
        out string newName)
    {
        newName = string.Empty;

        // Degenerate-area backstop: a near-zero-height (or -width) area would
        // zero only a 1-sample strip, leaving the term readable — a LEAK dressed
        // as a fix. RedactText now passes the full glyph bbox for the image pass
        // (not the thin glyph-match centreline, #1195), so this should not fire
        // on that path; it protects any other caller that hands over a thin rect.
        if (areas.Any(area => area.Normalize() is var a && (a.Height < 1.0 || a.Width < 1.0)))
            return false;

        if (!placed.TryInvert(out var toUnit)) return false;
        var units = areas.Select(area => toUnit.TransformBounds(area.Normalize())).ToList();
        if (Blanked(page, image, units) is not { } redacted) return false;

        foreach (var key in (string[])["SMask", "Mask"])
        {
            if (image.GetOptional(key) is not { } mask) continue;
            // An array names the colors that don't show, which says nothing about the area.
            if (page.Document.Resolve(mask) is PdfArray) redacted[key] = mask;
            else if (page.Document.Resolve(mask) is PdfStream shape && Blanked(page, shape, units) is { } blankedMask)
                redacted[key] = page.Document.AddIndirectObject(blankedMask);
            else return false;
        }

        if (XObjectsOf(page) is not { } xobjects) return false;
        newName = FreshName(xobjects);
        // A stream object MUST be indirect (§7.3.8); registering it and storing
        // the reference is what makes it a real stream to other readers — an
        // inline stream in the dict reads as "object is not a stream".
        xobjects[newName] = page.Document.AddIndirectObject(redacted);
        return true;
    }

    /// <summary>The page's XObjects, added when it has none: a picture written into the page needs no entry there.</summary>
    private static PdfDictionary? XObjectsOf(PdfPage page)
    {
        if (page.Resources is not { } resources) return null;
        if (resources.GetOptional("XObject") == null) resources["XObject"] = new PdfDictionary();
        return resources.ResolveDictionary(page.Document, "XObject");
    }

    /// <summary>A copy of the picture without its mask and without what is in the areas, given in its unit square.</summary>
    /// <returns>Null when it can't be made.</returns>
    /// <remarks>
    /// #1493: READ the original's samples, never edit them. The zeroes go
    /// into a copy that only this page's new XObject owns. Zeroing the
    /// original in place (the behaviour before #1493) made every other
    /// page drawing the same image look redacted in the viewer while the
    /// saved file kept that page's unchanged encoded bytes, and leaked one
    /// page's blackout into another page's later redacted copy. Left
    /// pristine, the original stays ordinary decoder output: the viewer and
    /// the saved file agree on every page, and a #1492 release can drop and
    /// re-decode it safely. The pages still drawing it are reported by
    /// RedactText, not silently redacted (surface, don't guess).
    /// </remarks>
    private static PdfStream? Blanked(PdfPage page, PdfStream image, IReadOnlyList<PdfRectangle> units)
    {
        if (PictureSamples.Read(page, image) is not { } samples) return null;
        var boxes = units.Select(unit => PixelsOf(samples, unit))
            .Where(box => box.Left < box.Right && box.Top < box.Bottom).ToList();
        if (boxes.Count == 0) return null; // no coverage: the caller drops the image

        var isJpeg = PictureSamples.IsJpeg(image);
        byte[] pixels;
        if (isJpeg)
        {
            var components = PictureSamples.ComponentCount(page, image);
            if (JpegArea.Blank(image.DecodedData, samples.Width, samples.Height, components, boxes) is not { } jpeg)
                return null;
            pixels = jpeg;
        }
        else
        {
            pixels = samples.CopyData();
            foreach (var box in boxes) Blank(pixels, samples, box);
        }

        // Re-encode the edited samples as Flate. A JPEG stays one.
        var encoded = isJpeg ? pixels : BasicStreamFilters.EncodeFlate(pixels);
        var dict = new PdfDictionary();
        dict["Type"] = new PdfName("XObject");
        dict["Subtype"] = new PdfName("Image");
        dict["Width"] = new PdfInteger(samples.Width);
        dict["Height"] = new PdfInteger(samples.Height);
        CopyIfPresent(image, dict, "ColorSpace");
        CopyIfPresent(image, dict, "Decode");     // sample polarity — NOT DecodeParms
        CopyIfPresent(image, dict, "Intent");
        CopyIfPresent(image, dict, "Interpolate");
        CopyIfPresent(image, dict, "Matte");      // of a soft mask: how the picture's colors were mixed for it
        if (image.ResolveBool(page.Document, "ImageMask"))
            dict["ImageMask"] = PdfBoolean.True;
        else
            dict["BitsPerComponent"] = new PdfInteger(samples.BitsPerComponent);
        dict["Filter"] = new PdfName(isJpeg ? "DCTDecode" : "FlateDecode");
        if (isJpeg && PictureSamples.LastDecodeParms(page, image) is { } parms)
            dict["DecodeParms"] = parms;
        var redacted = new PdfStream(dict, encoded);
        redacted["Length"] = new PdfInteger(encoded.Length);
        // Cache the decoded samples so a SECOND redaction area on this same image
        // (a term that repeats on the scan — the common case) sees pixels, not a
        // "stream not decoded" throw that would drop the whole image and reinstate
        // the collateral this class removes. The writer still emits EncodedData
        // (the Flate bytes), so the saved file is unaffected. A JPEG's decoded data is the JPEG.
        redacted.SetDecodedData(pixels);
        return redacted;
    }

    /// <summary>The pixels a box of the unit square covers, rounded outward to whole ones (fail secure).</summary>
    private static PixelBox PixelsOf(PictureSamples samples, PdfRectangle unit)
    {
        // unit (u,v): u is left→right, v is bottom→top. Image row 0 is the TOP.
        int x0 = (int)Math.Floor(Math.Clamp(unit.Left, 0, 1) * samples.Width);
        int x1 = (int)Math.Ceiling(Math.Clamp(unit.Right, 0, 1) * samples.Width);
        int y0 = (int)Math.Floor((1.0 - Math.Clamp(unit.Top, 0, 1)) * samples.Height);
        int y1 = (int)Math.Ceiling((1.0 - Math.Clamp(unit.Bottom, 0, 1)) * samples.Height);
        return new PixelBox(x0, y0, x1, y1);
    }

    /// <summary>
    /// Zero the samples of a box. Only the covered pixels: at one bit each, a whole byte is up to seven more, enough
    /// to cut into the next word.
    /// </summary>
    private static void Blank(byte[] pixels, PictureSamples samples, PixelBox box)
    {
        var bitsPerPixel = (long)samples.Components * samples.BitsPerComponent;
        long bitStart = box.Left * bitsPerPixel, bitEnd = box.Right * bitsPerPixel;
        long firstByte = bitStart >> 3, lastByte = (bitEnd - 1) >> 3;
        var keepBefore = (byte)~(0xFF >> (int)(bitStart & 7));
        var keepAfter = (byte)(0xFF >> (int)(((bitEnd - 1) & 7) + 1));
        for (long y = box.Top; y < box.Bottom; y++)
        {
            var row = y * samples.BytesPerRow;
            byte first = pixels[row + firstByte], last = pixels[row + lastByte];
            Array.Clear(pixels, checked((int)(row + firstByte)), (int)(lastByte - firstByte + 1));
            pixels[row + firstByte] |= (byte)(first & keepBefore);
            pixels[row + lastByte] |= (byte)(last & keepAfter);
        }
    }

    private static void CopyIfPresent(PdfStream src, PdfDictionary dst, string key)
    {
        var v = src.GetOptional(key);
        if (v != null) dst[key] = v;
    }

    private static string FreshName(PdfDictionary xobjects)
    {
        for (int i = 0; ; i++)
        {
            var candidate = "ImRdct" + i;
            if (!xobjects.ContainsKey(candidate))
                return candidate;
        }
    }
}
