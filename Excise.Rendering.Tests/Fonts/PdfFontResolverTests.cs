using AwesomeAssertions;
using System.Text;
using Excise.Objects.Primitives;
using Excise.Rendering.Fonts;
using Xunit;

namespace Excise.Rendering.Tests.Fonts;

[Trait("Kind", "Unit")]
public class PdfFontResolverTests
{
    [Fact]
    public void Resolve_UsesEncodingDictionaryBaseEncoding()
    {
        var encoding = new PdfDictionary
        {
            ["BaseEncoding"] = new PdfName("MacRomanEncoding"),
            ["Differences"] = new PdfArray(new PdfInteger(65), new PdfName("A"))
        };
        var font = new PdfDictionary
        {
            ["Subtype"] = new PdfName("Type1"),
            ["BaseFont"] = new PdfName("TestSubset"),
            ["Encoding"] = encoding
        };

        var resolved = PdfFontResolver.Resolve("F1", font);

        resolved.ResourceName.Should().Be("F1");
        resolved.Subtype.Should().Be("Type1");
        resolved.BaseFont.Should().Be("TestSubset");
        resolved.EncodingName.Should().Be("MacRomanEncoding");
        resolved.EncodingDictionary.Should().BeSameAs(encoding);
    }

    [Fact]
    public void Resolve_NameEncodingOverridesDictionaryBaseEncodingFallback()
    {
        var font = new PdfDictionary
        {
            ["Subtype"] = new PdfName("Type3"),
            ["Encoding"] = new PdfName("WinAnsiEncoding")
        };

        var resolved = PdfFontResolver.Resolve("F2", font);

        resolved.IsType3.Should().BeTrue();
        resolved.EncodingName.Should().Be("WinAnsiEncoding");
        resolved.EncodingDictionary.Should().BeNull();
    }

    [Theory]
    [InlineData("WinAnsiEncoding", 180, 333)]  // quotesingle, grave (#2196, as the walk does for #1847)
    [InlineData(null, 333, 333)]                // built-in StandardEncoding: quoteright, quoteleft
    public void Resolve_StandardFontWithoutWidths_TakesCodes39And96FromTheDeclaredEncoding(
        string? encoding, int expected39, int expected96)
    {
        var font = new PdfDictionary
        {
            ["Subtype"] = new PdfName("Type1"),
            ["BaseFont"] = new PdfName("Times-Roman"),
        };
        if (encoding != null) font["Encoding"] = new PdfName(encoding);

        var resolved = PdfFontResolver.Resolve("F1", font);

        resolved.Widths.Should().NotBeNull();
        resolved.Widths![39].Should().Be(expected39);
        resolved.Widths[96].Should().Be(expected96);
    }

    /// <summary>render fuzz target: a /Widths entry that is no number threw and cost the page.</summary>
    [Fact]
    public void Resolve_NonNumericWidth_TakesMissingWidth()
    {
        var font = new PdfDictionary
        {
            ["Subtype"] = new PdfName("Type1"),
            ["BaseFont"] = new PdfName("Test"),
            ["Widths"] = new PdfArray(new PdfInteger(500), new PdfName("X")),
            ["FontDescriptor"] = new PdfDictionary { ["MissingWidth"] = new PdfInteger(250) },
        };

        PdfFontResolver.Resolve("F1", font).Widths.Should().Equal(500f, 250f);
    }

    [Fact]
    public void Resolve_CapturesWidthsFirstCharAndDescriptorMissingWidth()
    {
        var descriptor = new PdfDictionary
        {
            ["MissingWidth"] = new PdfInteger(375)
        };
        var font = new PdfDictionary
        {
            ["Subtype"] = new PdfName("Type1"),
            ["FirstChar"] = new PdfInteger(32),
            ["Widths"] = new PdfArray(new PdfInteger(250), new PdfInteger(500), new PdfInteger(750)),
            ["FontDescriptor"] = descriptor
        };

        var resolved = PdfFontResolver.Resolve("F3", font);

        resolved.FirstChar.Should().Be(32);
        resolved.Widths.Should().Equal(250f, 500f, 750f);
        resolved.MissingWidth.Should().Be(375f);
        resolved.FontDescriptor.Should().BeSameAs(descriptor);
    }

    [Fact]
    public void Resolve_ParsesToUnicodeCMapIntoResolvedModel()
    {
        var cmap = Encoding.ASCII.GetBytes("""
            1 begincodespacerange
            <00> <ff>
            endcodespacerange
            1 beginbfchar
            <41> <0041>
            endbfchar
            """);
        var font = new PdfDictionary
        {
            ["Subtype"] = new PdfName("Type1"),
            ["ToUnicode"] = new PdfStream(cmap)
        };

        var resolved = PdfFontResolver.Resolve("F4", font);

        resolved.ToUnicodeMap.Should().NotBeNull();
        resolved.ToUnicodeMap![0x41].Should().Be("A");
    }

    [Fact]
    public void Resolve_DefaultsToHelveticaWinAnsiAndNonCompositeFlagsWhenFontMissing()
    {
        var resolved = PdfFontResolver.Resolve("Missing", null);

        resolved.BaseFont.Should().Be("Helvetica");
        resolved.EncodingName.Should().Be("WinAnsiEncoding");
        resolved.IsType0.Should().BeFalse();
        resolved.IsType3.Should().BeFalse();
        resolved.Widths.Should().BeNull();
    }
}
