using AwesomeAssertions;
using Excise.Core.Document;
using Excise.Core.Primitives;
using SkiaSharp;
using System;
using System.Collections.Generic;
using System.Globalization;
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
    internal static string? FindRepoFile(params string[] parts)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null)
        {
            var candidate = Path.Combine(new[] { dir.FullName }.Concat(parts).ToArray());
            if (File.Exists(candidate))
                return candidate;
            dir = dir.Parent;
        }

        return null;
    }

    internal static byte[] CreatePdfWithContent(string content)
    {
        using var ms = new MemoryStream();
        using var writer = new StreamWriter(ms, Encoding.ASCII, leaveOpen: true);
        writer.NewLine = "\n";

        writer.WriteLine("%PDF-1.4");
        writer.Flush();

        var offsets = new long[6];

        offsets[1] = ms.Position;
        writer.WriteLine("1 0 obj");
        writer.WriteLine("<< /Type /Catalog /Pages 2 0 R >>");
        writer.WriteLine("endobj");
        writer.Flush();

        offsets[2] = ms.Position;
        writer.WriteLine("2 0 obj");
        writer.WriteLine("<< /Type /Pages /Kids [3 0 R] /Count 1 >>");
        writer.WriteLine("endobj");
        writer.Flush();

        offsets[3] = ms.Position;
        writer.WriteLine("3 0 obj");
        writer.WriteLine("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Contents 4 0 R /Resources << /Font << /F1 5 0 R >> >> >>");
        writer.WriteLine("endobj");
        writer.Flush();

        offsets[4] = ms.Position;
        writer.WriteLine("4 0 obj");
        writer.WriteLine($"<< /Length {content.Length} >>");
        writer.WriteLine("stream");
        writer.Write(content);
        writer.WriteLine();
        writer.WriteLine("endstream");
        writer.WriteLine("endobj");
        writer.Flush();

        offsets[5] = ms.Position;
        writer.WriteLine("5 0 obj");
        writer.WriteLine("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>");
        writer.WriteLine("endobj");
        writer.Flush();

        long xrefPos = ms.Position;
        writer.WriteLine("xref");
        writer.WriteLine("0 6");
        writer.WriteLine("0000000000 65535 f ");
        for (int i = 1; i <= 5; i++)
            writer.WriteLine($"{offsets[i]:D10} 00000 n ");
        writer.Flush();

        writer.WriteLine("trailer");
        writer.WriteLine("<< /Root 1 0 R /Size 6 >>");
        writer.WriteLine("startxref");
        writer.WriteLine(xrefPos.ToString());
        writer.WriteLine("%%EOF");
        writer.Flush();

        return ms.ToArray();
    }

    internal static byte[] CreatePdfWithAxialShadingPatternFill()
    {
        const string content = "/CS1 cs\n/P1 scn\n100 100 200 100 re f\n";
        var sb = new StringBuilder();
        sb.AppendLine("%PDF-1.4");
        var offsets = new long[5];

        offsets[1] = sb.Length;
        sb.AppendLine("1 0 obj");
        sb.AppendLine("<< /Type /Catalog /Pages 2 0 R >>");
        sb.AppendLine("endobj");

        offsets[2] = sb.Length;
        sb.AppendLine("2 0 obj");
        sb.AppendLine("<< /Type /Pages /Kids [3 0 R] /Count 1 >>");
        sb.AppendLine("endobj");

        offsets[3] = sb.Length;
        sb.AppendLine("3 0 obj");
        sb.AppendLine("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Contents 4 0 R");
        sb.AppendLine("   /Resources <<");
        sb.AppendLine("     /ColorSpace << /CS1 [/Pattern] >>");
        sb.AppendLine("     /Pattern << /P1 << /PatternType 2 /Matrix [1 0 0 1 0 0]");
        sb.AppendLine("       /Shading << /ShadingType 2 /ColorSpace /DeviceRGB /Coords [100 100 300 100]");
        sb.AppendLine("         /Function << /FunctionType 2 /Domain [0 1] /C0 [1 0 0] /C1 [0 0 1] /N 1 >>");
        sb.AppendLine("         /Extend [true true]");
        sb.AppendLine("       >>");
        sb.AppendLine("     >> >>");
        sb.AppendLine("   >>");
        sb.AppendLine(">>");
        sb.AppendLine("endobj");

        offsets[4] = sb.Length;
        sb.AppendLine("4 0 obj");
        sb.AppendLine($"<< /Length {content.Length} >>");
        sb.AppendLine("stream");
        sb.Append(content);
        sb.AppendLine("endstream");
        sb.AppendLine("endobj");

        var xrefPos = sb.Length;
        sb.AppendLine("xref");
        sb.AppendLine("0 5");
        sb.AppendLine("0000000000 65535 f ");
        for (int i = 1; i <= 4; i++)
            sb.AppendLine($"{offsets[i]:D10} 00000 n ");
        sb.AppendLine("trailer");
        sb.AppendLine("<< /Root 1 0 R /Size 5 >>");
        sb.AppendLine("startxref");
        sb.AppendLine(xrefPos.ToString());
        sb.AppendLine("%%EOF");

        return Encoding.ASCII.GetBytes(sb.ToString());
    }

    internal static byte[] CreatePdfWithTilingPatternFill()
    {
        const string content = "/Pattern cs\n/P1 scn\n100 100 200 100 re f\n";
        const string patternContent = "0 0 1 rg\n0 0 20 20 re f\n";
        var sb = new StringBuilder();
        sb.AppendLine("%PDF-1.4");
        var offsets = new long[6];

        offsets[1] = sb.Length;
        sb.AppendLine("1 0 obj");
        sb.AppendLine("<< /Type /Catalog /Pages 2 0 R >>");
        sb.AppendLine("endobj");

        offsets[2] = sb.Length;
        sb.AppendLine("2 0 obj");
        sb.AppendLine("<< /Type /Pages /Kids [3 0 R] /Count 1 >>");
        sb.AppendLine("endobj");

        offsets[3] = sb.Length;
        sb.AppendLine("3 0 obj");
        sb.AppendLine("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Contents 4 0 R");
        sb.AppendLine("   /Resources << /Pattern << /P1 5 0 R >> >>");
        sb.AppendLine(">>");
        sb.AppendLine("endobj");

        offsets[4] = sb.Length;
        sb.AppendLine("4 0 obj");
        sb.AppendLine($"<< /Length {content.Length} >>");
        sb.AppendLine("stream");
        sb.Append(content);
        sb.AppendLine("endstream");
        sb.AppendLine("endobj");

        offsets[5] = sb.Length;
        sb.AppendLine("5 0 obj");
        sb.AppendLine($"<< /PatternType 1 /PaintType 1 /TilingType 1 /BBox [0 0 20 20] /XStep 20 /YStep 20 /Length {patternContent.Length} >>");
        sb.AppendLine("stream");
        sb.Append(patternContent);
        sb.AppendLine("endstream");
        sb.AppendLine("endobj");

        var xrefPos = sb.Length;
        sb.AppendLine("xref");
        sb.AppendLine("0 6");
        sb.AppendLine("0000000000 65535 f ");
        for (int i = 1; i <= 5; i++)
            sb.AppendLine($"{offsets[i]:D10} 00000 n ");
        sb.AppendLine("trailer");
        sb.AppendLine("<< /Root 1 0 R /Size 6 >>");
        sb.AppendLine("startxref");
        sb.AppendLine(xrefPos.ToString());
        sb.AppendLine("%%EOF");

        return Encoding.ASCII.GetBytes(sb.ToString());
    }

    internal static byte[] CreatePdfWithTilingPatternBBoxClip()
    {
        const string content = "/Pattern cs\n/P1 scn\n100 100 80 40 re f\n";
        const string patternContent = "1 0 0 rg\n0 0 10 10 re f\n0 0 1 rg\n10 0 10 10 re f\n";
        var sb = new StringBuilder();
        sb.AppendLine("%PDF-1.4");
        var offsets = new long[6];

        offsets[1] = sb.Length;
        sb.AppendLine("1 0 obj");
        sb.AppendLine("<< /Type /Catalog /Pages 2 0 R >>");
        sb.AppendLine("endobj");

        offsets[2] = sb.Length;
        sb.AppendLine("2 0 obj");
        sb.AppendLine("<< /Type /Pages /Kids [3 0 R] /Count 1 >>");
        sb.AppendLine("endobj");

        offsets[3] = sb.Length;
        sb.AppendLine("3 0 obj");
        sb.AppendLine("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 300 300] /Contents 4 0 R");
        sb.AppendLine("   /Resources << /Pattern << /P1 5 0 R >> >>");
        sb.AppendLine(">>");
        sb.AppendLine("endobj");

        offsets[4] = sb.Length;
        sb.AppendLine("4 0 obj");
        sb.AppendLine($"<< /Length {content.Length} >>");
        sb.AppendLine("stream");
        sb.Append(content);
        sb.AppendLine("endstream");
        sb.AppendLine("endobj");

        offsets[5] = sb.Length;
        sb.AppendLine("5 0 obj");
        sb.AppendLine($"<< /PatternType 1 /PaintType 1 /TilingType 1 /BBox [0 0 10 10] /XStep 20 /YStep 20 /Length {patternContent.Length} >>");
        sb.AppendLine("stream");
        sb.Append(patternContent);
        sb.AppendLine("endstream");
        sb.AppendLine("endobj");

        var xrefPos = sb.Length;
        sb.AppendLine("xref");
        sb.AppendLine("0 6");
        sb.AppendLine("0000000000 65535 f ");
        for (int i = 1; i <= 5; i++)
            sb.AppendLine($"{offsets[i]:D10} 00000 n ");
        sb.AppendLine("trailer");
        sb.AppendLine("<< /Root 1 0 R /Size 6 >>");
        sb.AppendLine("startxref");
        sb.AppendLine(xrefPos.ToString());
        sb.AppendLine("%%EOF");

        return Encoding.ASCII.GetBytes(sb.ToString());
    }

    internal static byte[] CreatePdfWithOverlappingColoredTilingPattern()
    {
        const string content = "/Pattern cs\n/P1 scn\n0 0 500 500 re f\n";
        const string patternContent = "1 0 1 0 k\n0 0 80 80 re f\n";
        var sb = new StringBuilder();
        sb.AppendLine("%PDF-1.4");
        var offsets = new long[6];

        offsets[1] = sb.Length;
        sb.AppendLine("1 0 obj");
        sb.AppendLine("<< /Type /Catalog /Pages 2 0 R >>");
        sb.AppendLine("endobj");

        offsets[2] = sb.Length;
        sb.AppendLine("2 0 obj");
        sb.AppendLine("<< /Type /Pages /Kids [3 0 R] /Count 1 >>");
        sb.AppendLine("endobj");

        offsets[3] = sb.Length;
        sb.AppendLine("3 0 obj");
        sb.AppendLine("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 500 500] /Contents 4 0 R");
        sb.AppendLine("   /Group << /S /Transparency /CS [/CalGray << /WhitePoint [1 1 1] /Gamma 1 >>] >>");
        sb.AppendLine("   /Resources << /Pattern << /P1 5 0 R >> >>");
        sb.AppendLine(">>");
        sb.AppendLine("endobj");

        offsets[4] = sb.Length;
        sb.AppendLine("4 0 obj");
        sb.AppendLine($"<< /Length {content.Length} >>");
        sb.AppendLine("stream");
        sb.Append(content);
        sb.AppendLine("endstream");
        sb.AppendLine("endobj");

        offsets[5] = sb.Length;
        sb.AppendLine("5 0 obj");
        sb.AppendLine($"<< /Type /Pattern /PatternType 1 /PaintType 1 /TilingType 1 /BBox [0 0 80 80] /XStep 15 /YStep 15 /Length {patternContent.Length} >>");
        sb.AppendLine("stream");
        sb.Append(patternContent);
        sb.AppendLine("endstream");
        sb.AppendLine("endobj");

        var xrefPos = sb.Length;
        sb.AppendLine("xref");
        sb.AppendLine("0 6");
        sb.AppendLine("0000000000 65535 f ");
        for (int i = 1; i <= 5; i++)
            sb.AppendLine($"{offsets[i]:D10} 00000 n ");
        sb.AppendLine("trailer");
        sb.AppendLine("<< /Root 1 0 R /Size 6 >>");
        sb.AppendLine("startxref");
        sb.AppendLine(xrefPos.ToString());
        sb.AppendLine("%%EOF");

        return Encoding.ASCII.GetBytes(sb.ToString());
    }

    internal static byte[] CreatePdfWithMissingTilingPatternFill()
    {
        const string content = "/Pattern cs\n/Missing scn\n80 80 80 80 re f\n";
        var sb = new StringBuilder();
        sb.AppendLine("%PDF-1.4");
        var offsets = new long[5];

        offsets[1] = sb.Length;
        sb.AppendLine("1 0 obj");
        sb.AppendLine("<< /Type /Catalog /Pages 2 0 R >>");
        sb.AppendLine("endobj");

        offsets[2] = sb.Length;
        sb.AppendLine("2 0 obj");
        sb.AppendLine("<< /Type /Pages /Kids [3 0 R] /Count 1 >>");
        sb.AppendLine("endobj");

        offsets[3] = sb.Length;
        sb.AppendLine("3 0 obj");
        sb.AppendLine("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 300 300] /Contents 4 0 R");
        sb.AppendLine("   /Resources << /Pattern << >> >>");
        sb.AppendLine(">>");
        sb.AppendLine("endobj");

        offsets[4] = sb.Length;
        sb.AppendLine("4 0 obj");
        sb.AppendLine($"<< /Length {content.Length} >>");
        sb.AppendLine("stream");
        sb.Append(content);
        sb.AppendLine("endstream");
        sb.AppendLine("endobj");

        var xrefPos = sb.Length;
        sb.AppendLine("xref");
        sb.AppendLine("0 5");
        sb.AppendLine("0000000000 65535 f ");
        for (int i = 1; i <= 4; i++)
            sb.AppendLine($"{offsets[i]:D10} 00000 n ");
        sb.AppendLine("trailer");
        sb.AppendLine("<< /Root 1 0 R /Size 5 >>");
        sb.AppendLine("startxref");
        sb.AppendLine(xrefPos.ToString());
        sb.AppendLine("%%EOF");

        return Encoding.ASCII.GetBytes(sb.ToString());
    }

    internal static byte[] CreatePdfWithFunctionBasedShading(string functionProgram = "{ pop }\n")
    {
        const string content = "q\n100 100 200 100 re W n\n/SH1 sh\nQ\n";
        var sb = new StringBuilder();
        sb.AppendLine("%PDF-1.4");
        var offsets = new long[7];

        offsets[1] = sb.Length;
        sb.AppendLine("1 0 obj");
        sb.AppendLine("<< /Type /Catalog /Pages 2 0 R >>");
        sb.AppendLine("endobj");

        offsets[2] = sb.Length;
        sb.AppendLine("2 0 obj");
        sb.AppendLine("<< /Type /Pages /Kids [3 0 R] /Count 1 >>");
        sb.AppendLine("endobj");

        offsets[3] = sb.Length;
        sb.AppendLine("3 0 obj");
        sb.AppendLine("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Contents 4 0 R");
        sb.AppendLine("   /Resources << /Shading << /SH1 5 0 R >> >>");
        sb.AppendLine(">>");
        sb.AppendLine("endobj");

        offsets[4] = sb.Length;
        sb.AppendLine("4 0 obj");
        sb.AppendLine($"<< /Length {content.Length} >>");
        sb.AppendLine("stream");
        sb.Append(content);
        sb.AppendLine("endstream");
        sb.AppendLine("endobj");

        offsets[5] = sb.Length;
        sb.AppendLine("5 0 obj");
        sb.AppendLine("<< /ShadingType 1 /ColorSpace /DeviceGray /Domain [0 1 0 1]");
        sb.AppendLine("   /Matrix [200 0 0 100 100 100]");
        sb.AppendLine("   /Function 6 0 R");
        sb.AppendLine(">>");
        sb.AppendLine("endobj");

        offsets[6] = sb.Length;
        sb.AppendLine("6 0 obj");
        sb.AppendLine($"<< /FunctionType 4 /Domain [0 1 0 1] /Range [0 1] /Length {functionProgram.Length} >>");
        sb.AppendLine("stream");
        sb.Append(functionProgram);
        sb.AppendLine("endstream");
        sb.AppendLine("endobj");

        var xrefPos = sb.Length;
        sb.AppendLine("xref");
        sb.AppendLine("0 7");
        sb.AppendLine("0000000000 65535 f ");
        for (int i = 1; i <= 6; i++)
            sb.AppendLine($"{offsets[i]:D10} 00000 n ");
        sb.AppendLine("trailer");
        sb.AppendLine("<< /Root 1 0 R /Size 7 >>");
        sb.AppendLine("startxref");
        sb.AppendLine(xrefPos.ToString());
        sb.AppendLine("%%EOF");

        return Encoding.ASCII.GetBytes(sb.ToString());
    }

    internal static byte[] CreatePdfWithNamedIndexedImageColorSpace()
    {
        const string content = "q\n100 0 0 100 100 100 cm\n/Im1 Do\nQ\n";
        const string imageData = "\x01";
        var sb = new StringBuilder();
        sb.AppendLine("%PDF-1.4");
        var offsets = new long[6];

        offsets[1] = sb.Length;
        sb.AppendLine("1 0 obj");
        sb.AppendLine("<< /Type /Catalog /Pages 2 0 R >>");
        sb.AppendLine("endobj");

        offsets[2] = sb.Length;
        sb.AppendLine("2 0 obj");
        sb.AppendLine("<< /Type /Pages /Kids [3 0 R] /Count 1 >>");
        sb.AppendLine("endobj");

        offsets[3] = sb.Length;
        sb.AppendLine("3 0 obj");
        sb.AppendLine("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Contents 4 0 R");
        sb.AppendLine("   /Resources <<");
        sb.AppendLine("     /ColorSpace << /CS1 [/Indexed /DeviceRGB 1 <0000FFFF0000>] >>");
        sb.AppendLine("     /XObject << /Im1 5 0 R >>");
        sb.AppendLine("   >>");
        sb.AppendLine(">>");
        sb.AppendLine("endobj");

        offsets[4] = sb.Length;
        sb.AppendLine("4 0 obj");
        sb.AppendLine($"<< /Length {content.Length} >>");
        sb.AppendLine("stream");
        sb.Append(content);
        sb.AppendLine("endstream");
        sb.AppendLine("endobj");

        offsets[5] = sb.Length;
        sb.AppendLine("5 0 obj");
        sb.AppendLine("<< /Type /XObject /Subtype /Image /Width 1 /Height 1");
        sb.AppendLine("   /BitsPerComponent 8 /ColorSpace /CS1 /Length 1 >>");
        sb.AppendLine("stream");
        sb.Append(imageData);
        sb.AppendLine();
        sb.AppendLine("endstream");
        sb.AppendLine("endobj");

        var xrefPos = sb.Length;
        sb.AppendLine("xref");
        sb.AppendLine("0 6");
        sb.AppendLine("0000000000 65535 f ");
        for (int i = 1; i <= 5; i++)
            sb.AppendLine($"{offsets[i]:D10} 00000 n ");
        sb.AppendLine("trailer");
        sb.AppendLine("<< /Root 1 0 R /Size 6 >>");
        sb.AppendLine("startxref");
        sb.AppendLine(xrefPos.ToString());
        sb.AppendLine("%%EOF");

        return Encoding.Latin1.GetBytes(sb.ToString());
    }

    internal static byte[] CreatePdfWithImageMaskXObject(string? decode = null)
    {
        const string content = "0 0 1 rg\nq\n80 0 0 40 100 100 cm\n/Im1 Do\nQ\n";
        const string imageData = "\xF0";
        var decodeEntry = decode is null ? string.Empty : $" /Decode {decode}";
        var sb = new StringBuilder();
        sb.AppendLine("%PDF-1.4");
        var offsets = new long[6];

        offsets[1] = sb.Length;
        sb.AppendLine("1 0 obj");
        sb.AppendLine("<< /Type /Catalog /Pages 2 0 R >>");
        sb.AppendLine("endobj");

        offsets[2] = sb.Length;
        sb.AppendLine("2 0 obj");
        sb.AppendLine("<< /Type /Pages /Kids [3 0 R] /Count 1 >>");
        sb.AppendLine("endobj");

        offsets[3] = sb.Length;
        sb.AppendLine("3 0 obj");
        sb.AppendLine("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Contents 4 0 R");
        sb.AppendLine("   /Resources << /XObject << /Im1 5 0 R >> >>");
        sb.AppendLine(">>");
        sb.AppendLine("endobj");

        offsets[4] = sb.Length;
        sb.AppendLine("4 0 obj");
        sb.AppendLine($"<< /Length {content.Length} >>");
        sb.AppendLine("stream");
        sb.Append(content);
        sb.AppendLine("endstream");
        sb.AppendLine("endobj");

        offsets[5] = sb.Length;
        sb.AppendLine("5 0 obj");
        sb.AppendLine("<< /Type /XObject /Subtype /Image /Width 8 /Height 1");
        sb.AppendLine($"   /ImageMask true /BitsPerComponent 1{decodeEntry} /Length {imageData.Length} >>");
        sb.AppendLine("stream");
        sb.Append(imageData);
        sb.AppendLine();
        sb.AppendLine("endstream");
        sb.AppendLine("endobj");

        var xrefPos = sb.Length;
        sb.AppendLine("xref");
        sb.AppendLine("0 6");
        sb.AppendLine("0000000000 65535 f ");
        for (int i = 1; i <= 5; i++)
            sb.AppendLine($"{offsets[i]:D10} 00000 n ");
        sb.AppendLine("trailer");
        sb.AppendLine("<< /Root 1 0 R /Size 6 >>");
        sb.AppendLine("startxref");
        sb.AppendLine(xrefPos.ToString());
        sb.AppendLine("%%EOF");

        return Encoding.Latin1.GetBytes(sb.ToString());
    }

    internal static byte[] CreatePdfWithCcittImageMaskXObject()
    {
        const string content = "1 0 0 rg\nq\n80 0 0 40 100 100 cm\n/Im1 Do\nQ\n";
        const string imageData = "\x36\xC0";
        var sb = new StringBuilder();
        sb.AppendLine("%PDF-1.4");
        var offsets = new long[6];

        offsets[1] = sb.Length;
        sb.AppendLine("1 0 obj");
        sb.AppendLine("<< /Type /Catalog /Pages 2 0 R >>");
        sb.AppendLine("endobj");

        offsets[2] = sb.Length;
        sb.AppendLine("2 0 obj");
        sb.AppendLine("<< /Type /Pages /Kids [3 0 R] /Count 1 >>");
        sb.AppendLine("endobj");

        offsets[3] = sb.Length;
        sb.AppendLine("3 0 obj");
        sb.AppendLine("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Contents 4 0 R");
        sb.AppendLine("   /Resources << /XObject << /Im1 5 0 R >> >>");
        sb.AppendLine(">>");
        sb.AppendLine("endobj");

        offsets[4] = sb.Length;
        sb.AppendLine("4 0 obj");
        sb.AppendLine($"<< /Length {content.Length} >>");
        sb.AppendLine("stream");
        sb.Append(content);
        sb.AppendLine("endstream");
        sb.AppendLine("endobj");

        offsets[5] = sb.Length;
        sb.AppendLine("5 0 obj");
        sb.AppendLine("<< /Type /XObject /Subtype /Image /Width 8 /Height 1");
        sb.AppendLine("   /ImageMask true /BitsPerComponent 1 /Filter /CCITTFaxDecode");
        sb.AppendLine($"   /DecodeParms << /K -1 /Columns 8 /Rows 1 >> /Length {imageData.Length} >>");
        sb.AppendLine("stream");
        sb.Append(imageData);
        sb.AppendLine();
        sb.AppendLine("endstream");
        sb.AppendLine("endobj");

        var xrefPos = sb.Length;
        sb.AppendLine("xref");
        sb.AppendLine("0 6");
        sb.AppendLine("0000000000 65535 f ");
        for (int i = 1; i <= 5; i++)
            sb.AppendLine($"{offsets[i]:D10} 00000 n ");
        sb.AppendLine("trailer");
        sb.AppendLine("<< /Root 1 0 R /Size 6 >>");
        sb.AppendLine("startxref");
        sb.AppendLine(xrefPos.ToString());
        sb.AppendLine("%%EOF");

        return Encoding.Latin1.GetBytes(sb.ToString());
    }

    internal static byte[] CreatePdfWithOneBitDecodeImage()
    {
        const string content = "q\n80 0 0 40 100 100 cm\n/Im1 Do\nQ\n";
        const string imageData = "\x7F";
        var sb = new StringBuilder();
        sb.AppendLine("%PDF-1.4");
        var offsets = new long[6];

        offsets[1] = sb.Length;
        sb.AppendLine("1 0 obj");
        sb.AppendLine("<< /Type /Catalog /Pages 2 0 R >>");
        sb.AppendLine("endobj");

        offsets[2] = sb.Length;
        sb.AppendLine("2 0 obj");
        sb.AppendLine("<< /Type /Pages /Kids [3 0 R] /Count 1 >>");
        sb.AppendLine("endobj");

        offsets[3] = sb.Length;
        sb.AppendLine("3 0 obj");
        sb.AppendLine("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Contents 4 0 R");
        sb.AppendLine("   /Resources << /XObject << /Im1 5 0 R >> >>");
        sb.AppendLine(">>");
        sb.AppendLine("endobj");

        offsets[4] = sb.Length;
        sb.AppendLine("4 0 obj");
        sb.AppendLine($"<< /Length {content.Length} >>");
        sb.AppendLine("stream");
        sb.Append(content);
        sb.AppendLine("endstream");
        sb.AppendLine("endobj");

        offsets[5] = sb.Length;
        sb.AppendLine("5 0 obj");
        sb.AppendLine("<< /Type /XObject /Subtype /Image /Width 8 /Height 1");
        sb.AppendLine($"   /ColorSpace /DeviceGray /BitsPerComponent 1 /Decode [1 0] /Length {imageData.Length} >>");
        sb.AppendLine("stream");
        sb.Append(imageData);
        sb.AppendLine();
        sb.AppendLine("endstream");
        sb.AppendLine("endobj");

        var xrefPos = sb.Length;
        sb.AppendLine("xref");
        sb.AppendLine("0 6");
        sb.AppendLine("0000000000 65535 f ");
        for (int i = 1; i <= 5; i++)
            sb.AppendLine($"{offsets[i]:D10} 00000 n ");
        sb.AppendLine("trailer");
        sb.AppendLine("<< /Root 1 0 R /Size 6 >>");
        sb.AppendLine("startxref");
        sb.AppendLine(xrefPos.ToString());
        sb.AppendLine("%%EOF");

        return Encoding.Latin1.GetBytes(sb.ToString());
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

        using var ms = new MemoryStream();
        var offsets = new long[7];

        WriteAscii(ms, "%PDF-1.4\n");

        offsets[1] = ms.Position;
        WriteAscii(ms, "1 0 obj\n<< /Type /Catalog /Pages 2 0 R >>\nendobj\n");

        offsets[2] = ms.Position;
        WriteAscii(ms, "2 0 obj\n<< /Type /Pages /Kids [3 0 R] /Count 1 >>\nendobj\n");

        offsets[3] = ms.Position;
        WriteAscii(ms, "3 0 obj\n");
        WriteAscii(ms, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Contents 4 0 R\n");
        WriteAscii(ms, "   /Resources << /XObject << /Im1 5 0 R >> >> >>\n");
        WriteAscii(ms, "endobj\n");

        offsets[4] = ms.Position;
        WriteAscii(ms, "4 0 obj\n");
        WriteAscii(ms, $"<< /Length {Encoding.ASCII.GetByteCount(content)} >>\nstream\n");
        WriteAscii(ms, content);
        WriteAscii(ms, "endstream\nendobj\n");

        offsets[5] = ms.Position;
        WriteAscii(ms, "5 0 obj\n");
        WriteAscii(ms, $"<< /Type /XObject /Subtype /Image /Width {width} /Height {height}\n");
        WriteAscii(ms, $"   /ColorSpace /DeviceRGB /BitsPerComponent 8 /SMask 6 0 R /Length {imageData.Length} >>\n");
        WriteAscii(ms, "stream\n");
        ms.Write(imageData);
        WriteAscii(ms, "\nendstream\nendobj\n");

        offsets[6] = ms.Position;
        WriteAscii(ms, "6 0 obj\n");
        WriteAscii(ms, $"<< /Type /XObject /Subtype /Image /Width {width} /Height {height}\n");
        WriteAscii(ms, $"   /ColorSpace /DeviceGray /BitsPerComponent 8 /Filter /DCTDecode /Length {maskData.Length} >>\n");
        WriteAscii(ms, "stream\n");
        ms.Write(maskData);
        WriteAscii(ms, "\nendstream\nendobj\n");

        var xrefPos = ms.Position;
        WriteAscii(ms, "xref\n0 7\n0000000000 65535 f \n");
        for (var i = 1; i <= 6; i++)
            WriteAscii(ms, $"{offsets[i]:D10} 00000 n \n");
        WriteAscii(ms, "trailer\n<< /Root 1 0 R /Size 7 >>\nstartxref\n");
        WriteAscii(ms, xrefPos.ToString(CultureInfo.InvariantCulture));
        WriteAscii(ms, "\n%%EOF\n");

        return ms.ToArray();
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

        using var ms = new MemoryStream();
        var offsets = new long[7];

        WriteAscii(ms, "%PDF-1.4\n");

        offsets[1] = ms.Position;
        WriteAscii(ms, "1 0 obj\n<< /Type /Catalog /Pages 2 0 R >>\nendobj\n");

        offsets[2] = ms.Position;
        WriteAscii(ms, "2 0 obj\n<< /Type /Pages /Kids [3 0 R] /Count 1 >>\nendobj\n");

        offsets[3] = ms.Position;
        WriteAscii(ms, "3 0 obj\n");
        WriteAscii(ms, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Contents 4 0 R\n");
        WriteAscii(ms, "   /Resources << /XObject << /Im1 5 0 R >> >> >>\n");
        WriteAscii(ms, "endobj\n");

        offsets[4] = ms.Position;
        WriteAscii(ms, "4 0 obj\n");
        WriteAscii(ms, $"<< /Length {Encoding.ASCII.GetByteCount(content)} >>\nstream\n");
        WriteAscii(ms, content);
        WriteAscii(ms, "endstream\nendobj\n");

        offsets[5] = ms.Position;
        WriteAscii(ms, "5 0 obj\n");
        WriteAscii(ms, $"<< /Type /XObject /Subtype /Image /Width {width} /Height {height}\n");
        WriteAscii(ms, $"   /ColorSpace /DeviceRGB /BitsPerComponent 8 /SMask 6 0 R /Length {imageData.Length} >>\n");
        WriteAscii(ms, "stream\n");
        ms.Write(imageData);
        WriteAscii(ms, "\nendstream\nendobj\n");

        offsets[6] = ms.Position;
        WriteAscii(ms, "6 0 obj\n");
        WriteAscii(ms, $"<< /Type /XObject /Subtype /Image /Width {width} /Height {height}\n");
        WriteAscii(ms, $"   /ColorSpace /DeviceGray /BitsPerComponent 8 /Length {maskData.Length} >>\n");
        WriteAscii(ms, "stream\n");
        ms.Write(maskData);
        WriteAscii(ms, "\nendstream\nendobj\n");

        var xrefPos = ms.Position;
        WriteAscii(ms, "xref\n0 7\n0000000000 65535 f \n");
        for (var i = 1; i <= 6; i++)
            WriteAscii(ms, $"{offsets[i]:D10} 00000 n \n");
        WriteAscii(ms, "trailer\n<< /Root 1 0 R /Size 7 >>\nstartxref\n");
        WriteAscii(ms, xrefPos.ToString(CultureInfo.InvariantCulture));
        WriteAscii(ms, "\n%%EOF\n");

        return ms.ToArray();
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

        using var ms = new MemoryStream();
        var offsets = new long[6];

        WriteAscii(ms, "%PDF-1.4\n");

        offsets[1] = ms.Position;
        WriteAscii(ms, "1 0 obj\n<< /Type /Catalog /Pages 2 0 R >>\nendobj\n");

        offsets[2] = ms.Position;
        WriteAscii(ms, "2 0 obj\n<< /Type /Pages /Kids [3 0 R] /Count 1 >>\nendobj\n");

        offsets[3] = ms.Position;
        WriteAscii(ms, "3 0 obj\n");
        WriteAscii(ms, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Contents 4 0 R\n");
        WriteAscii(ms, "   /Resources << /XObject << /Im1 5 0 R >> >> >>\n");
        WriteAscii(ms, "endobj\n");

        offsets[4] = ms.Position;
        WriteAscii(ms, "4 0 obj\n");
        WriteAscii(ms, $"<< /Length {Encoding.ASCII.GetByteCount(content)} >>\nstream\n");
        WriteAscii(ms, content);
        WriteAscii(ms, "endstream\nendobj\n");

        offsets[5] = ms.Position;
        WriteAscii(ms, "5 0 obj\n");
        WriteAscii(ms, $"<< /Type /XObject /Subtype /Image /Width {width} /Height {height}\n");
        WriteAscii(ms, $"   /ColorSpace /DeviceRGB /BitsPerComponent 8 /Filter [/FlateDecode /DCTDecode] /Length {compressedJpegData.Length} >>\n");
        WriteAscii(ms, "stream\n");
        ms.Write(compressedJpegData);
        WriteAscii(ms, "\nendstream\nendobj\n");

        var xrefPos = ms.Position;
        WriteAscii(ms, "xref\n0 6\n0000000000 65535 f \n");
        for (var i = 1; i <= 5; i++)
            WriteAscii(ms, $"{offsets[i]:D10} 00000 n \n");
        WriteAscii(ms, "trailer\n<< /Root 1 0 R /Size 6 >>\nstartxref\n");
        WriteAscii(ms, xrefPos.ToString(CultureInfo.InvariantCulture));
        WriteAscii(ms, "\n%%EOF\n");

        return ms.ToArray();
    }

    internal static byte[] CreatePdfWithOversizedAnnotationAppearance()
    {
        const string pageContent = " ";
        const string appearanceContent = "0.75 g\n10 10 980 980 re\nf\n";

        using var ms = new MemoryStream();
        var offsets = new long[7];

        WriteAscii(ms, "%PDF-1.4\n");

        offsets[1] = ms.Position;
        WriteAscii(ms, "1 0 obj\n<< /Type /Catalog /Pages 2 0 R >>\nendobj\n");

        offsets[2] = ms.Position;
        WriteAscii(ms, "2 0 obj\n<< /Type /Pages /Kids [3 0 R] /Count 1 >>\nendobj\n");

        offsets[3] = ms.Position;
        WriteAscii(ms, "3 0 obj\n");
        WriteAscii(ms, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 200] /Contents 4 0 R\n");
        WriteAscii(ms, "   /Resources << /ProcSet [/PDF] >> /Annots [5 0 R] >>\n");
        WriteAscii(ms, "endobj\n");

        offsets[4] = ms.Position;
        WriteAscii(ms, "4 0 obj\n");
        WriteAscii(ms, $"<< /Length {Encoding.ASCII.GetByteCount(pageContent)} >>\nstream\n");
        WriteAscii(ms, pageContent);
        WriteAscii(ms, "\nendstream\nendobj\n");

        offsets[5] = ms.Position;
        WriteAscii(ms, "5 0 obj\n");
        WriteAscii(ms, "<< /Type /Annot /Subtype /Square /Rect [50 50 90 80] /F 4\n");
        WriteAscii(ms, "   /AP << /N 6 0 R >> >>\n");
        WriteAscii(ms, "endobj\n");

        offsets[6] = ms.Position;
        WriteAscii(ms, "6 0 obj\n");
        WriteAscii(ms, "<< /Type /XObject /Subtype /Form /FormType 1 /BBox [50 50 90 80]\n");
        WriteAscii(ms, "   /Matrix [1 0 0 1 -50 -50] /Resources << /ProcSet [/PDF] >>\n");
        WriteAscii(ms, $"   /Length {Encoding.ASCII.GetByteCount(appearanceContent)} >>\nstream\n");
        WriteAscii(ms, appearanceContent);
        WriteAscii(ms, "endstream\nendobj\n");

        var xrefPos = ms.Position;
        WriteAscii(ms, "xref\n0 7\n0000000000 65535 f \n");
        for (var i = 1; i <= 6; i++)
            WriteAscii(ms, $"{offsets[i]:D10} 00000 n \n");
        WriteAscii(ms, "trailer\n<< /Root 1 0 R /Size 7 >>\nstartxref\n");
        WriteAscii(ms, xrefPos.ToString(CultureInfo.InvariantCulture));
        WriteAscii(ms, "\n%%EOF\n");

        return ms.ToArray();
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

        using var ms = new MemoryStream();
        var offsets = new long[9];

        WriteAscii(ms, "%PDF-1.4\n");

        offsets[1] = ms.Position;
        WriteAscii(ms, "1 0 obj\n<< /Type /Catalog /Pages 2 0 R /AcroForm 7 0 R >>\nendobj\n");

        offsets[2] = ms.Position;
        WriteAscii(ms, "2 0 obj\n<< /Type /Pages /Kids [3 0 R] /Count 1 >>\nendobj\n");

        offsets[3] = ms.Position;
        WriteAscii(ms, "3 0 obj\n");
        WriteAscii(ms, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 200] /Contents 4 0 R\n");
        WriteAscii(ms, "   /Resources << /ProcSet [/PDF] >> /Annots [5 0 R 8 0 R] >>\n");
        WriteAscii(ms, "endobj\n");

        offsets[4] = ms.Position;
        WriteAscii(ms, "4 0 obj\n");
        WriteAscii(ms, $"<< /Length {Encoding.ASCII.GetByteCount(pageContent)} >>\nstream\n");
        WriteAscii(ms, pageContent);
        WriteAscii(ms, "\nendstream\nendobj\n");

        offsets[5] = ms.Position;
        WriteAscii(ms, "5 0 obj\n");
        WriteAscii(ms, "<< /Type /Annot /Subtype /Widget /FT /Tx /Rect [20 150 190 180]\n");
        WriteAscii(ms, $"   /DA ({da}) /V (First Value) >>\n");
        WriteAscii(ms, "endobj\n");

        offsets[6] = ms.Position;
        WriteAscii(ms, "6 0 obj\n<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>\nendobj\n");

        offsets[7] = ms.Position;
        WriteAscii(ms, "7 0 obj\n<< /DR << /Font << /F1 6 0 R >> >> /Fields [5 0 R 8 0 R] >>\nendobj\n");

        offsets[8] = ms.Position;
        WriteAscii(ms, "8 0 obj\n");
        WriteAscii(ms, "<< /Type /Annot /Subtype /Widget /FT /Tx /Rect [20 60 190 90]\n");
        WriteAscii(ms, $"   /DA ({da}) /V (Second Value) >>\n");
        WriteAscii(ms, "endobj\n");

        var xrefPos = ms.Position;
        WriteAscii(ms, "xref\n0 9\n0000000000 65535 f \n");
        for (var i = 1; i <= 8; i++)
            WriteAscii(ms, $"{offsets[i]:D10} 00000 n \n");
        WriteAscii(ms, "trailer\n<< /Root 1 0 R /Size 9 >>\nstartxref\n");
        WriteAscii(ms, xrefPos.ToString(CultureInfo.InvariantCulture));
        WriteAscii(ms, "\n%%EOF\n");

        return ms.ToArray();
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
        using var ms = new MemoryStream();
        using var writer = new StreamWriter(ms, Encoding.ASCII, leaveOpen: true);
        writer.NewLine = "\n";

        writer.WriteLine("%PDF-1.4");
        writer.Flush();

        var offsets = new long[6];

        offsets[1] = ms.Position;
        writer.WriteLine("1 0 obj");
        writer.WriteLine("<< /Type /Catalog /Pages 2 0 R >>");
        writer.WriteLine("endobj");
        writer.Flush();

        offsets[2] = ms.Position;
        writer.WriteLine("2 0 obj");
        writer.WriteLine("<< /Type /Pages /Kids [3 0 R] /Count 1 >>");
        writer.WriteLine("endobj");
        writer.Flush();

        offsets[3] = ms.Position;
        writer.WriteLine("3 0 obj");
        writer.WriteLine($"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 {(int)width} {(int)height}] /Contents 4 0 R /Resources << /Font << /F1 5 0 R >> >> >>");
        writer.WriteLine("endobj");
        writer.Flush();

        var contentText = "0 G";
        offsets[4] = ms.Position;
        writer.WriteLine("4 0 obj");
        writer.WriteLine($"<< /Length {contentText.Length} >>");
        writer.WriteLine("stream");
        writer.Write(contentText);
        writer.WriteLine();
        writer.WriteLine("endstream");
        writer.WriteLine("endobj");
        writer.Flush();

        offsets[5] = ms.Position;
        writer.WriteLine("5 0 obj");
        writer.WriteLine("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>");
        writer.WriteLine("endobj");
        writer.Flush();

        long xrefPos = ms.Position;
        writer.WriteLine("xref");
        writer.WriteLine("0 6");
        writer.WriteLine("0000000000 65535 f ");
        for (int i = 1; i <= 5; i++)
            writer.WriteLine($"{offsets[i]:D10} 00000 n ");
        writer.Flush();

        writer.WriteLine("trailer");
        writer.WriteLine("<< /Root 1 0 R /Size 6 >>");
        writer.WriteLine("startxref");
        writer.WriteLine(xrefPos.ToString());
        writer.WriteLine("%%EOF");
        writer.Flush();

        return ms.ToArray();
    }

    internal static byte[] CreatePdfWithExtGState(Dictionary<string, object> extGStateParams)
    {
        using var ms = new MemoryStream();
        using var writer = new StreamWriter(ms, Encoding.ASCII, leaveOpen: true);
        writer.NewLine = "\n";

        writer.WriteLine("%PDF-1.4");
        writer.Flush();

        var offsets = new long[7];

        offsets[1] = ms.Position;
        writer.WriteLine("1 0 obj");
        writer.WriteLine("<< /Type /Catalog /Pages 2 0 R >>");
        writer.WriteLine("endobj");
        writer.Flush();

        offsets[2] = ms.Position;
        writer.WriteLine("2 0 obj");
        writer.WriteLine("<< /Type /Pages /Kids [3 0 R] /Count 1 >>");
        writer.WriteLine("endobj");
        writer.Flush();

        offsets[3] = ms.Position;
        writer.WriteLine("3 0 obj");
        writer.WriteLine("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Contents 4 0 R /Resources << /Font << /F1 6 0 R >> /ExtGState << /GS1 5 0 R >> >> >>");
        writer.WriteLine("endobj");
        writer.Flush();

        var contentText = @"
            /GS1 gs
            1 0 0 rg
            100 100 150 150 re f
            0 0 1 rg
            150 150 150 150 re f
        ";
        offsets[4] = ms.Position;
        writer.WriteLine("4 0 obj");
        writer.WriteLine($"<< /Length {contentText.Length} >>");
        writer.WriteLine("stream");
        writer.Write(contentText);
        writer.WriteLine();
        writer.WriteLine("endstream");
        writer.WriteLine("endobj");
        writer.Flush();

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

        offsets[5] = ms.Position;
        writer.WriteLine("5 0 obj");
        writer.WriteLine(extGStateDict.ToString());
        writer.WriteLine("endobj");
        writer.Flush();

        offsets[6] = ms.Position;
        writer.WriteLine("6 0 obj");
        writer.WriteLine("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>");
        writer.WriteLine("endobj");
        writer.Flush();

        long xrefPos = ms.Position;
        writer.WriteLine("xref");
        writer.WriteLine("0 7");
        writer.WriteLine("0000000000 65535 f ");
        for (int i = 1; i <= 6; i++)
            writer.WriteLine($"{offsets[i]:D10} 00000 n ");
        writer.Flush();

        writer.WriteLine("trailer");
        writer.WriteLine("<< /Root 1 0 R /Size 7 >>");
        writer.WriteLine("startxref");
        writer.WriteLine(xrefPos.ToString());
        writer.WriteLine("%%EOF");
        writer.Flush();

        return ms.ToArray();
    }
}
