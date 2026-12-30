using System.Buffers.Binary;
using AwesomeAssertions;
using Excise.TestSupport.Fixtures;
using Xunit;

namespace Excise.Fonts.Tests;

public class TrueTypeGlyphHeightTests
{
    [Fact]
    public void HeightsFromThePoints_AreThoseTheGlyphsState()
    {
        var font = TestFontFixtures.LoadDejaVuSansBytes();
        var heights = TrueTypeGlyphHeight.Read(font)!;
        var checkedGlyphs = 0;

        for (var glyph = 0; glyph < TrueTypeFontFile.Parse(font).GlyphCount; glyph++)
        {
            if (BoxOf(font, glyph) is not { } box) continue;
            if (heights.Of(glyph) is not { } height) continue;      // put together from turned or scaled parts
            // A curve's outer point can lie above the curve, never below it.
            height.Should().BeGreaterThanOrEqualTo(Math.Max(0, (int)Stated(font, box)) / 2048.0 - 0.001, "glyph {0}", glyph);
            height.Should().BeLessThan(Math.Max(0, (int)Stated(font, box)) / 2048.0 + 0.1, "glyph {0}", glyph);
            checkedGlyphs++;
        }

        checkedGlyphs.Should().BeGreaterThan(4000);
    }

    [Fact]
    public void AWrongBoxInTheGlyph_ChangesNothing()
    {
        var font = TestFontFixtures.LoadDejaVuSansBytes();
        var glyph = TrueTypeFontFile.Parse(font).GidForCodepoint('H');
        var height = TrueTypeGlyphHeight.Read(font)!.Of(glyph);
        height.Should().BeApproximately(0.729, 0.001);

        BinaryPrimitives.WriteInt16BigEndian(font.AsSpan(BoxOf(font, glyph)!.Value + 8), 0);

        TrueTypeGlyphHeight.Read(font)!.Of(glyph).Should().Be(height);
    }

    [Fact]
    public void NothingIsSaidOfAFontWithOtherOutlines_OrOfAGlyphThatIsNotThere()
    {
        TrueTypeGlyphHeight.Read(TestFontFixtures.LoadLibertinusSerifCffBytes()).Should().BeNull();
        TrueTypeGlyphHeight.Read([1, 2, 3]).Should().BeNull();
        TrueTypeGlyphHeight.Read(TestFontFixtures.LoadDejaVuSansBytes())!.Of(70000).Should().BeNull();
    }

    private static short Stated(byte[] font, int glyph) => BinaryPrimitives.ReadInt16BigEndian(font.AsSpan(glyph + 8));

    private static int? BoxOf(byte[] font, int glyph)
    {
        var tables = SfntTables.Read(font);
        var loca = tables.Find("loca")!.Value.Offset;
        var isLong = BinaryPrimitives.ReadInt16BigEndian(font.AsSpan(tables.Find("head")!.Value.Offset + 50)) == 1;
        long At(int i) => isLong ? BinaryPrimitives.ReadUInt32BigEndian(font.AsSpan(loca + 4 * i))
            : 2 * BinaryPrimitives.ReadUInt16BigEndian(font.AsSpan(loca + 2 * i));
        return At(glyph) == At(glyph + 1) ? null : tables.Find("glyf")!.Value.Offset + (int)At(glyph);
    }
}
