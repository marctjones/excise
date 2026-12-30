using AwesomeAssertions;
using Excise.Objects.ColorSpaces;
using Excise.Objects.Primitives;
using Xunit;

namespace Excise.Objects.Tests.ColorSpaces;

/// <summary>
/// #2230: ExtGState <c>/BM</c> (ISO 32000-2 §11.6.3, §11.3.5) is a name or an array of names;
/// for an array a reader uses the first name it recognises, Normal if none. The renderer read
/// only the name form, so <c>/BM [/SoftLight]</c> drew Normal; the walker read the array's
/// first entry whether it knew it or not. Both now read through <see cref="PdfBlendModes"/>.
/// <para>Renderer-free on purpose: mutool takes an array's first entry even when it does not
/// recognise it, so <c>[/Bogus /Multiply]</c> is pinned to the spec here; pdftocairo follows the
/// spec (<c>BlendModeArrayOracleTests</c>).</para>
/// </summary>
public class BlendModeNameTests
{
    [Theory]
    [InlineData("Multiply", "Multiply")]
    [InlineData("SoftLight", "SoftLight")]
    [InlineData("Luminosity", "Luminosity")]
    [InlineData("Normal", "Normal")]
    [InlineData("Compatible", "Normal")] // Table 134: deprecated synonym of Normal
    [InlineData("Bogus", "Normal")]
    public void Name_IsReadThroughTables134And135(string name, string expected)
        => PdfBlendModes.FromObject(new PdfName(name)).Should().Be(expected);

    [Fact]
    public void Array_OfOneName_SelectsThatName()
        => PdfBlendModes.FromObject(new PdfArray(new PdfName("SoftLight"))).Should().Be("SoftLight");

    [Fact]
    public void Array_SelectsTheFirstRecognisedName_NotTheFirstEntry()
        => PdfBlendModes.FromObject(new PdfArray(new PdfName("Bogus"), new PdfName("Multiply"), new PdfName("Screen")))
            .Should().Be("Multiply");

    [Fact]
    public void Array_WithNoRecognisedName_IsNormal()
        => PdfBlendModes.FromObject(new PdfArray(new PdfName("Bogus"), new PdfInteger(3))).Should().Be("Normal");

    [Fact]
    public void EmptyArray_MissingEntry_AndNonName_AreNormal()
    {
        PdfBlendModes.FromObject(new PdfArray()).Should().Be("Normal");
        PdfBlendModes.FromObject(null).Should().Be("Normal");
        PdfBlendModes.FromObject(new PdfInteger(1)).Should().Be("Normal");
    }
}
