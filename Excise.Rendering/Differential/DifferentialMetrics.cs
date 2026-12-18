using System;
using System.IO;
using SkiaSharp;

namespace Excise.Rendering.Differential;

/// <summary>
/// Computes per-pixel diff statistics between two equally-sized bitmaps.
/// Used by <see cref="DifferentialRenderingTests"/> to flag pages where
/// excise's output diverges meaningfully from <c>mutool draw</c>.
/// </summary>
internal sealed record DifferentialReport(
    int Width,
    int Height,
    int PixelCount,
    int DifferingPixels,
    double DifferingPixelFraction,
    double MeanAbsoluteError,
    double MaxAbsoluteError)
{
    public override string ToString() =>
        $"{Width}x{Height} px — diff {DifferingPixelFraction:P2} " +
        $"({DifferingPixels:N0}/{PixelCount:N0}), MAE {MeanAbsoluteError:F1}/255, " +
        $"max-pixel-Δ {MaxAbsoluteError:F0}/255";
}

internal static class DifferentialMetrics
{
    /// <summary>
    /// Per-channel L1 threshold above which a pixel is considered to
    /// differ. Calibrated against the IRS / SCOTUS / CDC smoke corpus:
    /// at 64/255, two visually-identical renderings of the same page
    /// (same fonts, same layout, only sub-pixel AA + hinting drift) sit
    /// well below the suite-level "differing-pixel fraction" gate, while
    /// real disagreements (wrong font, wide spacing, missing glyphs)
    /// produce 30%+ differing pixels and trip the gate cleanly.
    /// </summary>
    private const int PerPixelTolerance = 64;

    /// <summary>
    /// Compare two bitmaps. The bitmaps must have the same dimensions —
    /// callers should normalize via <see cref="ResizeMatch"/> if not.
    /// </summary>
    public static DifferentialReport Compare(SKBitmap a, SKBitmap b)
    {
        if (a.Width != b.Width || a.Height != b.Height)
            throw new ArgumentException(
                $"Dimension mismatch: {a.Width}x{a.Height} vs {b.Width}x{b.Height}. " +
                $"Use ResizeMatch first if intentional.");

        if (TryComparePacked32(a, b, out var fastReport))
            return fastReport;

        int w = a.Width, h = a.Height;
        long pixelCount = (long)w * h;
        long differingPixels = 0;
        long sumL1 = 0;
        int maxL1 = 0;

        // GetPixel is slow per-call but correct across all SKColorTypes.
        // For our test sizes (~1700×2200 ≈ 3.7M pixels) this is ~1s,
        // acceptable for test-suite use.
        for (int y = 0; y < h; y++)
        {
            for (int x = 0; x < w; x++)
            {
                var pa = a.GetPixel(x, y);
                var pb = b.GetPixel(x, y);
                int dR = Math.Abs(pa.Red   - pb.Red);
                int dG = Math.Abs(pa.Green - pb.Green);
                int dB = Math.Abs(pa.Blue  - pb.Blue);
                int l1 = dR + dG + dB;          // 0..765
                int worst = Math.Max(dR, Math.Max(dG, dB)); // 0..255

                sumL1 += l1;
                if (worst > maxL1) maxL1 = worst;
                if (worst > PerPixelTolerance) differingPixels++;
            }
        }

        return new DifferentialReport(
            Width: w,
            Height: h,
            PixelCount: (int)pixelCount,
            DifferingPixels: (int)differingPixels,
            DifferingPixelFraction: (double)differingPixels / pixelCount,
            // sumL1 is over 3 channels per pixel; divide by 3 for mean
            // per-channel L1 in 0..255 units.
            MeanAbsoluteError: (double)sumL1 / (pixelCount * 3.0),
            MaxAbsoluteError: maxL1);
    }

    private static unsafe bool TryComparePacked32(
        SKBitmap a,
        SKBitmap b,
        out DifferentialReport report)
    {
        report = default!;

        // Each bitmap is read in its own layout: an excise render (premultiplied) and a
        // decoded reference PNG (opaque) differ in alpha type, and requiring them to match
        // sent every excise-vs-reference comparison down the per-pixel GetPixel loop.
        if (!TryGetPacked32Layout(a, out var aLayout) || !TryGetPacked32Layout(b, out var bLayout))
            return false;

        var aPixels = a.GetPixels();
        var bPixels = b.GetPixels();
        if (aPixels == IntPtr.Zero || bPixels == IntPtr.Zero)
            return false;

        int w = a.Width, h = a.Height;
        long pixelCount = (long)w * h;
        long differingPixels = 0;
        long sumL1 = 0;
        int maxL1 = 0;
        var aBase = (byte*)aPixels;
        var bBase = (byte*)bPixels;
        var aRowBytes = a.RowBytes;
        var bRowBytes = b.RowBytes;
        int aRed = aLayout.RedOffset, aBlue = aLayout.BlueOffset;
        int bRed = bLayout.RedOffset, bBlue = bLayout.BlueOffset;
        var aAlphaType = aLayout.AlphaType;
        var bAlphaType = bLayout.AlphaType;

        for (int y = 0; y < h; y++)
        {
            var aRow = aBase + y * aRowBytes;
            var bRow = bBase + y * bRowBytes;
            for (int x = 0; x < w; x++)
            {
                var offset = x * 4;
                byte aAlpha = aRow[offset + 3], bAlpha = bRow[offset + 3];
                int aR = UnpremultiplyChannel(aRow[offset + aRed], aAlpha, aAlphaType);
                int aG = UnpremultiplyChannel(aRow[offset + 1], aAlpha, aAlphaType);
                int aB = UnpremultiplyChannel(aRow[offset + aBlue], aAlpha, aAlphaType);
                int bR = UnpremultiplyChannel(bRow[offset + bRed], bAlpha, bAlphaType);
                int bG = UnpremultiplyChannel(bRow[offset + 1], bAlpha, bAlphaType);
                int bB = UnpremultiplyChannel(bRow[offset + bBlue], bAlpha, bAlphaType);
                int dR = Math.Abs(aR - bR);
                int dG = Math.Abs(aG - bG);
                int dB = Math.Abs(aB - bB);
                int l1 = dR + dG + dB;
                int worst = Math.Max(dR, Math.Max(dG, dB));

                sumL1 += l1;
                if (worst > maxL1) maxL1 = worst;
                if (worst > PerPixelTolerance) differingPixels++;
            }
        }

        report = new DifferentialReport(
            Width: w,
            Height: h,
            PixelCount: (int)pixelCount,
            DifferingPixels: (int)differingPixels,
            DifferingPixelFraction: (double)differingPixels / pixelCount,
            MeanAbsoluteError: (double)sumL1 / (pixelCount * 3.0),
            MaxAbsoluteError: maxL1);
        return true;
    }

    /// <summary>Where a packed 32-bit pixel keeps red and blue, and how its colour relates to alpha.</summary>
    internal readonly record struct Packed32Layout(int RedOffset, int BlueOffset, SKAlphaType AlphaType);

    /// <summary>
    /// The layout of <paramref name="bitmap"/> when it is one of the two packed 32-bit
    /// colour types the direct-memory readers handle; false for any other colour or
    /// alpha type, whose callers fall back to <see cref="SKBitmap.GetPixel"/>.
    /// </summary>
    internal static bool TryGetPacked32Layout(SKBitmap bitmap, out Packed32Layout layout)
    {
        layout = default;
        if (bitmap.AlphaType is not (SKAlphaType.Premul or SKAlphaType.Unpremul or SKAlphaType.Opaque))
            return false;
        switch (bitmap.ColorType)
        {
            case SKColorType.Rgba8888:
                layout = new Packed32Layout(0, 2, bitmap.AlphaType);
                return true;
            case SKColorType.Bgra8888:
                layout = new Packed32Layout(2, 0, bitmap.AlphaType);
                return true;
            default:
                return false;
        }
    }

    /// <summary>
    /// A stored colour channel as <see cref="SKBitmap.GetPixel"/> reports it: divided by
    /// alpha (rounded) for a premultiplied bitmap, unchanged otherwise. The exhaustive
    /// test pins this against GetPixel for every (alpha, channel) pair.
    /// </summary>
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
    internal static int UnpremultiplyChannel(byte channel, byte alpha, SKAlphaType alphaType)
    {
        if (alphaType != SKAlphaType.Premul || alpha == 255)
            return channel;
        if (alpha == 0)
            return 0;

        // Skia's SkUnPreMultiply: a 8.24 fixed-point reciprocal per alpha, rounded, then
        // applied with rounding. Plain integer division differs from it by one on most
        // semi-transparent values.
        return (int)((UnpremultiplyScale[alpha] * channel + (1u << 23)) >> 24);
    }

    private static readonly uint[] UnpremultiplyScale = BuildUnpremultiplyScale();

    private static uint[] BuildUnpremultiplyScale()
    {
        var table = new uint[256];
        for (uint alpha = 1; alpha < 256; alpha++)
            table[alpha] = ((255u << 24) + (alpha >> 1)) / alpha;
        return table;
    }

    /// <summary>
    /// Pixel (<paramref name="x"/>, <paramref name="y"/>) of a packed 32-bit bitmap's
    /// pixel memory, read the way <see cref="SKBitmap.GetPixel"/> reports it.
    /// </summary>
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
    internal static SKColor ReadPacked32Pixel(ReadOnlySpan<byte> pixels, int rowBytes, int x, int y, Packed32Layout layout)
    {
        var offset = y * rowBytes + x * 4;
        var alpha = pixels[offset + 3];
        return new SKColor(
            (byte)UnpremultiplyChannel(pixels[offset + layout.RedOffset], alpha, layout.AlphaType),
            (byte)UnpremultiplyChannel(pixels[offset + 1], alpha, layout.AlphaType),
            (byte)UnpremultiplyChannel(pixels[offset + layout.BlueOffset], alpha, layout.AlphaType),
            alpha);
    }

    /// <summary>
    /// Resize <paramref name="src"/> to (<paramref name="targetW"/>, <paramref name="targetH"/>)
    /// using a high-quality scaler. Used when the two renderers produce
    /// slightly different bitmap sizes due to rounding (mutool floors,
    /// excise rounds-to-nearest, etc.).
    /// </summary>
    public static SKBitmap ResizeMatch(SKBitmap src, int targetW, int targetH)
    {
        if (src.Width == targetW && src.Height == targetH)
            return src.Copy();
        // SkiaSharp 3 retired SKFilterQuality; Mitchell cubic is the closest
        // analog to the old "High" filter for arbitrary up/downscales.
        var sampling = new SKSamplingOptions(SKCubicResampler.Mitchell);
        return src.Resize(new SKImageInfo(targetW, targetH), sampling)
            ?? throw new InvalidOperationException("Resize failed");
    }

    /// <summary>
    /// Save a side-by-side diff PNG to <paramref name="path"/>: left = excise,
    /// middle = mutool, right = pixel-difference highlighted in red. Useful
    /// when a test fails so the dev can eyeball what diverged.
    /// </summary>
    public static void SaveTriptych(string path, SKBitmap excise, SKBitmap mutool, SKBitmap? diff = null)
    {
        diff ??= BuildDiffOverlay(excise, mutool);
        int w = excise.Width;
        int h = excise.Height;
        int gap = 8;

        using var combined = new SKBitmap(w * 3 + gap * 2, h);
        using var canvas = new SKCanvas(combined);
        canvas.Clear(SKColors.White);
        canvas.DrawBitmap(excise,   0, 0);
        canvas.DrawBitmap(mutool, w + gap, 0);
        canvas.DrawBitmap(diff,   2 * (w + gap), 0);
        canvas.Flush();

        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var img  = SKImage.FromBitmap(combined);
        using var data = img.Encode(SKEncodedImageFormat.Png, 90);
        using var fs   = File.OpenWrite(path);
        data.SaveTo(fs);
    }

    /// <summary>
    /// Build a diff bitmap: grey background + red pixels where the two
    /// inputs differ. Cheap to compute; not statistically meaningful.
    /// </summary>
    public static SKBitmap BuildDiffOverlay(SKBitmap a, SKBitmap b)
    {
        if (a.Width != b.Width || a.Height != b.Height)
            throw new ArgumentException("Dimension mismatch");

        var diff = new SKBitmap(a.Width, a.Height);
        for (int y = 0; y < a.Height; y++)
        {
            for (int x = 0; x < a.Width; x++)
            {
                var pa = a.GetPixel(x, y);
                var pb = b.GetPixel(x, y);
                int worst = Math.Max(Math.Max(
                    Math.Abs(pa.Red - pb.Red),
                    Math.Abs(pa.Green - pb.Green)),
                    Math.Abs(pa.Blue - pb.Blue));
                if (worst > PerPixelTolerance)
                    diff.SetPixel(x, y, new SKColor(255, 32, 32));
                else
                    diff.SetPixel(x, y, new SKColor(240, 240, 240));
            }
        }
        return diff;
    }
}
