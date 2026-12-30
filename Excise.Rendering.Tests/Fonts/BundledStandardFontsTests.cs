using System.Security.Cryptography;
using System.Text.RegularExpressions;
using AwesomeAssertions;
using Excise.Rendering.Fonts;
using Excise.TestSupport;
using SkiaSharp;
using Xunit;

namespace Excise.Rendering.Tests.Fonts;

/// <summary>
/// #2191: a non-embedded Latin standard font keeps the system face when the system has an
/// accepted match for its family (Helvetica, Arial, Times, Courier and their metric clones),
/// and falls back to the bundled Liberation face when it does not. Symbol, ZapfDingbats,
/// missing Type0 fonts and fonts reaching characters Liberation lacks never use the bundled
/// face.
/// </summary>
[Trait("Kind", "Unit")]
public sealed partial class BundledStandardFontsTests
{
    [Theory]
    [InlineData("Helvetica", "Helvetica")]
    [InlineData("Helvetica-BoldOblique", "Helvetica")]
    [InlineData("ABCDEF+Arial,Bold", "Helvetica")]
    [InlineData("Times-Roman", "Times")]
    [InlineData("TimesNewRomanPS-ItalicMT", "Times")]
    [InlineData("Courier", "Courier")]
    [InlineData("Courier-Bold", "Courier")]
    public void StandardLatinFont_ResolvesToAnAcceptedFace_OnAnyPlatform(string baseFont, string familyName)
    {
        var family = Enum.Parse<BundledStandardFonts.Family>(familyName);
        // Whatever this machine has installed, the result is the standard font, a known
        // equivalent, or the bundled fallback; never a generic sans.
        SubstituteTypefaces.GetTypeface(baseFont).FamilyName.Should()
            .Match(name => BundledStandardFonts.IsAcceptedSystemMatch(family, name));
    }

    [Theory]
    [InlineData("Helvetica", "Helvetica", true)]
    [InlineData("Helvetica", "arial", true)]
    [InlineData("Helvetica", "Nimbus Sans", true)]
    [InlineData("Helvetica", "DejaVu Sans", false)]
    [InlineData("Helvetica", "Liberation Serif", false)]
    [InlineData("Times", "Times New Roman", true)]
    [InlineData("Times", "Tinos", true)]
    [InlineData("Times", "DejaVu Serif", false)]
    [InlineData("Courier", "Courier New", true)]
    [InlineData("Courier", "Nimbus Mono PS", true)]
    [InlineData("Courier", "DejaVu Sans Mono", false)]
    [InlineData("Courier", null, false)]
    public void AcceptedSystemMatch_IsTheFamilyOrAMetricClone(string familyName, string? name, bool accepted)
    {
        var family = Enum.Parse<BundledStandardFonts.Family>(familyName);
        BundledStandardFonts.IsAcceptedSystemMatch(family, name).Should().Be(accepted);
    }

    [Theory]
    [InlineData("Times New Roman", "Times")]
    [InlineData("Courier New", "Courier")]
    public void ClassicFamily_IsPreferredWhenInstalled(string family, string classic)
    {
        // The lookup is faked: the result must not depend on this machine's fonts.
        using var newFace = FreshLiberation("LiberationSerif-Regular");
        using var classicFace = FreshLiberation("LiberationMono-Regular");
        var asked = new List<string>();

        var chosen = SubstituteTypefaces.PreferClassicFace(family, newFace, SKFontStyle.Normal, (name, _) =>
        {
            asked.Add(name);
            return (classicFace, classic);
        });

        asked.Should().Equal(classic);
        chosen.Should().BeSameAs(classicFace);
    }

    [Fact]
    public void ClassicFamily_FallsBackToTheCurrentFamilyWhenAbsent()
    {
        // Skia answers a missing family with some other face; that must not count.
        using var newFace = FreshLiberation("LiberationSerif-Regular");
        using var other = FreshLiberation("LiberationMono-Regular");

        SubstituteTypefaces.PreferClassicFace("Times New Roman", newFace, SKFontStyle.Normal, (_, _) => (other, "Liberation Mono"))
            .Should().BeSameAs(newFace);
    }

    [Fact]
    public void ClassicFamily_NotAskedForOtherFamilies()
    {
        using var system = FreshLiberation("LiberationSerif-Regular");
        SubstituteTypefaces.PreferClassicFace("Helvetica", system, SKFontStyle.Normal,
            (_, _) => throw new InvalidOperationException("must not look up"))
            .Should().BeSameAs(system);
    }

    // #2829: a system without the family answered with a face that has no glyphs, and Symbol text was blank.
    [Fact]
    public void Symbol_WithoutAnyInstalledFace_StillHasTheGreekLetters()
    {
        var face = SubstituteTypefaces.SymbolFace(SKFontStyle.Normal, (_, _) => null);

        face.ContainsGlyphs("ΑΒΧαβγπΣΩ").Should().BeTrue();
    }

    [Fact]
    public void Symbol_PassesOverATextFaceWithoutTheSigns_ForOneThatHasThem()
    {
        using var text = FreshLiberation("LiberationSerif-Regular"); // Greek, but no ∈ or ∀
        using var signs = SKTypeface.FromFile(TestRepoLayout.FindFile("Excise.Core.Tests", "Fixtures", "Fonts", "DejaVuSans.ttf"));

        SubstituteTypefaces.SymbolFace(SKFontStyle.Normal, (family, _) => family == "DejaVu Sans" ? signs : text)
            .Should().BeSameAs(signs);
    }

    [Fact]
    public void AcceptedSystemFace_IsKept()
    {
        using var system = FreshLiberation("LiberationSerif-Regular");

        SubstituteTypefaces.ChooseStandardFace(BundledStandardFonts.Family.Times, system, SKFontStyle.Normal, null)
            .Should().BeSameAs(system);
    }

    [Theory]
    [InlineData("Helvetica", "Liberation Sans", false, false)]
    [InlineData("Helvetica", "Liberation Sans", true, true)]
    [InlineData("Times", "Liberation Serif", false, true)]
    [InlineData("Times", "Liberation Serif", true, false)]
    [InlineData("Courier", "Liberation Mono", false, false)]
    [InlineData("Courier", "Liberation Mono", true, true)]
    public void SystemWithoutAMatch_FallsBackToTheBundledFace(
        string familyName, string bundledFamily, bool bold, bool italic)
    {
        var family = Enum.Parse<BundledStandardFonts.Family>(familyName);
        // A face from another family stands in for what fontconfig returns on a machine
        // without the standard fonts (a generic sans).
        using var system = FreshLiberation(family == BundledStandardFonts.Family.Times ? "LiberationMono-Regular" : "LiberationSerif-Regular");
        var style = new SKFontStyle(
            bold ? SKFontStyleWeight.Bold : SKFontStyleWeight.Normal,
            SKFontStyleWidth.Normal,
            italic ? SKFontStyleSlant.Italic : SKFontStyleSlant.Upright);

        var chosen = SubstituteTypefaces.ChooseStandardFace(family, system, style, null);

        chosen.FamilyName.Should().Be(bundledFamily);
        (chosen.FontStyle.Weight >= (int)SKFontStyleWeight.Bold).Should().Be(bold);
        (chosen.FontStyle.Slant != SKFontStyleSlant.Upright).Should().Be(italic);
        chosen.Should().BeSameAs(BundledStandardFonts.Get(family, bold, italic), "the fallback face is loaded once and shared");
    }

    [Fact]
    public void FontReachingACharacterLiberationLacks_KeepsTheSystemFont()
    {
        // A non-embedded "Helvetica" whose /ToUnicode reaches CJK would draw missing-glyph boxes
        // from Liberation; the system font cascade can draw it.
        using var system = FreshLiberation("LiberationSerif-Regular");

        SubstituteTypefaces.ChooseStandardFace(BundledStandardFonts.Family.Helvetica, system, SKFontStyle.Normal, ['A', 0x4E2D])
            .Should().BeSameAs(system);
    }

    [Fact]
    public void PrivateUseCodePoints_DoNotBlockTheFallback()
    {
        // MacRomanEncoding reaches the Apple logo (U+F8FF), which Liberation and the standard
        // Helvetica both lack; it must not decide which face draws the rest of the text.
        using var system = FreshLiberation("LiberationSerif-Regular");

        SubstituteTypefaces.ChooseStandardFace(BundledStandardFonts.Family.Helvetica, system, SKFontStyle.Normal, ['A', 0xE9, 0xF8FF])
            .FamilyName.Should().Be("Liberation Sans");
    }

    [Theory]
    [InlineData("Symbol")]
    [InlineData("ZapfDingbats")]
    public void SymbolAndDingbats_AreNotBundled(string baseFont)
    {
        Assert.SkipWhen(SKTypeface.Default.GlyphCount == 0, "This system has no default font, so a bundled face is the last resort (#2829).");
        var typeface = SubstituteTypefaces.GetTypeface(baseFont);

        AllBundledFaces().Should().NotContain(typeface);
    }

    [Fact]
    public void MissingType0Font_IsNotRoutedToTheBundledFace()
    {
        Assert.SkipWhen(SKTypeface.Default.GlyphCount == 0, "This system has no default font, so a bundled face is the last resort (#2829).");
        var typeface = SubstituteTypefaces.GetTypeface("Helvetica", suppressSyntheticStyleForMissingType0: true);

        AllBundledFaces().Should().NotContain(typeface);
    }

    private static SKTypeface FreshLiberation(string file)
    {
        // A private copy: ChooseStandardFace may be handed any system face, and the test owns it.
        using var stream = typeof(Excise.Core.Fonts.AdobeGlyphList).Assembly.GetManifestResourceStream($"StandardFonts/{file}.ttf")!;
        return SKTypeface.FromStream(stream)!;
    }

    private static SKTypeface[] AllBundledFaces()
        => [.. from family in Enum.GetValues<BundledStandardFonts.Family>()
               from bold in new[] { false, true }
               from italic in new[] { false, true }
               select BundledStandardFonts.Get(family, bold, italic)!];

    [Fact]
    public void EmbeddedFontFiles_AreTheUnmodifiedReleaseFiles()
    {
        // The font files are never edited. LICENSE.md records each file's SHA-256 as downloaded;
        // the bytes in the assembly must match it, and every recorded file must be embedded.
        var licencePath = TestRepoLayout.FindFileInLocalCheckout("Excise.Fonts/Resources/StandardFonts/LICENSE.md");
        licencePath.Should().NotBeNull("the font provenance record lives beside the fonts");
        var licence = File.ReadAllText(licencePath!);
        var recorded = HashRow().Matches(licence).ToDictionary(m => m.Groups[1].Value, m => m.Groups[2].Value);
        recorded.Should().HaveCount(12);

        var assembly = typeof(Excise.Core.Fonts.AdobeGlyphList).Assembly;
        var embedded = assembly.GetManifestResourceNames().Where(n => n.StartsWith("StandardFonts/", StringComparison.Ordinal)).ToList();
        embedded.Select(n => n["StandardFonts/".Length..]).Should().BeEquivalentTo(recorded.Keys);

        foreach (var name in embedded)
        {
            using var stream = assembly.GetManifestResourceStream(name)!;
            var hash = Convert.ToHexStringLower(SHA256.HashData(stream));
            hash.Should().Be(recorded[name["StandardFonts/".Length..]], $"{name} must be the file as downloaded");
        }
    }

    [GeneratedRegex(@"\|\s*(Liberation[A-Za-z]+-[A-Za-z]+\.ttf)\s*\|\s*([0-9a-f]{64})\s*\|")]
    private static partial Regex HashRow();
}
