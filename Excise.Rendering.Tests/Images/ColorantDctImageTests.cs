using System.Text;
using AwesomeAssertions;
using BitMiracle.LibJpeg.Classic;
using Excise.Core.Document;
using Excise.Rendering.Differential;
using Excise.TestSupport;
using SkiaSharp;
using Xunit;

namespace Excise.Rendering.Tests.Images;

/// <summary>
/// #2223 — a DCTDecode image whose /ColorSpace is Separation or DeviceN. The
/// JPEG's decoded components are colorant tints (ISO 32000-2 §8.6.6.4-5) that
/// go through the tint transform; excise drew them as DeviceRGB.
/// <para>The tint transform is a PostScript calculator function into
/// DeviceRGB, so the expected colour is computed by hand from the encoded
/// samples, independent of any CMYK conversion: DeviceN <c>{3 1 roll}</c>
/// maps (a, b, c) to (c, a, b); Separation <c>{dup 0.5 mul 0}</c> maps t to
/// (t, t/2, 0).</para>
/// </summary>
internal static class ColorantDctFixture
{
    internal const int Size = 16;
    internal const string DeviceN = "[/DeviceN [/A /B /C] /DeviceRGB 6 0 R]";
    internal const string Separation = "[/Separation /Spot /DeviceRGB 6 0 R]";
    internal const string PermuteFunction = "3 1 roll";
    internal const string SpotFunction = "dup 0.5 mul 0";

    internal static readonly byte[] Rgb = [200, 100, 50];

    /// <summary>A flat <see cref="Size"/>-square JPEG written by libjpeg.</summary>
    /// <param name="adobeRgb">3 components stored as-is under an Adobe
    /// transform-0 marker; otherwise the usual JFIF YCbCr.</param>
    internal static byte[] FlatJpeg(byte[] sample, bool adobeRgb = false)
    {
        var compressor = new jpeg_compress_struct();
        using var output = new MemoryStream();
        compressor.jpeg_stdio_dest(output);
        compressor.Image_width = Size;
        compressor.Image_height = Size;
        compressor.Input_components = sample.Length;
        compressor.In_color_space = sample.Length == 1 ? J_COLOR_SPACE.JCS_GRAYSCALE : J_COLOR_SPACE.JCS_RGB;
        compressor.jpeg_set_defaults();
        if (adobeRgb)
            compressor.jpeg_set_colorspace(J_COLOR_SPACE.JCS_RGB);
        compressor.jpeg_set_quality(100, true);
        compressor.jpeg_start_compress(true);
        var row = new[] { new byte[Size * sample.Length] };
        for (var x = 0; x < Size; x++)
            Array.Copy(sample, 0, row[0], x * sample.Length, sample.Length);
        for (var y = 0; y < Size; y++)
            compressor.jpeg_write_scanlines(row, 1);
        compressor.jpeg_finish_compress();
        return output.ToArray();
    }

    /// <summary>
    /// A 100 x 100 pt page with the image drawn over (10,10)-(90,90) and the
    /// tint transform as object 6: a type 4 function into DeviceRGB.
    /// </summary>
    internal static byte[] Pdf(byte[] jpeg, string colorSpace, string function, int inputs, string extra = "")
    {
        var content = Ascii("q 80 0 0 80 10 10 cm /Im0 Do Q");
        var body = Ascii($"{{ {function} }}");
        var domain = string.Join(" ", Enumerable.Repeat("0 1", inputs));
        var objects = new List<byte[]>
        {
            Ascii("<< /Type /Catalog /Pages 2 0 R >>"),
            Ascii("<< /Type /Pages /Kids [3 0 R] /Count 1 >>"),
            Ascii("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 100 100] " +
                  "/Resources << /XObject << /Im0 5 0 R >> >> /Contents 4 0 R >>"),
            Stream($"<< /Length {content.Length} >>", content),
            Stream($"<< /Type /XObject /Subtype /Image /Width {Size} /Height {Size} /BitsPerComponent 8 " +
                   $"/ColorSpace {colorSpace} {extra} /Filter /DCTDecode /Length {jpeg.Length} >>", jpeg),
            Stream($"<< /FunctionType 4 /Domain [{domain}] /Range [0 1 0 1 0 1] /Length {body.Length} >>", body),
        };

        using var output = new MemoryStream();
        output.Write(Ascii("%PDF-1.7\n"));
        var offsets = new List<long>();
        for (var i = 0; i < objects.Count; i++)
        {
            offsets.Add(output.Position);
            output.Write(Ascii($"{i + 1} 0 obj\n"));
            output.Write(objects[i]);
            output.Write(Ascii("\nendobj\n"));
        }

        var xref = output.Position;
        output.Write(Ascii($"xref\n0 {objects.Count + 1}\n0000000000 65535 f \n"));
        foreach (var offset in offsets)
            output.Write(Ascii($"{offset:D10} 00000 n \n"));
        output.Write(Ascii($"trailer\n<< /Size {objects.Count + 1} /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF\n"));
        return output.ToArray();

        static byte[] Stream(string dictionary, byte[] data)
            => [.. Ascii(dictionary + "\nstream\n"), .. data, .. Ascii("\nendstream")];
    }

    internal static SKBitmap Render(byte[] pdf, List<string>? diagnostics = null)
    {
        using var document = PdfDocument.Open(pdf);
        return new SkiaRenderer().RenderPage(
            document.GetPage(1),
            new RenderOptions { Dpi = 72, BackgroundColor = SKColors.White, Diagnostics = diagnostics });
    }

    /// <summary>The centre of image column <paramref name="column"/>, row <paramref name="row"/> (top-down) at 72 dpi.</summary>
    internal static (int X, int Y) Device(int column, int row) => (10 + (column * 5) + 2, 10 + (row * 5) + 2);

    internal static (int R, int G, int B) Rgb3(SKColor color) => (color.Red, color.Green, color.Blue);

    /// <summary>JFIF YCbCr of an RGB sample (ITU-R BT.601, as libjpeg encodes it).</summary>
    internal static (int Y, int Cb, int Cr) YCbCr(byte[] rgb)
    {
        var (r, g, b) = (rgb[0], rgb[1], rgb[2]);
        return (
            (int)Math.Round((0.299 * r) + (0.587 * g) + (0.114 * b)),
            (int)Math.Round(128 - (0.168736 * r) - (0.331264 * g) + (0.5 * b)),
            (int)Math.Round(128 + (0.5 * r) - (0.418688 * g) - (0.081312 * b)));
    }

    private static byte[] Ascii(string text) => Encoding.ASCII.GetBytes(text);
}

[Trait("Kind", "Unit")]
public sealed class ColorantDctImageTests
{
    private const int Tolerance = 4;

    /// <summary>
    /// The issue's case: three colorant samples under an Adobe transform-0
    /// marker (Altona one-patch p9's image 253). Before #2223 this drew the
    /// samples as RGB, (200, 100, 50).
    /// </summary>
    [Fact]
    public void DeviceN_AdobeTransformZero_SamplesGoThroughTheTintTransform()
    {
        var jpeg = ColorantDctFixture.FlatJpeg(ColorantDctFixture.Rgb, adobeRgb: true);

        using var rendered = ColorantDctFixture.Render(ColorantDctFixture.Pdf(
            jpeg, ColorantDctFixture.DeviceN, ColorantDctFixture.PermuteFunction, 3));

        AssertNear(rendered.GetPixel(50, 50), (50, 200, 100), "§8.6.6.5: (a, b, c) -> {3 1 roll} -> (c, a, b)");
    }

    /// <summary>No Adobe marker, no /ColorTransform: three components default to YCbCr (§7.4.8 Table 13).</summary>
    [Fact]
    public void DeviceN_YCbCrJpeg_IsColourTransformedBeforeTheTintTransform()
    {
        var jpeg = ColorantDctFixture.FlatJpeg(ColorantDctFixture.Rgb);

        using var rendered = ColorantDctFixture.Render(ColorantDctFixture.Pdf(
            jpeg, ColorantDctFixture.DeviceN, ColorantDctFixture.PermuteFunction, 3));

        AssertNear(rendered.GetPixel(50, 50), (50, 200, 100), "the YCbCr samples are converted back first");
    }

    /// <summary>
    /// No Adobe marker and <c>/ColorTransform 0</c>: the stored Y, Cb, Cr are
    /// the samples (§7.4.8 Table 13). pdftocairo agrees; Ghostscript ignores
    /// the entry and converts anyway.
    /// </summary>
    [Fact]
    public void DeviceN_DeclaredColorTransformZero_KeepsTheStoredComponents()
    {
        var jpeg = ColorantDctFixture.FlatJpeg(ColorantDctFixture.Rgb);
        var (y, cb, cr) = ColorantDctFixture.YCbCr(ColorantDctFixture.Rgb);

        using var rendered = ColorantDctFixture.Render(ColorantDctFixture.Pdf(
            jpeg, ColorantDctFixture.DeviceN, ColorantDctFixture.PermuteFunction, 3,
            "/DecodeParms << /ColorTransform 0 >>"));

        AssertNear(rendered.GetPixel(50, 50), (cr, y, cb), "(Y, Cb, Cr) -> {3 1 roll} -> (Cr, Y, Cb)");
    }

    [Theory]
    [InlineData("", 200)]
    [InlineData("/Decode [1 0]", 55)]
    public void Separation_GrayJpeg_HonoursDecodeAndTheTintTransform(string extra, int tint)
    {
        var jpeg = ColorantDctFixture.FlatJpeg([200]);

        using var rendered = ColorantDctFixture.Render(ColorantDctFixture.Pdf(
            jpeg, ColorantDctFixture.Separation, ColorantDctFixture.SpotFunction, 1, extra));

        AssertNear(rendered.GetPixel(50, 50), (tint, tint / 2, 0), "t -> {dup 0.5 mul 0} -> (t, t/2, 0)");
    }

    /// <summary>
    /// A 3-component JPEG under a 1-component Separation: the decoded
    /// interleaved bytes are consumed sequentially as tints, as Ghostscript
    /// and pdftocairo do (stripes), and as the #2182 Indexed path does.
    /// </summary>
    [Fact]
    public void Separation_OverAThreeComponentJpeg_ReadsTheByteStream()
    {
        var jpeg = ColorantDctFixture.FlatJpeg(ColorantDctFixture.Rgb, adobeRgb: true);

        using var rendered = ColorantDctFixture.Render(ColorantDctFixture.Pdf(
            jpeg, ColorantDctFixture.Separation, ColorantDctFixture.SpotFunction, 1));

        foreach (var (column, row) in new[] { (0, 0), (1, 0), (2, 0), (0, 1), (5, 3) })
        {
            var tint = ColorantDctFixture.Rgb[((row * ColorantDctFixture.Size) + column) % 3];
            var (x, y) = ColorantDctFixture.Device(column, row);
            AssertNear(rendered.GetPixel(x, y), (tint, tint / 2, 0), $"image sample ({column},{row})");
        }
    }

    /// <summary>
    /// A 1-component JPEG under a 3-colorant DeviceN cannot fill the image.
    /// Ghostscript and pdftocairo draw nothing; so does excise, and says so.
    /// </summary>
    [Fact]
    public void DeviceN_OverAOneComponentJpeg_DrawsNothingAndReportsIt()
    {
        var jpeg = ColorantDctFixture.FlatJpeg([200]);
        var diagnostics = new List<string>();

        using var rendered = ColorantDctFixture.Render(ColorantDctFixture.Pdf(
            jpeg, ColorantDctFixture.DeviceN, ColorantDctFixture.PermuteFunction, 3), diagnostics);

        ColorantDctFixture.Rgb3(rendered.GetPixel(50, 50)).Should().Be((255, 255, 255));
        diagnostics.Should().Contain(d => d.Contains("#2223") && d.Contains("fewer components"));
    }

    private static void AssertNear(SKColor actual, (int R, int G, int B) expected, string because)
    {
        ((int)actual.Red).Should().BeCloseTo(expected.R, Tolerance, because);
        ((int)actual.Green).Should().BeCloseTo(expected.G, Tolerance, because);
        ((int)actual.Blue).Should().BeCloseTo(expected.B, Tolerance, because);
    }
}

/// <summary>#2223 against independent renderers: Ghostscript and pdftocairo.</summary>
[Trait("Kind", "Oracle")]
public sealed class ColorantDctImageOracleTests
{
    public static TheoryData<string> Fixtures() => new()
    {
        "devicen-adobe",
        "devicen-ycbcr",
        "separation-decode",
        "separation-over-rgb-jpeg",
    };

    [Theory]
    [MemberData(nameof(Fixtures))]
    public void MatchesGhostscriptAndPdftocairo(string fixture)
    {
        OracleTools.Require(GhostscriptReferenceRenderer.IsAvailable, "Ghostscript not installed");
        OracleTools.Require(PdftocairoReferenceRenderer.IsAvailable, "pdftocairo not installed");
        var pdf = fixture switch
        {
            "devicen-adobe" => ColorantDctFixture.Pdf(
                ColorantDctFixture.FlatJpeg(ColorantDctFixture.Rgb, adobeRgb: true),
                ColorantDctFixture.DeviceN, ColorantDctFixture.PermuteFunction, 3),
            "devicen-ycbcr" => ColorantDctFixture.Pdf(
                ColorantDctFixture.FlatJpeg(ColorantDctFixture.Rgb),
                ColorantDctFixture.DeviceN, ColorantDctFixture.PermuteFunction, 3),
            "separation-decode" => ColorantDctFixture.Pdf(
                ColorantDctFixture.FlatJpeg([200]),
                ColorantDctFixture.Separation, ColorantDctFixture.SpotFunction, 1, "/Decode [1 0]"),
            _ => ColorantDctFixture.Pdf(
                ColorantDctFixture.FlatJpeg(ColorantDctFixture.Rgb, adobeRgb: true),
                ColorantDctFixture.Separation, ColorantDctFixture.SpotFunction, 1),
        };
        var path = Path.Combine(Path.GetTempPath(), $"excise-2223-{fixture}-{Guid.NewGuid():N}.pdf");
        File.WriteAllBytes(path, pdf);
        try
        {
            using var excise = ColorantDctFixture.Render(pdf);
            using var gs = GhostscriptReferenceRenderer.RenderPage(path, 1, 72);
            using var cairo = PdftocairoReferenceRenderer.RenderPage(path, 1, 72);
            gs.Should().NotBeNull();
            cairo.Should().NotBeNull();

            foreach (var (column, row) in new[] { (0, 0), (1, 0), (2, 0), (7, 7), (15, 15), (4, 11) })
            {
                var (x, y) = ColorantDctFixture.Device(column, row);
                var actual = excise.GetPixel(x, y);
                foreach (var (name, reference) in new[] { ("Ghostscript", gs!), ("pdftocairo", cairo!) })
                {
                    var expected = reference.GetPixel(x, y);
                    var because = $"{name} at image sample ({column},{row})";
                    ((int)actual.Red).Should().BeCloseTo(expected.Red, 4, because);
                    ((int)actual.Green).Should().BeCloseTo(expected.Green, 4, because);
                    ((int)actual.Blue).Should().BeCloseTo(expected.Blue, 4, because);
                }
            }
        }
        finally
        {
            File.Delete(path);
        }
    }
}
