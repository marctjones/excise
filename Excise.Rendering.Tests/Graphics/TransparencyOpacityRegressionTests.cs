using System.Text;
using AwesomeAssertions;
using Excise.Core.Document;
using SkiaSharp;
using Xunit;

namespace Excise.Rendering.Tests.Graphics;

/// <summary>
/// #2172: three transparency fixtures painted a different opacity from every
/// reference renderer, each for its own reason. Every expectation here is
/// derived from ISO 32000-2, not from an earlier excise render:
///
/// <list type="bullet">
/// <item>§11.4.7: the page group is composited with the paper as
/// <c>C = (1 - αg) × W + αg × Cg</c>. On a <c>/CS /DeviceCMYK</c> page a
/// <c>/ca 0.5</c> black fill therefore equals an opaque <c>K = 0.5</c> fill.
/// excise wrote <c>Cg</c> without <c>αg</c> and drew it solid black (veraPDF
/// 6-2-10-t03-fail-g).</item>
/// <item>§11.6.5.1: an <c>/S /Alpha</c> soft mask is the group's alpha, so an
/// opaque mask shape of any colour reveals the object fully. excise read the
/// luminosity of <c>0 0.4 0.6 rg</c> (0.33) instead (Isartor 6-4-t01-fail-a).</item>
/// <item>§11.6.4.3: the graphics state's soft mask applies to images too.
/// excise never applied it to an image XObject (veraPDF 6-2-10-t07-fail-c) or
/// to the <c>sh</c> operator (pdf.js issue18956),
/// and the mask group is placed by the CTM at <c>gs</c> time (§11.6.5.1), not
/// the image's <c>cm</c>.</item>
/// </list>
/// </summary>
[Trait("Kind", "Unit")]
public sealed class TransparencyOpacityRegressionTests
{
    private const int PageSize = 100;

    [Theory]
    [InlineData("")]            // the initial fill colour: DeviceGray black (§8.4.1)
    [InlineData("0 0 0 1 k ")]  // the same black as explicit DeviceCMYK
    public void DeviceCmykPageGroup_HalfAlphaBlack_EqualsOpaqueHalfBlack(string fillColour)
    {
        var content =
            $"q /GA gs {fillColour}10 10 30 80 re f Q\n" +
            "0 0 0 0.5 k 60 10 30 80 re f\n";
        using var bmp = Render(Pdf(
            content,
            "/ExtGState << /GA << /ca 0.5 >> >>",
            "/Group << /S /Transparency /CS /DeviceCMYK >>"));

        var halfAlpha = bmp.GetPixel(25, 50);
        var opaqueHalf = bmp.GetPixel(75, 50);
        MaxChannelDelta(halfAlpha, opaqueHalf).Should().BeLessThanOrEqualTo(2,
            $"§11.4.7: black at alpha 0.5 composited with white paper in the CMYK page group is " +
            $"K = 0.5, which is {opaqueHalf}; it rendered {halfAlpha}");
        // Absolute bound from the references for this same page: mutool draws
        // the half-alpha square (146,144,145), pdftocairo (127,127,127). The
        // bug drew it about (35,31,32).
        halfAlpha.Red.Should().BeInRange(119, 154, "the references draw this square mid grey");
        halfAlpha.Green.Should().BeInRange(119, 152, "the references draw this square mid grey");
        halfAlpha.Blue.Should().BeInRange(119, 153, "the references draw this square mid grey");
        bmp.GetPixel(50, 50).Should().Be(SKColors.White, "the gap between the squares is bare paper");
    }

    [Fact]
    public void AlphaSoftMask_OpaqueColouredMaskShape_RevealsTheFillCompletely()
    {
        // The mask group paints an opaque blue-green rectangle over the LEFT half.
        // Its luminosity is about 0.33; its alpha is 1.
        const string maskForm = "0 0.4 0.6 rg 0 0 50 100 re f";
        using var bmp = Render(Pdf(
            "/GS gs 1 0 0 rg 0 0 100 100 re f",
            "/ExtGState << /GS << /SMask << /Type /Mask /S /Alpha /G 5 0 R >> >> >>",
            pageExtra: "",
            extra: new[]
            {
                (5, "/Type /XObject /Subtype /Form /BBox [0 0 100 100] " +
                    "/Group << /S /Transparency /CS /DeviceRGB >>", maskForm),
            }));

        MaxChannelDelta(bmp.GetPixel(25, 50), new SKColor(255, 0, 0)).Should().BeLessThanOrEqualTo(1,
            "§11.6.5.1: an /Alpha mask is the group's alpha, 1 under an opaque shape whatever its colour");
        bmp.GetPixel(75, 50).Should().Be(SKColors.White,
            "outside the mask shape the group alpha is 0, so the fill is hidden");
    }

    [Fact]
    public void ImageXObject_UnderGraphicsStateLuminositySoftMask_IsMasked()
    {
        // A one-pixel red image stretched over the page; the luminosity mask is
        // black (0) on the left half and white (1) on the right half.
        const string maskForm = "0 g 0 0 50 100 re f 1 g 50 0 50 100 re f";
        using var bmp = Render(Pdf(
            "q /GS gs 100 0 0 100 0 0 cm /Im Do Q",
            "/ExtGState << /GS << /SMask << /Type /Mask /S /Luminosity /G 5 0 R >> >> >> " +
            "/XObject << /Im 6 0 R >>",
            pageExtra: "",
            extra: new[]
            {
                (5, "/Type /XObject /Subtype /Form /BBox [0 0 100 100] " +
                    "/Group << /S /Transparency /CS /DeviceRGB >>", maskForm),
                (6, "/Type /XObject /Subtype /Image /Width 1 /Height 1 /ColorSpace /DeviceRGB " +
                    "/BitsPerComponent 8 /Filter /ASCIIHexDecode", "FF0000>"),
            }));

        bmp.GetPixel(25, 50).Should().Be(SKColors.White,
            "§11.6.4.3: where the luminosity mask is 0 the image is hidden");
        MaxChannelDelta(bmp.GetPixel(75, 50), new SKColor(255, 0, 0)).Should().BeLessThanOrEqualTo(1,
            "where the luminosity mask is 1 the image shows at full strength");
    }

    [Fact]
    public void ShadingOperator_UnderGraphicsStateLuminositySoftMask_IsMasked()
    {
        // A flat red axial shading painted with `sh` after a `cm`, through the
        // same black-left / white-right luminosity mask (pdf.js issue18956's shape).
        const string maskForm = "0 g 0 0 50 100 re f 1 g 50 0 50 100 re f";
        using var bmp = Render(Pdf(
            "q /GS gs 1 0 0 1 0 0 cm /Sh sh Q",
            "/ExtGState << /GS << /SMask << /Type /Mask /S /Luminosity /G 5 0 R >> >> >> " +
            "/Shading << /Sh << /ShadingType 2 /ColorSpace /DeviceRGB /Coords [0 0 100 0] " +
            "/Function << /FunctionType 2 /Domain [0 1] /C0 [1 0 0] /C1 [1 0 0] /N 1 >> >> >>",
            pageExtra: "",
            extra: new[]
            {
                (5, "/Type /XObject /Subtype /Form /BBox [0 0 100 100] " +
                    "/Group << /S /Transparency /CS /DeviceRGB >>", maskForm),
            }));

        bmp.GetPixel(25, 50).Should().Be(SKColors.White,
            "§11.6.4.3: where the luminosity mask is 0 the shading is hidden");
        MaxChannelDelta(bmp.GetPixel(75, 50), new SKColor(255, 0, 0)).Should().BeLessThanOrEqualTo(1,
            "where the luminosity mask is 1 the shading shows at full strength");
    }

    /// <summary>
    /// A shape or text filled with a gradient was painted at full strength, while strokes with
    /// the same gradient and the sh operator were masked. mutool masks them all.
    /// </summary>
    [Theory]
    [InlineData("/Pattern cs /P scn 0 0 100 100 re f")]
    [InlineData("/Pattern cs /P scn 0 G 1 w 0 0 100 100 re B")]
    [InlineData("/Pattern cs /P scn q 100 0 0 100 0 0 cm BI /W 1 /H 1 /IM true /BPC 1 ID \0 EI Q")]
    public void GradientFill_UnderGraphicsStateLuminositySoftMask_IsMasked(string fill)
    {
        const string maskForm = "0 g 0 0 50 100 re f 1 g 50 0 50 100 re f";
        using var bmp = Render(Pdf(
            "/GS gs " + fill,
            "/ExtGState << /GS << /SMask << /Type /Mask /S /Luminosity /G 5 0 R >> >> >> " +
            "/Pattern << /P << /PatternType 2 /Shading << /ShadingType 2 /ColorSpace /DeviceRGB /Coords [0 0 100 0] " +
            "/Function << /FunctionType 2 /Domain [0 1] /C0 [1 0 0] /C1 [1 0 0] /N 1 >> >> >> >>",
            pageExtra: "",
            extra: new[]
            {
                (5, "/Type /XObject /Subtype /Form /BBox [0 0 100 100] " +
                    "/Group << /S /Transparency /CS /DeviceRGB >>", maskForm),
            }));

        bmp.GetPixel(25, 50).Should().Be(SKColors.White, "the mask is 0 there");
        MaxChannelDelta(bmp.GetPixel(75, 50), new SKColor(255, 0, 0)).Should().BeLessThanOrEqualTo(1,
            "the mask is 1 there");
    }

    [Fact]
    public void ImageWithCoarserSoftMaskImage_KeepsTheImageResolution()
    {
        // §8.9.5: the image and its /SMask are each mapped onto the unit square
        // at their own resolution. A 2x1 red|blue image with a 1x1 mask at
        // half alpha must still show red on the left and blue on the right.
        // Composing at the mask's 1x1 grid kept one image sample for the whole
        // image (Isartor 6-4-t01-fail-b: a 64x64 image under a 2x2 mask).
        using var bmp = Render(Pdf(
            "q 100 0 0 100 0 0 cm /Im Do Q",
            "/XObject << /Im 5 0 R >>",
            pageExtra: "",
            extra: new[]
            {
                (5, "/Type /XObject /Subtype /Image /Width 2 /Height 1 /ColorSpace /DeviceRGB " +
                    "/BitsPerComponent 8 /SMask 6 0 R /Filter /ASCIIHexDecode", "FF00000000FF>"),
                (6, "/Type /XObject /Subtype /Image /Width 1 /Height 1 /ColorSpace /DeviceGray " +
                    "/BitsPerComponent 8 /Filter /ASCIIHexDecode", "80>"),
            }));

        var left = bmp.GetPixel(25, 50);
        var right = bmp.GetPixel(75, 50);
        left.Red.Should().Be(255, "the left image sample is red, over white paper");
        left.Blue.Should().BeInRange(120, 135, "half-alpha red over white has blue about 127");
        right.Blue.Should().Be(255, "the right image sample is blue, over white paper");
        right.Red.Should().BeInRange(120, 135, "half-alpha blue over white has red about 127");
    }

    [Fact]
    public void MaskedImage_OnDeviceCmykPage_DoesNotLeakIntoTheCmykBackdrop()
    {
        // The masked-out half of the image must contribute nothing, so a later
        // half-alpha black fill over it composites with bare paper. Before the
        // image was contained in the mask layer, the CMYK backdrop held the
        // UNMASKED red image and the fill blended with it.
        const string maskForm = "0 g 0 0 50 100 re f 1 g 50 0 50 100 re f";
        const string resources =
            "/ExtGState << /GS << /SMask << /Type /Mask /S /Luminosity /G 5 0 R >> >> /GA << /ca 0.5 >> >> " +
            "/XObject << /Im 6 0 R >>";
        const string cmykGroup = "/Group << /S /Transparency /CS /DeviceCMYK >>";
        var extra = new[]
        {
            (5, "/Type /XObject /Subtype /Form /BBox [0 0 100 100] " +
                "/Group << /S /Transparency /CS /DeviceRGB >>", maskForm),
            (6, "/Type /XObject /Subtype /Image /Width 1 /Height 1 /ColorSpace /DeviceRGB " +
                "/BitsPerComponent 8 /Filter /ASCIIHexDecode", "FF0000>"),
        };
        const string fill = "q /GA gs 0 0 0 1 k 10 10 80 30 re f Q";

        using var withImage = Render(Pdf("q /GS gs 100 0 0 100 0 0 cm /Im Do Q " + fill, resources, cmykGroup, extra));
        using var withoutImage = Render(Pdf(fill, resources, cmykGroup, extra));

        MaxChannelDelta(withImage.GetPixel(25, 80), withoutImage.GetPixel(25, 80)).Should().BeLessThanOrEqualTo(1,
            "where the luminosity mask is 0 the image is not painted, so nothing of it may reach the " +
            "CMYK backdrop the later fill blends with (mutool draws (146,144,145) here)");
    }

    /// <summary>
    /// ISO 32000-2 §11.7.4.4: fill and stroke are one knockout group, so the fill does not show
    /// through the inner half of a transparent or blended stroke (#2867). Ghostscript and mutool
    /// give the stroke one color over its whole width.
    /// </summary>
    [Theory]
    [InlineData("/CA 0.5", "", 35, 55, 128, 128, 255)]
    [InlineData("/BM /Multiply", "", 35, 55, 0, 0, 255)]
    // A gap in the dashes shows the fill, as does the middle of the shape.
    [InlineData("/CA 0.5", "[20 20] 0 d", 35, 45, 255, 255, 0)]
    [InlineData("/CA 0.5", "", 50, 50, 255, 255, 0)]
    // An opaque stroke covers its fill, as ever.
    [InlineData("/CA 1", "", 35, 55, 0, 0, 255)]
    public void FillAndStroke_FillDoesNotShowThroughTheStroke(
        string state, string dash, int x, int y, byte r, byte g, byte b)
    {
        // The left edge's stroke covers x 20 to 40, and the fill starts at 30.
        var content = $"/GX gs 1 1 0 rg 0 0 1 RG 20 w {dash} 30 30 40 40 re B";
        using var bitmap = Render(Pdf(content, $"/ExtGState << /GX << {state} >> >>", pageExtra: ""));

        var pixel = bitmap.GetPixel(x, PageSize - y);
        MaxChannelDelta(pixel, new SKColor(r, g, b)).Should().BeLessThanOrEqualTo(2, $"pixel is {pixel}");
    }

    // ── fixture ──────────────────────────────────────────────────────────────

    private static byte[] Pdf(string content, string resources, string pageExtra,
        params (int Number, string Dictionary, string Stream)[] extra)
    {
        var objects = new List<(int Number, string Body)>
        {
            (1, "<< /Type /Catalog /Pages 2 0 R >>"),
            (2, "<< /Type /Pages /Kids [3 0 R] /Count 1 >>"),
            (3, $"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 {PageSize} {PageSize}] /Contents 4 0 R " +
                $"{pageExtra} /Resources << {resources} >> >>"),
            (4, $"<< /Length {content.Length} >>\nstream\n{content}\nendstream"),
        };
        foreach (var (number, dictionary, stream) in extra)
            objects.Add((number, $"<< {dictionary} /Length {stream.Length} >>\nstream\n{stream}\nendstream"));

        var sb = new StringBuilder("%PDF-1.7\n");
        var offsets = new int[objects.Count + 1];
        foreach (var (number, body) in objects)
        {
            offsets[number] = sb.Length;
            sb.Append(number).Append(" 0 obj\n").Append(body).Append("\nendobj\n");
        }

        var xref = sb.Length;
        sb.Append("xref\n0 ").Append(objects.Count + 1).Append("\n0000000000 65535 f \n");
        for (var i = 1; i <= objects.Count; i++)
            sb.Append(offsets[i].ToString("D10")).Append(" 00000 n \n");
        sb.Append("trailer\n<< /Size ").Append(objects.Count + 1)
            .Append(" /Root 1 0 R >>\nstartxref\n").Append(xref).Append("\n%%EOF");
        return Encoding.ASCII.GetBytes(sb.ToString());
    }

    private static SKBitmap Render(byte[] pdf)
    {
        using var doc = PdfDocument.Open(pdf);
        return new SkiaRenderer().RenderPage(doc.GetPage(1),
            new RenderOptions { Dpi = 72, AntiAlias = false, BackgroundColor = SKColors.White });
    }

    private static int MaxChannelDelta(SKColor a, SKColor b) =>
        Math.Max(Math.Abs(a.Red - b.Red), Math.Max(Math.Abs(a.Green - b.Green), Math.Abs(a.Blue - b.Blue)));
}
