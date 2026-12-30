using System.Buffers.Binary;
using AwesomeAssertions;
using Excise.Formats.Pictures;
using Excise.TestSupport;
using SkiaSharp;
using Xunit;

namespace Excise.Formats.Tests.Pictures;

/// <summary>
/// Excise's own PNG, BMP and GIF readers against Skia's, over the files of the file type bench: PngSuite, bmpsuite and
/// what Pillow wrote. Skia is only the judge here; the app doesn't use it for these files.
/// </summary>
public sealed class PixelFileTests
{
    private static readonly string Bench = Path.GetDirectoryName(TestRepoLayout.FindFile("tests/file-types", "README.md")!)!;

    public static TheoryData<string> Files => [.. Directory.EnumerateFiles(Path.Combine(Bench, "files"), "*", SearchOption.AllDirectories)
        .Where(file => PixelFile.IsPixelFile(File.ReadAllBytes(file)))
        .Select(file => Path.GetRelativePath(Bench, file)).Order(StringComparer.Ordinal)];

    [Theory]
    [MemberData(nameof(Files))]
    public void Gives_the_same_pixels_as_Skia(string file)
    {
        var bytes = File.ReadAllBytes(Path.Combine(Bench, file));
        using var codec = SKCodec.Create(new MemoryStream(bytes));
        using var expected = codec == null ? null : SKBitmap.Decode(codec);
        if (expected == null)
        {
            // Skia reads neither a JPEG or PNG inside a BMP, nor the oldest OS/2 header with fewer colours than 256.
            Path.GetFileName(file).Should().BeOneOf("rgb24jpeg.bmp", "rgb24png.bmp", "pal8os2sp.bmp");
            return;
        }

        var actual = PixelFile.Open(bytes)!.Decode();

        (actual.Width, actual.Height).Should().Be((expected.Width, expected.Height));
        var pixels = expected.Pixels;
        for (var i = 0; i < pixels.Length; i++)
        {
            int alpha = actual.Alpha?[i] ?? 255;
            alpha.Should().Be(pixels[i].Alpha);
            // Skia multiplies a colour by its opacity and divides again, which loses the lower bits.
            var lost = alpha is 0 or 255 ? 0 : 255 / alpha + 1;
            Math.Abs(actual.Rgb[i * 3] - pixels[i].Red).Should().BeLessThanOrEqualTo(lost);
            Math.Abs(actual.Rgb[i * 3 + 1] - pixels[i].Green).Should().BeLessThanOrEqualTo(lost);
            Math.Abs(actual.Rgb[i * 3 + 2] - pixels[i].Blue).Should().BeLessThanOrEqualTo(lost);
        }
    }

    [Theory]
    [InlineData("files/png/color.png")]
    [InlineData("files/bmp/color.bmp")]
    [InlineData("files/gif/color.gif")]
    public void A_file_that_ends_early_shows_what_it_has(string file)
    {
        var bytes = File.ReadAllBytes(Path.Combine(Bench, file));
        var whole = PixelFile.Open(bytes)!.Decode();

        var cut = PixelFile.Open(bytes[..(bytes.Length * 3 / 4)])!.Decode();

        cut.Alpha.Should().NotBeNull();
        cut.Alpha.Should().Contain((byte)0).And.Contain((byte)255);
        for (var i = 0; i < cut.Alpha!.Length; i++)
        {
            if (cut.Alpha[i] == 255)
                cut.Rgb.AsSpan(i * 3, 3).SequenceEqual(whole.Rgb.AsSpan(i * 3, 3)).Should().BeTrue();
        }
    }

    [Fact]
    public void In_an_interlaced_gif_that_ends_early_rows_stand_for_the_missing_ones()
    {
        var bytes = File.ReadAllBytes(Path.Combine(Bench, "files/gif/interlaced.gif"));

        PixelFile.Open(bytes[..(bytes.Length * 3 / 4)])!.Decode().Alpha.Should().BeNull();
    }

    [Theory]
    [InlineData("files/png/color.png")]
    [InlineData("files/bmp/color.bmp")]
    [InlineData("files/bmp/bmpsuite/pal8rle.bmp")]
    [InlineData("files/gif/interlaced.gif")]
    public void Damage_is_refused_and_nothing_else_happens(string file)
    {
        var bytes = File.ReadAllBytes(Path.Combine(Bench, file));
        var random = new Random(7);
        for (var round = 0; round < 400; round++)
        {
            var damaged = (byte[])bytes.Clone();
            for (var i = 0; i <= round % 4; i++)
                damaged[random.Next(2, round % 2 == 0 ? Math.Min(80, damaged.Length) : damaged.Length)] = (byte)random.Next(256);
            try
            {
                // A damaged size can ask for a picture that is large and still allowed, which only takes time.
                if (PixelFile.Open(damaged) is { } picture && (long)picture.Width * picture.Height < 1_000_000)
                    picture.Decode();
            }
            catch (InvalidDataException)
            {
                // What the caller turns into a message.
            }
        }
    }

    [Theory]
    [InlineData("files/png/color.png", 16, true)]
    [InlineData("files/bmp/color.bmp", 18, false)]
    public void A_size_beyond_the_limit_is_refused_before_memory_is_taken(string file, int sizeAt, bool isBigEndian)
    {
        var bytes = File.ReadAllBytes(Path.Combine(Bench, file));
        foreach (var at in new[] { sizeAt, sizeAt + 4 })
        {
            if (isBigEndian)
                BinaryPrimitives.WriteInt32BigEndian(bytes.AsSpan(at), 60_000);
            else
                BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(at), 60_000);
        }
        if (isBigEndian)
            BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(29), Excise.Objects.Pictures.Crc32.Of(bytes.AsSpan(12, 17)));
        var picture = PixelFile.Open(bytes)!;
        var before = GC.GetAllocatedBytesForCurrentThread();

        picture.Invoking(p => p.Decode()).Should().Throw<InvalidDataException>();

        (GC.GetAllocatedBytesForCurrentThread() - before).Should().BeLessThan(1_000_000);
    }

    /// <summary>
    /// Skia asks its stream to skip this far, and SkiaSharp then throws where nothing can catch it: the whole
    /// program ended.
    /// </summary>
    [Fact]
    public void A_bitmap_whose_pixels_start_beyond_two_gigabytes_is_refused()
    {
        var bytes = File.ReadAllBytes(Path.Combine(Bench, "files/bmp/color.bmp"));
        bytes[13] = 0xA6;

        FluentActions.Invoking(() => PixelFile.Open(bytes)).Should().Throw<InvalidDataException>();
    }

    [Fact]
    public void The_color_of_a_pixel_that_does_not_show_is_left_out()
    {
        using var bitmap = new SKBitmap(new SKImageInfo(2, 1, SKColorType.Rgba8888, SKAlphaType.Unpremul));
        bitmap.SetPixel(0, 0, new SKColor(10, 20, 30, 0));
        bitmap.SetPixel(1, 0, new SKColor(10, 20, 30, 1));
        using var png = bitmap.Encode(SKEncodedImageFormat.Png, 100);

        var picture = PixelFile.Open(png.ToArray())!.Decode();

        picture.Rgb.Should().Equal(0, 0, 0, 10, 20, 30);
        picture.Alpha.Should().Equal(0, 1);
    }
}
