using System.Text;
using AwesomeAssertions;
using Excise.Core.Document;
using Excise.ReferenceTools;
using Excise.Rendering.Verification;
using SkiaSharp;
using Xunit;

namespace Excise.Rendering.Tests.Differential.Overprint;

/// <summary>
/// #2271: a process-colour paint (DeviceGray, DeviceCMYK, a Separation /Black) painted
/// with overprint on over a spot colour, on a page with no transparency group.
///
/// <para>ISO 32000-2 §8.6.7: painting in a device colour space marks the process
/// colourants of the output device, all four of them, and with overprint on leaves
/// every other colourant undisturbed. A spot ink is such a colourant. So
/// <c>.5 g</c>, or <c>0 0 0 .5 k</c> at /OPM 0, over a spot keeps the spot and sets
/// C, M, Y and K; over a process-CMYK green the same paint replaces the green
/// (all four process colourants are marked). /OPM 1 narrows only DeviceCMYK to its
/// nonzero components. GWG030 (Ghent patch 3.0) draws its failure X exactly this
/// way: the X is invisible when the spot survives.</para>
///
/// <para>Each page holds three backdrops painted without overprint: a
/// <c>/DeviceN [/Black /Spot]</c> at (.5, 1), a <c>/Separation /Spot</c> at 1, and the
/// process green <c>.5 0 1 .5 k</c> those two equal. A band of the source colour then
/// crosses all three under <c>/OP true /op true</c> and /OPM omitted (the spec
/// default, 0), 0 or 1. The knockout twin paints the band with overprint off.</para>
///
/// <para>Judges: mutool and Ghostscript with <c>-dOverprint=/simulate</c>, both of
/// which simulate overprint on an RGB device. Where the judges draw the overprint
/// and the knockout differently, excise must land on the overprint side. Where they
/// do not (the spec says the paint replaces every colourant there), excise must draw
/// exactly its own knockout. Where the judges draw the band invisible, excise must
/// too: that is the GWG030 X.</para>
/// </summary>
[Trait("Kind", "Oracle")]
public sealed class SpotBackdropProcessOverprintOracleTests
{
    private const int Dpi = 72;

    // Device pixels at 72 dpi on the 300 x 100 page (y grows downwards).
    private static readonly (int X, int Y)[] Overlaps = [(50, 50), (150, 50), (250, 50)];
    private static readonly (int X, int Y)[] Backdrops = [(50, 20), (150, 20), (250, 20)];
    private static readonly string[] BackdropNames = ["DeviceN [Black Spot]", "Separation Spot", "process CMYK"];

    public static TheoryData<string, string, bool> Cases()
    {
        var data = new TheoryData<string, string, bool>();
        foreach (var source in new[] { "gray", "cmykK", "sepBlack" })
            foreach (var opm in new[] { "omitted", "0", "1" })
                foreach (var stroke in new[] { false, true })
                    data.Add(source, opm, stroke);
        return data;
    }

    [Theory(Timeout = 120000)]
    [MemberData(nameof(Cases))]
    public void ProcessPaintOverSpot_KeepsTheSpotAndReplacesTheProcessColourants(
        string source, string opm, bool stroke)
    {
        var overprint = BuildPdf(source, opm, stroke, overprint: true);
        var knockout = BuildPdf(source, opm, stroke, overprint: false);
        var (mutoolOp, gsOp) = RenderOracles(overprint);
        var (mutoolKo, gsKo) = RenderOracles(knockout);
        using var exciseOp = RenderExcise(overprint);
        using var exciseKo = RenderExcise(knockout);

        for (var i = 0; i < Overlaps.Length; i++)
        {
            var probe = Overlaps[i];
            var what = $"{source} {(stroke ? "stroke" : "fill")} /OPM {opm} over {BackdropNames[i]}";

            // The two judges must agree before either can judge excise.
            Delta(At(mutoolOp, probe), At(gsOp, probe)).Should().BeLessThanOrEqualTo(16,
                "mutool {0} and Ghostscript {1} must agree on {2}", At(mutoolOp, probe), At(gsOp, probe), what);

            var actual = At(exciseOp, probe);
            if (Delta(At(mutoolOp, probe), At(mutoolKo, probe)) > 40)
            {
                Delta(actual, At(mutoolOp, probe)).Should().BeLessThan(Delta(actual, At(mutoolKo, probe)) / 2,
                    "{0}: excise {1} must sit on mutool's overprint side ({2}), not its knockout ({3})",
                    what, actual, At(mutoolOp, probe), At(mutoolKo, probe));
                Delta(actual, At(gsOp, probe)).Should().BeLessThan(Delta(actual, At(gsKo, probe)) / 2,
                    "{0}: excise {1} must sit on Ghostscript's overprint side ({2}), not its knockout ({3})",
                    what, actual, At(gsOp, probe), At(gsKo, probe));
            }
            else
            {
                Delta(actual, At(exciseKo, probe)).Should().BeLessThanOrEqualTo(3,
                    "{0}: the judges draw overprint as knockout here, so excise {1} must equal its knockout {2}",
                    what, actual, At(exciseKo, probe));
            }

            if (Delta(At(mutoolOp, probe), At(mutoolOp, Backdrops[i])) <= 3 &&
                Delta(At(gsOp, probe), At(gsOp, Backdrops[i])) <= 3)
            {
                Delta(actual, At(exciseOp, Backdrops[i])).Should().BeLessThanOrEqualTo(3,
                    "{0}: the judges draw the band invisible, so excise {1} must equal its backdrop {2}",
                    what, actual, At(exciseOp, Backdrops[i]));
            }
        }

        mutoolOp.Dispose();
        gsOp.Dispose();
        mutoolKo.Dispose();
        gsKo.Dispose();
    }

    /// <summary>
    /// An opaque process paint over the spot erases it (§8.6.7, overprint off). A later
    /// gray overprint must then knock out to grey; the spot must not come back.
    /// </summary>
    [Fact(Timeout = 60000)]
    public void SpotCoveredByAnOpaqueProcessPaint_IsNotResurrectedByALaterOverprint()
    {
        var pdf = BuildPdf("gray", "omitted", stroke: false, overprint: true, coverWithOpaqueYellow: true);
        var knockout = BuildPdf("gray", "omitted", stroke: false, overprint: false, coverWithOpaqueYellow: true);
        var (mutool, gs) = RenderOracles(pdf);
        using var excise = RenderExcise(pdf);
        using var exciseKo = RenderExcise(knockout);

        foreach (var probe in Overlaps)
        {
            Delta(At(mutool, probe), At(gs, probe)).Should().BeLessThanOrEqualTo(16);
            Delta(At(excise, probe), At(exciseKo, probe)).Should().BeLessThanOrEqualTo(3,
                "the yellow erased the spot, so the gray band at {0} knocks out: excise {1}, knockout {2}",
                probe, At(excise, probe), At(exciseKo, probe));
        }

        mutool.Dispose();
        gs.Dispose();
    }

    /// <summary>
    /// The band is clipped to x &lt; 130. Right of the clip the spot backdrop must stay
    /// exactly as painted.
    /// </summary>
    [Fact(Timeout = 60000)]
    public void GrayOverprintOverSpot_HonoursTheClip()
    {
        var pdf = BuildPdf("gray", "omitted", stroke: false, overprint: true, clipBandLeftOf: 130);
        using var excise = RenderExcise(pdf);

        Delta(At(excise, (170, 50)), At(excise, (170, 20))).Should().BeLessThanOrEqualTo(1,
            "the clip excludes x 170, so the spot there is untouched");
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

        var path = Path.Combine(Path.GetTempPath(), $"excise-2271-{Guid.NewGuid():N}.pdf");
        File.WriteAllBytes(path, pdf);
        try
        {
            var mutool = MutoolReferenceRenderer.RenderPage(path, 1, Dpi);
            var gs = GhostscriptReferenceRenderer.TryRenderPageWithOverprintSimulation(path, 1, Dpi);
            mutool.Should().NotBeNull("mutool must render the synthetic page");
            gs.Bitmap.Should().NotBeNull("Ghostscript must render the synthetic page with -dOverprint=/simulate");
            return (mutool!, gs.Bitmap!);
        }
        finally
        {
            File.Delete(path);
        }
    }

    private static byte[] BuildPdf(
        string source,
        string opm,
        bool stroke,
        bool overprint,
        bool coverWithOpaqueYellow = false,
        int? clipBandLeftOf = null)
    {
        var colour = (source, stroke) switch
        {
            ("gray", false) => ".5 g",
            ("gray", true) => ".5 G",
            ("cmykK", false) => "0 0 0 .5 k",
            ("cmykK", true) => "0 0 0 .5 K",
            ("sepBlack", false) => "/SB cs .5 scn",
            ("sepBlack", true) => "/SB CS .5 SCN",
            _ => throw new ArgumentOutOfRangeException(nameof(source)),
        };
        var band = stroke ? "20 w 0 50 m 300 50 l S" : "0 40 300 20 re f";
        var clip = clipBandLeftOf is { } right ? $"0 0 {right} 100 re W n " : string.Empty;
        var content =
            "q /GSko gs /DN cs .5 1 scn 10 10 80 80 re f /SP cs 1 scn 110 10 80 80 re f " +
            ".5 0 1 .5 k 210 10 80 80 re f Q\n" +
            (coverWithOpaqueYellow ? "q /GSko gs 0 0 1 0 k 0 30 300 40 re f Q\n" : string.Empty) +
            $"q {clip}{(overprint ? "/GSop" : "/GSko")} gs {colour} {band} Q\n";
        var opmEntry = opm == "omitted" ? string.Empty : $" /OPM {opm}";

        const string deviceNFunction = "{ dup 0.5 mul exch 0 exch 4 -1 roll }";
        var objects = new List<string>
        {
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 300 100] /Contents 4 0 R " +
            "/Resources << /ExtGState << " +
            $"/GSop << /Type /ExtGState /OP true /op true{opmEntry} >> " +
            "/GSko << /Type /ExtGState /OP false /op false >> >> " +
            "/ColorSpace << /DN [/DeviceN [/Black /Spot] /DeviceCMYK 5 0 R] " +
            "/SP [/Separation /Spot /DeviceCMYK << /FunctionType 2 /Domain [0 1] /C0 [0 0 0 0] /C1 [.5 0 1 0] /N 1 >>] " +
            "/SB [/Separation /Black /DeviceCMYK << /FunctionType 2 /Domain [0 1] /C0 [0 0 0 0] /C1 [0 0 0 1] /N 1 >>] " +
            ">> >> >>",
            $"<< /Length {content.Length} >>\nstream\n{content}\nendstream",
            "<< /FunctionType 4 /Domain [0 1 0 1] /Range [0 1 0 1 0 1 0 1] " +
            $"/Length {deviceNFunction.Length} >>\nstream\n{deviceNFunction}\nendstream",
        };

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
