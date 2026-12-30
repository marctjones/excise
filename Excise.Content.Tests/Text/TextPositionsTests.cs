using System.Text;
using AwesomeAssertions;
using Excise.Content.Text;
using Excise.Core.Document;
using Excise.Objects.Primitives;
using Excise.TestSupport;
using Excise.TestSupport.Content;
using Excise.TestSupport.Text;
using Xunit;

namespace Excise.Content.Tests.Text;

/// <summary>A position for every character of the page text (#2782).</summary>
public class TextPositionsTests
{
    [Theory]
    [InlineData("usgs-fs-2020-3001-north-slope-oil-gas-assessment.pdf")]
    [InlineData("multilingual-noto-cjk.pdf")]
    [InlineData("birth-certificate-request-scrambled.pdf")]
    public void RealPages_KeepTheirText_WithOnePositionForEachCodePoint(string file)
    {
        using var document = PdfDocument.Open(TestRepoLayout.FindFile("test-pdfs", "sample-pdfs", file)!);
        foreach (var page in document.GetPages())
        {
            var (text, positions) = page.GetTextWithPositions();

            text.Should().Be(page.Text);
            var runes = text.EnumerateRunes().ToArray();
            positions.Should().HaveCount(runes.Length);
            for (int i = 0; i < runes.Length; i++)
            {
                if (runes[i].Value == '\n')
                    positions[i].Should().BeNull();
                else if (!Rune.IsWhiteSpace(runes[i]))
                    positions[i]!.Value.Width.Should().BePositive();
            }
        }
    }

    [Fact]
    public void ASpaceThatIsOnlyAGap_HasTheGap_AndALineEndHasNothing()
    {
        var (text, positions) = Read("BT /F1 10 Tf 100 700 Td (AB) Tj 50 0 Td (CD) Tj -50 -20 Td (E) Tj ET");

        text.Should().Be("AB CD\nE");
        positions[2]!.Value.Left.Should().Be(positions[1]!.Value.Right);
        positions[2]!.Value.Right.Should().Be(150);
        positions[5].Should().BeNull();
        positions[6]!.Value.Top.Should().BeLessThan(positions[0]!.Value.Bottom);
    }

    [Fact]
    public void AHebrewLineDrawnInPieces_ReadsFromRightToLeft_AsShown()
    {
        // Each piece is drawn from left to right, the pieces from right to left, and the full stop first.
        // On the page, from the left: . ד ג 1 5 ב א
        int[] drawn = ['.', 'ב', 'א', '1', '5', 'ד', 'ג'];
        int[] places = [100, 180, 194, 152, 166, 114, 128];
        using var document = PdfDocument.Open(RtlPdfFixtures.PerGlyphAtPositions(drawn, places));

        var (text, _) = document.GetPage(1).GetShownTextWithPositions();

        text.Replace(" ", "").Should().Be("אב15גד.");
    }

    [Fact]
    public void TheBoxesOfALine_AreAsHighAsTheLine()
    {
        var (_, positions) = Read("BT /F1 12 Tf 100 700 Td (A) Tj /F1 9 Tf (b) Tj ET");

        positions[1]!.Value.Top.Should().Be(positions[0]!.Value.Top);
        positions[1]!.Value.Bottom.Should().Be(positions[0]!.Value.Bottom);
    }

    [Fact]
    public void ALigature_IsSharedOutAmongItsLetters()
    {
        var (text, positions) = TextPositions.Join([At("\uFB03", 100, 118), At("x", 118, 124)]);

        text.Should().Be("ffix");
        positions.Select(p => (p!.Value.Left, p.Value.Right)).Should().Equal((100, 106), (106, 112), (112, 118), (118, 124));
    }

    [Fact]
    public void AGlyphOfSeveralRightToLeftLetters_IsSharedOutFromTheRight()
    {
        var (_, positions) = TextPositions.Join([At("\u0644\u0627", 100, 112)]);

        positions.Select(p => p!.Value.Left).Should().Equal(106, 100);
    }

    [Fact]
    public void ACharacterOutsideTheBasicPlane_AndHalfOfOne_CountOnce()
    {
        var (text, positions) = TextPositions.Join([At("\U0001F600", 100, 112), At("\uD83D", 112, 118), At("x", 118, 124)]);

        text.Should().Be("\U0001F600\uD83Dx");
        positions.Select(p => p!.Value.Left).Should().Equal(100, 112, 118);
    }

    [Theory]
    [InlineData("0 1 -1 0")]
    [InlineData("0 -1 1 0")]
    [InlineData("-1 0 0 -1")]
    [InlineData("0.8 0.6 -0.6 0.8")]
    public void ATurnedLine_HasTheBoxesOfItsGlyphs(string matrix)
    {
        using var document = PdfDocument.Open(ContentStreamFixture.Build($"BT /F1 12 Tf {matrix} 300 400 Tm (Turned) Tj ET"));
        var page = document.GetPage(1);
        var (text, positions) = page.GetTextWithPositions();

        text.Should().Be("Turned");
        for (int i = 0; i < text.Length; i++)
        {
            var (box, glyph) = (positions[i]!.Value, page.Letters[i].GlyphRectangle.Normalize());
            box.Left.Should().BeApproximately(glyph.Left, 0.01);
            box.Bottom.Should().BeApproximately(glyph.Bottom, 0.01);
            box.Right.Should().BeApproximately(glyph.Right, 0.01);
            box.Top.Should().BeApproximately(glyph.Top, 0.01);
        }
    }

    [Fact]
    public void AVerticalColumn_RunsDownThePage()
    {
        var (_, positions) = TextPositions.Join([Vertical("\u7E26", 700), Vertical("\u66F8", 688)]);

        positions.Should().Equal(new PdfRectangle(100, 688, 112, 700), new PdfRectangle(100, 676, 112, 688));

        static Letter Vertical(string value, double top) =>
            new(value, new PdfRectangle(100, top - 12, 112, top), 12, "F1", 106, top, 12, 0) { IsVerticalWriting = true };
    }

    [Fact]
    public void AnEmptyPage_HasNoPositions()
    {
        var (text, positions) = Read("");

        text.Should().BeEmpty();
        positions.Should().BeEmpty();
    }

    private static Letter At(string value, double left, double right) =>
        new(value, new PdfRectangle(left, 700, right, 712), 12, "F1", left, 700, right - left, 0);

    private static (string Text, IReadOnlyList<PdfRectangle?> Positions) Read(string content)
    {
        using var document = PdfDocument.Open(ContentStreamFixture.Build(content));
        return document.GetPage(1).GetTextWithPositions();
    }
}
