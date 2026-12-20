using System.Text;
using AwesomeAssertions;
using Excise.Core.Document;
using Excise.ReferenceTools;
using Excise.TestSupport;
using SkiaSharp;
using Xunit;

namespace Excise.Rendering.Tests.Differential.Imaging;

/// <summary>
/// #2229: ISO 32000-2 §8.7.3.1 lets a pattern be the stroking colour. excise had no Pattern
/// branch for <c>SC</c>/<c>SCN</c>, so a pattern stroke drew whatever stroke colour was left
/// (usually black; flat grey at <c>/CA 0.25</c> on poppler's stroke-alpha-pattern.pdf).
/// The stroke's outline (width, caps, joins, dash) is now filled through the same tiling and
/// shading routines as a pattern fill, with the stroke alpha.
/// <para>The form case pins §8.7.2: a pattern selected inside a form XObject maps to the form's
/// space as painted, not the page's. excise used page space for every pattern, which left
/// pdf.js bug1019475_1's header stripes at the gradient's first colour; fills had the same
/// defect.</para>
/// <para>Judges: mutool, Ghostscript and pdftocairo, each asserted against excise per probe.
/// Probes sit in the middle of 20 pt strokes, away from antialiased edges.</para>
/// </summary>
[Trait("Kind", "Oracle")]
public sealed class PatternStrokeOracleTests
{
    private const int Dpi = 72;
    private const int Tolerance = 24;

    [Fact]
    public void ShadingPatternStroke_WithStrokeAlpha_PaintsTheGradient()
        => AssertProbes(
            "/Pattern CS /PAx SCN /GA gs 20 w 10 50 m 190 50 l S",
            (40, 50, "left end: mostly red at /CA 0.5"),
            (100, 50, "middle: purple at /CA 0.5"),
            (160, 50, "right end: mostly blue at /CA 0.5"));

    [Fact]
    public void ColouredTilingPatternStroke_PaintsTheCell()
        => AssertProbes(
            "/Pattern CS /PTile SCN 20 w 10 50 m 190 50 l S",
            (100, 50, "the cell's green"));

    [Fact]
    public void UncolouredTilingPatternStroke_TakesTheScnTint()
        => AssertProbes(
            "/CSP CS 0 0 1 /PUnc SCN 20 w 10 50 m 190 50 l S",
            (100, 50, "the SCN tint, blue"));

    [Fact]
    public void DashedPatternStroke_PaintsOnlyTheDashes()
        => AssertProbes(
            "/Pattern CS /PAx SCN 20 w [20 20] 0 d 0 50 m 200 50 l S",
            (10, 50, "first dash"),
            (30, 50, "first gap: paper"),
            (50, 50, "second dash"));

    [Fact]
    public void PatternStroke_ThenGrey_DrawsThePlainColour()
        => AssertProbes(
            "/Pattern CS /PAx SCN 0.5 G 20 w 10 50 m 190 50 l S",
            (100, 50, "G replaces the pattern"));

    [Fact]
    public void FillAndStroke_StrokesWithThePattern()
        => AssertProbes(
            "/Pattern CS /PTile SCN 1 1 0 rg 20 w 40 20 120 60 re B",
            (40, 50, "left edge of the stroke: the cell's green"),
            (100, 50, "interior: the yellow fill"));

    [Fact]
    public void PatternSelectedInsideAForm_LivesInTheFormsSpace()
        => AssertProbes(
            "0.5 0 0 0.5 0 0 cm /FmStroke Do",
            (40, 50, "Coords 0..400 in form space span the 200 pt page"),
            (150, 50, "three quarters along the form-space gradient"));

    [Fact]
    public void PatternFillSelectedInsideAForm_LivesInTheFormsSpace()
        => AssertProbes(
            "0.5 0 0 0.5 0 0 cm /FmFill Do",
            (40, 50, "Coords 0..400 in form space span the 200 pt page"),
            (150, 50, "three quarters along the form-space gradient"));

    /// <summary>
    /// mutool and Ghostscript keep the space of the stream that selected the pattern;
    /// pdftocairo re-reads it in the form's space (measured (152,0,103) at x 40 where
    /// both draw (204,0,51)), so it is not a judge here.
    /// </summary>
    [Fact]
    public void PatternSelectedOnThePage_KeepsPageSpaceInsideAForm()
        => AssertProbes(
            "/Pattern cs /PAx scn /Pattern CS /PAx SCN 0.5 0 0 0.5 0 0 cm /FmPaint Do",
            withPdftocairo: false,
            (40, 50, "fill and stroke keep the page's gradient"),
            (60, 85, "the fill, page-space gradient"));

    /// <summary>
    /// pdftocairo ignores this luminosity mask for every paint, a plain stroke included
    /// (it draws full green), so mutool and Ghostscript judge: both draw (128,204,128).
    /// </summary>
    [Fact]
    public void TilingPatternStroke_UnderASoftMask_IsMaskedOnce()
        => AssertProbes(
            "/GM gs /Pattern CS /PTile SCN 20 w 10 50 m 190 50 l S",
            withPdftocairo: false,
            (100, 50, "the cell's green at the mask's 50%"));

    /// <summary>
    /// Text render mode 1 (stroke) under a pattern stroking colour. Substitute fonts differ
    /// between renderers, so this compares what the ink is, not where: the stroked glyphs
    /// are the tiling cell's green, not the plain stroke colour (black).
    /// </summary>
    [Fact]
    public void StrokedText_PaintsThePattern()
    {
        RequireOracles();
        var pdf = BuildPdf("/Pattern CS /PTile SCN 2 w BT 1 Tr /Helv 60 Tf 10 30 Td (HH) Tj ET");
        var path = Path.Combine(Path.GetTempPath(), $"excise-2229-{Guid.NewGuid():N}.pdf");
        File.WriteAllBytes(path, pdf);
        try
        {
            using var excise = RenderExcise(pdf);
            using var mutool = MutoolReferenceRenderer.RenderPage(path, 1, Dpi)!;
            var (mutoolInk, mutoolGreen) = GreenShare(mutool);
            mutoolInk.Should().BeGreaterThan(100, "fixture sanity: mutool strokes the glyphs");
            ((double)mutoolGreen / mutoolInk).Should().BeGreaterThan(0.95, "fixture sanity: mutool strokes them green");

            var (ink, green) = GreenShare(excise);
            ink.Should().BeGreaterThan(100, "excise strokes the glyphs");
            ((double)green / ink).Should().BeGreaterThan(0.95, $"{green} of {ink} inked pixels are the pattern's green");
        }
        finally
        {
            File.Delete(path);
        }

        static (int Ink, int Green) GreenShare(SKBitmap bitmap)
        {
            int ink = 0, green = 0;
            for (var y = 0; y < bitmap.Height; y++)
                for (var x = 0; x < bitmap.Width; x++)
                {
                    var p = bitmap.GetPixel(x, y);
                    if (Delta(p, SKColors.White) < 64) continue;
                    ink++;
                    // Grey (all channels within 24) is the plain-colour stroke the defect drew;
                    // any green-dominant pixel, edges included, is the pattern.
                    if (p.Green > p.Red + 8 && p.Green > p.Blue + 8) green++;
                }
            return (ink, green);
        }
    }

    /// <summary>poppler stroke-alpha-pattern.pdf p1: the shading-pattern stroke at /CA 0.25.</summary>
    [Fact]
    public void PopplerStrokeAlphaPattern_MatchesTheReferences()
    {
        var path = TestRepoLayout.FindFile("test-pdfs", "poppler", "unittestcases", "stroke-alpha-pattern.pdf");
        Assert.SkipWhen(path == null, "gitignored poppler corpus not present (stroke-alpha-pattern.pdf)."); // [requires: corpus:poppler]
        RequireOracles();

        using var excise = RenderExcise(File.ReadAllBytes(path!));
        using var mutool = MutoolReferenceRenderer.RenderPage(path!, 1, Dpi)!;
        using var pdftocairo = PdftocairoReferenceRenderer.RenderPage(path!, 1, Dpi)!;

        // The stroke of the first square (x 121..255, y 144..278 at 72 dpi): measured
        // (247,199,206) in mutool where excise drew (192,192,192).
        var differing = 0;
        var inked = 0;
        for (var y = 140; y <= 282; y++)
            for (var x = 117; x <= 259; x++)
            {
                var m = mutool.GetPixel(x, y);
                if (Delta(m, SKColors.White) < 16) continue;
                inked++;
                if (Delta(excise.GetPixel(x, y), m) > Tolerance || Delta(excise.GetPixel(x, y), pdftocairo.GetPixel(x, y)) > Tolerance)
                    differing++;
            }

        inked.Should().BeGreaterThan(1000, "fixture sanity: mutool inks the pattern stroke here");
        ((double)differing / inked).Should().BeLessThan(0.05,
            $"{differing} of {inked} stroke pixels differ from mutool or pdftocairo by more than {Tolerance}");
    }

    private static void AssertProbes(string content, params (int X, int Y, string What)[] probes)
        => AssertProbes(content, withPdftocairo: true, probes);

    private static void AssertProbes(string content, bool withPdftocairo, params (int X, int Y, string What)[] probes)
    {
        RequireOracles();
        var pdf = BuildPdf(content);
        var path = Path.Combine(Path.GetTempPath(), $"excise-2229-{Guid.NewGuid():N}.pdf");
        File.WriteAllBytes(path, pdf);
        try
        {
            using var excise = RenderExcise(pdf);
            using var mutool = MutoolReferenceRenderer.RenderPage(path, 1, Dpi)!;
            using var gs = GhostscriptReferenceRenderer.RenderPage(path, 1, Dpi)!;
            using var pdftocairo = PdftocairoReferenceRenderer.RenderPage(path, 1, Dpi)!;

            foreach (var (x, y, what) in probes)
            {
                var e = excise.GetPixel(x, y);
                var judges = withPdftocairo
                    ? new[] { ("mutool", mutool), ("Ghostscript", gs), ("pdftocairo", pdftocairo) }
                    : new[] { ("mutool", mutool), ("Ghostscript", gs) };
                foreach (var (name, reference) in judges)
                {
                    var r = reference.GetPixel(x, y);
                    Delta(e, r).Should().BeLessThanOrEqualTo(Tolerance, $"{what} at ({x},{y}): excise {e}, {name} {r}");
                }
            }
        }
        finally
        {
            File.Delete(path);
        }
    }

    private static void RequireOracles()
    {
        OracleTools.Require(MutoolReferenceRenderer.IsAvailable, "mutool not installed [requires: tool:mutool]");
        OracleTools.Require(GhostscriptReferenceRenderer.IsAvailable, "Ghostscript not installed [requires: tool:gs]");
        OracleTools.Require(PdftocairoReferenceRenderer.IsAvailable, "pdftocairo not installed [requires: tool:pdftocairo]");
    }

    private static SKBitmap RenderExcise(byte[] pdf)
    {
        using var doc = PdfDocument.Open(pdf);
        return new SkiaRenderer().RenderPage(doc.GetPage(1), new RenderOptions { Dpi = Dpi, BackgroundColor = SKColors.White });
    }

    private static int Delta(SKColor a, SKColor b)
        => Math.Max(Math.Abs(a.Red - b.Red), Math.Max(Math.Abs(a.Green - b.Green), Math.Abs(a.Blue - b.Blue)));

    /// <summary>
    /// A 200 x 100 pt page. Resources: /PAx an axial red-to-blue shading pattern over x 0..200;
    /// /PTile a coloured 10 pt tiling cell filled green; /PUnc an uncoloured cell with
    /// /CSP <c>[/Pattern /DeviceRGB]</c>; /GA <c>/CA 0.5</c>; /GM a luminosity soft mask of
    /// 50% grey; forms that select /PForm (red-to-blue over form x 0..400) inside themselves
    /// (/FmStroke, /FmFill) or only paint (/FmPaint).
    /// </summary>
    private static byte[] BuildPdf(string content)
    {
        static string Stream(string dict, string body) => $"<< {dict} /Length {body.Length} >>\nstream\n{body}\nendstream";
        const string redToBlue = "/FunctionType 2 /Domain [0 1] /C0 [1 0 0] /C1 [0 0 1] /N 1";

        const string formResources =
            "/Resources << /Pattern << /PForm 14 0 R >> >>";
        var objects = new[]
        {
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 100] /Contents 4 0 R /Resources << " +
            "/Pattern << /PAx 5 0 R /PTile 6 0 R /PUnc 7 0 R >> " +
            "/ColorSpace << /CSP [/Pattern /DeviceRGB] >> " +
            "/ExtGState << /GA << /CA 0.5 >> /GM << /SMask << /Type /Mask /S /Luminosity /G 8 0 R >> >> >> " +
            "/XObject << /FmStroke 9 0 R /FmFill 10 0 R /FmPaint 11 0 R >> " +
            "/Font << /Helv << /Type /Font /Subtype /Type1 /BaseFont /Helvetica >> >> >> >>",
            Stream("", content),
            $"<< /Type /Pattern /PatternType 2 /Shading << /ShadingType 2 /ColorSpace /DeviceRGB /Coords [0 0 200 0] /Extend [true true] /Function << {redToBlue} >> >> >>",
            Stream("/Type /Pattern /PatternType 1 /PaintType 1 /TilingType 1 /BBox [0 0 10 10] /XStep 10 /YStep 10 /Resources << >>",
                "0 0.6 0 rg 0 0 10 10 re f"),
            Stream("/Type /Pattern /PatternType 1 /PaintType 2 /TilingType 1 /BBox [0 0 10 10] /XStep 10 /YStep 10 /Resources << >>",
                "0 0 10 10 re f"),
            Stream("/Type /XObject /Subtype /Form /BBox [0 0 200 100] /Group << /S /Transparency /CS /DeviceGray >>",
                "0.5 g 0 0 200 100 re f"),
            Stream($"/Type /XObject /Subtype /Form /BBox [0 0 400 200] {formResources}",
                "/Pattern CS /PForm SCN 40 w 0 100 m 400 100 l S"),
            Stream($"/Type /XObject /Subtype /Form /BBox [0 0 400 200] {formResources}",
                "/Pattern cs /PForm scn 0 80 400 40 re f"),
            Stream("/Type /XObject /Subtype /Form /BBox [0 0 400 200]",
                "40 w 0 100 m 400 100 l S 0 0 400 60 re f"),
            "null",
            "null",
            $"<< /Type /Pattern /PatternType 2 /Shading << /ShadingType 2 /ColorSpace /DeviceRGB /Coords [0 0 400 0] /Extend [true true] /Function << {redToBlue} >> >> >>",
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
