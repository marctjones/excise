using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using AwesomeAssertions;
using Excise.Core.Document;
using Excise.ReferenceTools;
using Excise.TestSupport;
using SkiaSharp;
using Xunit;

namespace Excise.Rendering.Tests.Differential;

/// <summary>
/// #2219: colour that reaches a DeviceCMYK backdrop as RGB, judged against mutool and
/// Ghostscript, never against excise.
/// <list type="bullet">
/// <item>DeviceGray and DeviceRGB paint inside a DeviceCMYK group is folded into the
/// group's CMYK backdrop and read back through the DeviceCMYK conversion. The fold must
/// invert that conversion for colours, and follow the spec's K = 1 - gray for greys.</item>
/// <item>An ICCBased colour on a page with a CMYK OutputIntent is proofed into the
/// OutputIntent's inks, which must be drawn back through that profile (GWG133).</item>
/// </list>
/// </summary>
[Trait("Kind", "Oracle")]
public class DeviceCmykFoldOracleTests
{
    private const int Dpi = 72;

    // Max channel difference: the references themselves are up to 7 apart on these
    // patches (checked in the test). The k = 1 - max fold missed the colours by 20 or
    // more; a fold that draws 0 g as rich black misses it by 35.
    private const int Tolerance = 8;

    // A colour is drawn as painted (within Tolerance) and within this of each reference:
    // mutool's and Ghostscript's SWOP profile moves some in-gamut sRGB colours by up to 15
    // (0.8 0.4 0.1 rg: painted (204, 102, 26), both draw (205, 104, 40)) where PDFium's
    // table, which excise uses, reaches them.
    private const int ColourReferenceTolerance = 16;

    /// <summary>
    /// Patches painted inside an isolated DeviceCMYK group on a DeviceCMYK page. A grey
    /// is K = 1 - gray (ISO 32000-2 §10.4.2), opaque and at <c>/ca 0.5</c>, as both
    /// references draw it; a colour comes back as painted.
    /// </summary>
    [Theory]
    [InlineData("0 g", "0 g: K = 1, drawn (35, 31, 32) by both references")]
    [InlineData(".5 g", "0.5 g: K = 0.5")]
    public void GreyFoldedIntoACmykGroup_IsKAloneAsBothReferencesDrawIt(string colour, string what)
        => AssertPatches(colour, what, painted: null);

    [Theory]
    [InlineData(".2 .6 .3 rg", 51, 153, 77, "an in-gamut green; the k = 1 - max fold drew it 25 levels too blue")]
    [InlineData(".8 .4 .1 rg", 204, 102, 26, "an in-gamut orange; the k = 1 - max fold drew it 20 levels too green")]
    [InlineData(".3 .1 .5 rg", 77, 26, 128, "an in-gamut violet; the k = 1 - max fold drew it 26 levels too red")]
    public void ColourFoldedIntoACmykGroup_IsDrawnAsPainted(string colour, int r, int g, int b, string what)
        => AssertPatches(colour, what, painted: (r, g, b));

    private static void AssertPatches(string colour, string what, (int R, int G, int B)? painted)
    {
        OracleTools.Require(MutoolReferenceRenderer.IsAvailable, "mutool not installed [requires: tool:mutool]");
        OracleTools.Require(GhostscriptReferenceRenderer.IsAvailable, "Ghostscript not installed [requires: tool:gs]");
        var path = WriteGroupFixture(colour);
        try
        {
            using var mutool = MutoolReferenceRenderer.RenderPage(path, 1, Dpi)!;
            using var gs = GhostscriptReferenceRenderer.RenderPage(path, 1, Dpi)!;
            using var doc = PdfDocument.Open(path);
            using var excise = new SkiaRenderer().RenderPage(doc.GetPage(1),
                new RenderOptions { Dpi = Dpi, BackgroundColor = SKColors.White });

            // Colours only opaque: at /ca 0.5 the references disagree with each other by
            // up to 16.
            var rows = painted == null ? new[] { (30, "opaque"), (90, "/ca 0.5") } : new[] { (30, "opaque") };
            var referenceTolerance = painted == null ? Tolerance : ColourReferenceTolerance;
            foreach (var (y, row) in rows)
            {
                var m = Mean(mutool, 35, y);
                var g = Mean(gs, 35, y);
                var e = Mean(excise, 35, y);
                Distance(m, g).Should().BeLessThanOrEqualTo(Tolerance,
                    $"fixture sanity: mutool {m} and Ghostscript {g} agree on {what} ({row})");
                Distance(e, m).Should().BeLessThanOrEqualTo(referenceTolerance, $"{what} ({row}): excise {e}, mutool {m}");
                Distance(e, g).Should().BeLessThanOrEqualTo(referenceTolerance, $"{what} ({row}): excise {e}, Ghostscript {g}");
                if (painted is { } p)
                    Distance(e, p).Should().BeLessThanOrEqualTo(Tolerance, $"{what} ({row}): excise {e}, painted {p}");
            }
        }
        finally
        {
            File.Delete(path);
        }
    }

    /// <summary>
    /// GWG133 p1: an ICCBased sRGB green (0.216, 0.665, 0.198) on a page whose OutputIntent
    /// is ISO Coated v2. mutool draws (58, 168, 52), Ghostscript (55, 170, 50). Drawing the
    /// proofed inks through the generic DeviceCMYK table instead of the OutputIntent drew
    /// (50, 165, 76).
    /// </summary>
    [Fact]
    public void Gwg133_IccBasedRgbGreen_OnAnIsoCoatedPage_MatchesBothReferences()
    {
        var path = TestRepoLayout.FindFile("test-pdfs", "ghent", "extracted", "patches", "Ghent_PDF_Output_Suite_V50_Patches",
            "Categories", "3-ICC-CMS", "Patches", "GWG133_ICCbasedRGB_OverPrint_x4.pdf");
        Assert.SkipWhen(path == null, "gitignored Ghent corpus not present (GWG133_ICCbasedRGB_OverPrint_x4.pdf)."); // [requires: corpus:ghent]
        OracleTools.Require(MutoolReferenceRenderer.IsAvailable, "mutool not installed [requires: tool:mutool]");
        OracleTools.Require(GhostscriptReferenceRenderer.IsAvailable, "Ghostscript not installed [requires: tool:gs]");

        using var mutool = MutoolReferenceRenderer.RenderPage(path!, 1, Dpi)!;
        using var gs = GhostscriptReferenceRenderer.RenderPage(path!, 1, Dpi)!;
        using var doc = PdfDocument.Open(path!);
        using var excise = new SkiaRenderer().RenderPage(doc.GetPage(1),
            new RenderOptions { Dpi = Dpi, BackgroundColor = SKColors.White });

        // Centre of the 56.7 pt green square at (129, 56.3) on a 141.7 pt high page.
        const int x = 157, y = 57;
        var m = Mean(mutool, x, y);
        var g = Mean(gs, x, y);
        var e = Mean(excise, x, y);
        m.G.Should().BeGreaterThan(150, $"fixture sanity: mutool draws the green patch here, not {m}");
        Distance(e, m).Should().BeLessThanOrEqualTo(8, $"excise {e}, mutool {m}");
        Distance(e, g).Should().BeLessThanOrEqualTo(8, $"excise {e}, Ghostscript {g}");
    }

    private static (int R, int G, int B) Mean(SKBitmap bitmap, int cx, int cy)
    {
        int r = 0, g = 0, b = 0, n = 0;
        for (var y = cy - 2; y <= cy + 2; y++)
            for (var x = cx - 2; x <= cx + 2; x++)
            {
                var c = bitmap.GetPixel(x, y);
                r += c.Red;
                g += c.Green;
                b += c.Blue;
                n++;
            }

        return (r / n, g / n, b / n);
    }

    private static int Distance((int R, int G, int B) a, (int R, int G, int B) b)
        => Math.Max(Math.Abs(a.R - b.R), Math.Max(Math.Abs(a.G - b.G), Math.Abs(a.B - b.B)));

    /// <summary>
    /// A DeviceCMYK page group drawing one isolated DeviceCMYK group form: the colour
    /// opaque in the top half, at <c>/ca 0.5</c> in the bottom half.
    /// </summary>
    private static string WriteGroupFixture(string colour)
    {
        const string pageContent = "/Fm0 Do";
        var groupContent = $"q {colour} 10 70 50 40 re f Q q /GS0 gs {colour} 10 10 50 40 re f Q";
        var objects = new[]
        {
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 70 120] /Group << /S /Transparency /CS /DeviceCMYK >> " +
                "/Contents 4 0 R /Resources << /XObject << /Fm0 6 0 R >> >> >>",
            $"<< /Length {pageContent.Length} >>\nstream\n{pageContent}\nendstream",
            "<< /Type /ExtGState /ca 0.5 >>",
            "<< /Type /XObject /Subtype /Form /BBox [0 0 70 120] " +
                "/Group << /S /Transparency /CS /DeviceCMYK /I true >> " +
                $"/Resources << /ExtGState << /GS0 5 0 R >> >> /Length {groupContent.Length} >>\n" +
                $"stream\n{groupContent}\nendstream",
        };

        var pdf = new StringBuilder("%PDF-1.7\n");
        var offsets = new List<int>();
        for (var i = 0; i < objects.Length; i++)
        {
            offsets.Add(pdf.Length);
            pdf.Append($"{i + 1} 0 obj\n{objects[i]}\nendobj\n");
        }

        var xref = pdf.Length;
        pdf.Append($"xref\n0 {objects.Length + 1}\n0000000000 65535 f \n");
        foreach (var offset in offsets)
            pdf.Append($"{offset:D10} 00000 n \n");
        pdf.Append($"trailer\n<< /Size {objects.Length + 1} /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF\n");

        var path = Path.Combine(Path.GetTempPath(), $"excise-2219-{Guid.NewGuid():N}.pdf");
        File.WriteAllBytes(path, Encoding.Latin1.GetBytes(pdf.ToString()));
        return path;
    }
}
