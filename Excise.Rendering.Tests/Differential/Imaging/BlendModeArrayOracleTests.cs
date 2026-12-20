using System.Text;
using AwesomeAssertions;
using Excise.Core.Document;
using Excise.ReferenceTools;
using Excise.TestSupport;
using SkiaSharp;
using Xunit;

namespace Excise.Rendering.Tests.Differential.Imaging;

/// <summary>
/// #2230: ExtGState <c>/BM</c> may be an array of names; a reader uses the first one it
/// recognises (ISO 32000-2 §11.3.5). The renderer read only the name form, so
/// <c>/BM [/SoftLight]</c> composited as Normal.
/// <para>Judges differ by case, measured 2026-12-18 on the fixture below:
/// <list type="bullet">
/// <item><c>[/SoftLight]</c> on a page with no group: mutool and pdftocairo blend; Ghostscript
/// draws Normal there (it blends the same array inside a transparency group, issue11279).</item>
/// <item><c>[/Bogus /Multiply]</c>: only pdftocairo follows the spec; mutool takes the first
/// entry and draws Normal. The spec reading is pinned renderer-free in
/// <c>Excise.Core.Tests.ColorSpaces.BlendModeNameTests</c>.</item>
/// </list></para>
/// </summary>
[Trait("Kind", "Oracle")]
public sealed class BlendModeArrayOracleTests
{
    private const int Dpi = 72;
    private const int Tolerance = 12;

    [Fact]
    public void SingleNameArray_SoftLight_BlendsAsMutoolAndPdftocairoDo()
    {
        OracleTools.Require(MutoolReferenceRenderer.IsAvailable, "mutool not installed [requires: tool:mutool]");
        OracleTools.Require(PdftocairoReferenceRenderer.IsAvailable, "pdftocairo not installed [requires: tool:pdftocairo]");
        var (excise, normal, refs) = Render("[/SoftLight]", ("mutool", MutoolReferenceRenderer.RenderPage), ("pdftocairo", PdftocairoReferenceRenderer.RenderPage));

        foreach (var (name, r) in refs)
        {
            Delta(r, normal).Should().BeGreaterThan(40, $"fixture sanity: {name} blends ({r}), not Normal ({normal})");
            Delta(excise, r).Should().BeLessThanOrEqualTo(Tolerance, $"excise {excise}, {name} {r}");
        }
    }

    [Fact]
    public void Array_UsesTheFirstRecognisedName_AsPdftocairoDoes()
    {
        OracleTools.Require(PdftocairoReferenceRenderer.IsAvailable, "pdftocairo not installed [requires: tool:pdftocairo]");
        var (excise, normal, refs) = Render("[/Bogus /Multiply]", ("pdftocairo", PdftocairoReferenceRenderer.RenderPage));
        var (_, pdftocairo) = refs[0];

        Delta(pdftocairo, normal).Should().BeGreaterThan(40, $"fixture sanity: pdftocairo multiplies ({pdftocairo})");
        Delta(excise, pdftocairo).Should().BeLessThanOrEqualTo(Tolerance, $"excise {excise}, pdftocairo {pdftocairo}");
    }

    [Fact]
    public void UnrecognisedName_IsNormal()
    {
        OracleTools.Require(MutoolReferenceRenderer.IsAvailable, "mutool not installed [requires: tool:mutool]");
        OracleTools.Require(GhostscriptReferenceRenderer.IsAvailable, "Ghostscript not installed [requires: tool:gs]");
        var (excise, normal, refs) = Render("/Bogus", ("mutool", MutoolReferenceRenderer.RenderPage), ("Ghostscript", GhostscriptReferenceRenderer.RenderPage));

        foreach (var (name, r) in refs)
            Delta(r, normal).Should().BeLessThanOrEqualTo(Tolerance, $"fixture sanity: {name} draws Normal ({r})");
        Delta(excise, normal).Should().BeLessThanOrEqualTo(Tolerance, $"excise {excise}, Normal {normal}");
    }

    /// <summary>pdf.js issue11279 p1: two shapes overlapping under <c>/BM [/SoftLight]</c> in a group.</summary>
    [Fact]
    public void PdfjsIssue11279_SoftLightOverlap_MatchesGhostscriptAndPdftocairo()
    {
        var path = TestRepoLayout.FindFile("test-pdfs", "pdfjs", "issue11279.pdf");
        Assert.SkipWhen(path == null, "gitignored pdf.js corpus not present (issue11279.pdf)."); // [requires: corpus:pdfjs]
        OracleTools.Require(GhostscriptReferenceRenderer.IsAvailable, "Ghostscript not installed [requires: tool:gs]");
        OracleTools.Require(PdftocairoReferenceRenderer.IsAvailable, "pdftocairo not installed [requires: tool:pdftocairo]");

        using var doc = PdfDocument.Open(path!);
        using var excise = new SkiaRenderer().RenderPage(doc.GetPage(1), new RenderOptions { Dpi = Dpi, BackgroundColor = SKColors.White });
        using var gs = GhostscriptReferenceRenderer.RenderPage(path!, 1, Dpi)!;
        using var pdftocairo = PdftocairoReferenceRenderer.RenderPage(path!, 1, Dpi)!;

        // The soft-light overlap: pixels both references draw as (255,214,193).
        var overlap = 0;
        var differing = 0;
        var softLight = new SKColor(255, 214, 193);
        for (var y = 0; y < gs.Height; y++)
            for (var x = 0; x < gs.Width; x++)
            {
                if (Delta(gs.GetPixel(x, y), softLight) > 6 || Delta(pdftocairo.GetPixel(x, y), softLight) > 6) continue;
                overlap++;
                if (Delta(excise.GetPixel(x, y), softLight) > Tolerance) differing++;
            }

        overlap.Should().BeGreaterThan(2000, "fixture sanity: both references draw the soft-light overlap");
        ((double)differing / overlap).Should().BeLessThan(0.02, $"{differing} of {overlap} overlap pixels are not soft-light in excise");
    }

    private static (SKColor Excise, SKColor Normal, (string Name, SKColor Pixel)[] Refs) Render(
        string blendMode, params (string Name, Func<string, int, int, int, SKBitmap?> Render)[] oracles)
    {
        var pdf = BuildPdf(blendMode);
        var path = Path.Combine(Path.GetTempPath(), $"excise-2230-{Guid.NewGuid():N}.pdf");
        File.WriteAllBytes(path, pdf);
        try
        {
            using var doc = PdfDocument.Open(pdf);
            using var excise = new SkiaRenderer().RenderPage(doc.GetPage(1), new RenderOptions { Dpi = Dpi, BackgroundColor = SKColors.White });
            var refs = oracles.Select(o =>
            {
                using var bitmap = o.Render(path, 1, Dpi, 30_000)!;
                return (o.Name, bitmap.GetPixel(100, 50));
            }).ToArray();
            // Normal: the source colour (0.2 0.6 0.9) as is.
            return (excise.GetPixel(100, 50), new SKColor(51, 153, 230), refs);
        }
        finally
        {
            File.Delete(path);
        }
    }

    private static int Delta(SKColor a, SKColor b)
        => Math.Max(Math.Abs(a.Red - b.Red), Math.Max(Math.Abs(a.Green - b.Green), Math.Abs(a.Blue - b.Blue)));

    /// <summary>An orange backdrop with a blue box over its middle under <c>/BM</c> <paramref name="blendMode"/>.</summary>
    private static byte[] BuildPdf(string blendMode)
    {
        const string content = "0.8 0.4 0.2 rg 0 0 200 100 re f q /G gs 0.2 0.6 0.9 rg 50 25 100 50 re f Q";
        var objects = new[]
        {
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 100] /Contents 4 0 R " +
            $"/Resources << /ExtGState << /G << /BM {blendMode} >> >> >> >>",
            $"<< /Length {content.Length} >>\nstream\n{content}\nendstream",
        };

        var sb = new StringBuilder("%PDF-1.7\n");
        var offsets = new long[objects.Length + 1];
        for (var i = 0; i < objects.Length; i++)
        {
            offsets[i + 1] = sb.Length;
            sb.Append($"{i + 1} 0 obj\n{objects[i]}\nendobj\n");
        }

        var xref = sb.Length;
        sb.Append($"xref\n0 {objects.Length + 1}\n0000000000 65535 f \n");
        for (var i = 1; i <= objects.Length; i++)
            sb.Append($"{offsets[i]:D10} 00000 n \n");
        sb.Append($"trailer\n<< /Root 1 0 R /Size {objects.Length + 1} >>\nstartxref\n{xref}\n%%EOF\n");
        return Encoding.ASCII.GetBytes(sb.ToString());
    }
}
