using System.Text;
using AwesomeAssertions;
using Excise.Core.Document;
using Excise.ReferenceTools;
using Excise.Rendering.Verification;
using SkiaSharp;
using Xunit;

namespace Excise.Rendering.Tests.Differential.Overprint;

/// <summary>
/// #2226 and #2253: an image in a <c>/DeviceN [/Black]</c> space (DeviceGray alternate)
/// painted with <c>/op true</c> over an orange fill inside a <c>/CS /DeviceCMYK</c>
/// transparency group, on a page with no page group (#2226) and on a page that is
/// itself a DeviceCMYK group (#2253), with the group invoked plainly or under a soft
/// mask (#2255). Overprint (§8.6.7) changes
/// only the colorants the image names, so K takes the image's tint and the
/// orange's C, M and Y stay: brown. Painting the image through its DeviceGray
/// alternate knocks the orange out: grey. That grey is what Altona's
/// one-patch-per-page p9 strip 4 drew.
///
/// <para>The ExtGState omits <c>/OPM</c> on purpose. The default is 0, and for a
/// Separation or DeviceN colour the overprint rule does not depend on it.</para>
///
/// <para>Judges: mutool and Ghostscript at their defaults. Both overprint here
/// because the group's blending space is DeviceCMYK. The knockout twin of each
/// fixture is checked first, so the oracles are shown to tell the two apart.</para>
/// </summary>
[Trait("Kind", "Oracle")]
public sealed class ProcessColorantImageOverprintOracleTests
{
    private const int Dpi = 72;

    // Device pixels at 72 dpi on the 200 x 200 page (y grows downwards).
    private static readonly (int X, int Y) InsideClip = (100, 130);
    private static readonly (int X, int Y) ImageOutsideClip = (100, 70);
    private static readonly (int X, int Y) OrangeOnly = (30, 30);

    [Theory]
    [InlineData(false, false, false)]
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]
    [InlineData(true, true, false)]
    [InlineData(false, false, true)]
    [InlineData(true, false, true)]
    [InlineData(false, true, true)]
    [InlineData(true, true, true)]
    public void BlackDeviceNImageUnderOverprint_KeepsTheOrangeUnderneath(
        bool nestedLikeAltona, bool deviceCmykPageGroup, bool softMaskedInvocation)
    {
        var overprint = BuildPdf(overprint: true, nestedLikeAltona, deviceCmykPageGroup, softMaskedInvocation);
        var knockout = BuildPdf(overprint: false, nestedLikeAltona, deviceCmykPageGroup, softMaskedInvocation);
        var (mutoolOp, gsOp) = RenderOracles(overprint);
        var (mutoolKo, gsKo) = RenderOracles(knockout);

        // Premise: both oracles draw the overprint differently from the knockout.
        Delta(At(mutoolOp, InsideClip), At(mutoolKo, InsideClip)).Should().BeGreaterThan(60,
            "mutool must tell overprint from knockout before it can judge excise");
        Delta(At(gsOp, InsideClip), At(gsKo, InsideClip)).Should().BeGreaterThan(60,
            "Ghostscript must tell overprint from knockout before it can judge excise");

        using var excise = RenderExcise(overprint);
        foreach (var probe in new[] { InsideClip, ImageOutsideClip, OrangeOnly })
        {
            var actual = At(excise, probe);
            Delta(actual, At(mutoolOp, probe)).Should().BeLessThanOrEqualTo(12,
                "excise {0} at {1} must match mutool {2}", actual, probe, At(mutoolOp, probe));
            Delta(actual, At(gsOp, probe)).Should().BeLessThanOrEqualTo(12,
                "excise {0} at {1} must match Ghostscript {2}", actual, probe, At(gsOp, probe));
        }
    }

    [Theory]
    [InlineData(false, false, false)]
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]
    [InlineData(true, true, false)]
    [InlineData(false, false, true)]
    [InlineData(true, false, true)]
    [InlineData(false, true, true)]
    [InlineData(true, true, true)]
    public void BlackDeviceNImageWithoutOverprint_StillKnocksOut(
        bool nestedLikeAltona, bool deviceCmykPageGroup, bool softMaskedInvocation)
    {
        var knockout = BuildPdf(overprint: false, nestedLikeAltona, deviceCmykPageGroup, softMaskedInvocation);
        var (mutoolKo, _) = RenderOracles(knockout);
        var (mutoolOp, _) = RenderOracles(
            BuildPdf(overprint: true, nestedLikeAltona, deviceCmykPageGroup, softMaskedInvocation));

        // Only the side is asserted. excise paints a knocked-out DeviceN image through
        // its DeviceGray alternate (grey 127), the references paint /Black as process K
        // (grey 146); that difference is not overprint.
        using var excise = RenderExcise(knockout);
        var actual = At(excise, InsideClip);
        Delta(actual, At(mutoolKo, InsideClip)).Should().BeLessThan(Delta(actual, At(mutoolOp, InsideClip)) / 2,
            "without /op the image replaces every colorant: excise {0}, mutool knockout {1}, mutool overprint {2}",
            actual, At(mutoolKo, InsideClip), At(mutoolOp, InsideClip));
    }

    private static SKColor At(SKBitmap bitmap, (int X, int Y) probe) => bitmap.GetPixel(probe.X, probe.Y);

    private static int Delta(SKColor a, SKColor b)
        => Math.Max(Math.Abs(a.Red - b.Red), Math.Max(Math.Abs(a.Green - b.Green), Math.Abs(a.Blue - b.Blue)));

    private static SKBitmap RenderExcise(byte[] pdf)
    {
        using var doc = PdfDocument.Open(pdf);
        return new SkiaRenderer().RenderPage(
            doc.GetPage(1),
            new RenderOptions { Dpi = Dpi, BackgroundColor = SKColors.White });
    }

    private static (SKBitmap Mutool, SKBitmap Ghostscript) RenderOracles(byte[] pdf)
    {
        Excise.TestSupport.OracleTools.Require(MutoolReferenceRenderer.IsAvailable, "mutool not installed");
        Excise.TestSupport.OracleTools.Require(GhostscriptReferenceRenderer.IsAvailable, "ghostscript not installed");

        var path = Path.Combine(Path.GetTempPath(), $"excise-2226-{Guid.NewGuid():N}.pdf");
        File.WriteAllBytes(path, pdf);
        try
        {
            var mutool = MutoolReferenceRenderer.RenderPage(path, 1, Dpi);
            var ghostscript = GhostscriptReferenceRenderer.RenderPage(path, 1, Dpi);
            mutool.Should().NotBeNull("mutool must render the synthetic page");
            ghostscript.Should().NotBeNull("Ghostscript must render the synthetic page");
            return (mutool!, ghostscript!);
        }
        finally
        {
            File.Delete(path);
        }
    }

    /// <summary>
    /// No page /Group unless <paramref name="deviceCmykPageGroup"/>, which makes
    /// the page itself a <c>/CS /DeviceCMYK</c> transparency group (#2253): there
    /// the image reaches the retained CMYK backdrop instead of a Skia layer. An isolated /CS /DeviceCMYK group holds an orange fill and a
    /// 50% <c>/DeviceN [/Black]</c> image clipped to its lower half. With
    /// <paramref name="nestedLikeAltona"/> the fill and image sit one level deeper,
    /// in a non-isolated /CS /DeviceCMYK group invoked under /BM /Multiply, which
    /// is the shape of Altona's form 266 inside 267. With
    /// <paramref name="softMaskedInvocation"/> the page invokes the outer group
    /// under a luminosity <c>/SMask</c> whose group paints 0.8 grey (#2255).
    /// </summary>
    private static byte[] BuildPdf(
        bool overprint, bool nestedLikeAltona, bool deviceCmykPageGroup, bool softMaskedInvocation)
    {
        var paintingForm =
            "0 0.64 1 0 k 20 20 160 160 re f\n" +
            $"q {(overprint ? "/GSop gs " : string.Empty)}40 40 120 60 re W n 120 0 0 120 40 40 cm /Im Do Q\n";
        const string paintingResources =
            "/Resources << /ExtGState << /GSop << /op true /OP true >> >> /XObject << /Im 6 0 R >> >>";
        const string outerForm = "q /GM gs /F2 Do Q\n";
        var content = softMaskedInvocation ? "q /GS gs /F1 Do Q\n" : "q /F1 Do Q\n";
        const string maskForm = "0.8 g 0 0 200 200 re f\n";

        var objects = new List<string>
        {
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 200] /Contents 4 0 R " +
            (deviceCmykPageGroup ? "/Group << /S /Transparency /CS /DeviceCMYK >> " : string.Empty) +
            "/Resources << /XObject << /F1 5 0 R >> " +
            "/ExtGState << /GS << /SMask << /S /Luminosity /G 7 0 R >> >> >> >> >>",
            $"<< /Length {content.Length} >>\nstream\n{content}\nendstream",
            nestedLikeAltona
                ? "<< /Type /XObject /Subtype /Form /BBox [0 0 200 200] " +
                  "/Group << /S /Transparency /CS /DeviceCMYK /I true >> " +
                  "/Resources << /ExtGState << /GM << /BM /Multiply >> >> /XObject << /F2 8 0 R >> >> " +
                  $"/Length {outerForm.Length} >>\nstream\n{outerForm}\nendstream"
                : "<< /Type /XObject /Subtype /Form /BBox [0 0 200 200] " +
                  "/Group << /S /Transparency /CS /DeviceCMYK /I true >> " +
                  $"{paintingResources} /Length {paintingForm.Length} >>\nstream\n{paintingForm}\nendstream",
            "<< /Type /XObject /Subtype /Image /Width 4 /Height 4 /BitsPerComponent 8 " +
            "/ColorSpace [/DeviceN [/Black] /DeviceGray << /FunctionType 2 /Domain [0 1] /C0 [1] /C1 [0] /N 1 >>] " +
            "/Length 16 >>\nstream\n" + new string('\x80', 16) + "\nendstream",
            "<< /Type /XObject /Subtype /Form /BBox [0 0 200 200] /Group << /S /Transparency /CS /DeviceGray >> " +
            $"/Length {maskForm.Length} >>\nstream\n{maskForm}\nendstream",
        };
        if (nestedLikeAltona)
        {
            objects.Add(
                "<< /Type /XObject /Subtype /Form /BBox [0 0 200 200] " +
                "/Group << /S /Transparency /CS /DeviceCMYK /I false >> " +
                $"{paintingResources} /Length {paintingForm.Length} >>\nstream\n{paintingForm}\nendstream");
        }

        var latin1 = Encoding.Latin1;
        var sb = new StringBuilder("%PDF-1.7\n");
        var offsets = new long[objects.Count + 1];
        for (var i = 0; i < objects.Count; i++)
        {
            offsets[i + 1] = latin1.GetByteCount(sb.ToString());
            sb.Append($"{i + 1} 0 obj\n{objects[i]}\nendobj\n");
        }

        var xref = latin1.GetByteCount(sb.ToString());
        sb.Append($"xref\n0 {objects.Count + 1}\n0000000000 65535 f \n");
        for (var i = 1; i <= objects.Count; i++)
            sb.Append($"{offsets[i]:D10} 00000 n \n");
        sb.Append($"trailer\n<< /Root 1 0 R /Size {objects.Count + 1} >>\nstartxref\n{xref}\n%%EOF\n");
        return latin1.GetBytes(sb.ToString());
    }
}
