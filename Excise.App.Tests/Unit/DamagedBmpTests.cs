using System.Buffers.Binary;
using AwesomeAssertions;
using Excise.App.Services;
using Excise.Formats.Pictures;
using SkiaSharp;
using Xunit;

namespace Excise.App.Tests.Unit;

/// <summary>
/// A BMP whose header puts the pixels beyond two gigabytes used to end the whole program, from inside Skia.
/// Where that comes back, the test run itself ends here.
/// </summary>
public class DamagedBmpTests
{
    /// <summary>A sound 7 x 5 bitmap of 32 bits, except for where it says its pixels start.</summary>
    private static byte[] Bmp(uint pixelOffset)
    {
        var bytes = new byte[54 + 7 * 5 * 4];
        "BM"u8.CopyTo(bytes);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(2), bytes.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(10), pixelOffset);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(14), 40);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(18), 7);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(22), 5);
        BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan(26), 1);
        BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan(28), 32);
        return bytes;
    }

    [Theory]
    [InlineData(0x7FFFFFFFu)]
    [InlineData(0x80000000u)]
    [InlineData(0xA6000036u)]
    [InlineData(0xFFFFFFFFu)]
    public void PixelsFarBeyondTheEnd_AreRefusedEverywhere(uint pixelOffset)
    {
        var bytes = Bmp(pixelOffset);
        var path = Path.Combine(Path.GetTempPath(), $"excise-damaged-{Guid.NewGuid():N}.bmp");
        File.WriteAllBytes(path, bytes);
        try
        {
            ((Action)(() => ImagePages.ToDocument(path).Dispose())).Should().Throw<InvalidDataException>()
                .WithMessage("*is not an image Excise can read*");
            ((Action)(() => ImagePages.ToPicture(path))).Should().Throw<InvalidDataException>();
            ((Action)(() => ImagePages.CountPages(path))).Should().NotThrow<ArgumentException>();
            ImageStampDecoder.TryDecode(path, out _).Should().BeFalse();
            SignaturePictures.FromFile(path, removePaper: true).Should().BeNull();
            XfaImageDecoder.Instance.Decode(bytes).Should().BeNull();
            ((Action)(() => XfaImageDecoder.Instance.ReadSize(bytes))).Should().NotThrow();
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void TheSameBitmap_WithTheRightOffset_Opens()
    {
        XfaImageDecoder.Instance.Decode(Bmp(54))!.Width.Should().Be(7);
        using var codec = ImagePages.OpenCodec(Bmp(54));
        codec!.EncodedFormat.Should().Be(SKEncodedImageFormat.Bmp);
    }
}
