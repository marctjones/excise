using System;
using System.Linq;
using AwesomeAssertions;
using Excise.Core.Fonts;
using Xunit;

namespace Excise.Core.Tests.Fonts;

public sealed class CffDictTests
{
    /// <summary>The integer examples of Technical Note #5176, Table 4.</summary>
    [Theory]
    [InlineData(new byte[] { 0x8b }, 0)]
    [InlineData(new byte[] { 0xef }, 100)]
    [InlineData(new byte[] { 0x27 }, -100)]
    [InlineData(new byte[] { 0xfa, 0x7c }, 1000)]
    [InlineData(new byte[] { 0xfe, 0x7c }, -1000)]
    [InlineData(new byte[] { 0x1c, 0x27, 0x10 }, 10000)]
    [InlineData(new byte[] { 0x1c, 0xd8, 0xf0 }, -10000)]
    [InlineData(new byte[] { 0x1d, 0x00, 0x01, 0x86, 0xa0 }, 100000)]
    [InlineData(new byte[] { 0x1d, 0xff, 0xfe, 0x79, 0x60 }, -100000)]
    public void Integers_AreReadInEveryLength(byte[] operand, int value) =>
        CffDict.Read([.. operand, 17])[17].Should().Equal(value);

    [Fact]
    public void Entries_SayWhereTheyAre_AndSkipReservedBytes()
    {
        // 1 and the real -2.25 for operator 12 7, a reserved byte and 5 for operator 15, then 7 for nothing.
        byte[] dict = [140, 30, 0xe2, 0xa2, 0x5f, 12, 7, 255, 144, 15, 146];

        var entries = CffDict.Entries(dict).ToList();

        entries.Select(e => (e.Operator, e.Start, e.OperatorStart, e.End)).Should().Equal((1207, 0, 5, 7), (15, 7, 9, 10));
        entries[0].Operands.Should().Equal(1, -2.25);
        entries[1].Operands.Should().Equal(5);
    }

    /// <summary>The second real of Technical Note #5176 §4, and one that isn't a number.</summary>
    [Theory]
    [InlineData(new byte[] { 30, 0x0a, 0x14, 0x05, 0x41, 0xc3, 0xff }, 0.140541e-3)]
    [InlineData(new byte[] { 30, 0xaa, 0xff }, 0)]
    public void Reals_AreRead(byte[] operand, double value) =>
        CffDict.Read([.. operand, 17])[17].Should().Equal(value);

    [Fact]
    public void AnOperandThatRunsPastTheEnd_Throws() =>
        FluentActions.Invoking(() => CffDict.Read([29, 0, 0])).Should().Throw<IndexOutOfRangeException>();
}
