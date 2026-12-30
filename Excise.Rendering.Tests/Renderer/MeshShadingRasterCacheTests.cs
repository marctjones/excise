using System;
using System.Linq;
using AwesomeAssertions;
using Excise.Core.Document;
using Excise.Objects.Primitives;
using Excise.Rendering.Shadings;
using Excise.Rendering.Tests.Differential;
using SkiaSharp;
using Xunit;

namespace Excise.Rendering.Tests.Renderer;

/// <summary>
/// #2358: the viewer keeps a mesh shading's raster with its stream between
/// renders. The raster never depended on the zoom, so a render that reads the
/// kept raster must write the same bytes as one that rasterizes the mesh again.
/// The reference renders here release samples, which neither reads nor fills
/// the cache.
/// </summary>
[Trait("Kind", "Unit")]
public class MeshShadingRasterCacheTests
{
    private const int ShadingObjectNumber = 6;

    public static TheoryData<int> MeshTypes => new() { 5, 7 };

    [Theory]
    [MemberData(nameof(MeshTypes))]
    public void KeptRaster_DrawsTheSameBytesAsARasterizedOne_AtEveryZoom(int shadingType)
    {
        var pdf = CreateMeshPatternPdf(shadingType);
        var dpis = new[] { 72, 150, 241 };
        var reference = dpis.Select(dpi => Render(pdf, dpi, keepSamples: false)).ToArray();

        using var doc = PdfDocument.Open(pdf);
        var stream = (PdfStream)doc.GetObject(ShadingObjectNumber);
        var key = new MeshShadingRasterCache.Key(shadingType, null);
        var renderer = new SkiaRenderer();

        using (renderer.RenderPage(doc.GetPage(1), Options(dpis[0], keepSamples: true))) { }
        var kept = MeshShadingRasterCache.TryGet(stream, stream.DecodedData, key);
        kept.Should().NotBeNull("a render that keeps samples keeps the mesh raster");

        for (var i = 0; i < dpis.Length; i++)
        {
            using var bitmap = renderer.RenderPage(doc.GetPage(1), Options(dpis[i], keepSamples: true));
            MeshShadingRasterCache.TryGet(stream, stream.DecodedData, key).Should().BeSameAs(
                kept, "every later render reads the raster the first one kept");
            bitmap.GetPixelSpan().ToArray().SequenceEqual(reference[i]).Should().BeTrue(
                $"the kept raster must draw the bytes a fresh rasterization draws at {dpis[i]} dpi");
        }
    }

    [Fact]
    public void ReleasingRender_NeitherKeepsNorReads()
    {
        var pdf = CreateMeshPatternPdf(7);
        using var doc = PdfDocument.Open(pdf);
        var stream = (PdfStream)doc.GetObject(ShadingObjectNumber);

        using (new SkiaRenderer().RenderPage(doc.GetPage(1), Options(96, keepSamples: false))) { }

        MeshShadingRasterCache.TryGet(stream, stream.DecodedData, new MeshShadingRasterCache.Key(7, null))
            .Should().BeNull("CLI, thumbnail and print renders release samples and keep nothing");
    }

    [Fact]
    public void ReplacedStreamBytes_RasterizeAgain()
    {
        var original = CreateMeshPatternPdf(5);
        var recoloured = MeshShadingPdfFixtures.BuildType5MeshBytes();
        for (var vertex = 0; vertex < 4; vertex++)
            (recoloured[(vertex * 5) + 2], recoloured[(vertex * 5) + 4]) = (recoloured[(vertex * 5) + 4], recoloured[(vertex * 5) + 2]);
        var expected = Render(
            MeshShadingPdfFixtures.CreateShadingPatternFillPdf(MeshShadingPdfFixtures.Type5ShadingDictExtra, recoloured),
            96,
            keepSamples: false);

        using var doc = PdfDocument.Open(original);
        var stream = (PdfStream)doc.GetObject(ShadingObjectNumber);
        var renderer = new SkiaRenderer();
        byte[] before;
        using (var first = renderer.RenderPage(doc.GetPage(1), Options(96, keepSamples: true)))
            before = first.GetPixelSpan().ToArray();

        stream.DecodedData = recoloured;
        using var after = renderer.RenderPage(doc.GetPage(1), Options(96, keepSamples: true));

        before.SequenceEqual(expected).Should().BeFalse("the recoloured mesh must look different, or this proves nothing");
        after.GetPixelSpan().ToArray().SequenceEqual(expected).Should().BeTrue(
            "a stream whose bytes were replaced (a redaction, an edit) must not draw the old raster");
    }

    [Fact]
    public void KeptRasters_StayWithinTheBudget_OldestOut()
    {
        const int side = 1024;
        var perRaster = (long)side * side * 4;
        var count = (int)(MeshShadingRasterCache.BudgetBytes / perRaster) + 4;
        var streams = Enumerable.Range(0, count).Select(_ => new PdfStream(new byte[] { 1 })).ToArray();
        var key = new MeshShadingRasterCache.Key(4, null);

        foreach (var stream in streams)
        {
            var raster = new MeshShadingRaster(new byte[perRaster], side, side, 0, 0, 1, 1);
            MeshShadingRasterCache.Store(stream, stream.DecodedData, key, raster);
        }

        MeshShadingRasterCache.ChargedBytes.Should().BeLessThanOrEqualTo(MeshShadingRasterCache.BudgetBytes);
        MeshShadingRasterCache.TryGet(streams[0], streams[0].DecodedData, key).Should().BeNull(
            "the least recently used raster goes first once the budget is full");
        MeshShadingRasterCache.TryGet(streams[^1], streams[^1].DecodedData, key).Should().NotBeNull();
        GC.KeepAlive(streams);
    }

    private static byte[] CreateMeshPatternPdf(int shadingType) => shadingType switch
    {
        5 => MeshShadingPdfFixtures.CreateShadingPatternFillPdf(
            MeshShadingPdfFixtures.Type5ShadingDictExtra, MeshShadingPdfFixtures.BuildType5MeshBytes()),
        7 => MeshShadingPdfFixtures.CreateShadingPatternFillPdf(
            MeshShadingPdfFixtures.Type7ShadingDictExtra, MeshShadingPdfFixtures.BuildType7TensorPatchBytes()),
        _ => throw new ArgumentOutOfRangeException(nameof(shadingType)),
    };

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
}
