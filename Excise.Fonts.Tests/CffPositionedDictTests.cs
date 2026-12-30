using System;
using AwesomeAssertions;
using Excise.Core.Fonts;
using Xunit;

namespace Excise.Core.Tests.Fonts;

public sealed class CffPositionedDictTests
{
    // Two bytes before it, then 5 for operator 15, the pair 3 and 9 for the Private DICT, and a real for 12 7.
    private static readonly byte[] Font = [0, 0, 144, 15, 142, 148, 18, 30, 0x5f, 12, 7];

    [Fact]
    public void Operands_KeepTheirPlaceInTheFont()
    {
        var dict = new CffPositionedDict(Font, 2, Font.Length);

        dict.First(CffProgram.OpCharset).Should().Be(new CffPositionedDict.Operand(2, 1, 5));
        dict.Private!.Value.Offset.Should().Be(new CffPositionedDict.Operand(5, 1, 9));
        dict.First(1207).Should().Be(new CffPositionedDict.Operand(7, 2, 0));
        dict.First(CffProgram.OpEncoding).Should().BeNull();
    }

    [Fact]
    public void Encode_ChangesTheNamedOffsetsAndCopiesTheRest()
    {
        var dict = new CffPositionedDict(Font, 2, Font.Length);

        dict.Encode(null, null).Should().Equal(Font[2..]);
        dict.Encode(new System.Collections.Generic.Dictionary<int, int> { [CffProgram.OpCharset] = 0x01020304 }, (3, 7)).Should().Equal(
            29, 1, 2, 3, 4, 15, 29, 0, 0, 0, 3, 29, 0, 0, 0, 7, 18, 30, 0x5f, 12, 7);
    }

    [Fact]
    public void ADictThatEndsWithOperandsOrHasAReservedByte_IsNotWritten()
    {
        FluentActions.Invoking(() => new CffPositionedDict([144, 15, 144], 0, 3).Encode(null, null)).Should().Throw<InvalidOperationException>();
        FluentActions.Invoking(() => new CffPositionedDict([255, 15], 0, 2)).Should().Throw<InvalidOperationException>();
    }
}
