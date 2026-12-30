using System.Security.Cryptography;
using System.Text;
using AwesomeAssertions;
using Excise.Rendering.Fonts;
using Excise.TestSupport;
using SkiaSharp;
using Xunit;

namespace Excise.Rendering.Tests.Fonts;

/// <summary>The Chinese, Japanese and Korean font in the packages, and when it is used instead of an installed one.</summary>
[Trait("Kind", "Unit")]
public sealed class BundledCjkFontTests
{
    private static readonly string FontPath = TestRepoLayout.FindFile("Excise.App", "Assets", "cjk-font", "NotoSansCJK-Regular.ttc")!;

    [Theory]
    [InlineData("GB1", "Noto Sans CJK SC")]
    [InlineData("CNS1", "Noto Sans CJK TC")]
    [InlineData("Japan1", "Noto Sans CJK JP")]
    [InlineData("Korea1", "Noto Sans CJK KR")]
    public void AnInstalledFontComesFirst_ElseTheBundledFaceOfTheLanguage(string ordering, string family)
    {
        using var installed = Load(BundledCjkFont.Language.Japanese);

        RenderFontBuilder.ChooseCjkFace(ordering, (_, _) => installed, _ => throw new InvalidOperationException("not needed"))
            .Should().BeSameAs(installed);
        using var bundled = RenderFontBuilder.ChooseCjkFace(ordering, (_, _) => null, Load);
        bundled!.FamilyName.Should().Be(family);
    }

    [Fact]
    public void AFontWithoutSimplifiedCharacters_IsOnlyUsedWhenNoneIsBundled()
    {
        using var japanese = Load(BundledCjkFont.Language.Japanese);
        using var bundled = Load(BundledCjkFont.Language.SimplifiedChinese);
        SKTypeface? Installed(string language, int character) => character == '中' ? japanese : null;

        RenderFontBuilder.ChooseCjkFace("GB1", Installed, _ => bundled).Should().BeSameAs(bundled);
        RenderFontBuilder.ChooseCjkFace("GB1", Installed, _ => null).Should().BeSameAs(japanese);
    }

    [Theory]
    [InlineData("gb2312", 0xB0, 0xF7, 6763)]
    [InlineData("ks_c_5601-1987", 0xB0, 0xC8, 2350)]
    [InlineData("euc-jp", 0xB0, 0xF4, 6355)]
    public void ItHasEveryCharacterOfTheUsualSets(string encoding, int firstRow, int lastRow, int count)
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        var decoder = Encoding.GetEncoding(encoding, EncoderFallback.ExceptionFallback, new DecoderReplacementFallback(""));
        var characters = (from row in Enumerable.Range(firstRow, lastRow - firstRow + 1)
                          from cell in Enumerable.Range(0xA1, 0xFE - 0xA1 + 1)
                          let text = decoder.GetString([(byte)row, (byte)cell])
                          where text.Length == 1 && text[0] is not (>= '\uE000' and <= '\uF8FF')
                          select text).ToList();
        using var font = Load(BundledCjkFont.Language.Korean);

        characters.Should().HaveCount(count);
        characters.Where(c => !font!.ContainsGlyphs(c)).Should().BeEmpty();
    }

    [Fact]
    public void WithoutTheFile_ThereIsNoFont()
        => BundledCjkFont.Load(Path.Combine(AppContext.BaseDirectory, "fonts", "none.ttc"), BundledCjkFont.Language.Korean).Should().BeNull();

    [Fact]
    public void TheFontIsTheOneItsLicenseFileNames()
        => File.ReadAllText(Path.Combine(Path.GetDirectoryName(FontPath)!, "LICENSE.md")).Should()
            .Contain($"| {Path.GetFileName(FontPath)} | {Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(FontPath)))} |");

    private static SKTypeface? Load(BundledCjkFont.Language language) => BundledCjkFont.Load(FontPath, language);
}
