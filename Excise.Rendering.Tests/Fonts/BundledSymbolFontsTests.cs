using System.Security.Cryptography;
using AwesomeAssertions;
using Excise.Fonts;
using Excise.Rendering.Fonts;
using Excise.TestSupport;
using SkiaSharp;
using Xunit;

namespace Excise.Rendering.Tests.Fonts;

/// <summary>The bundled Symbol and ZapfDingbats: complete, as wide as Adobe's, and used only without the real ones.</summary>
[Trait("Kind", "Unit")]
public sealed class BundledSymbolFontsTests
{
    [Theory]
    [InlineData("Symbol")]
    [InlineData("ZapfDingbats")]
    public void EveryCharacterIsDrawn_AsWideAsAdobes(string name)
    {
        var symbol = name == "Symbol";
        var face = (symbol ? BundledSymbolFonts.Symbol : BundledSymbolFonts.Dingbats)!;
        using var font = new SKFont(face, 1000) { Hinting = SKFontHinting.None, Subpixel = true, LinearMetrics = true };

        var names = (symbol ? SymbolEncoding.Names : ZapfDingbatsEncoding.Names).OfType<string>().Where(n => n != "space").ToList();
        names.Should().HaveCountGreaterThan(180);
        foreach (var glyphName in names)
        {
            var character = ZapfDingbatsEncoding.TryGetChar(glyphName, out var dingbat) ? dingbat : GlyphNames.ToUnicode(glyphName)![0];
            var glyph = font.GetGlyph(character);
            glyph.Should().NotBe(0, glyphName);
            using var outline = font.GetGlyphPath(glyph);
            outline.IsEmpty.Should().BeFalse(glyphName);
            StandardFontMetrics.TryGetWidthByGlyphName(name, glyphName, out var width).Should().BeTrue(glyphName);
            font.GetGlyphWidths([glyph])[0].Should().BeApproximately((float)width, 1, glyphName);
        }
    }

    [Fact]
    public void TheLettersThatLookLikeSigns_AreThereToo()
        => BundledSymbolFonts.Symbol!.ContainsGlyphs("\u03A9\u2126\u0394\u2206\u03BC\u00B5").Should().BeTrue();

    // #2829: a system without the family answers with another face, or with none.
    [Fact]
    public void AnotherFaceForTheName_LosesToTheBundledOne()
    {
        using var other = SKTypeface.FromFile(TestRepoLayout.FindFile("Excise.Core.Tests", "Fixtures", "Fonts", "DejaVuSans.ttf"));

        SubstituteTypefaces.SymbolFace(SKFontStyle.Normal, (_, _) => other).Should().BeSameAs(BundledSymbolFonts.Symbol);
        SubstituteTypefaces.SymbolFace(SKFontStyle.Normal, (_, _) => null).Should().BeSameAs(BundledSymbolFonts.Symbol);
        SubstituteTypefaces.ZapfDingbatsFace(SKFontStyle.Normal, (_, _) => other).Should().BeSameAs(BundledSymbolFonts.Dingbats);
        SubstituteTypefaces.ZapfDingbatsFace(SKFontStyle.Normal, (_, _) => null).Should().BeSameAs(BundledSymbolFonts.Dingbats);
    }

    [Theory]
    [InlineData("FoxitSymbol")]
    [InlineData("FoxitDingbats")]
    public void TheFontIsTheOneItsLicenseFileNames(string name)
    {
        using var resource = typeof(StandardFontFaces).Assembly.GetManifestResourceStream($"SymbolFonts/{name}.cff")!;
        File.ReadAllText(TestRepoLayout.FindFile("Excise.Fonts", "Resources", "SymbolFonts", "LICENSE.md")!).Should()
            .Contain($"| {name}.cff | {Convert.ToHexStringLower(SHA256.HashData(resource))} |");
    }
}
