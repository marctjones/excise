using AwesomeAssertions;
using Excise.Objects.Filters.Jpx;
using Excise.TestSupport;
using Xunit;

namespace Excise.Objects.Tests.Filters.Jpx;

/// <summary>
/// #2279: the JP2 header's colour facts are read from the bytes as stored, so a
/// codec handed the bare codestream does not take them with it.
/// </summary>
public sealed class Jp2HeaderTests
{
    [Fact]
    public void BareCodestream_HasNoHeader()
        => JpxDecoder.ReadJp2Header(JpxColourFixtures.FlatRgbCodestream()).Should().BeSameAs(Jp2Header.Empty);

    [Fact]
    public void EnumeratedColr_IsReadWithItsParameters()
    {
        var jp2 = JpxColourFixtures.Jp2(
            JpxColourFixtures.FlatRgbCodestream(), 3,
            [JpxColourFixtures.Enumerated(14, JpxColourFixtures.LabRangeLikePdf)]);

        var header = JpxDecoder.ReadJp2Header(jp2);

        var colour = header.ColourSpecifications.Should().ContainSingle().Subject;
        colour.Method.Should().Be(1);
        colour.EnumeratedColourSpace.Should().Be(14);
        colour.Data.Length.Should().Be(4 + (7 * 4), "EnumCS then RL OL RA OA RB OB IL");
        header.HasPalette.Should().BeFalse();
    }

    [Fact]
    public void IccColr_KeepsTheProfileBytes()
    {
        var profile = JpxColourFixtures.LinearSrgbPrimariesProfile();
        var jp2 = JpxColourFixtures.Jp2(
            JpxColourFixtures.FlatRgbCodestream(), 3, [JpxColourFixtures.RestrictedIcc(profile)]);

        var colour = JpxDecoder.ReadJp2Header(jp2).ColourSpecifications.Should().ContainSingle().Subject;

        colour.Method.Should().Be(2);
        colour.EnumeratedColourSpace.Should().Be(-1);
        colour.Data.Should().Equal(profile);
    }

    [Fact]
    public void SeveralColrBoxes_PaletteAndCdef_AreAllRead()
    {
        var jp2 = JpxColourFixtures.Jp2(
            JpxColourFixtures.FlatRgbCodestream(), 3,
            [JpxColourFixtures.Enumerated(16), JpxColourFixtures.Enumerated(Jp2Header.EnumeratedSycc)],
            JpxColourFixtures.Box("pclr", [0, 1, 3, 7, 7, 7, 1, 2, 3]),
            JpxColourFixtures.Cdef((0, 0, 3), (1, 0, 2), (2, 0, 1)));

        var header = JpxDecoder.ReadJp2Header(jp2);

        header.ColourSpecifications.Select(c => c.EnumeratedColourSpace).Should().Equal(16, 18);
        header.HasEnumeratedColourSpace(Jp2Header.EnumeratedSycc).Should().BeTrue();
        header.HasPalette.Should().BeTrue();
        header.ComponentDefinitions.Should().Equal(
            new JpxComponentDefinition(0, 0, 3),
            new JpxComponentDefinition(1, 0, 2),
            new JpxComponentDefinition(2, 0, 1));
    }

    [Fact]
    public void ByPrecedence_HighestPrecedenceThenBestApproximation()
    {
        // colr payloads: METH PREC APPROX EnumCS. File order: 17 (prec 0, approx 0),
        // 16 (prec 0, approx 1), 12 (prec 1, approx 2).
        var jp2 = JpxColourFixtures.Jp2(
            JpxColourFixtures.FlatRgbCodestream(), 3,
            [[1, 0, 0, 0, 0, 0, 17], [1, 0, 1, 0, 0, 0, 16], [1, 1, 2, 0, 0, 0, 12]]);

        var header = JpxDecoder.ReadJp2Header(jp2);

        header.ByPrecedence().Select(c => c.EnumeratedColourSpace).Should().Equal(12, 16, 17);
        header.BitsPerComponent.Should().Be(8, "ihdr BPC 7 means 8 bits");
        header.PrefersSycc.Should().BeFalse();
    }

    [Fact]
    public void PrefersSycc_OnlyWhenSyccLeads()
    {
        var syccFirst = JpxColourFixtures.Jp2(
            JpxColourFixtures.FlatRgbCodestream(), 3,
            [JpxColourFixtures.Enumerated(18), JpxColourFixtures.Enumerated(16)]);
        var syccOutranked = JpxColourFixtures.Jp2(
            JpxColourFixtures.FlatRgbCodestream(), 3,
            [JpxColourFixtures.Enumerated(18), [1, 1, 1, 0, 0, 0, 16]]);

        JpxDecoder.ReadJp2Header(syccFirst).PrefersSycc.Should().BeTrue();
        JpxDecoder.ReadJp2Header(syccOutranked).PrefersSycc.Should().BeFalse();
    }

    [Fact]
    public void TruncatedHeaderBox_IsNotAFact()
    {
        var jp2 = JpxColourFixtures.Jp2(JpxColourFixtures.FlatRgbCodestream(), 3, [JpxColourFixtures.Enumerated(16)]);
        var truncated = jp2.AsSpan(0, 40).ToArray(); // cut inside jp2h

        JpxDecoder.ReadJp2Header(truncated).ColourSpecifications.Should().BeEmpty();
    }
}
