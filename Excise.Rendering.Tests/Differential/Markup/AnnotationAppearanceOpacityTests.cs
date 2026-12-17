using System.Text;
using AwesomeAssertions;
using Excise.Core.Document;
using Excise.Rendering.Differential;
using SkiaSharp;
using Xunit;

namespace Excise.Rendering.Tests.Differential.Markup;

/// <summary>
/// #2218 — <c>/CA</c> belongs to the appearance excise synthesizes, never to a
/// supplied <c>/AP /N</c> stream. ISO 32000-2 Table 166: the value "shall not be
/// used if the annotation has an appearance stream; in that case, the appearance
/// stream shall specify any transparency". §12.5.5 contradicts it (composite the
/// group "using the values of the BM, ca and CA entries"); mutool, Ghostscript and
/// pdftocairo all follow Table 166 on every fixture below, so excise does too.
///
/// <para>Before the fix, #1072's opacity layer wrapped every annotation, so an
/// Acrobat highlight whose stream sets <c>/ca 0.4</c> under an annotation
/// <c>/CA 0.4</c> drew at 0.16, and the layer also isolated a <c>/BM /Multiply</c>
/// appearance from the page it is meant to blend with.</para>
///
/// <para>Expected colours are the §11.3 compositing formula, not an excise render:
/// over backdrop <c>b</c>, source <c>s</c> at alpha <c>α</c> gives
/// <c>(1 − α)·b + α·s</c> per channel; Multiply replaces <c>s</c> with <c>s·b</c>.</para>
/// </summary>
internal static class AnnotationAppearanceOpacityFixtures
{
    public const int Dpi = 72;

    /// <summary>Centre of every annotation below, in 72-dpi device pixels.</summary>
    public const int SampleX = 100, SampleY = 100;

    private const string BlueFill = "0 0 1 rg 0 0 120 120 re f\n";
    private const string YellowFill = "1 1 0 rg 0 0 120 120 re f\n";
    private const string OwnOpacity = "/ExtGState << /G << /ca 0.4 /CA 0.4 >> >>";
    private const string OwnOpacityMultiply = "/ExtGState << /G << /ca 0.4 /CA 0.4 /BM /Multiply >> >>";

    private static string Square(string extra) =>
        "<< /Type /Annot /Subtype /Square /F 4 /Rect [40 40 160 160] /C [0.8 0.1 0.1] " +
        "/IC [0 0 1] /BS << /W 4 >>" + extra + " >>";

    private static string Highlight(string colour, string extra) =>
        "<< /Type /Annot /Subtype /Highlight /F 4 /Rect [40 40 160 160] " +
        "/QuadPoints [40 160 160 160 40 40 160 40] /C [" + colour + "]" + extra + " >>";

    /// <summary>(a) A plain opaque blue appearance with <c>/CA 0.5</c>: drawn opaque.</summary>
    public static byte[] PlainAppearanceCA05() =>
        Build(Square(" /CA 0.5"), BlueFill, "", pageFill: null);

    /// <summary>(b) The appearance sets its own 0.4 and the annotation says 0.4 too: drawn once at 0.4.</summary>
    public static byte[] SelfOpacityAppearanceCA04() =>
        Build(Square(" /CA 0.4"), "/G gs " + BlueFill, OwnOpacity, pageFill: null);

    /// <summary>
    /// (b′) The pdfua 7.18.1 shape: a Highlight whose stream multiplies yellow at
    /// 0.4 over a coloured page. The page must be the Multiply backdrop.
    /// </summary>
    public static byte[] MultiplyHighlightOverColouredPage() =>
        Build(Highlight("1 1 0", " /CA 0.4"), "/G gs " + YellowFill, OwnOpacityMultiply, pageFill: "0.2 0.6 1");

    /// <summary>(c) No /AP: excise synthesizes the Square, and /CA 0.5 applies.</summary>
    public static byte[] NoAppearanceSquareCA05() =>
        Build(Square(" /CA 0.5"), appearance: null, "", pageFill: null);

    /// <summary>
    /// (d) An /AP form without /BBox: excise's plan replaces it with its own
    /// synthesized appearance (§8.10.2 requires /BBox), so /CA applies there too.
    /// The references draw nothing for this file, so it is a Unit case only.
    /// </summary>
    public static byte[] AppearanceWithoutBBoxCA05() =>
        Build(Square(" /CA 0.5"), BlueFill, "", pageFill: null, withBBox: false);

    private static byte[] Build(string annot, string? appearance, string appearanceResources,
        string? pageFill, bool withBBox = true)
    {
        var objects = new List<string>
        {
            "1 0 obj\n<< /Type /Catalog /Pages 2 0 R >>\nendobj\n",
            "2 0 obj\n<< /Type /Pages /Kids [3 0 R] /Count 1 /MediaBox [0 0 200 200] >>\nendobj\n",
            "3 0 obj\n<< /Type /Page /Parent 2 0 R /Annots [4 0 R]" +
                (pageFill == null ? "" : " /Contents 6 0 R") + " >>\nendobj\n",
        };
        objects.Add(appearance == null
            ? $"4 0 obj\n{annot}\nendobj\n"
            : $"4 0 obj\n{annot[..^2]} /AP << /N 5 0 R >> >>\nendobj\n");
        // Object 5 is always present so object 6 keeps its number.
        var ap = appearance ?? "";
        objects.Add("5 0 obj\n<< /Type /XObject /Subtype /Form" +
                    (withBBox ? " /BBox [0 0 120 120]" : "") +
                    $" /Resources << {appearanceResources} >> /Length {ap.Length} >>\nstream\n{ap}endstream\nendobj\n");
        if (pageFill != null)
        {
            var content = $"{pageFill} rg 0 0 200 200 re f\n";
            objects.Add($"6 0 obj\n<< /Length {content.Length} >>\nstream\n{content}endstream\nendobj\n");
        }
        return Assemble(objects);
    }

    private static byte[] Assemble(IReadOnlyList<string> objects)
    {
        var sb = new StringBuilder("%PDF-1.7\n");
        var offsets = new List<int>();
        foreach (var o in objects) { offsets.Add(sb.Length); sb.Append(o); }
        int xref = sb.Length;
        sb.Append("xref\n0 ").Append(objects.Count + 1).Append("\n0000000000 65535 f \n");
        foreach (var o in offsets) sb.Append(o.ToString("D10")).Append(" 00000 n \n");
        sb.Append("trailer\n<< /Size ").Append(objects.Count + 1)
          .Append(" /Root 1 0 R >>\nstartxref\n").Append(xref).Append("\n%%EOF");
        return Encoding.ASCII.GetBytes(sb.ToString());
    }

    public static SKBitmap RenderWithExcise(string path)
    {
        using var doc = PdfDocument.Open(path);
        return new SkiaRenderer().RenderPage(doc.GetPage(1),
            new RenderOptions { Dpi = Dpi, AntiAlias = false, BackgroundColor = SKColors.White });
    }

    public static (int R, int G, int B) Centre(SKBitmap bmp)
    {
        var c = bmp.GetPixel(SampleX, SampleY);
        return (c.Red, c.Green, c.Blue);
    }

    /// <summary>§11.3 Normal compositing of one channel, both in 0..1, to 0..255.</summary>
    public static int Over(double backdrop, double source, double alpha) =>
        (int)Math.Round(((1 - alpha) * backdrop + alpha * source) * 255.0);
}

[Trait("Kind", "Unit")]
public sealed class AnnotationAppearanceOpacityUnitTests : IDisposable
{
    private const uint Tolerance = 2;
    private readonly List<string> _temp = new();

    [Fact]
    public void SuppliedAppearance_IgnoresAnnotationCA()
    {
        // /CA 0.5 would give (128,128,255); Table 166 says the stream is drawn as written.
        AssertCentre(AnnotationAppearanceOpacityFixtures.PlainAppearanceCA05(), (0, 0, 255),
            "a supplied /AP is drawn as written: /CA does not apply (ISO 32000-2 Table 166)");
    }

    [Fact]
    public void SuppliedAppearanceWithOwnOpacity_IsNotFadedTwice()
    {
        // Blue at 0.4 over white. Applying /CA 0.4 again gives alpha 0.16 → (214,214,255).
        var rg = AnnotationAppearanceOpacityFixtures.Over(1, 0, 0.4);
        AssertCentre(AnnotationAppearanceOpacityFixtures.SelfOpacityAppearanceCA04(), (rg, rg, 255),
            "the stream's own /ca 0.4 is the only opacity (#2218)");
    }

    [Fact]
    public void MultiplyAppearance_BlendsWithThePage()
    {
        // Backdrop (0.2,0.6,1), yellow (1,1,0) multiplied → (0.2,0.6,0), at alpha 0.4.
        var expected = (
            AnnotationAppearanceOpacityFixtures.Over(0.2, 0.2 * 1, 0.4),
            AnnotationAppearanceOpacityFixtures.Over(0.6, 0.6 * 1, 0.4),
            AnnotationAppearanceOpacityFixtures.Over(1.0, 1.0 * 0, 0.4));
        AssertCentre(AnnotationAppearanceOpacityFixtures.MultiplyHighlightOverColouredPage(), expected,
            "the appearance's /BM /Multiply blends with the page, not with an empty /CA layer");
    }

    [Fact]
    public void SynthesizedAppearance_AppliesCA()
    {
        var rg = AnnotationAppearanceOpacityFixtures.Over(1, 0, 0.5);
        AssertCentre(AnnotationAppearanceOpacityFixtures.NoAppearanceSquareCA05(), (rg, rg, 255),
            "with no /AP excise regenerates the appearance and /CA 0.5 applies (#1072)");
    }

    [Fact]
    public void AppearanceReplacedBySynthesis_AppliesCA()
    {
        var rg = AnnotationAppearanceOpacityFixtures.Over(1, 0, 0.5);
        AssertCentre(AnnotationAppearanceOpacityFixtures.AppearanceWithoutBBoxCA05(), (rg, rg, 255),
            "an /AP without /BBox is replaced by excise's own appearance, which /CA governs");
    }

    private void AssertCentre(byte[] pdf, (int R, int G, int B) expected, string because)
    {
        var path = Path.Combine(Path.GetTempPath(), $"excise-apca-{Guid.NewGuid():N}.pdf");
        File.WriteAllBytes(path, pdf);
        _temp.Add(path);
        using var bmp = AnnotationAppearanceOpacityFixtures.RenderWithExcise(path);
        var (r, g, b) = AnnotationAppearanceOpacityFixtures.Centre(bmp);
        r.Should().BeCloseTo(expected.R, Tolerance, because);
        g.Should().BeCloseTo(expected.G, Tolerance, because);
        b.Should().BeCloseTo(expected.B, Tolerance, because);
    }

    public void Dispose()
    {
        foreach (var p in _temp) { try { File.Delete(p); } catch { } }
    }
}

/// <summary>
/// The same fixtures against mutool. Measured 2026-12-17 on all three references
/// (mutool / Ghostscript / pdftocairo), centre pixel: (a) 0,0,255 everywhere;
/// (b) 153,153,255 everywhere; (b′) 51,152–153,153–154; (c) 127–128,127–128,255.
/// Pre-fix excise drew (a) 127, (b) 214 and (b′) 83,169,214.
/// </summary>
[Trait("Kind", "Oracle")]
public sealed class AnnotationAppearanceOpacityOracleTests : IDisposable
{
    private const uint Tolerance = 3;
    private readonly List<string> _temp = new();

    public static TheoryData<string> Cases => new()
    {
        nameof(AnnotationAppearanceOpacityFixtures.PlainAppearanceCA05),
        nameof(AnnotationAppearanceOpacityFixtures.SelfOpacityAppearanceCA04),
        nameof(AnnotationAppearanceOpacityFixtures.MultiplyHighlightOverColouredPage),
        nameof(AnnotationAppearanceOpacityFixtures.NoAppearanceSquareCA05),
    };

    [Theory]
    [MemberData(nameof(Cases))]
    public void CentreMatchesMutool(string fixture)
    {
        Excise.TestSupport.OracleTools.Require(MutoolReferenceRenderer.IsAvailable, "mutool not installed");

        var bytes = (byte[])typeof(AnnotationAppearanceOpacityFixtures).GetMethod(fixture)!.Invoke(null, null)!;
        var path = Path.Combine(Path.GetTempPath(), $"excise-apca-{Guid.NewGuid():N}.pdf");
        File.WriteAllBytes(path, bytes);
        _temp.Add(path);

        using var reference = MutoolReferenceRenderer.RenderPage(path, 1, AnnotationAppearanceOpacityFixtures.Dpi);
        reference.Should().NotBeNull();
        using var excise = AnnotationAppearanceOpacityFixtures.RenderWithExcise(path);

        var expected = AnnotationAppearanceOpacityFixtures.Centre(reference!);
        var actual = AnnotationAppearanceOpacityFixtures.Centre(excise);
        actual.R.Should().BeCloseTo(expected.R, Tolerance, $"{fixture}: red vs mutool {expected}");
        actual.G.Should().BeCloseTo(expected.G, Tolerance, $"{fixture}: green vs mutool {expected}");
        actual.B.Should().BeCloseTo(expected.B, Tolerance, $"{fixture}: blue vs mutool {expected}");
    }

    public void Dispose()
    {
        foreach (var p in _temp) { try { File.Delete(p); } catch { } }
    }
}
