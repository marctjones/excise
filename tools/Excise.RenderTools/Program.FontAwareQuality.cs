using System.Security.Cryptography;
using System.Text;
using Excise.Core.Document;
using Excise.Core.Primitives;
using Excise.ReferenceTools;
using Excise.Rendering.Verification;
using SkiaSharp;

namespace Excise.RenderTools;

/// <summary>
/// Font-aware page verdict (#2189 phase 2). A PDF that names a font without embedding it is drawn
/// with whatever substitute each renderer has: mutool and Ghostscript with URW Nimbus, PDFium with
/// Foxit's faces, pdftocairo and excise with system fonts or excise's bundled Liberation (#2191).
/// When the references share a substitute and excise uses another valid one, the pixel measures
/// flag a font choice as a defect.
///
/// For every character on the page (cells from mutool's structured text, an independent tool,
/// never excise's own extraction), this judges the drawn ink rather than its shape. Embedded fonts
/// included: anti-aliasing and hinting make the references disagree on a fifth to two fifths of a
/// text page's inked pixels even with identical fonts, and ink mass and centroid per cell ignore
/// that detail, so a misplaced embedded glyph (#2195) is seen directly:
/// <list type="bullet">
/// <item><b>Glyph placement</b>: the ink's mass and centroid inside the cell. A different font
/// with the same advance widths keeps both close; a glyph drawn in the wrong place (#2195) or
/// squeezed to nothing (#2196) moves them.</item>
/// <item><b>Text colour</b>: the hue of the cell's inked pixels (coloured against neutral, or
/// two hues far apart). Lightness is left out: it follows stroke weight, which is the
/// font's.</item>
/// </list>
/// The cells of substituted-font characters are then masked out of the ink and colour measures,
/// which judge everything else on the page (embedded text included) as before. Each measure is taken against every reference and between every pair of
/// references, with the same floor-and-spread rule as <see cref="PerceptualVerdict"/>. A page the
/// unmasked verdict flags and this one passes is <c>FONT_SUBSTITUTION</c>: visible, not counted as
/// a defect. The unmasked fields and <c>perceptualStatus</c> are unchanged.
/// </summary>
partial class Program
{
    // A defect in a few glyphs of a dense page (#2196: about 18 of 3,693) is a tiny share, so
    // placement and text colour are flagged on a minimum count of differing glyphs plus the
    // spread rule, not on a share floor.
    internal const int GlyphDefectMinimumCount = 5;

    // Text colour is judged by hue: mixing ink with white at a glyph's edges changes lightness and
    // saturation, so a thin system Courier and a heavy URW Courier average to different greys.
    // Neutral ink (both black or grey) is never a colour difference; grey text drawn black is out
    // of reach of this measure.
    private const double NeutralChroma = 6;
    private const double ChromaticChroma = 15;
    private const double HueDifferenceDegrees = 30;

    // A cell differs when the ink mass ratio falls below this, or the centroid moves by more than
    // this share of the cell. Measured on the 13 pages Liberation-first moved (#2191).
    private const double GlyphMassRatioFloor = 0.5;
    private const double GlyphCentroidShift = 0.25;
    private const int GlyphMinimumInkedPixels = 4;

    internal readonly record struct PixelBox(int Left, int Top, int Right, int Bottom);

    /// <summary>A character's pixel cell; <paramref name="Substituted"/> when its font is not embedded.</summary>
    internal readonly record struct GlyphCell(PixelBox Box, bool Substituted);

    internal readonly record struct GlyphComparison(int Considered, int PlacementDiffering, int ColourConsidered, int ColourDiffering)
    {
        public double Placement => Considered == 0 ? 0 : PlacementDiffering / (double)Considered;
        public double TextColour => ColourConsidered == 0 ? 0 : ColourDiffering / (double)ColourConsidered;
    }

    /// <summary>
    /// Fills the font-aware fields of <paramref name="entry"/>. Needs <see cref="ApplyPerceptualMetrics"/>
    /// to have run first; copies its verdict when the page has no text or its cells cannot be had.
    /// </summary>
    internal static void ApplyFontAwareMetrics(
        CorpusScanEntry entry,
        SKBitmap? exciseBmp,
        IReadOnlyList<(string Name, SKBitmap? Bitmap)> oracles,
        IReadOnlyList<GlyphCell>? cells)
    {
        entry.glyphCells = cells?.Count;
        entry.substituteFontGlyphs = cells?.Count(c => c.Substituted);
        if (exciseBmp == null
            || cells == null
            || cells.Count == 0
            || entry.perceptualStatus is null or "BLANK" or "NO_VERDICT")
        {
            entry.fontAwareStatus = entry.perceptualStatus;
            return;
        }

        int w = exciseBmp.Width, h = exciseBmp.Height;
        var references = oracles
            .Where(o => o.Bitmap != null && HasComparableGeometry(exciseBmp, o.Bitmap!))
            .Select(o => NormalizeOnWhite(o.Bitmap!, w, h))
            .ToArray();
        if (references.Length < 2)
        {
            entry.fontAwareStatus = entry.perceptualStatus;
            return;
        }

        var excise = NormalizeOnWhite(exciseBmp, w, h);
        var verdict = FontAwareVerdict(excise, references, w, h, cells, out var measures);
        entry.maskedInkDifferenceBest = measures.InkBest;
        entry.maskedInkDifferenceReferenceSpread = measures.InkSpread;
        entry.maskedColourDifferenceBest = measures.ColourBest;
        entry.maskedColourDifferenceReferenceSpread = measures.ColourSpread;
        entry.glyphPlacementBest = measures.PlacementBest;
        entry.glyphPlacementReferenceSpread = measures.PlacementSpread;
        entry.textColourBest = measures.TextColourBest;
        entry.textColourReferenceSpread = measures.TextColourSpread;
        entry.glyphPlacementDifferingBest = measures.PlacementDifferingBest;
        entry.textColourDifferingBest = measures.TextColourDifferingBest;
        entry.fontAwareStatus = verdict == "OK" && entry.perceptualStatus != "OK" ? "FONT_SUBSTITUTION" : verdict;
    }

    internal readonly record struct FontAwareMeasures(
        double InkBest, double InkSpread,
        double ColourBest, double ColourSpread,
        double PlacementBest, double PlacementSpread,
        double TextColourBest, double TextColourSpread,
        int PlacementDifferingBest = 0, int TextColourDifferingBest = 0);

    /// <summary>
    /// The font-aware verdict for one page: <c>OK</c>, or the flagged measures joined by <c>+</c>
    /// (<c>INK_DIFF</c>, <c>COLOUR_DIFF</c>, <c>GLYPH_PLACEMENT_DIFF</c>, <c>TEXT_COLOUR_DIFF</c>).
    /// Buffers are RGBA composited on white, as <see cref="NormalizeOnWhite"/> makes them.
    /// </summary>
    internal static string FontAwareVerdict(
        byte[] excise,
        IReadOnlyList<byte[]> references,
        int w,
        int h,
        IReadOnlyList<GlyphCell> cells,
        out FontAwareMeasures measures)
    {
        var glyphs = cells.Select(c => c.Box).ToArray();
        var mask = new bool[w * h];
        foreach (var g in cells.Where(c => c.Substituted).Select(c => c.Box))
        {
            for (var y = Math.Max(0, g.Top); y < Math.Min(h, g.Bottom); y++)
                Array.Fill(mask, true, y * w + Math.Max(0, g.Left), Math.Max(0, Math.Min(w, g.Right) - Math.Max(0, g.Left)));
        }

        double inkBest = double.MaxValue, colourBest = double.MaxValue, placementBest = double.MaxValue, textBest = double.MaxValue;
        int placementBestCount = 0, textBestCount = 0;
        foreach (var reference in references)
        {
            var m = ComparePerceptual(excise, reference, w, h, mask);
            var g = CompareGlyphs(excise, reference, w, h, glyphs);
            inkBest = Math.Min(inkBest, m.InkDifference);
            colourBest = Math.Min(colourBest, m.ColourDifference);
            if (g.Placement < placementBest) { placementBest = g.Placement; placementBestCount = g.PlacementDiffering; }
            if (g.TextColour < textBest) { textBest = g.TextColour; textBestCount = g.ColourDiffering; }
        }

        var ink = new List<double>();
        var colour = new List<double>();
        var placement = new List<double>();
        var text = new List<double>();
        for (var i = 0; i < references.Count; i++)
            for (var j = i + 1; j < references.Count; j++)
            {
                var m = ComparePerceptual(references[i], references[j], w, h, mask);
                var g = CompareGlyphs(references[i], references[j], w, h, glyphs);
                ink.Add(m.InkDifference);
                colour.Add(m.ColourDifference);
                placement.Add(g.Placement);
                text.Add(g.TextColour);
            }

        measures = new FontAwareMeasures(
            inkBest, Median(ink), colourBest, Median(colour),
            placementBest, Median(placement), textBest, Median(text),
            placementBestCount, textBestCount);

        var flags = new List<string>();
        if (inkBest > Math.Max(InkDifferenceFloor, SpreadMultiplier * measures.InkSpread)) flags.Add("INK_DIFF");
        if (colourBest > Math.Max(ColourDifferenceFloor, SpreadMultiplier * measures.ColourSpread)) flags.Add("COLOUR_DIFF");
        if (placementBestCount >= GlyphDefectMinimumCount && placementBest > SpreadMultiplier * measures.PlacementSpread)
            flags.Add("GLYPH_PLACEMENT_DIFF");
        if (textBestCount >= GlyphDefectMinimumCount && textBest > SpreadMultiplier * measures.TextColourSpread)
            flags.Add("TEXT_COLOUR_DIFF");
        return flags.Count == 0 ? "OK" : string.Join('+', flags);
    }

    /// <summary>
    /// Compares the ink inside each glyph cell of two renders: placement (mass and centroid) and
    /// text colour (mean of the inked pixels). Cells with no ink in either render are skipped.
    /// </summary>
    internal static GlyphComparison CompareGlyphs(byte[] a, byte[] b, int w, int h, IReadOnlyList<PixelBox> glyphs)
    {
        int considered = 0, placementDiffering = 0, colourConsidered = 0, colourDiffering = 0;
        foreach (var g in glyphs)
        {
            var ia = CellInk(a, w, h, g);
            var ib = CellInk(b, w, h, g);
            if (ia.Inked < GlyphMinimumInkedPixels && ib.Inked < GlyphMinimumInkedPixels)
                continue;

            considered++;
            double cellW = Math.Max(1, g.Right - g.Left), cellH = Math.Max(1, g.Bottom - g.Top);
            var massRatio = Math.Min(ia.Mass, ib.Mass) / Math.Max(ia.Mass, ib.Mass);
            var moved = Math.Abs(ia.CentroidX - ib.CentroidX) > GlyphCentroidShift * Math.Max(cellW, 0.5 * cellH)
                        || Math.Abs(ia.CentroidY - ib.CentroidY) > GlyphCentroidShift * cellH;
            if (massRatio < GlyphMassRatioFloor || moved)
                placementDiffering++;

            if (ia.Inked >= GlyphMinimumInkedPixels && ib.Inked >= GlyphMinimumInkedPixels)
            {
                colourConsidered++;
                if (HuesDiffer(SrgbToLab(ia.R, ia.G, ia.B), SrgbToLab(ib.R, ib.G, ib.B)))
                    colourDiffering++;
            }
        }

        return new GlyphComparison(considered, placementDiffering, colourConsidered, colourDiffering);
    }

    internal static bool HuesDiffer((double L, double A, double B) x, (double L, double A, double B) y)
    {
        double cx = Math.Sqrt(x.A * x.A + x.B * x.B), cy = Math.Sqrt(y.A * y.A + y.B * y.B);
        if (cx < NeutralChroma || cy < NeutralChroma)
            return Math.Max(cx, cy) >= ChromaticChroma && Math.Min(cx, cy) < NeutralChroma;
        var dh = Math.Abs(Math.Atan2(x.B, x.A) - Math.Atan2(y.B, y.A)) * 180 / Math.PI;
        return Math.Min(dh, 360 - dh) > HueDifferenceDegrees;
    }

    private readonly record struct CellInkSummary(double Mass, double CentroidX, double CentroidY, int Inked, double R, double G, double B);

    private static CellInkSummary CellInk(byte[] px, int w, int h, PixelBox g)
    {
        double mass = 0, sx = 0, sy = 0, r = 0, gr = 0, b = 0;
        var inked = 0;
        for (var y = Math.Max(0, g.Top); y < Math.Min(h, g.Bottom); y++)
            for (var x = Math.Max(0, g.Left); x < Math.Min(w, g.Right); x++)
            {
                var i = (y * w + x) * 4;
                int min = Math.Min(px[i], Math.Min(px[i + 1], px[i + 2]));
                if (min >= MarkedChannelCeilingForGlyphs)
                    continue;
                double dark = 255 - min;
                mass += dark;
                sx += dark * x;
                sy += dark * y;
                if (min < 200)
                {
                    inked++;
                    r += px[i]; gr += px[i + 1]; b += px[i + 2];
                }
            }

        return mass == 0
            ? new CellInkSummary(0, 0, 0, 0, 0, 0, 0)
            : new CellInkSummary(mass, sx / mass, sy / mass, inked,
                inked == 0 ? 0 : r / inked, inked == 0 ? 0 : gr / inked, inked == 0 ? 0 : b / inked);
    }

    private const int MarkedChannelCeilingForGlyphs = 245;

    /// <summary>
    /// The pixel cells of the characters mutool draws, scaled to the comparison bitmap: the advance
    /// across, padded for overhangs (an italic f reaches into its neighbour), and the em around the
    /// baseline up and down. A cell is marked substituted when its font is one this page does not
    /// embed. Null when the structured text does not match the bitmap's shape.
    /// </summary>
    internal static IReadOnlyList<GlyphCell>? GlyphCells(
        MutoolStextPage stext,
        IReadOnlySet<string> substitutedFonts,
        int bitmapWidth,
        int bitmapHeight)
    {
        if (stext.Width <= 0 || stext.Height <= 0)
            return null;
        double sx = bitmapWidth / stext.Width, sy = bitmapHeight / stext.Height;
        if (Math.Abs(sx - sy) > 0.02 * Math.Max(sx, sy))
            return null;

        var boxes = new List<GlyphCell>();
        foreach (var c in stext.Chars)
        {
            if (string.IsNullOrWhiteSpace(c.Text))
                continue;
            // mutool's quad is the advance across but only its own glyph's outline up and down,
            // so another font's taller or wider glyph would spill out of it. The cell spans the
            // whole em around the baseline instead, padded sideways for overhangs.
            var size = c.FontSize > 0 ? c.FontSize : c.Bottom - c.Top;
            double top = c.Top, bottom = c.Bottom, side = 0.15 * size;
            if (c.Baseline is { } baseline)
            {
                top = Math.Min(top, baseline - 0.95 * size);
                bottom = Math.Max(bottom, baseline + 0.3 * size);
            }
            else
            {
                top -= 0.25 * size;
                bottom += 0.25 * size;
                side = 0.25 * size;
            }

            boxes.Add(new GlyphCell(
                new PixelBox(
                    (int)Math.Floor((c.Left - side) * sx),
                    (int)Math.Floor(top * sy),
                    (int)Math.Ceiling((c.Right + side) * sx),
                    (int)Math.Ceiling(bottom * sy)),
                substitutedFonts.Contains(WithoutSubsetPrefix(c.FontName))));
        }

        return boxes;
    }

    /// <summary>
    /// The base font names on a page whose font dictionaries carry no font program, so every
    /// renderer draws them with a substitute: the page's own resources, its form XObjects and its
    /// annotation appearances. A name also used by an embedded font on the page is left out, so
    /// the embedded text is still judged pixel by pixel. Type3 fonts are always "embedded".
    /// </summary>
    internal static IReadOnlySet<string> SubstitutedFontNames(PdfPage page) => SubstitutedFontNames(page, out _);

    /// <summary><see cref="SubstitutedFontNames(PdfPage)"/>, also counting every named font found.</summary>
    internal static IReadOnlySet<string> SubstitutedFontNames(PdfPage page, out int fontCount)
    {
        var notEmbedded = new HashSet<string>(StringComparer.Ordinal);
        var embedded = new HashSet<string>(StringComparer.Ordinal);
        var visited = new HashSet<PdfObject>(ReferenceEqualityComparer.Instance);
        var fontsSeen = 0;
        var doc = page.Document;

        void VisitResources(PdfObject? resourcesObj, int depth)
        {
            if (depth > 16 || resourcesObj == null || doc.Resolve(resourcesObj) is not PdfDictionary resources || !visited.Add(resources))
                return;

            if (doc.Resolve(resources.GetOptional("Font") ?? PdfNull.Instance) is PdfDictionary fonts)
            {
                foreach (var value in fonts.Values)
                {
                    if (doc.Resolve(value) is not PdfDictionary font) continue;
                    fontsSeen++;
                    var name = font.GetNameOrNull("BaseFont");
                    if (name == null) continue;
                    (HasFontProgram(doc, font) ? embedded : notEmbedded).Add(WithoutSubsetPrefix(name));
                    if (font.GetNameOrNull("Subtype") == "Type3")
                        VisitResources(font.GetOptional("Resources"), depth + 1);
                }
            }

            if (doc.Resolve(resources.GetOptional("XObject") ?? PdfNull.Instance) is PdfDictionary xobjects)
            {
                foreach (var value in xobjects.Values)
                {
                    if (doc.Resolve(value) is PdfStream form && form.GetNameOrNull("Subtype") == "Form")
                        VisitResources(form.GetOptional("Resources"), depth + 1);
                }
            }
        }

        VisitResources(page.Resources, 0);

        if (doc.Resolve(page.Dictionary.GetOptional("Annots") ?? PdfNull.Instance) is PdfArray annots)
        {
            foreach (var a in annots)
            {
                if (doc.Resolve(a) is not PdfDictionary annot
                    || doc.Resolve(annot.GetOptional("AP") ?? PdfNull.Instance) is not PdfDictionary ap)
                    continue;
                var normal = doc.Resolve(ap.GetOptional("N") ?? PdfNull.Instance);
                if (normal is PdfStream n)
                    VisitResources(n.GetOptional("Resources"), 1);
                else if (normal is PdfDictionary states)
                {
                    foreach (var s in states.Values)
                    {
                        if (doc.Resolve(s) is PdfStream st)
                            VisitResources(st.GetOptional("Resources"), 1);
                    }
                }
            }
        }

        fontCount = fontsSeen;
        notEmbedded.ExceptWith(embedded);
        return notEmbedded;
    }

    private static bool HasFontProgram(PdfDocument doc, PdfDictionary font)
    {
        if (font.GetNameOrNull("Subtype") == "Type3")
            return true;
        var descriptorOwner = font;
        if (font.GetNameOrNull("Subtype") == "Type0"
            && doc.Resolve(font.GetOptional("DescendantFonts") ?? PdfNull.Instance) is PdfArray { Count: > 0 } descendants
            && doc.Resolve(descendants[0]) is PdfDictionary descendant)
            descriptorOwner = descendant;
        return doc.Resolve(descriptorOwner.GetOptional("FontDescriptor") ?? PdfNull.Instance) is PdfDictionary fd
               && (fd.ContainsKey("FontFile") || fd.ContainsKey("FontFile2") || fd.ContainsKey("FontFile3"));
    }

    private static string WithoutSubsetPrefix(string name)
        => name.Length >= 8 && name[6] == '+' ? name[7..] : name;

    /// <summary>
    /// The glyph cells for one scanned page, or null when they cannot be had (no mutool, an
    /// unreadable page, a shape mismatch). Empty, without calling mutool, when the page has no
    /// fonts at all.
    /// </summary>
    private static IReadOnlyList<GlyphCell>? GlyphCellsFor(
        PdfDocument doc, string pdfPath, int pageNumber, string? userPassword,
        OracleRenderCache? cache, int timeoutMs, SKBitmap? exciseBmp)
    {
        if (exciseBmp == null)
            return null;
        IReadOnlySet<string> substituted;
        int fonts;
        try
        {
            substituted = SubstitutedFontNames(doc.GetPage(pageNumber), out fonts);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return null;
        }

        if (fonts == 0)
            return Array.Empty<GlyphCell>();
        var stext = MutoolStextWithCache(cache, pdfPath, pageNumber, userPassword, timeoutMs);
        return stext == null ? null : GlyphCells(stext, substituted, exciseBmp.Width, exciseBmp.Height);
    }

    /// <summary>
    /// mutool's structured text for a page, cached beside the oracle renders when a cache is in use
    /// (keyed like them: file, size, mtime, page, password).
    /// </summary>
    internal static MutoolStextPage? MutoolStextWithCache(
        OracleRenderCache? cache, string pdfPath, int pageNumber, string? userPassword, int timeoutMs)
    {
        string? cachePath = null;
        if (cache != null)
        {
            var info = new FileInfo(Path.GetFullPath(pdfPath));
            var material = string.Join('\n', "stext-v1", info.FullName,
                info.Length.ToString(System.Globalization.CultureInfo.InvariantCulture),
                info.LastWriteTimeUtc.Ticks.ToString(System.Globalization.CultureInfo.InvariantCulture),
                pageNumber.ToString(System.Globalization.CultureInfo.InvariantCulture),
                string.IsNullOrEmpty(userPassword) ? "<none>" : Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(userPassword))));
            var key = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(material)));
            cachePath = Path.Combine(cache.CacheDirectory, "stext", key[..2], key + ".xml");
            if (File.Exists(cachePath))
                return MutoolTextExtractor.ParseCharBoxes(File.ReadAllText(cachePath));
        }

        var xml = MutoolTextExtractor.ExtractStext(pdfPath, pageNumber, userPassword, timeoutMs);
        if (xml == null)
            return null;
        if (cachePath != null)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(cachePath)!);
                var temp = cachePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
                File.WriteAllText(temp, xml);
                File.Move(temp, cachePath, overwrite: true);
            }
            catch (IOException)
            {
                // A cache write that fails leaves the result correct, only uncached.
            }
        }

        return MutoolTextExtractor.ParseCharBoxes(xml);
    }
}
