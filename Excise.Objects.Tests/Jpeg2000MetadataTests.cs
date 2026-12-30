using System;
using System.Text;
using AwesomeAssertions;
using Excise.Core.Graphics;
using Excise.TestSupport;
using Xunit;
using static Excise.TestSupport.JpxColourFixtures;

namespace Excise.Core.Tests.Graphics;

/// <summary>#2610: metadata leaves a JPEG 2000 picture, and nothing the picture is drawn with does.</summary>
public class Jpeg2000MetadataTests
{
    private static readonly byte[] Secret = "Zanzibar"u8.ToArray();
    private static readonly byte[][] Srgb = [Enumerated(16)];

    /// <summary>The fixture codestream with its encoder's comment blanked, as a stripped picture has it.</summary>
    private static byte[] BlankedCodestream()
    {
        var codestream = FlatRgbCodestream();
        var comment = "Created by OpenJPEG version 2.5.4"u8;
        codestream.AsSpan(codestream.AsSpan().IndexOf(comment), comment.Length).Fill((byte)' ');
        return codestream;
    }

    private static byte[] CleanFile(params byte[][] headerBoxes) => Jp2(BlankedCodestream(), 3, Srgb, headerBoxes);

    [Fact]
    public void APictureWithoutMetadata_IsLeftAlone()
    {
        Jpeg2000Metadata.Strip(CleanFile()).Should().BeNull();
        Jpeg2000Metadata.Strip([.. BlankedCodestream(), 0, (byte)'\n']).Should().BeNull("padding is not metadata");
    }

    [Theory]
    [InlineData("xml ")]
    [InlineData("uuid")]
    [InlineData("asoc")]
    [InlineData("jp2i")]
    [InlineData("free")]
    [InlineData("zzzz")]
    public void ABoxThePictureDoesNotNeed_IsDropped(string type)
    {
        var box = Box(type, Secret);
        var clean = CleanFile();
        var codestreamBox = clean.Length - BlankedCodestream().Length - 8;

        Jpeg2000Metadata.Strip([.. clean, .. box]).Should().Equal(clean);
        Jpeg2000Metadata.Strip([.. clean[..codestreamBox], .. box, .. clean[codestreamBox..]]).Should().Equal(clean);
        Jpeg2000Metadata.Strip(CleanFile(box)).Should().Equal(clean, "a box inside the header is found too");
    }

    [Fact]
    public void TheBoxesThatDecideTheColours_Stay()
    {
        var channels = Cdef((0, 0, 1), (1, 0, 2), (2, 0, 3));

        Jpeg2000Metadata.Strip(CleanFile(channels, Box("lbl ", Secret))).Should().Equal(CleanFile(channels));
    }

    [Fact]
    public void AFurtherPicture_IsDropped()
    {
        var clean = CleanFile();

        Jpeg2000Metadata.Strip([.. clean, .. Box("jp2c", FlatRgbCodestream())]).Should().Equal(clean);
    }

    [Fact]
    public void Comments_AreBlanked_InTheMainAndTheTileHeader()
    {
        var original = FlatRgbCodestream();
        // A tile-part whose own header holds a comment, with its length (Psot) to match.
        var sod = original.AsSpan().IndexOf([(byte)0xFF, (byte)0x93]);
        var sot = original.AsSpan().IndexOf([(byte)0xFF, (byte)0x90]);
        byte[] comment = [0xFF, 0x64, 0, 12, 0, 1, .. Secret];
        byte[] codestream = [.. original[..sod], .. comment, .. original[sod..]];
        codestream[sot + 9] += (byte)comment.Length;

        var stripped = Jpeg2000Metadata.Strip(codestream)!;

        stripped.Length.Should().Be(codestream.Length, "lengths and offsets in the codestream still hold");
        Encoding.Latin1.GetString(stripped).Should().NotContain("Zanzibar").And.NotContain("OpenJPEG");
        stripped[(sod + comment.Length)..].Should().Equal(original[sod..], "the compressed picture is untouched");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void WhatFollowsTheEndMarker_IsCut(bool unknownTileLength)
    {
        var codestream = BlankedCodestream();
        if (unknownTileLength)
        {
            var sot = codestream.AsSpan().IndexOf([(byte)0xFF, (byte)0x90]);
            codestream.AsSpan(sot + 6, 4).Clear();
        }

        Jpeg2000Metadata.Strip([.. codestream, .. Secret]).Should().Equal(codestream);
        Jpeg2000Metadata.Strip(Jp2([.. codestream, .. Secret], 3, Srgb)).Should().Equal(Jp2(codestream, 3, Srgb));
    }

    [Fact]
    public void APictureCutShort_LosesItsCommentsAndKeepsItsData()
    {
        var cut = FlatRgbCodestream()[..^20];

        Jpeg2000Metadata.Strip(cut).Should().Equal(BlankedCodestream()[..^20]);
    }

    [Fact]
    public void DataThatCannotBeFollowed_IsRefused()
    {
        byte[][] damaged =
        [
            [],
            "no picture"u8.ToArray(),
            CleanFile()[..40],
            [.. Box("ftyp", Secret), .. Box("xml ", Secret)],
            Jp2(Secret, 3, Srgb),
            [0xFF, 0x4F, 0, 0, 0, 0],
        ];

        foreach (var data in damaged)
            FluentStrip(data).Should().Throw<ArgumentException>();

        static Action FluentStrip(byte[] data) => () => Jpeg2000Metadata.Strip(data);
    }
}
