using System.Text;
using AwesomeAssertions;
using BitMiracle.LibJpeg.Classic;
using Excise.Core.Document;
using Excise.Objects.Primitives;
using Excise.ReferenceTools;
using Excise.Rendering.Images.Decoding;
using Xunit;

namespace Excise.Rendering.Tests.Images;

/// <summary>
/// #2187, against an independent renderer: a CMYK JPEG past the decode ceiling
/// is decoded at half scale, and that half-scale image matches mutool's
/// rendering of the same JPEG drawn at the same size.
/// </summary>
[Trait("Kind", "Oracle")]
public class CeilingReducedJpegOracleTests : IDisposable
{
    private const int Half = 128;
    private readonly List<string> _temp = new();

    [Fact]
    public void ReducedCmykDecode_MatchesMutoolAtThatScale()
    {
        Excise.TestSupport.OracleTools.Require(MutoolReferenceRenderer.IsAvailable, "mutool not installed");

        var jpeg = CeilingReducedJpegDecodeTests.EncodeQuadrants(
            J_COLOR_SPACE.JCS_CMYK, CeilingReducedJpegDecodeTests.CmykQuadrants, progressive: false);
        using var reduced = DctImageDecoder.Decode(
            CeilingReducedJpegDecodeTests.CmykRequest(jpeg, maxDecodedBytes: 256 * 256 * 4 - 1), out _);
        reduced.Should().NotBeNull();
        reduced!.Width.Should().Be(Half);

        var path = Path.Combine(Path.GetTempPath(), $"excise-2187-{Guid.NewGuid():N}.pdf");
        File.WriteAllBytes(path, CmykImagePage(jpeg));
        _temp.Add(path);
        using var mutool = MutoolReferenceRenderer.RenderPage(path, 1, 72);
        mutool.Should().NotBeNull();

        foreach (var (x, y) in new[] { (32, 32), (96, 32), (32, 96), (96, 96), (8, 120), (120, 8) })
        {
            var expected = mutool!.GetPixel(x, y);
            var actual = reduced.GetPixel(x, y);
            ((int)actual.Red).Should().BeCloseTo(expected.Red, 12, $"red at ({x},{y})");
            ((int)actual.Green).Should().BeCloseTo(expected.Green, 12, $"green at ({x},{y})");
            ((int)actual.Blue).Should().BeCloseTo(expected.Blue, 12, $"blue at ({x},{y})");
        }
    }

    /// <summary>A 128 pt page with the 256 x 256 JPEG drawn across it: 128 px at 72 dpi.</summary>
    private static byte[] CmykImagePage(byte[] jpeg)
    {
        var dict = new PdfDictionary();
        dict.SetName("Type", "XObject");
        dict.SetName("Subtype", "Image");
        dict.SetInt("Width", 256);
        dict.SetInt("Height", 256);
        dict.SetInt("BitsPerComponent", 8);
        dict.SetName("ColorSpace", "DeviceCMYK");
        dict.SetName("Filter", "DCTDecode");

        using var doc = PdfDocument.CreateNew();
        var imageRef = doc.AddIndirectObject(new PdfStream(dict, jpeg));
        var page = doc.Pages.AddBlank(Half, Half);
        page.Dictionary["Resources"] = new PdfDictionary { ["XObject"] = new PdfDictionary { ["Im0"] = imageRef } };
        page.SetContentStreamBytes(Encoding.ASCII.GetBytes($"q {Half} 0 0 {Half} 0 0 cm /Im0 Do Q"));
        return doc.SaveToBytes();
    }

    public void Dispose()
    {
        foreach (var p in _temp) { try { File.Delete(p); } catch { } }
        GC.SuppressFinalize(this);
    }
}
