using System.Text;
using AwesomeAssertions;
using Excise.Core.Document;
using SkiaSharp;
using Xunit;

namespace Excise.Rendering.Tests.Color;

/// <summary>
/// A transparency group on a DeviceCMYK page paints only inside the clip in force at its
/// <c>Do</c> (ISO 32000-2 §8.5.4), as mutool, Ghostscript and Poppler draw it. The group is drawn
/// by a context of its own, whose canvas doesn't have that clip.
/// </summary>
[Trait("Kind", "Unit")]
public class CmykGroupClipTests
{
    private const string OwnGroup = "/S /Transparency";
    private const string CmykGroup = "/S /Transparency /CS /DeviceCMYK";
    private const string KnockoutGroup = "/S /Transparency /I true /K true";

    // Clips that leave (60, 50) painted and (160, 30), counted from the top left, not.
    private const string Rectangle = "20 20 100 60 re W n";
    private const string Triangle = "20 10 m 180 10 l 20 90 l h W n";
    private const string TwoBoxes = "20 20 60 60 re 190 5 5 5 re W n";

    [Theory]
    [InlineData(OwnGroup, "/ca .5", Rectangle)]
    [InlineData(OwnGroup, "/ca .5", Triangle)]
    [InlineData(OwnGroup, "/ca .5", TwoBoxes)]
    [InlineData(OwnGroup, "/BM /Multiply", Triangle)]
    [InlineData(CmykGroup, "", Rectangle)]
    [InlineData(CmykGroup, "", Triangle)]
    [InlineData(CmykGroup, "/ca .5", Rectangle)]
    [InlineData(CmykGroup, "/ca .5", TwoBoxes)]
    [InlineData(KnockoutGroup, "/ca .5", Triangle)]
    public void AGroup_PaintsOnlyInsideTheClip(string group, string invocation, string clip)
    {
        using var page = Render(group, invocation, clip);

        page.GetPixel(60, 50).Red.Should().BeLessThan(200, "the group is painted inside the clip");
        page.GetPixel(160, 30).Should().Be(SKColors.White, "the clip leaves this out");
    }

    [Fact]
    public void ASoftMaskedGroup_PaintsOnlyInsideTheClip()
    {
        using var page = Render(OwnGroup, "/SMask << /S /Luminosity /G 7 0 R >>", Triangle);

        page.GetPixel(60, 50).Red.Should().BeLessThan(200);
        page.GetPixel(160, 30).Should().Be(SKColors.White);
    }

    /// <summary>The clipped group sits in a knockout group, which Skia draws in a layer of its own.</summary>
    [Theory]
    [InlineData("/Y Do")]
    [InlineData("1 0 0 0 k /M gs 0 0 200 100 re f")]
    public void PaintInsideALayer_PaintsOnlyInsideTheClip(string paint)
    {
        using var page = Render("/S /Transparency /CS /DeviceRGB /K true", "", "0 0 200 100 re W n",
            $"0 0 0 1 k 0 0 200 100 re f {Triangle} {paint}");

        page.GetPixel(60, 50).Blue.Should().BeGreaterThan(150, "the cyan is painted inside the clip");
        page.GetPixel(160, 30).Blue.Should().BeLessThan(60, "the black around the clip stays");
        page.GetPixel(60, 50).Red.Should().BeLessThan(150, "the clip itself paints nothing");
    }

    private static SKBitmap Render(string group, string invocation, string clip, string content = "1 0 0 0 k 0 0 200 100 re f")
    {
        string[] bodies =
        [
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 100] /Contents 4 0 R /Resources 5 0 R " +
                "/Group << /S /Transparency /CS /DeviceCMYK >> >>",
            Stream("", $"q {clip} /E gs /X Do Q"),
            $"<< /ExtGState << /E << {invocation} >> /M << /ca .99 >> >> /XObject << /X 6 0 R /Y 8 0 R >> >>",
            Stream($"/Type /XObject /Subtype /Form /BBox [0 0 200 100] /Group << {group} >>", content),
            Stream("/Type /XObject /Subtype /Form /BBox [0 0 200 100] /Group << /S /Transparency /CS /DeviceGray >>",
                "1 g 0 0 200 100 re f"),
            Stream($"/Type /XObject /Subtype /Form /BBox [0 0 200 100] /Group << {CmykGroup} >>", "1 0 0 0 k 0 0 200 100 re f"),
        ];
        var pdf = new StringBuilder("%PDF-1.7\n");
        var offsets = new List<int>();
        for (var i = 0; i < bodies.Length; i++)
        {
            offsets.Add(pdf.Length);
            pdf.Append(i + 1).Append(" 0 obj\n").Append(bodies[i]).Append("\nendobj\n");
        }

        var xref = pdf.Length;
        pdf.Append("xref\n0 ").Append(bodies.Length + 1).Append("\n0000000000 65535 f \n");
        foreach (var offset in offsets)
            pdf.Append(offset.ToString("D10", System.Globalization.CultureInfo.InvariantCulture)).Append(" 00000 n \n");
        pdf.Append("trailer\n<< /Size ").Append(bodies.Length + 1).Append(" /Root 1 0 R >>\nstartxref\n").Append(xref).Append("\n%%EOF");

        using var document = PdfDocument.Open(Encoding.Latin1.GetBytes(pdf.ToString()));
        return new SkiaRenderer().RenderPage(document.GetPage(1), new RenderOptions { Dpi = 72 });
    }

    private static string Stream(string entries, string content) =>
        $"<< {entries} /Length {content.Length} >>\nstream\n{content}\nendstream";
}
