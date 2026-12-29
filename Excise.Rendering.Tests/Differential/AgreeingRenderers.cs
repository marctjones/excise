using Excise.ReferenceTools;
using Excise.TestSupport;
using SkiaSharp;
using Xunit;

namespace Excise.Rendering.Tests.Differential;

/// <summary>
/// What MuPDF, Ghostscript and Poppler draw for one page. A colour is a target only when two of them
/// agree on it: one version of a tool can be wrong. Ghostscript 10.02 (Ubuntu 24.04) reads a grey 0.25 in
/// a soft mask as about 0.05, and MuPDF 1.23 ignores a mask's /TR and applies the caller's /ca twice.
/// </summary>
internal sealed class AgreeingRenderers : IDisposable
{
    private readonly (string Tool, SKBitmap Page)[] _pages;

    private AgreeingRenderers((string, SKBitmap)[] pages) => _pages = pages;

    public static AgreeingRenderers Render(string path, int dpi)
    {
        OracleTools.Require(MutoolReferenceRenderer.IsAvailable, "mutool not installed");
        OracleTools.Require(GhostscriptReferenceRenderer.IsAvailable, "ghostscript not installed");
        OracleTools.Require(PdftocairoReferenceRenderer.IsAvailable, "pdftocairo not installed");
        return new AgreeingRenderers([
            ("MuPDF", MutoolReferenceRenderer.RenderPage(path, 1, dpi)!),
            ("Ghostscript", GhostscriptReferenceRenderer.RenderPage(path, 1, dpi)!),
            ("Poppler", PdftocairoReferenceRenderer.RenderPage(path, 1, dpi)!),
        ]);
    }

    /// <summary>
    /// The colour two tools agree on at a point. The test is skipped, naming what each tool drew, when
    /// no two do: there is no answer to hold Excise to.
    /// </summary>
    public (SKColor Colour, string Readings) ColourAt(int x, int y, int tolerance)
    {
        var colours = _pages.Select(p => (p.Tool, Colour: p.Page.GetPixel(x, y))).ToArray();
        var readings = string.Join(", ", colours.Select(c => $"{c.Tool} {c.Colour}"));
        for (var first = 0; first < colours.Length; first++)
        {
            for (var second = first + 1; second < colours.Length; second++)
            {
                if (Distance(colours[first].Colour, colours[second].Colour) <= tolerance)
                    return (colours[first].Colour, readings);
            }
        }

        Assert.Skip($"No two tools agree at ({x}, {y}): {readings}.");
        return default;
    }

    public static int Distance(SKColor a, SKColor b)
        => Math.Max(Math.Abs(a.Red - b.Red), Math.Max(Math.Abs(a.Green - b.Green), Math.Abs(a.Blue - b.Blue)));

    public void Dispose()
    {
        foreach (var (_, page) in _pages)
            page.Dispose();
    }
}
