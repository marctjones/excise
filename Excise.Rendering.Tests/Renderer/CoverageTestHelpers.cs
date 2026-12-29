using Excise.TestSupport;
using AwesomeAssertions;
using Excise.Core.Document;
using Excise.Core.Primitives;
using SkiaSharp;
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text;
using Xunit;

namespace Excise.Rendering.Tests.Renderer;

/// <summary>
/// PDF fixture builders shared by the renderer coverage tests in this folder.
/// </summary>
internal static class CoverageTestHelpers
{
    internal static string? FindRepoFile(params string[] parts) =>
        TestRepoLayout.FindFile(parts);

    internal static byte[] CreatePdfWithContent(string content)
    {
        return RawPdf.FromObjects([
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Contents 4 0 R /Resources << /Font << "
                + "/F1 5 0 R >> >> >>",
            RawPdf.Stream(content),
            "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>",
        ], version: "1.4");
    }

    internal static byte[] CreatePdfWithAxialShadingPatternFill()
    {
        const string content = "/CS1 cs\n/P1 scn\n100 100 200 100 re f\n";

        return RawPdf.FromObjects([
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Contents 4 0 R /Resources << "
                + "/ColorSpace << /CS1 [/Pattern] >> /Pattern << /P1 << /PatternType 2 /Matrix [1 0 0 1 0 0] "
                + "/Shading << /ShadingType 2 /ColorSpace /DeviceRGB /Coords [100 100 300 100] /Function << "
                + "/FunctionType 2 /Domain [0 1] /C0 [1 0 0] /C1 [0 0 1] /N 1 >> /Extend [true true] >> >> >> >> >>",
            RawPdf.Stream(content),
        ], version: "1.4");
    }

    internal static byte[] CreatePdfWithTilingPatternFill()
    {
        const string content = "/Pattern cs\n/P1 scn\n100 100 200 100 re f\n";
        const string patternContent = "0 0 1 rg\n0 0 20 20 re f\n";

        return RawPdf.FromObjects([
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Contents 4 0 R /Resources << /Pattern << "
                + "/P1 5 0 R >> >> >>",
            RawPdf.Stream(content),
            RawPdf.Stream(patternContent, "/PatternType 1 /PaintType 1 /TilingType 1 /BBox [0 0 20 20] /XStep 20 /YStep 20"),
        ], version: "1.4");
    }

    internal static byte[] CreatePdfWithTilingPatternBBoxClip()
    {
        const string content = "/Pattern cs\n/P1 scn\n100 100 80 40 re f\n";
        const string patternContent = "1 0 0 rg\n0 0 10 10 re f\n0 0 1 rg\n10 0 10 10 re f\n";

        return RawPdf.FromObjects([
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 300 300] /Contents 4 0 R /Resources << /Pattern << "
                + "/P1 5 0 R >> >> >>",
            RawPdf.Stream(content),
            RawPdf.Stream(patternContent, "/PatternType 1 /PaintType 1 /TilingType 1 /BBox [0 0 10 10] /XStep 20 /YStep 20"),
        ], version: "1.4");
    }

    internal static byte[] CreatePdfWithOverlappingColoredTilingPattern()
    {
        const string content = "/Pattern cs\n/P1 scn\n0 0 500 500 re f\n";
        const string patternContent = "1 0 1 0 k\n0 0 80 80 re f\n";

        return RawPdf.FromObjects([
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 500 500] /Contents 4 0 R /Group << /S /Transparency "
                + "/CS [/CalGray << /WhitePoint [1 1 1] /Gamma 1 >>] >> /Resources << /Pattern << "
                + "/P1 5 0 R >> >> >>",
            RawPdf.Stream(content),
            RawPdf.Stream(patternContent, "/Type /Pattern /PatternType 1 /PaintType 1 /TilingType 1 /BBox [0 0 80 80] /XStep 15 /YStep 15"),
        ], version: "1.4");
    }

    internal static byte[] CreatePdfWithMissingTilingPatternFill()
    {
        const string content = "/Pattern cs\n/Missing scn\n80 80 80 80 re f\n";

        return RawPdf.FromObjects([
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 300 300] /Contents 4 0 R /Resources << "
                + "/Pattern << >> >> >>",
            RawPdf.Stream(content),
        ], version: "1.4");
    }

    internal static byte[] CreatePdfWithFunctionBasedShading(string functionProgram = "{ pop }\n")
    {
        const string content = "q\n100 100 200 100 re W n\n/SH1 sh\nQ\n";

        return RawPdf.FromObjects([
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Contents 4 0 R /Resources << /Shading << "
                + "/SH1 5 0 R >> >> >>",
            RawPdf.Stream(content),
            "<< /ShadingType 1 /ColorSpace /DeviceGray /Domain [0 1 0 1] /Matrix [200 0 0 100 100 100] "
                + "/Function 6 0 R >>",
            RawPdf.Stream(functionProgram, "/FunctionType 4 /Domain [0 1 0 1] /Range [0 1]"),
        ], version: "1.4");
    }

    internal static byte[] CreatePdfWithNamedIndexedImageColorSpace()
    {
        const string content = "q\n100 0 0 100 100 100 cm\n/Im1 Do\nQ\n";
        const string imageData = "\x01";

        return RawPdf.FromObjects([
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Contents 4 0 R /Resources << "
                + "/ColorSpace << /CS1 [/Indexed /DeviceRGB 1 <0000FFFF0000>] >> /XObject << /Im1 5 0 R >> >> >>",
            RawPdf.Stream(content),
            "<< /Type /XObject /Subtype /Image /Width 1 /Height 1\n"
                + "   /BitsPerComponent 8 /ColorSpace /CS1 /Length 1 >>\n"
                + $"stream\n{imageData}\nendstream",
        ], version: "1.4");
    }

    internal static byte[] CreatePdfWithImageMaskXObject(string? decode = null)
    {
        const string content = "0 0 1 rg\nq\n80 0 0 40 100 100 cm\n/Im1 Do\nQ\n";
        const string imageData = "\xF0";
        var decodeEntry = decode is null ? string.Empty : $" /Decode {decode}";

        return RawPdf.FromObjects([
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Contents 4 0 R /Resources << /XObject << "
                + "/Im1 5 0 R >> >> >>",
            RawPdf.Stream(content),
            RawPdf.Stream(imageData, "/Type /XObject /Subtype /Image /Width 8 /Height 1 /ImageMask true "
                + $"/BitsPerComponent 1{decodeEntry}"),
        ], version: "1.4");
    }

    internal static byte[] CreatePdfWithCcittImageMaskXObject()
    {
        const string content = "1 0 0 rg\nq\n80 0 0 40 100 100 cm\n/Im1 Do\nQ\n";
        const string imageData = "\x36\xC0";

        return RawPdf.FromObjects([
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Contents 4 0 R /Resources << /XObject << "
                + "/Im1 5 0 R >> >> >>",
            RawPdf.Stream(content),
            RawPdf.Stream(imageData, "/Type /XObject /Subtype /Image /Width 8 /Height 1 /ImageMask true /BitsPerComponent 1 "
                + "/Filter /CCITTFaxDecode /DecodeParms << /K -1 /Columns 8 /Rows 1 >>"),
        ], version: "1.4");
    }

    internal static byte[] CreatePdfWithOneBitDecodeImage()
    {
        const string content = "q\n80 0 0 40 100 100 cm\n/Im1 Do\nQ\n";
        const string imageData = "\x7F";

        return RawPdf.FromObjects([
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Contents 4 0 R /Resources << /XObject << "
                + "/Im1 5 0 R >> >> >>",
            RawPdf.Stream(content),
            RawPdf.Stream(imageData, "/Type /XObject /Subtype /Image /Width 8 /Height 1 /ColorSpace /DeviceGray /BitsPerComponent 1 "
                + "/Decode [1 0]"),
        ], version: "1.4");
    }

    internal static byte[] CreatePdfWithDctSoftMaskImage()
    {
        const int width = 16;
        const int height = 16;
        const string content = "q\n160 0 0 80 100 100 cm\n/Im1 Do\nQ\n";
        var imageData = new byte[width * height * 3];
        for (var i = 0; i < imageData.Length; i += 3)
        {
            imageData[i] = 255;
            imageData[i + 1] = 0;
            imageData[i + 2] = 0;
        }

        var maskData = CreateHalfTransparentJpegMask(width, height);

        return RawPdf.FromObjects([
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Contents 4 0 R /Resources << /XObject << "
                + "/Im1 5 0 R >> >> >>",
            RawPdf.Stream(content),
            RawPdf.Stream(imageData, $"/Type /XObject /Subtype /Image /Width {width} /Height {height} /ColorSpace /DeviceRGB "
                + "/BitsPerComponent 8 /SMask 6 0 R"),
            RawPdf.Stream(maskData, $"/Type /XObject /Subtype /Image /Width {width} /Height {height} /ColorSpace /DeviceGray "
                + "/BitsPerComponent 8 /Filter /DCTDecode"),
        ], version: "1.4");
    }

    internal static byte[] CreatePdfWithHalfTransparentGrayImage()
    {
        const int width = 16;
        const int height = 16;
        const string content = "q\n80 0 0 80 100 100 cm\n/Im1 Do\nQ\n";
        var imageData = new byte[width * height * 3];
        for (var i = 0; i < imageData.Length; i++)
            imageData[i] = 128;

        var maskData = new byte[width * height];
        Array.Fill(maskData, (byte)128);

        return RawPdf.FromObjects([
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Contents 4 0 R /Resources << /XObject << "
                + "/Im1 5 0 R >> >> >>",
            RawPdf.Stream(content),
            RawPdf.Stream(imageData, $"/Type /XObject /Subtype /Image /Width {width} /Height {height} /ColorSpace /DeviceRGB "
                + "/BitsPerComponent 8 /SMask 6 0 R"),
            RawPdf.Stream(maskData, $"/Type /XObject /Subtype /Image /Width {width} /Height {height} /ColorSpace /DeviceGray "
                + "/BitsPerComponent 8"),
        ], version: "1.4");
    }

    internal static byte[] CreateHalfTransparentJpegMask(int width, int height)
    {
        using var mask = new SKBitmap(width, height, SKColorType.Rgba8888, SKAlphaType.Opaque);
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
                mask.SetPixel(x, y, x < width / 2 ? SKColors.Black : SKColors.White);
        }

        using var encoded = mask.Encode(SKEncodedImageFormat.Jpeg, 100);
        return encoded.ToArray();
    }

    internal static byte[] CreatePdfWithFlateWrappedDctImage()
    {
        const int width = 16;
        const int height = 16;
        const string content = "q\n80 0 0 80 100 100 cm\n/Im1 Do\nQ\n";
        var jpegData = CreateSolidColorJpeg(width, height, SKColors.Red);
        var compressedJpegData = CompressZlib(jpegData);

        return RawPdf.FromObjects([
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Contents 4 0 R /Resources << /XObject << "
                + "/Im1 5 0 R >> >> >>",
            RawPdf.Stream(content),
            RawPdf.Stream(compressedJpegData, $"/Type /XObject /Subtype /Image /Width {width} /Height {height} /ColorSpace /DeviceRGB "
                + "/BitsPerComponent 8 /Filter [/FlateDecode /DCTDecode]"),
        ], version: "1.4");
    }

    internal static byte[] CreatePdfWithOversizedAnnotationAppearance()
    {
        const string pageContent = " ";
        const string appearanceContent = "0.75 g\n10 10 980 980 re\nf\n";

        return RawPdf.FromObjects([
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 200] /Contents 4 0 R /Resources << "
                + "/ProcSet [/PDF] >> /Annots [5 0 R] >>",
            RawPdf.Stream(pageContent),
            "<< /Type /Annot /Subtype /Square /Rect [50 50 90 80] /F 4 /AP << /N 6 0 R >> >>",
            RawPdf.Stream(appearanceContent, "/Type /XObject /Subtype /Form /FormType 1 /BBox [50 50 90 80] /Matrix [1 0 0 1 -50 -50] "
                + "/Resources << /ProcSet [/PDF] >>"),
        ], version: "1.4");
    }

    /// <summary>
    /// A page with two /Widget /Tx annotations that each have a /V value
    /// but no /AP — the path that hits RenderTextFieldValue back-to-back,
    /// exercising the font-state save/restore that #513 changed.
    /// </summary>
    internal static byte[] CreatePdfWithTwoTextWidgetValues()
    {
        const string pageContent = " ";
        const string da = "/F1 12 Tf 0 g";

        return RawPdf.FromObjects([
            "<< /Type /Catalog /Pages 2 0 R /AcroForm 7 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 200] /Contents 4 0 R /Resources << "
                + "/ProcSet [/PDF] >> /Annots [5 0 R 8 0 R] >>",
            RawPdf.Stream(pageContent),
            $"<< /Type /Annot /Subtype /Widget /FT /Tx /Rect [20 150 190 180] /DA ({da}) /V (First Value) >>",
            "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>",
            "<< /DR << /Font << /F1 6 0 R >> >> /Fields [5 0 R 8 0 R] >>",
            $"<< /Type /Annot /Subtype /Widget /FT /Tx /Rect [20 60 190 90] /DA ({da}) /V (Second Value) >>",
        ], version: "1.4");
    }

    internal static byte[] CreateSolidColorJpeg(int width, int height, SKColor color)
    {
        using var bitmap = new SKBitmap(width, height, SKColorType.Rgba8888, SKAlphaType.Opaque);
        bitmap.Erase(color);
        using var encoded = bitmap.Encode(SKEncodedImageFormat.Jpeg, 100);
        return encoded.ToArray();
    }

    internal static byte[] CompressZlib(byte[] data)
    {
        using var output = new MemoryStream();
        using (var zlib = new ZLibStream(output, CompressionLevel.SmallestSize, leaveOpen: true))
            zlib.Write(data);

        return output.ToArray();
    }

    internal static void WriteAscii(Stream stream, string text)
    {
        var bytes = Encoding.ASCII.GetBytes(text);
        stream.Write(bytes);
    }

    internal static byte[] CreatePdfWithCustomPageSize(double width, double height)
    {
        var contentText = "0 G";

        return RawPdf.FromObjects([
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            $"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 {(int)width} {(int)height}] /Contents 4 0 R "
                + "/Resources << /Font << /F1 5 0 R >> >> >>",
            RawPdf.Stream(contentText),
            "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>",
        ], version: "1.4");
    }

    internal static byte[] CreatePdfWithExtGState(Dictionary<string, object> extGStateParams)
    {
        var contentText = @"
            /GS1 gs
            1 0 0 rg
            100 100 150 150 re f
            0 0 1 rg
            150 150 150 150 re f
        ";

        // Build extended graphics state dictionary
        var extGStateDict = new StringBuilder();
        extGStateDict.Append("<< ");
        foreach (var kvp in extGStateParams)
        {
            if (kvp.Value is double d)
                extGStateDict.Append($"/{kvp.Key} {d} ");
            else if (kvp.Value is int i)
                extGStateDict.Append($"/{kvp.Key} {i} ");
            else
                extGStateDict.Append($"/{kvp.Key} {kvp.Value} ");
        }
        extGStateDict.Append(">>");

        return RawPdf.FromObjects([
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Contents 4 0 R /Resources << /Font << "
                + "/F1 6 0 R >> /ExtGState << /GS1 5 0 R >> >> >>",
            RawPdf.Stream(contentText),
            extGStateDict.ToString(),
            "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>",
        ], version: "1.4");
    }
}
