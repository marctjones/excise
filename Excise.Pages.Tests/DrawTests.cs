using AwesomeAssertions;
using Excise.Core.Document;
using Excise.TestSupport;
using SkiaSharp;
using Xunit;

namespace Excise.Pages.Tests;

public class DrawTests
{
    private const double Scale = 1.3337;

    [Theory]
    [InlineData("")]
    [InlineData("/Rotate 90 /CropBox [50 60 500 700]")]
    [InlineData("/UserUnit 1.5")]
    public void TilesSideBySide_AreThePageDrawnAtOnce(string entries)
    {
        using var program = Conversation.About(Pdf(entries));
        const int side = 1200, tile = 170;
        var whole = program.Draw(0, Scale, 0, 0, side, side).Rest;
        whole.Should().HaveCount(4 * side * side);
        whole.Where((_, i) => i % 4 == 3).Should().OnlyContain(alpha => alpha == 255);
        whole.Should().Contain(value => value != 255, "the page has text on it");

        // Another program, so that the tiles are not cut from the drawing above.
        using var other = Conversation.About(Pdf(entries));
        for (var y = 0; y < side; y += tile)
        {
            for (var x = 0; x < side; x += tile)
            {
                var (width, height) = (Math.Min(tile, side - x), Math.Min(tile, side - y));
                var drawn = other.Draw(0, Scale, x, y, width, height).Rest;
                Cut(whole, side, x, y, width, height).AsSpan().SequenceEqual(drawn).Should().BeTrue($"the tile at {x}, {y}");
            }
        }
    }

    [Fact]
    public void ATurnOf90_DrawsThePageOnItsSide_AndMovesTheWordsWithIt()
    {
        using var program = Conversation.About(Pdf());

        var upright = program.Draw(0, 1, 60, 20, 80, 40);
        var turned = program.Ask("""{"ask":"draw","page":0,"turn":90,"scale":1,"x":700,"y":60,"width":80,"height":40}""");
        turned.Error.Should().BeNull();
        turned.Rest.Should().HaveCount(80 * 40 * 4);
        turned.Rest.Should().Contain(value => value != 255, "the turned tile covers the line that was at the top");
        upright.Rest.Should().Contain(value => value != 255);

        var words = program.Ask("""{"ask":"words","page":0,"turn":90}""");
        words["text"].GetString().Should().StartWith("Line 0");
        var place = words.Places()[0];
        place[0].Should().BeGreaterThan(700, "a turn of 90 moves the top of the page to the right");

        program.Ask("""{"ask":"draw","page":0,"turn":45,"scale":1,"x":0,"y":0,"width":10,"height":10}""")
            .Error.Should().Be("unsupported");
    }

    [Fact]
    public void WhatIsPastThePage_IsWhite()
    {
        using var program = Conversation.About(Pdf(contents: "0 0 0 rg 0 0 612 792 re f"));

        var drawn = program.Draw(0, 1, 602, 782, 20, 20).Rest;

        for (var y = 0; y < 20; y++)
            for (var x = 0; x < 20; x++)
                drawn[(y * 20 + x) * 4].Should().Be((byte)(x < 10 && y < 10 ? 0 : 255), $"at {x}, {y}");
        program.Draw(0, 1, 5000, 5000, 3, 3).Rest.Should().OnlyContain(value => value == 255);
        program.Draw(0, 1, -5, -5, 3, 3).Rest.Should().OnlyContain(value => value == 255);
    }

    [Fact]
    public void TheBytesAreRedGreenBlueAlpha_FromTheTop()
    {
        using var program = Conversation.About(Pdf(contents: "1 0 0 rg 0 700 612 92 re f 0 0 1 rg 0 0 612 92 re f"));

        program.Draw(0, 1, 300, 10, 1, 1).Rest.Should().Equal(255, 0, 0, 255);
        program.Draw(0, 1, 300, 400, 1, 1).Rest.Should().Equal(255, 255, 255, 255);
        program.Draw(0, 1, 300, 780, 1, 1).Rest.Should().Equal(0, 0, 255, 255);
    }

    [Fact]
    public void APageTooLargeToDrawAtOnce_IsDrawnInBlocksThatFit()
    {
        using var document = PdfDocument.Open(Pdf());
        using var whole = new DrawnPages(maxKeptPixels: 4_000_000, maxWholePagePixels: 4_000_000, blockSide: 256);
        using var blocks = new DrawnPages(maxKeptPixels: 256 * 256 * 3, maxWholePagePixels: 1000, blockSide: 256);
        var page = document.GetPage(1);
        var area = SKRectI.Create(90, 40, 600, 300);

        var expected = whole.Draw(page, Scale, area, CancellationToken.None);
        var drawn = blocks.Draw(page, Scale, area, CancellationToken.None);

        whole.Draws.Should().Be(1);
        blocks.Draws.Should().Be(3 * 2);
        // Skia rounds a few edges of letters differently where a drawing begins elsewhere (#2780).
        var different = expected.Zip(drawn).Count(pair => Math.Abs(pair.First - pair.Second) > 2);
        different.Should().BeLessThan(expected.Length / 500);
    }

    [Fact]
    public void DrawingsAreKept_AndTheOldestIsLetGo()
    {
        using var document = PdfDocument.Open(Pdf());
        using var drawn = new DrawnPages(maxKeptPixels: 1_000_000, maxWholePagePixels: 1_000_000, blockSide: 256);
        var page = document.GetPage(1);
        void Draw(double scale) => drawn.Draw(page, scale, SKRectI.Create(0, 0, 50, 50), CancellationToken.None);

        Draw(1);
        Draw(1);
        drawn.Draws.Should().Be(1);
        Draw(0.5);   // both fit
        Draw(1);
        drawn.Draws.Should().Be(2);
        Draw(0.95);  // the drawing at 0.5 has to go
        Draw(0.95);
        Draw(1);
        drawn.Draws.Should().Be(3);
        Draw(0.5);
        drawn.Draws.Should().Be(4);
    }

    [Theory]
    [InlineData("""{"ask":"draw","page":0,"scale":1,"x":0,"y":0,"width":4001,"height":4000}""", "too-large")]
    [InlineData("""{"ask":"draw","page":0,"scale":1,"x":2147483647,"y":0,"width":10,"height":10}""", "too-large")]
    [InlineData("""{"ask":"draw","page":0,"scale":1e300,"x":0,"y":0,"width":10,"height":10}""", "too-large")]
    [InlineData("""{"ask":"draw","page":0,"scale":1,"x":0,"y":0,"width":0,"height":10}""", "failed")]
    [InlineData("""{"ask":"draw","page":0,"scale":-1,"x":0,"y":0,"width":10,"height":10}""", "failed")]
    [InlineData("""{"ask":"draw","page":0,"scale":0,"x":0,"y":0,"width":10,"height":10}""", "failed")]
    [InlineData("""{"ask":"draw","page":0,"scale":"2","x":0,"y":0,"width":10,"height":10}""", "failed")]
    [InlineData("""{"ask":"draw","page":1,"scale":1,"x":0,"y":0,"width":10,"height":10}""", "failed")]
    [InlineData("""{"ask":"draw","page":-1,"scale":1,"x":0,"y":0,"width":10,"height":10}""", "failed")]
    [InlineData("""{"ask":"draw","page":0.5,"scale":1,"x":0,"y":0,"width":10,"height":10}""", "failed")]
    [InlineData("""{"ask":"draw","page":0}""", "failed")]
    [InlineData("[]", "failed")]
    public void AWrongQuestion_GetsAnError_AndTheNextOneAnAnswer(string question, string error)
    {
        using var program = Conversation.About(Pdf());

        program.Ask(question).Error.Should().Be(error);
        program.Draw(0, 1, 0, 0, 10, 10).Error.Should().BeNull();
    }

    [Fact]
    public void AVeryLargeAndAVerySmallScale_AreDrawn()
    {
        using var program = Conversation.About(Pdf(contents: "0 g 0 0 612 792 re f"));

        program.Draw(0, 400, 612 * 400 - 1, 792 * 400 - 1, 2, 2).Rest[..12].Should().Equal(0, 0, 0, 255, 255, 255, 255, 255, 255, 255, 255, 255);
        program.Draw(0, 0.0001, 0, 0, 1, 1).Error.Should().BeNull();
    }

    [Theory]
    [InlineData("", "/BaseFont /ABCDEF+HeiseiMin-W3", "missing-font: HeiseiMin-W3\n")]
    [InlineData("3 Tr", "/BaseFont /ABCDEF+HeiseiMin-W3", "")]
    [InlineData("", "", "")]
    public void AFontThatNobodyHas_IsNamed_WhenItHasANameAndItsTextIsShown(string state, string name, string expected)
    {
        var pdf = new RawPdf();
        pdf.Set(6, $"<< /Type /Font /Subtype /Type0 {name} /Encoding /Identity-H /DescendantFonts [7 0 R] /ToUnicode 8 0 R >>");
        pdf.Set(7, "<< /Type /Font /Subtype /CIDFontType0 /BaseFont /ABCDEF+HeiseiMin-W3 /CIDSystemInfo << /Registry (Adobe) /Ordering (Identity) /Supplement 0 >> >>");
        // U+10FFFD is for private use, so no system has a letter for it.
        pdf.SetStream(8, "", """
            /CIDInit /ProcSet findresource begin 12 dict begin begincmap
            1 begincodespacerange <0000> <FFFF> endcodespacerange
            2 beginbfchar <0001> <DBFFDFFD> <0002> <0020> endbfchar
            endcmap end end
            """);
        pdf.SetStream(5, "", $"BT {state} /F1 12 Tf 72 700 Td <00010002> Tj ET");
        using var program = Conversation.About(pdf.Build());

        var answers = new[] { program.Draw(0, 1, 0, 0, 200, 200), program.Draw(0, 1, 0, 0, 100, 100), program.Draw(0, 2, 0, 0, 200, 200) };

        foreach (var answer in answers)
        {
            answer.Json.GetRawText().Should().Be(expected.Length > 0 ? """{"missing-fonts":["HeiseiMin-W3"]}""" : "{}");
            answer.Rest.Should().NotBeEmpty("the page still comes with it");
        }
        program.Log.ReplaceLineEndings("\n").Should().Be(expected);
    }

    [Fact]
    public void OrdinaryText_IsMissingNoFont()
    {
        using var program = Conversation.About(Pdf());

        program.Draw(0, 1, 0, 0, 200, 200).Error.Should().BeNull();

        program.Log.Should().BeEmpty();
    }

    private static byte[] Pdf(string entries = "", string contents = "")
    {
        var pdf = new RawPdf();
        pdf.Set(3, RawPdf.Page(entries));
        var lines = Enumerable.Range(0, 40).Select(i => RawPdf.ShowText($"Line {i} of the page, with some letters", 760 - i * 18));
        pdf.SetStream(5, "", contents.Length > 0 ? contents : string.Join('\n', lines) + "\n0.7 w 0.2 0.5 0.8 RG 70 100 m 500 730 l S");
        return pdf.Build();
    }

    private static byte[] Cut(byte[] whole, int side, int x, int y, int width, int height)
    {
        var cut = new byte[width * height * 4];
        for (var row = 0; row < height; row++)
            whole.AsSpan(((y + row) * side + x) * 4, width * 4).CopyTo(cut.AsSpan(row * width * 4));
        return cut;
    }
}
