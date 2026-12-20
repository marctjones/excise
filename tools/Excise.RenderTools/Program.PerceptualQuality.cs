using SkiaSharp;

namespace Excise.RenderTools;

/// <summary>
/// Perceptual page comparison (#2189): what an office reader would notice, judged against how much
/// the reference renderers disagree among themselves.
///
/// The page-wide rule (<c>--max-diff-fraction</c> 0.10 of all pixels, 64/255 per channel) cannot see
/// a page whose ink is drawn in the wrong colour or the wrong place: text covers well under 10% of
/// a page, and a 64-level shift is a visible colour change. Two measures replace it here:
/// <list type="bullet">
/// <item><b>Ink difference</b>: pixels that differ by more than 64/255 in some channel, as a share
/// of the pixels inked in either render. Catches wrong shapes, spacing and missing ink.</item>
/// <item><b>Colour difference</b>: 8x8 blocks marked in either render whose mean colours differ by
/// more than <see cref="BlockDeltaEThreshold"/> (CIE76 in Lab), as a share of marked blocks.
/// Catches tints and casts a per-channel tolerance lets through.</item>
/// </list>
/// Each is computed for excise against every reference (best = the closest reference) and for every
/// pair of references (spread = the median pair). A page is flagged only where excise's best value
/// exceeds both a fixed floor and <see cref="SpreadMultiplier"/> times the spread, so a page the
/// references themselves cannot agree on is not counted against excise. The raw values are kept on
/// the entry so the floors can be re-chosen without rescanning.
/// </summary>
partial class Program
{
    internal const int PerceptualPixelTolerance = 64;
    internal const int PerceptualBlockSize = 8;
    internal const double BlockDeltaEThreshold = 10.0;
    internal const double InkDifferenceFloor = 0.10;
    internal const double ColourDifferenceFloor = 0.02;
    internal const double SpreadMultiplier = 2.0;

    // A block counts as marked when at least a quarter of its pixels are not near-white in either
    // render, so anti-aliased glyph edges alone do not make a block.
    private const int MarkedChannelCeiling = 245;
    private const double MarkedBlockShare = 0.25;

    internal readonly record struct PerceptualMetrics(double InkDifference, double ColourDifference, long InkedPixels, int MarkedBlocks);

    internal static void ApplyPerceptualMetrics(
        CorpusScanEntry entry,
        SKBitmap? exciseBmp,
        IReadOnlyList<(string Name, SKBitmap? Bitmap)> oracles)
    {
        if (exciseBmp == null || exciseBmp.Width <= 0 || exciseBmp.Height <= 0)
            return;

        var references = oracles
            .Where(o => o.Bitmap != null && HasComparableGeometry(exciseBmp, o.Bitmap!))
            .Select(o => (o.Name, Pixels: NormalizeOnWhite(o.Bitmap!, exciseBmp.Width, exciseBmp.Height)))
            .ToArray();
        entry.perceptualReferences = references.Length;
        if (references.Length == 0)
        {
            entry.perceptualStatus = "NO_VERDICT";
            return;
        }

        int w = exciseBmp.Width, h = exciseBmp.Height;
        var excise = NormalizeOnWhite(exciseBmp, w, h);

        string? bestInkName = null, bestColourName = null;
        double bestInk = double.MaxValue, bestColour = double.MaxValue;
        var anyMarked = false;
        foreach (var (name, pixels) in references)
        {
            var m = ComparePerceptual(excise, pixels, w, h);
            anyMarked |= m.InkedPixels > 0 || m.MarkedBlocks > 0;
            if (m.InkDifference < bestInk) { bestInk = m.InkDifference; bestInkName = name; }
            if (m.ColourDifference < bestColour) { bestColour = m.ColourDifference; bestColourName = name; }
        }
        entry.inkDifferenceBest = bestInk;
        entry.colourDifferenceBest = bestColour;
        entry.inkDifferenceBestOracle = bestInkName;
        entry.colourDifferenceBestOracle = bestColourName;

        if (references.Length >= 2)
        {
            var inkPairs = new List<double>();
            var colourPairs = new List<double>();
            for (var i = 0; i < references.Length; i++)
                for (var j = i + 1; j < references.Length; j++)
                {
                    var m = ComparePerceptual(references[i].Pixels, references[j].Pixels, w, h);
                    inkPairs.Add(m.InkDifference);
                    colourPairs.Add(m.ColourDifference);
                }
            entry.inkDifferenceReferenceSpread = Median(inkPairs);
            entry.colourDifferenceReferenceSpread = Median(colourPairs);
        }

        entry.perceptualStatus = !anyMarked
            ? "BLANK"
            : references.Length < 2
                ? "NO_VERDICT"
                : PerceptualVerdict(bestInk, entry.inkDifferenceReferenceSpread!.Value,
                    bestColour, entry.colourDifferenceReferenceSpread!.Value);
    }

    internal static string PerceptualVerdict(double ink, double inkSpread, double colour, double colourSpread)
    {
        var inkFlag = ink > Math.Max(InkDifferenceFloor, SpreadMultiplier * inkSpread);
        var colourFlag = colour > Math.Max(ColourDifferenceFloor, SpreadMultiplier * colourSpread);
        return (inkFlag, colourFlag) switch
        {
            (true, true) => "INK_AND_COLOUR_DIFF",
            (true, false) => "INK_DIFF",
            (false, true) => "COLOUR_DIFF",
            _ => "OK",
        };
    }

    /// <summary>
    /// Compare two same-size RGBA buffers already composited on white. Pixels under
    /// <paramref name="mask"/> are left out of the ink measure, and blocks containing any masked
    /// pixel out of the colour measure (#2189 phase 2: substitute-font text is judged separately).
    /// </summary>
    internal static PerceptualMetrics ComparePerceptual(byte[] a, byte[] b, int w, int h, bool[]? mask = null)
    {
        long inked = 0, inkDiffering = 0;
        int blocksX = (w + PerceptualBlockSize - 1) / PerceptualBlockSize;
        int blocksY = (h + PerceptualBlockSize - 1) / PerceptualBlockSize;
        var sumA = new long[blocksX * blocksY * 3];
        var sumB = new long[blocksX * blocksY * 3];
        var marked = new int[blocksX * blocksY];
        var count = new int[blocksX * blocksY];
        var maskedBlock = mask == null ? null : new bool[blocksX * blocksY];

        for (int y = 0; y < h; y++)
        {
            int rowBlock = (y / PerceptualBlockSize) * blocksX;
            int row = y * w * 4;
            for (int x = 0; x < w; x++)
            {
                int i = row + x * 4;
                if (mask != null && mask[y * w + x])
                {
                    maskedBlock![rowBlock + x / PerceptualBlockSize] = true;
                    continue;
                }
                int ra = a[i], ga = a[i + 1], ba = a[i + 2];
                int rb = b[i], gb = b[i + 1], bb = b[i + 2];

                bool inkA = ra < 200 || ga < 200 || ba < 200;
                bool inkB = rb < 200 || gb < 200 || bb < 200;
                if (inkA || inkB)
                {
                    inked++;
                    int worst = Math.Max(Math.Abs(ra - rb), Math.Max(Math.Abs(ga - gb), Math.Abs(ba - bb)));
                    if (worst > PerceptualPixelTolerance) inkDiffering++;
                }

                int blk = rowBlock + x / PerceptualBlockSize;
                count[blk]++;
                if (Math.Min(ra, Math.Min(ga, ba)) < MarkedChannelCeiling
                    || Math.Min(rb, Math.Min(gb, bb)) < MarkedChannelCeiling)
                    marked[blk]++;
                sumA[blk * 3] += ra; sumA[blk * 3 + 1] += ga; sumA[blk * 3 + 2] += ba;
                sumB[blk * 3] += rb; sumB[blk * 3 + 1] += gb; sumB[blk * 3 + 2] += bb;
            }
        }

        int markedBlocks = 0, colourDiffering = 0;
        for (int k = 0; k < count.Length; k++)
        {
            if (count[k] == 0 || marked[k] < MarkedBlockShare * count[k] || (maskedBlock != null && maskedBlock[k]))
                continue;
            markedBlocks++;
            double n = count[k];
            var labA = SrgbToLab(sumA[k * 3] / n, sumA[k * 3 + 1] / n, sumA[k * 3 + 2] / n);
            var labB = SrgbToLab(sumB[k * 3] / n, sumB[k * 3 + 1] / n, sumB[k * 3 + 2] / n);
            double dL = labA.L - labB.L, da = labA.A - labB.A, db = labA.B - labB.B;
            if (Math.Sqrt(dL * dL + da * da + db * db) > BlockDeltaEThreshold)
                colourDiffering++;
        }

        return new PerceptualMetrics(
            inked == 0 ? 0 : inkDiffering / (double)inked,
            markedBlocks == 0 ? 0 : colourDiffering / (double)markedBlocks,
            inked,
            markedBlocks);
    }

    /// <summary>
    /// The bitmap drawn onto an opaque white RGBA canvas of the given size: one pixel format for
    /// every renderer, transparency composited the way a viewer shows it, and the size matched.
    /// </summary>
    internal static byte[] NormalizeOnWhite(SKBitmap source, int width, int height)
    {
        var info = new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Premul);
        using var target = new SKBitmap(info);
        using (var canvas = new SKCanvas(target))
        {
            canvas.Clear(SKColors.White);
            using var image = SKImage.FromBitmap(source);
            canvas.DrawImage(image, new SKRect(0, 0, width, height),
                new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.None));
        }
        return target.GetPixelSpan().ToArray();
    }

    internal static (double L, double A, double B) SrgbToLab(double r, double g, double b)
    {
        static double Linear(double c)
        {
            c /= 255.0;
            return c <= 0.04045 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);
        }
        double rl = Linear(r), gl = Linear(g), bl = Linear(b);
        // sRGB D65 to XYZ, normalised by the D65 white point.
        double x = (0.4124564 * rl + 0.3575761 * gl + 0.1804375 * bl) / 0.95047;
        double y = 0.2126729 * rl + 0.7151522 * gl + 0.0721750 * bl;
        double z = (0.0193339 * rl + 0.1191920 * gl + 0.9503041 * bl) / 1.08883;
        static double F(double t) => t > 216.0 / 24389.0 ? Math.Cbrt(t) : (24389.0 / 27.0 * t + 16.0) / 116.0;
        double fx = F(x), fy = F(y), fz = F(z);
        return (116.0 * fy - 16.0, 500.0 * (fx - fy), 200.0 * (fy - fz));
    }

    private static double Median(List<double> values)
    {
        values.Sort();
        int n = values.Count;
        return n % 2 == 1 ? values[n / 2] : (values[n / 2 - 1] + values[n / 2]) / 2.0;
    }
}
