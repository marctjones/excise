using System.Buffers.Binary;
using System.Text;
using AwesomeAssertions;
using Excise.Core.Fonts;
using Xunit;

namespace Excise.Core.Tests.Fonts;

/// <summary>One answer to a damaged table list, for every reader (#2899).</summary>
public class SfntTablesTests
{
    private const int DataStart = 12 + 3 * 16;

    [Fact]
    public void TablesOfAWholeFont_AreReadInOrder()
    {
        var tables = SfntTables.Read(Font(("maxp", DataStart, 4), ("cvt ", DataStart + 4, 0), ("post", DataStart + 4, 4)));

        tables.IsDamaged.Should().BeFalse();
        tables.All.Select(t => t.Tag).Should().Equal("maxp", "cvt ", "post");
        tables.Copy("post").Should().Equal(5, 6, 7, 8);
        tables.Contains("cvt ").Should().BeTrue();
        tables.Copy("cvt ").Should().BeNull("it is empty");
        tables.Find("glyf").Should().BeNull();
    }

    [Fact]
    public void ATablePastTheEnd_IsCutThere_AndOneOutsideIsMissing()
    {
        var tables = SfntTables.Read(Font(("maxp", DataStart, 4), ("post", DataStart + 4, 400), ("name", uint.MaxValue - 2, 4)));

        tables.IsDamaged.Should().BeTrue();
        tables.Copy("post").Should().Equal(5, 6, 7, 8);
        tables.Contains("name").Should().BeFalse();
    }

    [Fact]
    public void TheFirstOfTwoTablesWithOneName_Counts()
    {
        var tables = SfntTables.Read(Font(("post", DataStart, 2), ("maxp", DataStart, 4), ("post", DataStart + 4, 4)));

        tables.IsDamaged.Should().BeFalse();
        tables.Copy("post").Should().Equal(1, 2);
        tables.All.Should().HaveCount(2);
    }

    [Fact]
    public void AListCutShort_GivesTheTablesItStillHas()
    {
        var font = Font(("maxp", 4, 4), ("post", 8, 4), ("name", 0, 4));

        var tables = SfntTables.Read(font[..40]);

        tables.IsDamaged.Should().BeTrue();
        tables.All.Select(t => t.Tag).Should().Equal("maxp");
        SfntTables.Read(font[..11]).IsDamaged.Should().BeTrue();
    }

    [Theory]
    [InlineData("\0\u0001\0\0", true)]
    [InlineData("OTTO", true)]
    [InlineData("true", true)]
    [InlineData("ttcf", false)] // a collection of fonts
    [InlineData("%!PS", false)]
    [InlineData("\u0001\0\u0004\u0001", false)] // bare CFF
    [InlineData("OTT", false)]
    public void TheStartOfAFile_TellsWhetherItIsAFont(string start, bool isFont) =>
        SfntTables.IsFont(Encoding.Latin1.GetBytes(start)).Should().Be(isFont);

    private static byte[] Font(params (string Tag, uint Offset, uint Length)[] list)
    {
        var font = new byte[DataStart + 8];
        for (var i = 0; i < 8; i++) font[DataStart + i] = (byte)(i + 1);
        font[1] = 1;
        font[5] = (byte)list.Length;
        for (var i = 0; i < list.Length; i++)
        {
            Encoding.ASCII.GetBytes(list[i].Tag, font.AsSpan(12 + 16 * i));
            BinaryPrimitives.WriteUInt32BigEndian(font.AsSpan(20 + 16 * i), list[i].Offset);
            BinaryPrimitives.WriteUInt32BigEndian(font.AsSpan(24 + 16 * i), list[i].Length);
        }
        return font;
    }
}
