using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using AwesomeAssertions;
using Excise.Core.Document;
using Excise.Rendering.Differential;
using Excise.TestSupport;
using SkiaSharp;
using Xunit;

namespace Excise.Rendering.Tests.Differential;

/// <summary>
/// #2201 / #1534: inside a <c>/CS /DeviceCMYK</c> transparency group on a page
/// whose own group is DeviceCMYK, text and gray fills are painted by Skia into
/// the group bitmap, while the composite reads colour from the group's CMYK
/// backdrop. That backdrop was synced from the bitmap only when a shading had
/// marked it dirty, so the text and fills composited as an empty backdrop and
/// vanished: every title, label and footer of the placed patches on Ghent
/// V50's test pages. Judged against MuPDF's ink, never excise's own.
/// </summary>
[Trait("Kind", "Oracle")]
public class DeviceCmykGroupTextFoldTests
{
    private const int Dpi = 72;

    [Theory]
    [InlineData("BT 0 g /F1 24 Tf 10 50 Td (Gray text) Tj ET", "gray text")]
    [InlineData("BT /CS0 cs 1 scn /F1 24 Tf 10 50 Td (Registration) Tj ET", "Separation /All text")]
    [InlineData("0 g 10 40 200 30 re f", "gray fill")]
    public void MarksInsideACmykGroupOnACmykPage_AreDrawn(string groupContent, string what)
    {
        OracleTools.Require(MutoolReferenceRenderer.IsAvailable, "mutool not installed [requires: tool:mutool]");
        var path = WriteFixture(groupContent);
        try
        {
            using var reference = MutoolReferenceRenderer.RenderPage(path, 1, Dpi)!;
            using var doc = PdfDocument.Open(path);
            using var excise = new SkiaRenderer().RenderPage(doc.GetPage(1),
                new RenderOptions { Dpi = Dpi, BackgroundColor = SKColors.White });

            var referenceInk = DarkPixels(reference);
            referenceInk.Should().BeGreaterThan(300, $"fixture sanity: MuPDF draws the {what}");
            DarkPixels(excise).Should().BeGreaterThan((int)(referenceInk * 0.8), $"excise must draw the {what} inside the group");
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void GhentV50TestPage_DrawsThePlacedPatchTitles_WhereMuPdfDoes()
    {
        var path = TestRepoLayout.FindFile("test-pdfs", "ghent", "extracted", "patches", "Ghent_PDF_Output_Suite_V50_Patches",
            "Categories", "1-CMYK", "Test pages", "Ghent_PDF-Output-Test-V50_CMYK_X4.pdf");
        Assert.SkipWhen(path == null, "gitignored Ghent corpus not present (Ghent_PDF-Output-Test-V50_CMYK_X4.pdf)."); // [requires: corpus:ghent]
        OracleTools.Require(MutoolStextGeometry.IsAvailable, "mutool not installed [requires: tool:mutool]");
        const int page = 2;

        var boxes = MutoolStextGeometry.Read(path!, page).FindChars("Blend Modes").SelectMany(h => h).ToList();
        boxes.Should().NotBeEmpty("fixture sanity: MuPDF places the patch titles on page 2");

        using var reference = MutoolReferenceRenderer.RenderPage(path!, page, 100)!;
        using var doc = PdfDocument.Open(path!);
        using var excise = new SkiaRenderer().RenderPage(doc.GetPage(page),
            new RenderOptions { Dpi = 100, BackgroundColor = SKColors.White });

        var referenceInk = Ink(reference, boxes, 100);
        referenceInk.Should().BeGreaterThan(0.05, "fixture sanity: MuPDF draws the titles");
        Ink(excise, boxes, 100).Should().BeGreaterThan(referenceInk * 0.5, "excise must draw the placed patch titles, not blank boxes");
    }

    /// <summary>
    /// One page whose group is DeviceCMYK, drawing one isolated DeviceCMYK group
    /// form. <c>/CS0</c> is <c>/Separation /All</c>, as the Ghent patches use.
    /// </summary>
    private static string WriteFixture(string groupContent)
    {
        const string pageContent = "/Fm0 Do";
        var objects = new[]
        {
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 300 120] /Group << /S /Transparency /CS /DeviceCMYK >> " +
                "/Contents 4 0 R /Resources << /XObject << /Fm0 7 0 R >> >> >>",
            $"<< /Length {pageContent.Length} >>\nstream\n{pageContent}\nendstream",
            "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>",
            "[ /Separation /All /DeviceCMYK << /C0 [0 0 0 0] /C1 [1 1 1 1] /Domain [0 1] /FunctionType 2 /N 1 /Range [0 1 0 1 0 1 0 1] >> ]",
            "<< /Type /XObject /Subtype /Form /BBox [0 0 300 120] " +
                "/Group << /S /Transparency /CS /DeviceCMYK /I true /K false >> " +
                $"/Resources << /Font << /F1 5 0 R >> /ColorSpace << /CS0 6 0 R >> >> /Length {groupContent.Length} >>\n" +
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

        var path = Path.Combine(Path.GetTempPath(), $"excise-2201-{Guid.NewGuid():N}.pdf");
        File.WriteAllBytes(path, Encoding.Latin1.GetBytes(pdf.ToString()));
        return path;
    }

    private static int DarkPixels(SKBitmap bmp)
    {
        var dark = 0;
        for (var y = 0; y < bmp.Height; y++)
            for (var x = 0; x < bmp.Width; x++)
            {
                var c = bmp.GetPixel(x, y);
                if (c.Red < 128 && c.Green < 128 && c.Blue < 128) dark++;
            }

        return dark;
    }

    private static double Ink(SKBitmap bmp, IReadOnlyList<VisualRegion> boxes, int dpi)
    {
        var scale = dpi / 72.0;
        int ink = 0, total = 0;
        foreach (var b in boxes)
        {
            for (var y = Math.Max(0, (int)(b.Top * scale)); y < Math.Min(bmp.Height, (int)Math.Ceiling(b.Bottom * scale)); y++)
                for (var x = Math.Max(0, (int)(b.Left * scale)); x < Math.Min(bmp.Width, (int)Math.Ceiling(b.Right * scale)); x++)
                {
                    total++;
                    var c = bmp.GetPixel(x, y);
                    if (c.Red < 160 && c.Green < 160 && c.Blue < 160) ink++;
                }
        }

        return total == 0 ? 0 : (double)ink / total;
    }
}
