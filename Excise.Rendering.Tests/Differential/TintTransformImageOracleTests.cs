using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using AwesomeAssertions;
using Excise.Core.Document;
using Excise.Rendering.Differential;
using Excise.TestSupport;
using SkiaSharp;
using Xunit;

namespace Excise.Rendering.Tests.Differential;

/// <summary>
/// #2231: a 3-component DeviceN image goes through its tint transform per sample, judged
/// by Ghostscript and pdftocairo, never by excise. The image is one row of 128 samples
/// (2i, 128, 128); the Type 4 tint transform is <c>sin(2880 a)</c> on the first colorant
/// into grey, eight periods across the row. excise converted every 3- and 4-component
/// space through a 17-node lattice, whose nodes a = k/16 all land on sin(180 k) = 0: the
/// row came out flat mid-grey where both references draw eight dark and light bands.
/// (pdfjs colorspace_sin/cos/atan, the issue's files, are thresholded curve plots that the
/// lattice smears the same way; mutool draws those blank, so they are not used here.)
/// </summary>
[Trait("Kind", "Oracle")]
public class TintTransformImageOracleTests
{
    private const int Dpi = 72;
    private const int Samples = 128;

    [Fact]
    public void DeviceN_PeriodicType4TintTransform_IsEvaluatedPerSample_AsGhostscriptAndPdftocairoDo()
    {
        OracleTools.Require(GhostscriptReferenceRenderer.IsAvailable, "Ghostscript not installed [requires: tool:gs]");
        OracleTools.Require(PdftocairoReferenceRenderer.IsAvailable, "pdftocairo not installed [requires: tool:pdftocairo]");

        var path = Path.Combine(Path.GetTempPath(), $"excise-2231-{Guid.NewGuid():N}.pdf");
        File.WriteAllBytes(path, BuildPdf());
        try
        {
            using var gs = GhostscriptReferenceRenderer.RenderPage(path, 1, Dpi)!;
            using var cairo = PdftocairoReferenceRenderer.RenderPage(path, 1, Dpi)!;
            using var doc = PdfDocument.Open(path);
            using var excise = new SkiaRenderer().RenderPage(doc.GetPage(1),
                new RenderOptions { Dpi = Dpi, BackgroundColor = SKColors.White });

            // Image space spans x 10..266 pt, 2 pt per sample; y 10..60 pt, row 35 is mid-image.
            const int y = 35;
            int gsMin = 255, gsMax = 0, worst = 0, worstColumn = -1;
            for (var i = 0; i < Samples; i++)
            {
                var x = 10 + (2 * i) + 1;
                var g = gs.GetPixel(x, y);
                var c = cairo.GetPixel(x, y);
                var e = excise.GetPixel(x, y);
                gsMin = Math.Min(gsMin, g.Red);
                gsMax = Math.Max(gsMax, g.Red);
                Distance(g, c).Should().BeLessThanOrEqualTo(8,
                    $"fixture sanity: the references agree at sample {i}: Ghostscript {g}, pdftocairo {c}");
                var d = Distance(e, g);
                if (d > worst)
                    (worst, worstColumn) = (d, i);
            }

            (gsMax - gsMin).Should().BeGreaterThan(200,
                "fixture sanity: Ghostscript draws dark and light bands across the row");
            worst.Should().BeLessThanOrEqualTo(8,
                $"excise must match Ghostscript at every sample; worst at sample {worstColumn}: " +
                $"excise {excise.GetPixel(10 + (2 * worstColumn) + 1, y)}, " +
                $"Ghostscript {gs.GetPixel(10 + (2 * worstColumn) + 1, y)}");
        }
        finally
        {
            File.Delete(path);
        }
    }

    private static int Distance(SKColor a, SKColor b)
        => Math.Max(Math.Abs(a.Red - b.Red), Math.Max(Math.Abs(a.Green - b.Green), Math.Abs(a.Blue - b.Blue)));

    private static byte[] BuildPdf()
    {
        var samples = new byte[Samples * 3];
        for (var i = 0; i < Samples; i++)
        {
            samples[(3 * i) + 0] = (byte)(2 * i);
            samples[(3 * i) + 1] = 128;
            samples[(3 * i) + 2] = 128;
        }

        var function = Ascii("{ pop pop 2880 mul sin 1 add 2 div }");
        var content = Ascii("q 256 0 0 50 10 10 cm /Im0 Do Q");
        var objects = new List<byte[]>
        {
            Ascii("<< /Type /Catalog /Pages 2 0 R >>"),
            Ascii("<< /Type /Pages /Kids [3 0 R] /Count 1 >>"),
            Ascii("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 276 70] " +
                  "/Resources << /XObject << /Im0 5 0 R >> >> /Contents 4 0 R >>"),
            Stream($"<< /Length {content.Length} >>", content),
            Stream($"<< /Type /XObject /Subtype /Image /Width {Samples} /Height 1 /BitsPerComponent 8 " +
                   $"/ColorSpace [/DeviceN [/A /B /C] /DeviceGray 6 0 R] /Length {samples.Length} >>", samples),
            Stream($"<< /FunctionType 4 /Domain [0 1 0 1 0 1] /Range [0 1] /Length {function.Length} >>", function),
        };

        using var output = new MemoryStream();
        output.Write(Ascii("%PDF-1.7\n"));
        var offsets = new List<long>();
        for (var i = 0; i < objects.Count; i++)
        {
            offsets.Add(output.Position);
            output.Write(Ascii($"{i + 1} 0 obj\n"));
            output.Write(objects[i]);
            output.Write(Ascii("\nendobj\n"));
        }

        var xref = output.Position;
        output.Write(Ascii($"xref\n0 {objects.Count + 1}\n0000000000 65535 f \n"));
        foreach (var offset in offsets)
            output.Write(Ascii($"{offset:D10} 00000 n \n"));
        output.Write(Ascii($"trailer\n<< /Size {objects.Count + 1} /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF\n"));
        return output.ToArray();

        static byte[] Stream(string dictionary, byte[] data)
            => [.. Ascii(dictionary + "\nstream\n"), .. data, .. Ascii("\nendstream")];
    }

    private static byte[] Ascii(string text) => Encoding.ASCII.GetBytes(text);
}
