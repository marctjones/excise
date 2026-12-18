using System;
using System.Collections.Generic;
using AwesomeAssertions;
using Excise.Core.ColorSpaces;
using Excise.Core.Content;
using Excise.Core.Document;
using Excise.Core.Primitives;
using Excise.TestSupport;
using Xunit;

namespace Excise.Core.Tests.ColorSpaces;

/// <summary>
/// #2224: the rendering intent (ISO 32000-2 §8.6.5.8). Its initial value is
/// RelativeColorimetric (§8.4.1 Table 52); <c>ri</c> and ExtGState <c>/RI</c> change it;
/// <c>q</c>/<c>Q</c> save and restore it; an image's <c>/Intent</c> overrides it for the
/// image. An ICC conversion reads the tag for the intent: A2B0/B2A0 perceptual,
/// A2B1/B2A1 colorimetric, A2B2/B2A2 saturation, falling back to tag 0 when the
/// optional tag is missing. excise read A2B0 for everything.
/// </summary>
public class RenderingIntentTests
{
    // ---- Names ----

    [Theory]
    [InlineData("RelativeColorimetric", "RelativeColorimetric")]
    [InlineData("AbsoluteColorimetric", "AbsoluteColorimetric")]
    [InlineData("Saturation", "Saturation")]
    [InlineData("Perceptual", "Perceptual")]
    [InlineData("Vivid", "RelativeColorimetric")] // §8.6.5.8: unrecognised -> RelativeColorimetric
    [InlineData(null, "RelativeColorimetric")]
    public void FromName_ReadsTable70_AndFallsBackToRelativeColorimetric(string? name, string expected)
        => PdfRenderingIntents.FromName(name).Should().Be(Enum.Parse<PdfRenderingIntent>(expected));

    [Fact]
    public void DefaultValue_IsRelativeColorimetric()
        => default(PdfRenderingIntent).Should().Be(PdfRenderingIntent.RelativeColorimetric,
            "a default-initialised graphics state must start at the §8.4.1 initial value");

    [Fact]
    public void ForImage_UsesTheImagesIntent_ElseTheGraphicsStates()
    {
        var withIntent = new PdfDictionary { ["Intent"] = new PdfName("Saturation") };
        var without = new PdfDictionary();

        PdfRenderingIntents.ForImage(withIntent, PdfRenderingIntent.Perceptual).Should().Be(PdfRenderingIntent.Saturation);
        PdfRenderingIntents.ForImage(without, PdfRenderingIntent.Perceptual).Should().Be(PdfRenderingIntent.Perceptual);
        PdfRenderingIntents.ForImage(without, default).Should().Be(PdfRenderingIntent.RelativeColorimetric);
    }

    // ---- Walker state ----

    private struct IntentAtPaintSink : IContentStreamSink
    {
        public ContentStreamWalker Walker;
        public List<PdfRenderingIntent> AtFill;
        public void OnOperator(string name, List<PdfObject> operands)
        {
            if (name == "f")
                AtFill.Add(Walker.RenderingIntent);
        }
        public void OnInlineImage(PdfDictionary imageParams, byte[] imageData) { }
        public void OnTextShowBegin() { }
        public void OnStringBegin() { }
        public void OnGlyph(in WalkedGlyph glyph) { }
        public void OnStringEnd(int byteCount) { }
        public void OnTextShowEnd() { }
        public void OnTjAdjustment(double adjustment) { }
        public void OnUnexecutedOperands(string? keyword, List<PdfObject> operands) { }
        public void OnSkippedBytes(System.ReadOnlySpan<byte> skipped) { }
    }

    /// <summary>The intent the walker holds at each <c>f</c> in <paramref name="content"/>.</summary>
    private static List<PdfRenderingIntent> IntentsAtFills(string content)
    {
        var bytes = RenderingIntentFixtures.BuildPdf(RenderingIntentFixtures.BuildProfile([0, 1, 2]), content);
        using var doc = PdfDocument.Open(bytes);
        var page = doc.GetPage(1);
        var walker = new ContentStreamWalker(page.GetContentStreamBytes(), page);
        if (page.Resources != null) walker.PushResources(page.Resources);
        var sink = new IntentAtPaintSink { Walker = walker, AtFill = new List<PdfRenderingIntent>() };
        walker.Walk(ref sink, default);
        return sink.AtFill;
    }

    [Fact]
    public void Walker_WithoutRi_IsRelativeColorimetric()
        => IntentsAtFills("0 0 10 10 re f").Should().Equal(PdfRenderingIntent.RelativeColorimetric);

    [Fact]
    public void Walker_RiOperator_SetsTheIntent()
        => IntentsAtFills("/Perceptual ri 0 0 10 10 re f /Saturation ri 0 0 10 10 re f /Bogus ri 0 0 10 10 re f")
            .Should().Equal(PdfRenderingIntent.Perceptual, PdfRenderingIntent.Saturation, PdfRenderingIntent.RelativeColorimetric);

    [Fact]
    public void Walker_ExtGStateRI_SetsTheIntent_AndAnExtGStateWithoutRILeavesIt()
        => IntentsAtFills("/GSP gs 0 0 10 10 re f /GSX gs 0 0 10 10 re f /GSS gs 0 0 10 10 re f")
            .Should().Equal(PdfRenderingIntent.Perceptual, PdfRenderingIntent.Perceptual, PdfRenderingIntent.Saturation);

    [Fact]
    public void Walker_QRestoresTheIntentQSaved()
        => IntentsAtFills("/Perceptual ri q /Saturation ri 0 0 10 10 re f Q 0 0 10 10 re f q /GSS gs Q 0 0 10 10 re f")
            .Should().Equal(PdfRenderingIntent.Saturation, PdfRenderingIntent.Perceptual, PdfRenderingIntent.Perceptual);

    // ---- ICC tag selection ----

    private static (double L, double A, double B) Lab(byte[] profileBytes, PdfRenderingIntent intent)
        => PdfIccProfile.TryParse(profileBytes)!.ToPcsLab([0.5, 0.5, 0.5], intent)!.Value;

    // The fixture writes the legacy lut16 Lab encoding (L* 100 at 0xFF00, a*, b* zero at
    // 0x8000), so a decoder that reads it right gets the numbers back to rounding (and the
    // fixture wtpt Z 0.8249 against D50 0.82521 for absolute colorimetric).
    private static void ShouldBeNear((double L, double A, double B) actual, (double L, double A, double B) expected, string because)
    {
        actual.L.Should().BeApproximately(expected.L, 0.05, because);
        actual.A.Should().BeApproximately(expected.A, 0.05, because);
        actual.B.Should().BeApproximately(expected.B, 0.05, because);
    }

    [Fact]
    public void ToPcsLab_ReadsTheTagForEachIntent()
    {
        var profile = RenderingIntentFixtures.BuildProfile([0, 1, 2]);

        ShouldBeNear(Lab(profile, PdfRenderingIntent.Perceptual), RenderingIntentFixtures.PerceptualLab, "perceptual reads A2B0");
        ShouldBeNear(Lab(profile, PdfRenderingIntent.RelativeColorimetric), RenderingIntentFixtures.ColorimetricLab, "relative colorimetric reads A2B1");
        ShouldBeNear(Lab(profile, PdfRenderingIntent.AbsoluteColorimetric), RenderingIntentFixtures.ColorimetricLab,
            "absolute colorimetric reads A2B1; with a D50 media white the rescale is the identity");
        ShouldBeNear(Lab(profile, PdfRenderingIntent.Saturation), RenderingIntentFixtures.SaturationLab, "saturation reads A2B2");
    }

    [Fact]
    public void ToRgb_WithoutAnIntent_IsRelativeColorimetric()
    {
        var profile = PdfIccProfile.TryParse(RenderingIntentFixtures.BuildProfile([0, 1, 2]))!;

        profile.ToRgb([0.5, 0.5, 0.5]).Should().Be(profile.ToRgb([0.5, 0.5, 0.5], PdfRenderingIntent.RelativeColorimetric));
        profile.ToRgb([0.5, 0.5, 0.5]).Should().NotBe(profile.ToRgb([0.5, 0.5, 0.5], PdfRenderingIntent.Perceptual),
            "fixture sanity: the tags differ, so the default is observable");
    }

    [Fact]
    public void ToRgb_CachesPerIntent()
    {
        var profile = PdfIccProfile.TryParse(RenderingIntentFixtures.BuildProfile([0, 1, 2]))!;
        var relative = profile.ToRgb([0.5, 0.5, 0.5], PdfRenderingIntent.RelativeColorimetric);

        profile.ToRgb([0.5, 0.5, 0.5], PdfRenderingIntent.Saturation).Should().NotBe(relative,
            "a cached relative-colorimetric answer must not be served for another intent");
    }

    [Theory]
    [InlineData("RelativeColorimetric")]
    [InlineData("AbsoluteColorimetric")]
    [InlineData("Saturation")]
    public void ToPcsLab_MissingOptionalTag_FallsBackToA2B0(string intent)
        => ShouldBeNear(Lab(RenderingIntentFixtures.BuildProfile([0]), Enum.Parse<PdfRenderingIntent>(intent)), RenderingIntentFixtures.PerceptualLab,
            "ICC.1 §8.3: A2B1 and A2B2 are optional and A2B0 stands in for them");

    [Fact]
    public void ToPcsLab_UnreadableColorimetricTag_FallsBackToA2B0()
        => ShouldBeNear(Lab(RenderingIntentFixtures.BuildProfileWithUnreadableColorimetricTag(), PdfRenderingIntent.RelativeColorimetric),
            RenderingIntentFixtures.PerceptualLab, "a tag excise cannot read is treated as missing");

    [Fact]
    public void ToPcsLab_AbsoluteColorimetric_RescalesByTheMediaWhitePoint()
    {
        // A paper white at 90 % of D50 on every axis: absolute XYZ = 0.9 x relative XYZ.
        var profile = RenderingIntentFixtures.BuildProfile([0, 1, 2], mediaWhite: (0.9642 * 0.9, 0.9, 0.8249 * 0.9));
        var relative = Lab(profile, PdfRenderingIntent.RelativeColorimetric);
        var absolute = Lab(profile, PdfRenderingIntent.AbsoluteColorimetric);

        // Y scales by 0.9; with a, b driven by ratios of equally scaled X, Y, Z they stay put.
        var yRelative = System.Math.Pow((relative.L + 16) / 116, 3);
        var expectedL = 116 * System.Math.Cbrt(0.9 * yRelative) - 16;
        absolute.L.Should().BeApproximately(expectedL, 0.01);
        absolute.L.Should().BeLessThan(relative.L - 2, "fixture sanity: the rescale is visible");
        absolute.A.Should().BeApproximately(relative.A * (116 * System.Math.Cbrt(0.9 * yRelative)) / (116 * System.Math.Cbrt(yRelative)), 0.5);
    }

    [Fact]
    public void FromPcsLab_ReadsTheBToATagForEachIntent_WithTheSameFallback()
    {
        var full = PdfIccProfile.TryParse(RenderingIntentFixtures.BuildProfile([0, 1, 2], withBToA: true))!;
        var perceptualOnly = PdfIccProfile.TryParse(RenderingIntentFixtures.BuildProfile([0], withBToA: true))!;

        // B2An maps everything to (n + 1) / 4.
        full.FromPcsLab(50, 0, 0, PdfRenderingIntent.Perceptual)![0].Should().BeApproximately(0.25, 0.001);
        full.FromPcsLab(50, 0, 0, PdfRenderingIntent.RelativeColorimetric)![0].Should().BeApproximately(0.50, 0.001);
        full.FromPcsLab(50, 0, 0, PdfRenderingIntent.Saturation)![0].Should().BeApproximately(0.75, 0.001);
        perceptualOnly.FromPcsLab(50, 0, 0, PdfRenderingIntent.RelativeColorimetric)![0].Should().BeApproximately(0.25, 0.001);
    }

    // ---- Black point compensation (§8.6.5.9, UseBlackPtComp Default) ----

    /// <summary>
    /// A profile whose colorimetric table reaches only a dark grey (L* 30): that grey is its
    /// black point, so relative colorimetric with compensation draws it as sRGB black. Absolute
    /// colorimetric never compensates (§8.6.5.9), and neither does the perceptual table here.
    /// </summary>
    [Theory]
    [InlineData("scnr", "RGB ", 3)]
    [InlineData("prtr", "CMYK", 4)] // a CMYK press: black found through B2A0 then A2B1
    public void RelativeColorimetric_MapsTheProfilesBlackPointToBlack(string deviceClass, string colorSpace, int channels)
    {
        var profile = PdfIccProfile.TryParse(RenderingIntentFixtures.BuildProfile(
            [0, 1, 2], withBToA: true, colorSpace: colorSpace, deviceChannels: channels,
            colorimetricLab: (30, 0, 0), deviceClass: deviceClass))!;
        var device = new double[channels];

        var relative = profile.ToRgb(device, PdfRenderingIntent.RelativeColorimetric)!.Value;
        var absolute = profile.ToRgb(device, PdfRenderingIntent.AbsoluteColorimetric)!.Value;

        relative.R.Should().BeLessThan(0.005, "the black point lands on black");
        relative.G.Should().BeLessThan(0.005);
        relative.B.Should().BeLessThan(0.005);
        absolute.G.Should().BeApproximately(0.278, 0.01, "L* 30 grey, uncompensated");
    }

    [Fact]
    public void RelativeColorimetric_MatrixProfile_IsUnchangedByCompensation()
    {
        // A matrix/TRC profile's black is PCS zero; compensating to sRGB's zero is the identity.
        var profile = PdfIccProfile.TryParse(PdfIccProfileTests.BuildMatrixRgbProfile(
            PdfIccProfileTests.CurveKind.Gamma, PdfIccProfileTests.CurveKind.Gamma, PdfIccProfileTests.CurveKind.Gamma))!;
        double[] colour = [0.2, 0.6, 0.3];

        profile.ToRgb(colour, PdfRenderingIntent.RelativeColorimetric)
            .Should().Be(profile.ToRgb(colour, PdfRenderingIntent.AbsoluteColorimetric));
    }

    // ---- lut8 (mft1) ----

    /// <summary>
    /// A press profile with its tables as lut8 (mft1), as the veraPDF 6-2-3-3 profile carries
    /// its B2A tags. excise read only lut16, so such a profile had no way back from PCS and no
    /// ink-limited black point, and its K100 drew (44, 37, 35) against (30, 19, 14).
    /// </summary>
    [Fact]
    public void Lut8Tables_AreReadWithThe8BitLabEncoding()
    {
        var profile = PdfIccProfile.TryParse(RenderingIntentFixtures.BuildProfile(
            [0, 1, 2], withBToA: true, colorSpace: "CMYK", deviceChannels: 4, deviceClass: "prtr", eightBit: true))!;

        // L* 50 is 127.5 in 8 bits, written as 128: 50.2 back. A 16-bit reading would be off by 30.
        var lab = profile.ToPcsLab([0.5, 0.5, 0.5, 0.5], PdfRenderingIntent.Saturation)!.Value;
        lab.L.Should().BeApproximately(50.196, 0.01, "A2B2 as lut8");
        lab.A.Should().BeApproximately(0, 0.01);
        lab.B.Should().BeApproximately(-50, 0.01);
        profile.FromPcsLab(50, 0, 0, PdfRenderingIntent.RelativeColorimetric)![0].Should().BeApproximately(0.50, 0.003,
            "B2A1 as lut8 maps everything to 128/255");
    }

    // ---- Colour space views ----

    [Fact]
    public void WithRenderingIntent_DeviceSpaces_AreUnchanged()
    {
        PdfColorSpace.DeviceRGB.WithRenderingIntent(PdfRenderingIntent.Perceptual).Should().BeSameAs(PdfColorSpace.DeviceRGB);
        PdfColorSpace.DeviceCMYK.WithRenderingIntent(PdfRenderingIntent.Saturation).Should().BeSameAs(PdfColorSpace.DeviceCMYK);
    }

    [Fact]
    public void WithRenderingIntent_IccBased_ConvertsThroughTheIntentsTag_AndIsCached()
    {
        var bytes = RenderingIntentFixtures.BuildPdf(RenderingIntentFixtures.BuildProfile([0, 1, 2]), "0 0 10 10 re f");
        using var doc = PdfDocument.Open(bytes);
        var page = doc.GetPage(1);
        var space = PdfColorSpace.Parse(page.GetColorSpaceObject("CS0")!, doc);
        var profile = PdfIccProfile.TryParse(RenderingIntentFixtures.BuildProfile([0, 1, 2]))!;
        double[] grey = [0.5, 0.5, 0.5];

        space.RenderingIntent.Should().Be(PdfRenderingIntent.RelativeColorimetric);
        space.ToRgb(grey).Should().Be(profile.ToRgb(grey, PdfRenderingIntent.RelativeColorimetric)!.Value);

        var perceptual = space.WithRenderingIntent(PdfRenderingIntent.Perceptual);
        perceptual.ToRgb(grey).Should().Be(profile.ToRgb(grey, PdfRenderingIntent.Perceptual)!.Value);
        space.WithRenderingIntent(PdfRenderingIntent.Perceptual).Should().BeSameAs(perceptual);
        perceptual.WithRenderingIntent(PdfRenderingIntent.RelativeColorimetric).Should().BeSameAs(space);
    }
}
