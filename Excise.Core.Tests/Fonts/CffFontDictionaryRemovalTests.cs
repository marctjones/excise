using System.Linq;
using AwesomeAssertions;
using Excise.Core.Fonts;
using Xunit;

namespace Excise.Core.Tests.Fonts;

/// <summary>
/// #2167: a CID-keyed CFF program made of several fonts, as Asian fonts are, where each glyph takes its widths and
/// hints from one of them.
/// </summary>
public sealed class CffFontDictionaryRemovalTests
{
    [Theory]
    [InlineData(0, 20, "10:0 30:1 40:1")]
    [InlineData(3, 20, "10:0 30:1 40:1")]
    [InlineData(3, 40, "10:0 20:0 30:1")]
    public void TheOtherGlyphs_KeepTheFontDictionaryTheyUse(int selectFormat, int removedCid, string left)
    {
        var cff = Build([10, 20, 30, 40], [0, 0, 0, 1, 1], selectFormat);
        Read(cff).Should().Be("10:0 20:0 30:1 40:1", "control");
        var gid = CffGlyphEditor.CidToGid(cff)![removedCid];

        var edited = CffGlyphEditor.BlankOrDeleteGlyphs(cff, new HashSet<int> { gid }, new HashSet<int> { 10, 20, 30, 40 },
            out var removed, out var refusal);

        refusal.Should().BeNull();
        removed.Should().Equal(removedCid);
        Read(edited!).Should().Be(left);
        CffProgram.Read(edited!)!.HasPrivateDictsOf(CffProgram.Read(cff)!).Should().BeTrue();
    }

    [Fact]
    public void AnOffsetThatCannotChange_StaysRight_WhenAGlyphIsEmptied()
    {
        // The document draws one CID of four, so the glyph is emptied in place, and the Top DICT's offsets have three bytes.
        var cff = Build([10, 20, 30, 40], [0, 0, 0, 1, 1], 3, offsetBytes: 3);

        var edited = CffGlyphEditor.BlankOrDeleteGlyphs(cff, new HashSet<int> { 1 }, new HashSet<int> { 10 }, out var removed, out var refusal);

        refusal.Should().BeNull();
        removed.Should().BeNull();
        edited.Should().HaveSameCount(cff);
        Read(edited!).Should().Be("10:0 20:0 30:1 40:1");
        CffGlyphEditor.OutlineGids(edited!).Should().BeEquivalentTo([2, 3, 4]);
    }

    /// <summary>Each CID and the font dictionary its glyph uses.</summary>
    private static string Read(byte[] cff)
    {
        var program = CffProgram.Read(cff)!;
        return string.Join(' ', program.GidToCid!.Zip(program.FontDictOfGlyphs()).Skip(1).Select(g => $"{g.First}:{g.Second}"));
    }

    private static byte[] Build(int[] cids, int[] fontDicts, int selectFormat, int offsetBytes = 5)
    {
        byte[] Int(int v) => offsetBytes == 5 ? [29, 0, 0, (byte)(v >> 8), (byte)v] : [28, (byte)(v >> 8), (byte)v];
        byte[] start = [1, 0, 4, 1, .. CffProgram.BuildIndex(["Test"u8.ToArray()])];
        var charset = CffProgram.WriteCharset([0, .. cids], 0);
        var select = CffProgram.WriteFdSelect(fontDicts, selectFormat);
        var glyphs = CffProgram.BuildIndex([[14], .. cids.Select(cid => new byte[] { 139, 139, 21, (byte)(139 + cid), 6, (byte)(139 + cid), 7, 14 })]);
        byte[][] privates = [[139 + 5, 20], [139 + 6, 20, 139 + 7, 21]];   // defaultWidthX, and nominalWidthX in one of them
        byte[] FontDicts(int at) => CffProgram.BuildIndex(
            [[139 + 2, .. Int(at), 18], [139 + 4, .. Int(at + privates[0].Length), 18]]);
        byte[] Top(int at) => CffProgram.BuildIndex([[
            139, 139, 139, 12, 30,
            .. Int(at), 15, .. Int(at += charset.Length), 12, 37, .. Int(at += select.Length), 17, .. Int(at + glyphs.Length), 12, 36]]);
        var tables = start.Length + Top(0).Length + 4;   // after the empty String and Global Subr INDEXes
        var fontDictsAt = tables + charset.Length + select.Length + glyphs.Length;
        return [.. start, .. Top(tables), 0, 0, 0, 0, .. charset, .. select, .. glyphs,
            .. FontDicts(fontDictsAt + FontDicts(0).Length), .. privates[0], .. privates[1]];
    }
}
