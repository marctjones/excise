using System;
using System.IO;
using System.Text;
using AwesomeAssertions;
using Excise.Core.Document;
using Excise.ReferenceTools;
using Excise.TestSupport;
using SkiaSharp;
using Xunit;

namespace Excise.Rendering.Tests.Graphics;

/// <summary>
/// ISO 32000-2 §8.7.4.5.3-4: an axial or radial shading paints s on [0, 1],
/// plus s &lt; 0 and s &gt; 1 only where /Extend enables them; /Extend
/// defaults to [false false]. Radial: a point takes the LARGEST s in that range
/// whose blend circle passes through it. Expected colours are computed from
/// that rule (DeviceRGB red -> blue, so colour(s) = (1 - s, 0, s)), not from
/// excise. #2209 (axial ignored /Extend), #2217 (radial approximated it with
/// two circle clips that fit only a growing sphere).
/// </summary>
[Trait("Kind", "Unit")]
public class ShadingExtendTests
{
    private const string RedToBlue = "<< /FunctionType 2 /Domain [0 1] /C0 [1 0 0] /C1 [0 0 1] /N 1 >>";
    private const string Cone = "80 100 60 320 100 15";
    private const string Shrink = "200 100 80 200 100 20";
    private const string Axis = "100 0 300 0";

    // s < 0 or s > 1 everywhere a point is "null": nothing painted, page stays white.
    [Theory]
    // #2209 axial, sampled before, inside and past the axis.
    [InlineData(2, Axis, "", 50, 100, null)]
    [InlineData(2, Axis, "", 200, 100, 0.5)]
    [InlineData(2, Axis, "", 350, 100, null)]
    [InlineData(2, Axis, "/Extend [true false]", 50, 100, 0.0)]
    [InlineData(2, Axis, "/Extend [true false]", 350, 100, null)]
    [InlineData(2, Axis, "/Extend [false true]", 50, 100, null)]
    [InlineData(2, Axis, "/Extend [false true]", 350, 100, 1.0)]
    [InlineData(2, Axis, "/Extend [true true]", 50, 100, 0.0)]
    [InlineData(2, Axis, "/Extend [true true]", 350, 100, 1.0)]
    // A zero-length axis defines no s: MuPDF and Ghostscript paint nothing.
    [InlineData(2, "200 100 200 100", "", 200, 100, null)]
    [InlineData(2, "200 100 200 100", "/Extend [true true]", 50, 100, null)]
    // #2217 cone, circles side by side. (330,100) lies on s = 0.974 and
    // s = 1.088; the colour is the larger one IN RANGE, 0.974 (the far half
    // of the end disk). (100,100): s = -0.205 and 0.281. (10,100): s = -0.667
    // and -0.035, so only an extended start paints it.
    [InlineData(3, Cone, "", 330, 100, 0.974)]
    [InlineData(3, Cone, "", 100, 100, 0.281)]
    [InlineData(3, Cone, "", 200, 100, 0.632)] // s = 0.308 and 0.632
    [InlineData(3, Cone, "", 10, 100, null)]
    [InlineData(3, Cone, "/Extend [true false]", 10, 100, 0.0)]
    [InlineData(3, Cone, "/Extend [true false]", 330, 100, 0.974)]
    [InlineData(3, Cone, "/Extend [false true]", 10, 100, null)]
    [InlineData(3, Cone, "/Extend [false true]", 330, 100, 1.0)]
    // #2217 shrinking concentric sphere: distance d from the centre is on
    // s = (80 - d) / 60. d = 50 -> 0.5; d = 10 -> 1.17; d = 90 -> -0.17.
    [InlineData(3, Shrink, "", 250, 100, 0.5)]
    [InlineData(3, Shrink, "", 210, 100, null)]
    [InlineData(3, Shrink, "", 290, 100, null)]
    [InlineData(3, Shrink, "/Extend [false true]", 210, 100, 1.0)]
    [InlineData(3, Shrink, "/Extend [true false]", 290, 100, 0.0)]
    [InlineData(3, Shrink, "/Extend [true false]", 210, 100, null)]
    // Growing sphere, the case the old clips did fit: keep it right.
    [InlineData(3, "200 100 20 200 100 80", "", 250, 100, 0.5)]
    [InlineData(3, "200 100 20 200 100 80", "", 290, 100, null)]
    [InlineData(3, "200 100 20 200 100 80", "", 210, 100, null)]
    public void ShShading_PaintsExactlyTheEnabledParameterRange(
        int type, string coords, string extend, int pdfX, int pdfY, double? s)
    {
        var shading = $"<< /ShadingType {type} /ColorSpace /DeviceRGB /Coords [{coords}] {extend} /Function {RedToBlue} >>";
        using var bitmap = Render(BuildPdf(shading, "/S1 sh", pattern: false));

        AssertColour(bitmap, pdfX, pdfY, s, $"type {type} [{coords}] {extend}");
    }

    /// <summary>
    /// A shading pattern goes through the same functions under a pattern
    /// /Matrix [0.5 0 0 0.5 100 50] and a 2x CTM (which the pattern ignores:
    /// it maps to the page's default space). Shading point (x, y) is page
    /// point (100 + x/2, 50 + y/2).
    /// </summary>
    [Theory]
    [InlineData(2, Axis, 125, 100, null)]   // shading x = 50, before the axis
    [InlineData(2, Axis, 200, 100, 0.5)]    // shading x = 200
    [InlineData(2, Axis, 275, 100, null)]   // shading x = 350, past the axis
    [InlineData(3, Cone, 265, 100, 0.974)]  // shading (330, 100)
    [InlineData(3, Cone, 150, 100, 0.281)]  // shading (100, 100)
    [InlineData(3, Cone, 105, 100, null)]   // shading (10, 100)
    public void ShadingPatternFill_PaintsExactlyTheEnabledParameterRange(
        int type, string coords, int pdfX, int pdfY, double? s)
    {
        var shading = $"<< /ShadingType {type} /ColorSpace /DeviceRGB /Coords [{coords}] /Function {RedToBlue} >>";
        using var bitmap = Render(BuildPdf(shading, "2 0 0 2 0 0 cm /Pattern cs /P1 scn 0 0 200 100 re f", pattern: true));

        AssertColour(bitmap, pdfX, pdfY, s, $"pattern type {type} [{coords}]");
    }

    private static void AssertColour(SKBitmap bitmap, int pdfX, int pdfY, double? s, string what)
    {
        // 72 dpi on a 400 x 200 page: one pixel per unit, screenY = 200 - pdfY.
        var pixel = bitmap.GetPixel(pdfX, 200 - pdfY);
        if (s is null)
        {
            pixel.Should().Be(SKColors.White, $"{what}: s at ({pdfX}, {pdfY}) is outside the enabled range, nothing is painted");
            return;
        }

        var red = (int)Math.Round((1 - s.Value) * 255);
        var blue = (int)Math.Round(s.Value * 255);
        ((int)pixel.Red).Should().BeInRange(red - 12, red + 12, $"{what}: red at ({pdfX}, {pdfY}), s = {s}");
        ((int)pixel.Green).Should().BeLessThan(12, $"{what}: green at ({pdfX}, {pdfY})");
        ((int)pixel.Blue).Should().BeInRange(blue - 12, blue + 12, $"{what}: blue at ({pdfX}, {pdfY}), s = {s}");
    }

    internal static SKBitmap Render(byte[] pdf)
    {
        using var doc = PdfDocument.Open(pdf);
        return new SkiaRenderer().RenderPage(doc.GetPage(1),
            new RenderOptions { Dpi = 72, BackgroundColor = SKColors.White });
    }

    internal static byte[] BuildPdf(string shading, string content, bool pattern)
    {
        var resources = pattern ? "/Pattern << /P1 6 0 R >>" : "/Shading << /S1 5 0 R >>";
        var objects = new System.Collections.Generic.List<string>
        {
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            $"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 400 200] /Resources << {resources} >> /Contents 4 0 R >>",
            $"<< /Length {content.Length} >>\nstream\n{content}\nendstream",
            shading,
        };
        if (pattern)
            objects.Add("<< /Type /Pattern /PatternType 2 /Shading 5 0 R /Matrix [0.5 0 0 0.5 100 50] >>");

        var pdf = new StringBuilder("%PDF-1.7\n");
        var offsets = new int[objects.Count];
        for (var i = 0; i < objects.Count; i++)
        {
            offsets[i] = pdf.Length;
            pdf.Append($"{i + 1} 0 obj\n{objects[i]}\nendobj\n");
        }

        var xref = pdf.Length;
        pdf.Append($"xref\n0 {objects.Count + 1}\n0000000000 65535 f \n");
        foreach (var offset in offsets)
            pdf.Append($"{offset:D10} 00000 n \n");
        pdf.Append($"trailer\n<< /Size {objects.Count + 1} /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF\n");
        return Encoding.ASCII.GetBytes(pdf.ToString());
    }
}

/// <summary>#2209 / #2217 fixtures against MuPDF, an independent renderer.</summary>
[Trait("Kind", "Oracle")]
public class ShadingExtendOracleTests
{
    private const string RedToBlue = "<< /FunctionType 2 /Domain [0 1] /C0 [1 0 0] /C1 [0 0 1] /N 1 >>";
    private const string Cone = "80 100 60 320 100 15";
    private const string Shrink = "200 100 80 200 100 20";
    private const string Axis = "100 0 300 0";

    /// <summary>
    /// The whole page against MuPDF, an independent renderer, for every
    /// geometry and /Extend combination above.
    /// </summary>
    [Theory]
    [InlineData(2, Axis, "")]
    [InlineData(2, Axis, "/Extend [true false]")]
    [InlineData(2, Axis, "/Extend [false true]")]
    [InlineData(2, "100 50 300 150", "")]
    [InlineData(3, Cone, "")]
    [InlineData(3, Cone, "/Extend [true false]")]
    [InlineData(3, Cone, "/Extend [false true]")]
    [InlineData(3, Cone, "/Extend [true true]")]
    [InlineData(3, Shrink, "")]
    [InlineData(3, Shrink, "/Extend [true false]")]
    [InlineData(3, Shrink, "/Extend [false true]")]
    [InlineData(3, "180 100 80 230 100 20", "")]
    [InlineData(3, "150 100 0 200 100 80", "")]
    public void ShShading_MatchesMuPdf(int type, string coords, string extend)
    {
        OracleTools.Require(MutoolReferenceRenderer.IsAvailable, "mutool not installed [requires: tool:mutool]");
        var shading = $"<< /ShadingType {type} /ColorSpace /DeviceRGB /Coords [{coords}] {extend} /Function {RedToBlue} >>";
        var path = Path.Combine(Path.GetTempPath(), $"shading-extend-{Guid.NewGuid():N}.pdf");
        File.WriteAllBytes(path, ShadingExtendTests.BuildPdf(shading, "/S1 sh", pattern: false));
        try
        {
            using var reference = MutoolReferenceRenderer.RenderPage(path, 1, 72)!;
            using var excise = ShadingExtendTests.Render(File.ReadAllBytes(path));

            var differing = 0;
            for (var y = 0; y < reference.Height; y++)
                for (var x = 0; x < reference.Width; x++)
                {
                    var a = reference.GetPixel(x, y);
                    var b = excise.GetPixel(x, y);
                    if (Math.Abs(a.Red - b.Red) + Math.Abs(a.Green - b.Green) + Math.Abs(a.Blue - b.Blue) > 80)
                        differing++;
                }

            // Edge anti-aliasing differs by about 0.5% of the page; a wrong
            // region (the defects) differs by 20% or more.
            ((double)differing / (reference.Width * reference.Height)).Should().BeLessThan(0.02,
                $"type {type} [{coords}] {extend} must cover what MuPDF covers");
        }
        finally
        {
            File.Delete(path);
        }
    }
}
