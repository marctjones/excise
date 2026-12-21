using System;
using System.IO;
using System.Linq;
using System.Text;
using AwesomeAssertions;
using Excise.Core.Document;
using Excise.Core.Primitives;
using Excise.ReferenceTools;
using Excise.Rendering.Shadings;
using SkiaSharp;
using Xunit;

namespace Excise.Rendering.Tests.Renderer;

/// <summary>
/// #2358: a function-based shading (ShadingType 1) is sampled on a grid over
/// its /Domain in shading space and drawn with bilinear filtering, as MuPDF
/// does, instead of evaluating the function once per device pixel. The viewer
/// keeps the grid with its shading dictionary between renders.
/// </summary>
public class FunctionShadingGridTests
{
    private const double PageHeight = 792;
    private const int ShadingObjectNumber = 6;

    // Domain [0 1]² mapped onto a 400 x 300 pt rectangle at (100, 200).
    private const double OriginX = 100, OriginY = 200, ScaleX = 400, ScaleY = 300;

    [Theory]
    [Trait("Kind", "Unit")]
    [InlineData(double.NaN, 2)]
    [InlineData(-5, 2)]
    [InlineData(0, 2)]
    [InlineData(2, 2)]
    [InlineData(2.5, 4)]
    [InlineData(100, 128)]
    [InlineData(128, 128)]
    [InlineData(129, 256)]
    [InlineData(256, 256)]
    [InlineData(100_000, 256)]
    public void GridSegments_AreThePowerOfTwoAtOrAboveTheDeviceSpan_CappedAtMuPdfs(double devicePixels, int expected)
    {
        RenderContext.FunctionShadingGridSegments(devicePixels).Should().Be(expected);
    }

    [Theory]
    [Trait("Kind", "Unit")]
    [InlineData(72)]
    [InlineData(150)]
    [InlineData(300)]
    public void NonlinearFunction_MatchesTheSpecValueAtEveryProbe(int dpi)
    {
        // Two sine periods across x: linear interpolation between grid points
        // must stay within rounding of the function itself.
        using var doc = PdfDocument.Open(CreatePdf(colorSpace: "/DeviceRGB"));
        using var bitmap = new SkiaRenderer().RenderPage(doc.GetPage(1), Options(dpi, keepSamples: false));

        for (var u = 0.05; u < 1; u += 0.1)
        {
            for (var v = 0.05; v < 1; v += 0.15)
            {
                var actual = PixelAt(bitmap, dpi, u, v);
                var expected = Expected(u, v);
                for (var c = 0; c < 3; c++)
                {
                    Math.Abs(actual[c] - expected[c]).Should().BeLessThanOrEqualTo(3,
                        $"channel {c} at domain ({u:F2}, {v:F2}) at {dpi} dpi "
                        + $"(expected {expected[0]},{expected[1]},{expected[2]}; got {actual[0]},{actual[1]},{actual[2]})");
                }
            }
        }
    }

    [Fact]
    [Trait("Kind", "Unit")]
    public void OutsideTheDomain_NothingIsPainted()
    {
        using var doc = PdfDocument.Open(CreatePdf(colorSpace: "/DeviceRGB"));
        using var bitmap = new SkiaRenderer().RenderPage(doc.GetPage(1), Options(72, keepSamples: false));

        foreach (var (u, v) in new[] { (-0.05, 0.5), (1.05, 0.5), (0.5, -0.05), (0.5, 1.05) })
            PixelAt(bitmap, 72, u, v).Should().Equal(new[] { 255, 255, 255 }, $"({u}, {v}) is outside /Domain");
    }

    [Fact]
    [Trait("Kind", "Unit")]
    public void FillAlpha_StillAppliesToTheGrid()
    {
        using var doc = PdfDocument.Open(CreatePdf(colorSpace: "/DeviceRGB", fillAlpha: 0.5));
        using var bitmap = new SkiaRenderer().RenderPage(doc.GetPage(1), Options(72, keepSamples: false));

        var actual = PixelAt(bitmap, 72, 0.25, 0.5);
        var opaque = Expected(0.25, 0.5);
        for (var c = 0; c < 3; c++)
            Math.Abs(actual[c] - ((opaque[c] + 255) / 2.0)).Should().BeLessThanOrEqualTo(3, $"channel {c} is half over white");
    }

    [Theory]
    [Trait("Kind", "Unit")]
    [InlineData("/DeviceRGB")]
    [InlineData("/CS0")]
    public void KeptGrid_DrawsTheSameBytesAsAFreshOne_AtEveryZoom(string colorSpace)
    {
        var pdf = CreatePdf(colorSpace);
        var dpis = new[] { 12, 24, 150, 12 };
        var reference = dpis.Select(dpi => Render(pdf, dpi, keepSamples: false)).ToArray();

        using var doc = PdfDocument.Open(pdf);
        var shading = (PdfDictionary)doc.GetObject(ShadingObjectNumber);
        var renderer = new SkiaRenderer();
        for (var i = 0; i < dpis.Length; i++)
        {
            using var bitmap = renderer.RenderPage(doc.GetPage(1), Options(dpis[i], keepSamples: true));
            bitmap.GetPixelSpan().ToArray().SequenceEqual(reference[i]).Should().BeTrue(
                $"a kept grid must draw the bytes a freshly sampled one draws at {dpis[i]} dpi");
        }

        FunctionShadingRasterCache.EntryCount(shading).Should().Be(3, "a render that keeps samples keeps one grid per size it drew");
    }

    [Fact]
    [Trait("Kind", "Unit")]
    public void ReleasingRender_KeepsNothing()
    {
        using var doc = PdfDocument.Open(CreatePdf("/DeviceRGB"));
        using (new SkiaRenderer().RenderPage(doc.GetPage(1), Options(96, keepSamples: false))) { }

        FunctionShadingRasterCache.EntryCount((PdfDictionary)doc.GetObject(ShadingObjectNumber)).Should().Be(
            0, "CLI, thumbnail and print renders release samples and keep nothing");
    }

    [Fact]
    [Trait("Kind", "Unit")]
    public void ReplacedDomain_SamplesAgain()
    {
        var expected = Render(CreatePdf("/DeviceRGB", domainMaxY: 0.5), 96, keepSamples: false);

        using var doc = PdfDocument.Open(CreatePdf("/DeviceRGB"));
        var shading = (PdfDictionary)doc.GetObject(ShadingObjectNumber);
        var renderer = new SkiaRenderer();
        byte[] before;
        using (var first = renderer.RenderPage(doc.GetPage(1), Options(96, keepSamples: true)))
            before = first.GetPixelSpan().ToArray();

        shading.Set("Domain", new PdfArray(new PdfInteger(0), new PdfInteger(1), new PdfInteger(0), new PdfReal(0.5)));
        using var after = renderer.RenderPage(doc.GetPage(1), Options(96, keepSamples: true));

        before.SequenceEqual(expected).Should().BeFalse("the edited domain must look different, or this proves nothing");
        after.GetPixelSpan().ToArray().SequenceEqual(expected).Should().BeTrue(
            "a shading whose entries were replaced must not draw the old grid");
    }

    [Fact]
    [Trait("Kind", "Unit")]
    public void KeptGrids_StayWithinTheBudget_OldestOut()
    {
        const int side = 257;
        var perGrid = (long)side * side * 4;
        var count = (int)(FunctionShadingRasterCache.BudgetBytes / perGrid) + 4;
        var shadings = Enumerable.Range(0, count).Select(_ => new PdfDictionary()).ToArray();
        var key = Key(columns: 256, rows: 256);

        foreach (var shading in shadings)
            FunctionShadingRasterCache.Store(shading, key, new MeshShadingRaster(new byte[perGrid], side, side, 0, 0, 1, 1));

        FunctionShadingRasterCache.ChargedBytes.Should().BeLessThanOrEqualTo(FunctionShadingRasterCache.BudgetBytes);
        FunctionShadingRasterCache.TryGet(shadings[0], key).Should().BeNull(
            "the least recently used grid goes first once the budget is full");
        FunctionShadingRasterCache.TryGet(shadings[^1], key).Should().NotBeNull();
        GC.KeepAlive(shadings);
    }

    [Fact]
    [Trait("Kind", "Unit")]
    public void OneGridPerSize_AStaleSameSizeGridIsReplaced()
    {
        var shading = new PdfDictionary();
        var source = new PdfDictionary();
        var small = Key(columns: 4, rows: 4) with { ColorSpaceSource = source };
        var large = Key(columns: 8, rows: 8) with { ColorSpaceSource = source };
        var smallGrid = Grid(5);
        var largeGrid = Grid(9);

        FunctionShadingRasterCache.Store(shading, small, smallGrid);
        FunctionShadingRasterCache.Store(shading, large, largeGrid);
        FunctionShadingRasterCache.TryGet(shading, small).Should().BeSameAs(smallGrid, "two zooms keep two sizes");
        FunctionShadingRasterCache.TryGet(shading, large).Should().BeSameAs(largeGrid);
        FunctionShadingRasterCache.TryGet(shading, small with { ColorSpaceSource = new PdfDictionary() }).Should().BeNull(
            "a NAME colour space resolved through another resource object can recolour the shading");
        FunctionShadingRasterCache.TryGet(shading, small with { ColorSpaceSource = null }).Should().BeNull();
        FunctionShadingRasterCache.TryGet(shading, small with { Function = new PdfDictionary() }).Should().BeNull();

        var edited = small with { XMax = 2 };
        var editedGrid = Grid(5);
        FunctionShadingRasterCache.Store(shading, edited, editedGrid);
        FunctionShadingRasterCache.TryGet(shading, small).Should().BeNull("the edited shading's grid replaced the stale one");
        FunctionShadingRasterCache.TryGet(shading, edited).Should().BeSameAs(editedGrid);
        FunctionShadingRasterCache.EntryCount(shading).Should().Be(2);
    }

    [Fact]
    [Trait("Kind", "Oracle")]
    public void NonlinearFunction_MatchesMutool()
    {
        Excise.TestSupport.OracleTools.Require(MutoolReferenceRenderer.IsAvailable, "mutool not on PATH — install mupdf-tools");
        const int dpi = 150;
        var path = Path.Combine(Path.GetTempPath(), $"excise-2358-type1-{Guid.NewGuid():N}.pdf");
        try
        {
            var bytes = CreatePdf("/DeviceRGB");
            File.WriteAllBytes(path, bytes);
            using var reference = MutoolReferenceRenderer.RenderPage(path, 1, dpi);
            reference.Should().NotBeNull("mutool must render the fixture");
            using var doc = PdfDocument.Open(bytes);
            using var bitmap = new SkiaRenderer().RenderPage(doc.GetPage(1), Options(dpi, keepSamples: false));

            double total = 0;
            var count = 0;
            for (var u = 0.01; u < 1; u += 0.02)
            {
                for (var v = 0.01; v < 1; v += 0.05)
                {
                    var actual = PixelAt(bitmap, dpi, u, v);
                    var expected = PixelAt(reference!, dpi, u, v);
                    for (var c = 0; c < 3; c++)
                    {
                        var difference = Math.Abs(actual[c] - expected[c]);
                        difference.Should().BeLessThanOrEqualTo(6, $"channel {c} at ({u:F2}, {v:F2}) must match mutool");
                        total += difference;
                        count++;
                    }
                }
            }

            (total / count).Should().BeLessThan(1.5, "the shading must match mutool within antialiasing noise");
        }
        finally
        {
            File.Delete(path);
        }
    }

    private static FunctionShadingRasterCache.Key Key(int columns, int rows)
        => new(null, null, null, 0, 1, 0, 1, columns, rows);

    private static MeshShadingRaster Grid(int side) => new(new byte[side * side * 4], side, side, 0, 0, 1, 1);

    private static RenderOptions Options(int dpi, bool keepSamples) => new()
    {
        Dpi = dpi,
        BackgroundColor = SKColors.White,
        ReleaseDecodedImageSamples = !keepSamples,
    };

    private static byte[] Render(byte[] pdf, int dpi, bool keepSamples)
    {
        using var doc = PdfDocument.Open(pdf);
        using var bitmap = new SkiaRenderer().RenderPage(doc.GetPage(1), Options(dpi, keepSamples));
        return bitmap.GetPixelSpan().ToArray();
    }

    private static int[] PixelAt(SKBitmap bitmap, int dpi, double u, double v)
    {
        var x = (int)((OriginX + (ScaleX * u)) * dpi / 72.0);
        var screenY = (int)((PageHeight - (OriginY + (ScaleY * v))) * dpi / 72.0);
        var p = bitmap.GetPixel(x, screenY);
        return new int[] { p.Red, p.Green, p.Blue };
    }

    // The fixture's Type 4 function: r = x, g = 0.5 + 0.5 sin(720 x), b = y².
    private static int[] Expected(double u, double v) => new[]
    {
        (int)Math.Round(u * 255),
        (int)Math.Round((0.5 + (0.5 * Math.Sin(720 * u * Math.PI / 180))) * 255),
        (int)Math.Round(v * v * 255),
    };

    private static byte[] CreatePdf(string colorSpace, double fillAlpha = 1, double domainMaxY = 1)
    {
        const string program = "{ 1 index 720 mul sin 0.5 mul 0.5 add exch dup mul }";
        var gs = fillAlpha < 1 ? "/GS0 gs\n" : string.Empty;
        var content = $"q\n0 0 612 792 re W n\n{gs}{ScaleX} 0 0 {ScaleY} {OriginX} {OriginY} cm\n/Sh0 sh\nQ\n";
        var domainY = domainMaxY.ToString(System.Globalization.CultureInfo.InvariantCulture);
        var alpha = fillAlpha.ToString(System.Globalization.CultureInfo.InvariantCulture);

        var objects = new[]
        {
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Contents 4 0 R "
                + $"/Resources << /Shading << /Sh0 6 0 R >> /ColorSpace << /CS0 /DeviceRGB >> /ExtGState << /GS0 << /ca {alpha} >> >> >> >>",
            $"<< /Length {content.Length} >>\nstream\n{content}endstream",
            $"<< /FunctionType 4 /Domain [0 1 0 1] /Range [0 1 0 1 0 1] /Length {program.Length} >>\nstream\n{program}\nendstream",
            $"<< /ShadingType 1 /ColorSpace {colorSpace} /Domain [0 1 0 {domainY}] /Function 5 0 R >>",
        };

        var sb = new StringBuilder("%PDF-1.4\n");
        var offsets = new int[objects.Length];
        for (var i = 0; i < objects.Length; i++)
        {
            offsets[i] = sb.Length;
            sb.Append($"{i + 1} 0 obj\n{objects[i]}\nendobj\n");
        }

        var xref = sb.Length;
        sb.Append($"xref\n0 {objects.Length + 1}\n0000000000 65535 f \n");
        foreach (var offset in offsets)
            sb.Append($"{offset:D10} 00000 n \n");
        sb.Append($"trailer\n<< /Root 1 0 R /Size {objects.Length + 1} >>\nstartxref\n{xref}\n%%EOF\n");
        return Encoding.ASCII.GetBytes(sb.ToString());
    }
}
