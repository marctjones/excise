using System.Text;
using AwesomeAssertions;
using Excise.Core.Fonts;
using Excise.Core.Primitives;
using Excise.Core.Text;
using Xunit;

namespace Excise.Core.Tests.Text;

/// <summary>
/// #2260: the one /Encoding resolver the walker and the renderer share.
/// </summary>
public class Type0EncodingCMapTests
{
    private static PdfStream Stream(string content)
    {
        var bytes = Encoding.ASCII.GetBytes(content);
        var dict = new PdfDictionary();
        dict.Set("Length", new PdfInteger(bytes.Length));
        return new PdfStream(dict, bytes);
    }

    [Fact]
    public void IdentityNames_HaveNoCMap()
    {
        Type0EncodingCMap.Resolve(new PdfName("Identity-H")).Should().Be(((CidCMap?)null, false));
        Type0EncodingCMap.Resolve(new PdfName("Identity-V")).Should().Be(((CidCMap?)null, true));
    }

    [Fact]
    public void RegisteredNames_LoadTheShippedCMap_AndTheirWritingMode()
    {
        var (h, hVertical) = Type0EncodingCMap.Resolve(new PdfName("90ms-RKSJ-H"));
        h.Should().NotBeNull();
        hVertical.Should().BeFalse();

        var (v, vVertical) = Type0EncodingCMap.Resolve(new PdfName("90ms-RKSJ-V"));
        v.Should().NotBeNull();
        vVertical.Should().BeTrue();

        Type0EncodingCMap.Resolve(new PdfName("No-Such-CMap")).CMap.Should().BeNull();
    }

    [Fact]
    public void JunkOrEmptyStream_HasNoCMap_SoCodesStayTwoByteIdentity()
    {
        // An empty CidCMap maps every code to CID 0 (§9.7.6.3, #2181); a
        // stream that declares nothing must not get one, or the renderer
        // draws .notdef where extraction reads identity CIDs.
        Type0EncodingCMap.Resolve(Stream("%% not a cmap <<<<[[[ (((")).CMap.Should().BeNull();
        Type0EncodingCMap.Resolve(Stream("/No-Such-CMap usecmap")).CMap.Should().BeNull();
    }

    [Fact]
    public void EmptyStreamWithWMode1_IsVertical()
    {
        Type0EncodingCMap.Resolve(Stream("/WMode 1 def")).Should().Be(((CidCMap?)null, true));
    }

    [Fact]
    public void ParsedStream_IsUsed()
    {
        var (cmap, vertical) = Type0EncodingCMap.Resolve(Stream("""
            1 begincodespacerange <00> <FF> endcodespacerange
            1 begincidrange <00> <FF> 0 endcidrange
            """));
        cmap.Should().NotBeNull();
        vertical.Should().BeFalse();
        cmap!.DecodeDetailed([0x99, 0x98]).Should().Equal((0x99, 0x99, 1), (0x98, 0x98, 1));
    }

    [Fact]
    public void OneByteIdentity_DecodesEachByteAsItsOwnCid()
    {
        // The #659 fallback for an unreadable stream with a uniformly 1-byte
        // codespace, as a CMap so both consumers decode through DecodeDetailed.
        CidCMap.OneByteIdentity.DecodeDetailed([0x99, 0x00, 0xFF])
            .Should().Equal((0x99, 0x99, 1), (0x00, 0x00, 1), (0xFF, 0xFF, 1));
        CidCMap.OneByteIdentity.IsEmpty.Should().BeFalse();
    }
}
