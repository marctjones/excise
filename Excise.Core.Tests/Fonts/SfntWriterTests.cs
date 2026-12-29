using System.Buffers.Binary;
using AwesomeAssertions;
using Excise.Core.Fonts;
using Xunit;

namespace Excise.Core.Tests.Fonts;

/// <summary>One writer for the font files Excise makes, cuts down or repairs (#2905).</summary>
public class SfntWriterTests
{
    [Fact]
    public void AWrittenFont_ReadsBack_AndSumsUpToTheFormatsConstant()
    {
        var head = Enumerable.Range(1, 54).Select(i => (byte)i).ToArray();
        var file = SfntWriter.Write(SfntWriter.TrueType, new Dictionary<string, byte[]> { ["post"] = [1, 2, 3, 4, 5], ["head"] = head, ["OS/2"] = [9] });

        var tables = SfntTables.Read(file);
        tables.IsDamaged.Should().BeFalse();
        tables.All.Select(t => t.Tag).Should().Equal("OS/2", "head", "post");
        tables.All.Should().OnlyContain(t => t.Offset % 4 == 0);
        tables.Copy("post").Should().Equal(1, 2, 3, 4, 5);
        tables.Copy("head")!.Where((_, i) => i is < 8 or >= 12).Should().Equal(head.Where((_, i) => i is < 8 or >= 12));
        head[8].Should().Be(9, "the caller's table is not touched");
        Words(file).Aggregate(0u, (sum, word) => unchecked(sum + word)).Should().Be(0xB1B0AFBA);
        // Search range, entry selector and range shift for three tables.
        file[4..12].Should().Equal(0, 3, 0, 32, 0, 1, 0, 16);
    }

    [Fact]
    public void ARewrittenFont_KeepsItsHeaderAndOrder()
    {
        byte[] header = [0x74, 0x72, 0x75, 0x65, 0, 9, 7, 7, 8, 8, 9, 9];

        var file = SfntWriter.Rewrite(header, [KeyValuePair.Create("post", new byte[] { 1 }), KeyValuePair.Create("cmap", new byte[] { 2 })]);

        file[..12].Should().Equal(0x74, 0x72, 0x75, 0x65, 0, 2, 7, 7, 8, 8, 9, 9);
        SfntTables.Read(file).All.Select(t => t.Tag).Should().Equal("post", "cmap");
    }

    [Fact]
    public void AFontOfACollection_BecomesAFileOfItsOwn()
    {
        var font = SfntWriter.Write(SfntWriter.TrueType, new Dictionary<string, byte[]> { ["post"] = [1, 2, 3], ["cmap"] = [4] });
        const int start = 20;
        var collection = new byte[start + font.Length];
        "ttcf"u8.CopyTo(collection);
        collection[11] = 2;
        collection[15] = collection[19] = start;
        font.CopyTo(collection, start);
        for (var i = 0; i < 2; i++)
            collection[start + 12 + 16 * i + 11] += start; // Offsets count from the start of the collection.

        SfntWriter.FromCollection(collection, 1).Should().Equal(font);
        SfntWriter.FromCollection(collection, 2).Should().BeNull();
        SfntWriter.FromCollection(collection[..^6], 0).Should().BeNull("a table is cut off");
        SfntWriter.FromCollection(font, 0).Should().BeNull();
    }

    [Fact]
    public void NamesOfACutOffPostTable_AreReadAsFarAsTheyGo()
    {
        // Version 2.0, three glyphs: the standard names "A" and "B", then the font's own first name.
        byte[] post = [0, 2, 0, 0, .. new byte[28], 0, 3, 0, 36, 0, 37, 1, 2, 3, (byte)'d', (byte)'o', (byte)'t'];

        TrueTypeGlyphData.ReadNames(post, 3).Should().Equal(new Dictionary<int, string> { [0] = "A", [1] = "B", [2] = "dot" });
        TrueTypeGlyphData.ReadNames(post.AsSpan()[..38], 3).Should().Equal(new Dictionary<int, string> { [0] = "A", [1] = "B" });
        TrueTypeGlyphData.ReadNames([0, 1, 0, 0], 37)[36].Should().Be("A");
    }

    private static IEnumerable<uint> Words(byte[] file) =>
        file.Chunk(4).Select(word => BinaryPrimitives.ReadUInt32BigEndian(word));
}
