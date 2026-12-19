using System.Text;
using AwesomeAssertions;
using Excise.Core.Document;
using SkiaSharp;
using Xunit;

namespace Excise.Rendering.Tests.Images;

/// <summary>
/// #2270: a JPXDecode image in DeviceCMYK whose JP2 header carries a <c>colr</c>
/// box with EnumCS 12 (CMYK), as InDesign writes them (govdocs1 000142). Handed
/// the JP2 file, opj_decompress converted CMYK to RGB itself with the naive
/// formula and excise drew that RGB, 8-14 levels off the DeviceCMYK conversion
/// every vector fill uses. ISO 32000-2 §7.4.9: the image dictionary's
/// <c>/ColorSpace</c> overrides the JPX colour information, so the four samples
/// are DeviceCMYK values and draw as a <c>k</c> fill of the same values draws.
/// <para>The codestream is a 16 x 16 flat CMYK (51, 26, 153, 26) written by
/// opj_compress 2.5.4 (lossless, 2 resolutions); the JP2 boxes around it are
/// built here. opj_decompress's naive conversion of it is (183, 205, 91).</para>
/// </summary>
[Trait("Kind", "Unit")]
public sealed class JpxCmykImageTests
{
    private const string FlatCmykCodestream =
        "/0//UQAyAAAAAAAQAAAAEAAAAAAAAAAAAAAAEAAAABAAAAAAAAAAAAAEBwEBBwEBBwEBBwEB/1IADAAAAAEBAQQEAAH/XAAHQEBISFD/ZAAlAAFDcmVhdGVkIGJ5IE9wZW5KUEVHIHZlcnNpb24gMi41LjT/kAAKAAAAAABIAAH/k8+0FBFQVKNvz7QUFABcr4fD5xoUAFyv/JCIAAAAGEhHz7RMEVBUr/yQiAAAABhIS7r1gAYSEYCAgID/2Q==";

    private const int Tolerance = 3;

    [Fact]
    public void Jp2WithCmykColrBox_DrawsAsTheSameDeviceCmykFill()
    {
        var jp2 = Jp2WithCmykColrBox(Convert.FromBase64String(FlatCmykCodestream), 16, 16);

        using var document = PdfDocument.Open(Pdf(jp2));
        using var bitmap = new SkiaRenderer().RenderPage(
            document.GetPage(1),
            new RenderOptions { Dpi = 72, BackgroundColor = SKColors.White });

        var fill = bitmap.GetPixel(25, 50);
        var image = bitmap.GetPixel(75, 50);
        fill.Should().NotBe(SKColors.White, "the vector fill must be drawn");
        image.Red.Should().BeCloseTo(fill.Red, Tolerance, $"image {image}, fill {fill}");
        image.Green.Should().BeCloseTo(fill.Green, Tolerance, $"image {image}, fill {fill}");
        image.Blue.Should().BeCloseTo(fill.Blue, Tolerance, $"image {image}, fill {fill}");
    }

    /// <summary>JP2 signature, ftyp, jp2h (ihdr: 4 components, 8 bpc; colr: method 1, EnumCS 12), jp2c.</summary>
    private static byte[] Jp2WithCmykColrBox(byte[] codestream, int width, int height)
    {
        using var output = new MemoryStream();
        output.Write([0x00, 0x00, 0x00, 0x0C, (byte)'j', (byte)'P', 0x20, 0x20, 0x0D, 0x0A, 0x87, 0x0A]);
        Box(output, "ftyp", [.. Ascii("jp2 "), 0, 0, 0, 0, .. Ascii("jp2 ")]);
        var ihdr = BoxBytes("ihdr", [.. U32(height), .. U32(width), 0, 4, 7, 7, 0, 0]);
        var colr = BoxBytes("colr", [1, 0, 0, .. U32(12)]);
        Box(output, "jp2h", [.. ihdr, .. colr]);
        Box(output, "jp2c", codestream);
        return output.ToArray();

        static void Box(Stream stream, string type, byte[] payload) => stream.Write(BoxBytes(type, payload));

        static byte[] BoxBytes(string type, byte[] payload)
            => [.. U32(8 + payload.Length), .. Ascii(type), .. payload];

        static byte[] U32(int value) => [(byte)(value >> 24), (byte)(value >> 16), (byte)(value >> 8), (byte)value];
    }

    /// <summary>
    /// A 100 x 100 pt page: the CMYK sample values as a <c>k</c> fill over
    /// (10,10)-(40,90) and the JPX image over (60,10)-(90,90).
    /// </summary>
    private static byte[] Pdf(byte[] jp2)
    {
        var cmyk = string.Join(" ", new[] { 51, 26, 153, 26 }.Select(v => (v / 255.0).ToString("0.######", System.Globalization.CultureInfo.InvariantCulture)));
        var content = Ascii($"{cmyk} k 10 10 30 80 re f q 30 0 0 80 60 10 cm /Im0 Do Q");
        var objects = new List<byte[]>
        {
            Ascii("<< /Type /Catalog /Pages 2 0 R >>"),
            Ascii("<< /Type /Pages /Kids [3 0 R] /Count 1 >>"),
            Ascii("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 100 100] " +
                  "/Resources << /XObject << /Im0 5 0 R >> >> /Contents 4 0 R >>"),
            Stream($"<< /Length {content.Length} >>", content),
            Stream("<< /Type /XObject /Subtype /Image /Width 16 /Height 16 /BitsPerComponent 8 " +
                   $"/ColorSpace /DeviceCMYK /Filter /JPXDecode /Length {jp2.Length} >>", jp2),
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

    private static byte[] Ascii(string text) => Encoding.ASCII.GetBytes(text);
}
