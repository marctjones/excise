using AwesomeAssertions;
using Excise.Objects.ColorSpaces;
using Excise.Rendering.Images.Decoding;
using Excise.Rendering.Transparency;
using Xunit;

namespace Excise.Rendering.Tests.Color;

/// <summary>
/// #2219: the renderer folds RGB paint into DeviceCMYK backdrops and reads it back
/// through its DeviceCMYK preview conversion, so the fold must invert that conversion.
/// Every assertion here is a round trip through the forward the renderer itself uses
/// (<see cref="ImageColorConverter"/> over <see cref="PdfColorSpace.DeviceCMYK"/>, i.e.
/// PDFium's SWOP table), never a table of expected CMYK numbers. Exact greys are the
/// exception by design: they follow the spec's DeviceGray rule (see
/// <see cref="ExactGrey_FoldsToKEqualsOneMinusGrey"/>).
/// </summary>
[Trait("Kind", "Unit")]
public sealed class DeviceCmykInverseTests
{
    private static readonly ImageColorConverter Converter =
        ImageColorConverter.For(PdfColorSpace.DeviceCMYK)!;

    private static (double R, double G, double B) Forward(double c, double m, double y, double k)
    {
        Span<double> values = stackalloc double[4] { c, m, y, k };
        var (r, g, b) = Converter.ToRgb(values);
        return (r / 255.0, g / 255.0, b / 255.0);
    }

    private static DeviceCmykInverse NewInverse() => new(Forward);

    private static (int R, int G, int B) Bytes((double R, double G, double B) rgb)
        => ((int)Math.Round(rgb.R * 255), (int)Math.Round(rgb.G * 255), (int)Math.Round(rgb.B * 255));

    private static int Chroma((int R, int G, int B) c)
        => Math.Max(c.R, Math.Max(c.G, c.B)) - Math.Min(c.R, Math.Min(c.G, c.B));

    private static double DeltaE((int R, int G, int B) a, (int R, int G, int B) b, double lightnessWeight = 1)
    {
        var la = DeviceCmykInverse.ToLab(a.R / 255.0, a.G / 255.0, a.B / 255.0);
        var lb = DeviceCmykInverse.ToLab(b.R / 255.0, b.G / 255.0, b.B / 255.0);
        return 100 * Math.Sqrt(Math.Pow(lightnessWeight * (la.L - lb.L), 2) + Math.Pow(la.A - lb.A, 2) + Math.Pow(la.B - lb.B, 2));
    }

    private static (int R, int G, int B) RoundTrip(DeviceCmykInverse inverse, (int R, int G, int B) rgb)
    {
        var cmyk = inverse.ToDeviceCmyk(rgb.R / 255.0, rgb.G / 255.0, rgb.B / 255.0);
        return Bytes(Forward(cmyk.C, cmyk.M, cmyk.Y, cmyk.K));
    }

    /// <summary>
    /// Every colour the forward draws (a 9^4 grid over CMYK) must come back from
    /// forward(inverse(·)) within CIELAB ΔE 1.5 (one sRGB byte in a dark colour is already about 1; 2.3 is just noticeable side by side); greys
    /// within the neutral blend are the spec's business, not the round trip's. The
    /// <c>k = 1 - max(r, g, b)</c> fold this replaces was off by up to ΔE 25 here.
    /// </summary>
    [Fact]
    public void ColoursTheForwardDraws_RoundTripWithinDeltaEOneAndAHalf()
    {
        var inverse = NewInverse();
        var worst = 0.0;
        var worstAt = "";
        const int steps = 8;
        for (var c = 0; c <= steps; c++)
            for (var m = 0; m <= steps; m++)
                for (var y = 0; y <= steps; y++)
                    for (var k = 0; k <= steps; k++)
                    {
                        var rgb = Bytes(Forward(c / (double)steps, m / (double)steps, y / (double)steps, k / (double)steps));
                        if (Chroma(rgb) < DeviceCmykInverse.NeutralBlendLevels)
                            continue;

                        var back = RoundTrip(inverse, rgb);
                        var distance = DeltaE(rgb, back);
                        if (distance > worst)
                        {
                            worst = distance;
                            worstAt = $"ΔE {distance:F2} at cmyk=({c},{m},{y},{k})/{steps} rgb={rgb} back={back}";
                        }
                    }

        worst.Should().BeLessThanOrEqualTo(1.5, $"forward(inverse(rgb)) must return rgb for every drawable colour; worst {worstAt}");
        TestContext.Current.TestOutputHelper?.WriteLine($"worst {worstAt}");
    }

    /// <summary>
    /// Arbitrary RGB, in and out of the SWOP gamut (saturated sRGB blues and greens are
    /// outside it): the fold must never land further from the target than the naive fold
    /// did, in the distance it minimises (CIELAB with lightness counted twice, so an
    /// out-of-gamut colour keeps its lightness as a reference CMM does).
    /// </summary>
    [Fact]
    public void ArbitraryRgb_IsNeverPerceptiblyWorseThanTheNaiveFold()
    {
        var inverse = NewInverse();
        var worseCount = 0;
        var examples = new List<string>();
        for (var r = 0; r <= 255; r += 15)
            for (var g = 0; g <= 255; g += 15)
                for (var b = 0; b <= 255; b += 15)
                {
                    var target = (r, g, b);
                    var solved = DeltaE(target, RoundTrip(inverse, target), lightnessWeight: 2);
                    var naive = Naive(r / 255.0, g / 255.0, b / 255.0);
                    var naiveDistance = DeltaE(target, Bytes(Forward(naive.C, naive.M, naive.Y, naive.K)), lightnessWeight: 2);
                    if (solved > naiveDistance + 1)
                    {
                        worseCount++;
                        if (examples.Count < 5)
                            examples.Add($"{target}: ΔE solved {solved:F1}, naive {naiveDistance:F1}");
                    }
                }

        worseCount.Should().Be(0, string.Join("; ", examples));
    }

    /// <summary>
    /// ISO 32000-2 §10.4.2: DeviceGray to DeviceCMYK is K = 1 - gray, and that is what
    /// mutool and Ghostscript draw for <c>0 g</c> and <c>0.5 g</c> painted in a DeviceCMYK
    /// group: (35, 31, 32) and (148, 150, 152), not black and mid-grey.
    /// </summary>
    [Theory]
    [InlineData(0)]
    [InlineData(64)]
    [InlineData(128)]
    [InlineData(200)]
    public void ExactGrey_FoldsToKEqualsOneMinusGrey(int grey)
    {
        var cmyk = NewInverse().ToDeviceCmyk(grey / 255.0, grey / 255.0, grey / 255.0);
        Math.Max(cmyk.C, Math.Max(cmyk.M, cmyk.Y)).Should().Be(0, $"grey {grey} is K alone");
        cmyk.K.Should().BeApproximately(1 - (grey / 255.0), 0.001, $"grey {grey} folds to K = 1 - g");
    }

    /// <summary>
    /// The K-only ramp folds back to K alone: <c>0 0 0 1 k</c> text painted through Skia
    /// as (35, 31, 32) and folded into a CMYK group must stay K = 1, not become a four-ink
    /// mix (#2204's navy text edges). Ramp colours that are not grey to within the
    /// neutral blend must also come back at their own K.
    /// </summary>
    [Fact]
    public void KOnlyRamp_FoldsBackToKAlone()
    {
        var inverse = NewInverse();
        for (var i = 0; i <= 20; i++)
        {
            var k = i / 20.0;
            var rgb = Bytes(Forward(0, 0, 0, k));
            var cmyk = inverse.ToDeviceCmyk(rgb.R / 255.0, rgb.G / 255.0, rgb.B / 255.0);
            Math.Max(cmyk.C, Math.Max(cmyk.M, cmyk.Y)).Should().BeLessThan(0.03,
                $"K={k} draws {rgb}, which must fold back to K only, not {cmyk}");
            if (Chroma(rgb) >= DeviceCmykInverse.NeutralBlendLevels)
                cmyk.K.Should().BeApproximately(k, 0.03, $"K={k} draws {rgb}");
        }
    }

    [Fact]
    public void Paper_FoldsToNoInk()
        => NewInverse().ToDeviceCmyk(1, 1, 1).Should().Be(new DeviceCmykColor(0, 0, 0, 0));

    [Fact]
    public void CachedAndFreshSolvesAgree()
    {
        var inverse = NewInverse();
        var first = inverse.ToDeviceCmyk(55 / 255.0, 170 / 255.0, 50 / 255.0);
        inverse.ToDeviceCmyk(55 / 255.0, 170 / 255.0, 50 / 255.0).Should().Be(first);
        NewInverse().ToDeviceCmyk(55 / 255.0, 170 / 255.0, 50 / 255.0).Should().Be(first);
    }

    private static DeviceCmykColor Naive(double r, double g, double b)
    {
        var k = 1 - Math.Max(r, Math.Max(g, b));
        if (k >= 1 - 1e-9)
            return new DeviceCmykColor(0, 0, 0, 1);
        var d = 1 - k;
        return new DeviceCmykColor((1 - r - k) / d, (1 - g - k) / d, (1 - b - k) / d, k);
    }
}
