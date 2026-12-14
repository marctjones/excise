using AwesomeAssertions;
using Excise.Core.Document;
using Excise.Rendering.Differential;
using SkiaSharp;
using System;
using System.IO;
using System.Text;
using Xunit;

namespace Excise.Rendering.Tests.Renderer;

/// <summary>
/// #2176: a ShadingType 1 shading whose /BBox is one user unit wide, painted
/// under a 100x CTM, with a 2x2 FunctionType 0 sampled function. The renderer
/// sized its sample grid in user units, so it evaluated the function once and
/// painted one flat colour. Expected colours come from the spec (ISO 32000-2
/// §7.10.2: a sampled function with the default /Order 1 interpolates
/// multilinearly between samples), and the oracle test checks mutool agrees.
/// </summary>
public class FunctionShadingType1Tests
{
    private const int Dpi = 150;
    private const double PageHeight = 842;

    // Samples in x-fastest order: (0,0) gray, (1,0) orange, (0,1) blue, (1,1) light gray.
    private static readonly byte[] Samples =
    {
        0x40, 0x40, 0x40, 0xFF, 0x99, 0x66,
        0x00, 0x66, 0x99, 0xC0, 0xC0, 0xC0,
    };

    private static readonly (double U, double V)[] Probes =
    {
        (0.1, 0.1), (0.9, 0.1), (0.1, 0.9), (0.9, 0.9), (0.5, 0.5),
    };

    [Fact]
    [Trait("Kind", "Unit")]
    public void UnitBBoxUnderScaledCtm_PaintsTheBilinearGradient()
    {
        using var doc = PdfDocument.Open(CreatePdf());
        using var bitmap = new SkiaRenderer().RenderPage(doc.GetPage(1), new RenderOptions { Dpi = Dpi });

        foreach (var (u, v) in Probes)
        {
            var actual = PixelAt(bitmap, u, v);
            var expected = Bilinear(u, v);
            for (var c = 0; c < 3; c++)
            {
                Math.Abs(actual[c] - expected[c]).Should().BeLessThanOrEqualTo(8,
                    $"channel {c} at shading ({u}, {v}) must be the multilinear interpolation of the samples "
                    + $"(expected {expected[0]},{expected[1]},{expected[2]}; got {actual[0]},{actual[1]},{actual[2]})");
            }
        }
    }

    [Fact]
    [Trait("Kind", "Oracle")]
    public void UnitBBoxUnderScaledCtm_MatchesMutool()
    {
        Excise.TestSupport.OracleTools.Require(MutoolReferenceRenderer.IsAvailable,
            "mutool not on PATH — install mupdf-tools");

        var path = Path.Combine(Path.GetTempPath(), $"excise-2176-{Guid.NewGuid():N}.pdf");
        try
        {
            var bytes = CreatePdf();
            File.WriteAllBytes(path, bytes);
            using var reference = MutoolReferenceRenderer.RenderPage(path, 1, Dpi);
            reference.Should().NotBeNull("mutool must render the fixture");

            using var doc = PdfDocument.Open(bytes);
            using var bitmap = new SkiaRenderer().RenderPage(doc.GetPage(1), new RenderOptions { Dpi = Dpi });

            foreach (var (u, v) in Probes)
            {
                var actual = PixelAt(bitmap, u, v);
                var expected = PixelAt(reference!, u, v);
                for (var c = 0; c < 3; c++)
                {
                    Math.Abs(actual[c] - expected[c]).Should().BeLessThanOrEqualTo(12,
                        $"channel {c} at shading ({u}, {v}) must match mutool "
                        + $"(mutool {expected[0]},{expected[1]},{expected[2]}; excise {actual[0]},{actual[1]},{actual[2]})");
                }
            }
        }
        finally
        {
            File.Delete(path);
        }
    }

    private static int[] PixelAt(SKBitmap bitmap, double u, double v)
    {
        var pdfX = 200 + 100 * u;
        var pdfY = 600 + 100 * v;
        var x = (int)(pdfX * Dpi / 72.0);
        var screenY = (int)((PageHeight - pdfY) * Dpi / 72.0);
        var p = bitmap.GetPixel(x, screenY);
        return new int[] { p.Red, p.Green, p.Blue };
    }

    private static int[] Bilinear(double u, double v)
    {
        var result = new int[3];
        for (var c = 0; c < 3; c++)
        {
            double s00 = Samples[c], s10 = Samples[3 + c], s01 = Samples[6 + c], s11 = Samples[9 + c];
            var value = (1 - u) * (1 - v) * s00 + u * (1 - v) * s10 + (1 - u) * v * s01 + u * v * s11;
            result[c] = (int)Math.Round(value);
        }
        return result;
    }

    // Mirrors the Isartor 6-2-3-3-t02 shading: DeviceRGB, /BBox [0 0 1 1], no
    // /Matrix and no /Domain on the shading (defaults: identity, [0 1 0 1]).
    private static byte[] CreatePdf()
    {
        var hex = Convert.ToHexString(Samples) + ">";
        var content = "q\n100 0 0 100 200 600 cm\n0 0 1 1 re W n\n/Sh0 sh\nQ\n";

        var objects = new[]
        {
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 595 842] /Contents 4 0 R "
                + "/Resources << /Shading << /Sh0 << /ShadingType 1 /ColorSpace /DeviceRGB "
                + "/BBox [0 0 1 1] /Function 5 0 R >> >> >> >>",
            $"<< /Length {content.Length} >>\nstream\n{content}endstream",
            "<< /FunctionType 0 /Domain [0 1 0 1] /Range [0 1 0 1 0 1] /Size [2 2] /BitsPerSample 8 "
                + $"/Filter /ASCIIHexDecode /Length {hex.Length} >>\nstream\n{hex}\nendstream",
        };

        var sb = new StringBuilder("%PDF-1.4\n");
        var offsets = new int[objects.Length];
        for (var i = 0; i < objects.Length; i++)
        {
            offsets[i] = sb.Length;
            sb.Append($"{i + 1} 0 obj\n{objects[i]}\nendobj\n");
        }

        var xref = sb.Length;
        sb.Append($"xref\n0 {objects.Length + 1}\n0000000000 65535 f \n");
        foreach (var offset in offsets)
            sb.Append($"{offset:D10} 00000 n \n");
        sb.Append($"trailer\n<< /Root 1 0 R /Size {objects.Length + 1} >>\nstartxref\n{xref}\n%%EOF\n");
        return Encoding.ASCII.GetBytes(sb.ToString());
    }
}
