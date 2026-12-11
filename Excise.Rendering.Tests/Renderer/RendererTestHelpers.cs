using AwesomeAssertions;
using Excise.Core.Document;
using SkiaSharp;
using Xunit;

namespace Excise.Rendering.Tests.Renderer;

/// <summary>
/// Fixture builders and pixel measurements shared by the renderer operator tests in this folder,
/// and by the Images and Differential tests that reuse them.
/// </summary>
internal static class RendererTestHelpers
{
    internal static byte[] CreateSimplePdf(string text)
    {
        var content = $"BT /F1 12 Tf 100 700 Td ({text}) Tj ET";
        return CreatePdfWithContent(content);
    }

    internal static byte[] CreateEmptyPdf()
    {
        return CreatePdfWithContent("");
    }

    internal static byte[] CreatePdfWithRectangle(int x, int y, int w, int h, bool fill = true, bool stroke = false)
    {
        var op = fill && stroke ? "B" : (fill ? "f" : (stroke ? "S" : "n"));
        var content = $"0 g {x} {y} {w} {h} re {op}";
        return CreatePdfWithContent(content);
    }

    internal static byte[] CreatePdfWithLine(int x1, int y1, int x2, int y2)
    {
        var content = $"0 G 1 w {x1} {y1} m {x2} {y2} l S";
        return CreatePdfWithContent(content);
    }

    internal static byte[] CreatePdfWithColoredRectangle(int x, int y, int w, int h, double r, double g, double b)
    {
        var content = $"{r} {g} {b} rg {x} {y} {w} {h} re f";
        return CreatePdfWithContent(content);
    }

    internal static byte[] CreatePdfWithSeparationRectangle()
    {
        using var ms = new MemoryStream();
        using var writer = new StreamWriter(ms, System.Text.Encoding.ASCII, leaveOpen: true);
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
        writer.WriteLine("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792]");
        writer.WriteLine("   /Contents 4 0 R");
        writer.WriteLine("   /Resources << /ColorSpace << /CS1 [ /Separation /Spot /DeviceRGB 5 0 R ] >> >> >>");
        writer.WriteLine("endobj");
        writer.Flush();

        offsets[4] = ms.Position;
        var content = "q /CS1 cs 1 scn 100 100 200 200 re f Q";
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
        writer.WriteLine("<< /FunctionType 2 /Domain [0 1] /Range [0 1 0 1 0 1] /N 1 /C0 [1 1 1] /C1 [1 0 0] >>");
        writer.WriteLine("endobj");
        writer.Flush();

        var xrefPos = ms.Position;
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

    internal static byte[] CreatePdfWithGrayscaleRectangle(int x, int y, int w, int h, double gray)
    {
        var content = $"{gray} g {x} {y} {w} {h} re f";
        return CreatePdfWithContent(content);
    }

    internal static byte[] CreatePdfWithTranslatedRectangle(int x, int y, int w, int h, double tx, double ty)
    {
        var content = $"q 1 0 0 1 {tx} {ty} cm 0 g {x} {y} {w} {h} re f Q";
        return CreatePdfWithContent(content);
    }

    internal static byte[] CreatePdfWithStateStack()
    {
        var content = "q 1 0 0 rg 50 50 100 100 re f Q 0 g 200 200 100 100 re f";
        return CreatePdfWithContent(content);
    }

    internal static byte[] CreatePdfWithCmykRectangle(int x, int y, int w, int h, double c, double m, double yy, double k)
    {
        var content = $"{c} {m} {yy} {k} k {x} {y} {w} {h} re f";
        return CreatePdfWithContent(content);
    }

    internal static byte[] CreatePdfWithThickLine(int x1, int y1, int x2, int y2, double lineWidth)
    {
        var content = $"0 G {lineWidth} w {x1} {y1} m {x2} {y2} l S";
        return CreatePdfWithContent(content);
    }

    internal static byte[] CreatePdfWithImageXObject(int width, int height, bool grayscale = true)
    {
        // Create a simple grayscale image (gray square)
        var imageData = new byte[width * height];
        for (int i = 0; i < imageData.Length; i++)
            imageData[i] = 128; // Mid-gray

        // Content stream that draws the image at 100x100 points at position (100, 400)
        var content = $"q 100 0 0 100 100 400 cm /Im1 Do Q";

        return CreatePdfWithImageXObjectAndContent(content, imageData, width, height, grayscale);
    }

    internal static byte[] CreatePdfWithScaledImageXObject()
    {
        // 2x2 gray image
        var imageData = new byte[] { 128, 128, 128, 128 };

        // Scale the image to 200x200 points
        var content = "q 200 0 0 200 150 350 cm /Im1 Do Q";

        return CreatePdfWithImageXObjectAndContent(content, imageData, 2, 2, grayscale: true);
    }

    internal static byte[] CreatePdfWithFormXObject()
    {
        // Form XObject content: a black rectangle
        var formContent = "0 g 10 10 80 80 re f";

        // Main content stream: invoke the Form XObject
        var content = "q 1 0 0 1 100 400 cm /Fm1 Do Q";

        return CreatePdfWithFormXObjectAndContent(content, formContent);
    }

    internal static byte[] CreatePdfWithImageXObjectAndContent(string content, byte[] imageData, int width, int height, bool grayscale)
    {
        using var ms = new MemoryStream();
        using var writer = new StreamWriter(ms, System.Text.Encoding.ASCII, leaveOpen: true);
        writer.NewLine = "\n";

        writer.WriteLine("%PDF-1.4");
        writer.Flush();

        var offsets = new long[7];

        // Catalog
        offsets[1] = ms.Position;
        writer.WriteLine("1 0 obj");
        writer.WriteLine("<< /Type /Catalog /Pages 2 0 R >>");
        writer.WriteLine("endobj");
        writer.Flush();

        // Pages
        offsets[2] = ms.Position;
        writer.WriteLine("2 0 obj");
        writer.WriteLine("<< /Type /Pages /Kids [3 0 R] /Count 1 >>");
        writer.WriteLine("endobj");
        writer.Flush();

        // Page
        offsets[3] = ms.Position;
        writer.WriteLine("3 0 obj");
        writer.WriteLine("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792]");
        writer.WriteLine("   /Contents 4 0 R");
        writer.WriteLine("   /Resources << /XObject << /Im1 6 0 R >> /Font << /F1 5 0 R >> >> >>");
        writer.WriteLine("endobj");
        writer.Flush();

        // Content stream
        offsets[4] = ms.Position;
        writer.WriteLine("4 0 obj");
        writer.WriteLine($"<< /Length {content.Length} >>");
        writer.WriteLine("stream");
        writer.Write(content);
        writer.WriteLine();
        writer.WriteLine("endstream");
        writer.WriteLine("endobj");
        writer.Flush();

        // Font
        offsets[5] = ms.Position;
        writer.WriteLine("5 0 obj");
        writer.WriteLine("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>");
        writer.WriteLine("endobj");
        writer.Flush();

        // Image XObject
        offsets[6] = ms.Position;
        writer.WriteLine("6 0 obj");
        var colorSpace = grayscale ? "/DeviceGray" : "/DeviceRGB";
        var bpc = 8;
        writer.WriteLine($"<< /Type /XObject /Subtype /Image /Width {width} /Height {height}");
        writer.WriteLine($"   /ColorSpace {colorSpace} /BitsPerComponent {bpc} /Length {imageData.Length} >>");
        writer.WriteLine("stream");
        writer.Flush();
        ms.Write(imageData, 0, imageData.Length);
        writer.WriteLine();
        writer.WriteLine("endstream");
        writer.WriteLine("endobj");
        writer.Flush();

        // Xref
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

    internal static byte[] CreatePdfWithFormXObjectAndContent(
        string content,
        string formContent,
        string? formResources = null)
    {
        using var ms = new MemoryStream();
        using var writer = new StreamWriter(ms, System.Text.Encoding.ASCII, leaveOpen: true);
        writer.NewLine = "\n";

        writer.WriteLine("%PDF-1.4");
        writer.Flush();

        var offsets = new long[8];

        // Catalog
        offsets[1] = ms.Position;
        writer.WriteLine("1 0 obj");
        writer.WriteLine("<< /Type /Catalog /Pages 2 0 R >>");
        writer.WriteLine("endobj");
        writer.Flush();

        // Pages
        offsets[2] = ms.Position;
        writer.WriteLine("2 0 obj");
        writer.WriteLine("<< /Type /Pages /Kids [3 0 R] /Count 1 >>");
        writer.WriteLine("endobj");
        writer.Flush();

        // Page
        offsets[3] = ms.Position;
        writer.WriteLine("3 0 obj");
        writer.WriteLine("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792]");
        writer.WriteLine("   /Contents 4 0 R");
        writer.WriteLine("   /Resources << /XObject << /Fm1 6 0 R >> /Font << /F1 5 0 R >> >> >>");
        writer.WriteLine("endobj");
        writer.Flush();

        // Content stream
        offsets[4] = ms.Position;
        writer.WriteLine("4 0 obj");
        writer.WriteLine($"<< /Length {content.Length} >>");
        writer.WriteLine("stream");
        writer.Write(content);
        writer.WriteLine();
        writer.WriteLine("endstream");
        writer.WriteLine("endobj");
        writer.Flush();

        // Font
        offsets[5] = ms.Position;
        writer.WriteLine("5 0 obj");
        writer.WriteLine("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>");
        writer.WriteLine("endobj");
        writer.Flush();

        // Form XObject
        offsets[6] = ms.Position;
        writer.WriteLine("6 0 obj");
        writer.WriteLine($"<< /Type /XObject /Subtype /Form /BBox [0 0 100 100]");
        if (!string.IsNullOrWhiteSpace(formResources))
        {
            writer.WriteLine($"   /Resources {formResources}");
        }
        writer.WriteLine($"   /Matrix [1 0 0 1 0 0] /Length {formContent.Length} >>");
        writer.WriteLine("stream");
        writer.Write(formContent);
        writer.WriteLine();
        writer.WriteLine("endstream");
        writer.WriteLine("endobj");
        writer.Flush();

        // Xref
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

    internal static byte[] CreatePdfWithExtGState(Dictionary<string, object> extGStateParams)
    {
        // Build ExtGState dictionary content
        var extGStateContent = new System.Text.StringBuilder();
        extGStateContent.Append("<< /Type /ExtGState ");

        foreach (var param in extGStateParams)
        {
            extGStateContent.Append($"/{param.Key} ");
            if (param.Value is int intValue)
                extGStateContent.Append(intValue);
            else if (param.Value is double doubleValue)
                extGStateContent.Append(doubleValue.ToString("0.0##", System.Globalization.CultureInfo.InvariantCulture));
            else
                extGStateContent.Append(param.Value);
            extGStateContent.Append(" ");
        }
        extGStateContent.Append(">>");

        // Create content stream that uses the ExtGState
        var content = "/GS1 gs\n100 100 200 200 re\nf\n";

        using var ms = new MemoryStream();
        using var writer = new StreamWriter(ms, System.Text.Encoding.ASCII, leaveOpen: true);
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
        writer.WriteLine("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Contents 4 0 R /Resources << /ExtGState << /GS1 6 0 R >> >> >>");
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

        offsets[6] = ms.Position;
        writer.WriteLine("6 0 obj");
        writer.WriteLine(extGStateContent.ToString());
        writer.WriteLine("endobj");
        writer.Flush();

        long xrefPos = ms.Position;
        writer.WriteLine("xref");
        writer.WriteLine("0 7");
        writer.WriteLine("0000000000 65535 f ");
        writer.WriteLine($"{offsets[1]:D10} 00000 n ");
        writer.WriteLine($"{offsets[2]:D10} 00000 n ");
        writer.WriteLine($"{offsets[3]:D10} 00000 n ");
        writer.WriteLine($"{offsets[4]:D10} 00000 n ");
        writer.WriteLine("0000000000 65535 f "); // Object 5 unused
        writer.WriteLine($"{offsets[6]:D10} 00000 n ");
        writer.Flush();

        writer.WriteLine("trailer");
        writer.WriteLine("<< /Root 1 0 R /Size 7 >>");
        writer.WriteLine("startxref");
        writer.WriteLine(xrefPos.ToString());
        writer.WriteLine("%%EOF");
        writer.Flush();

        return ms.ToArray();
    }

    internal static byte[] CreatePdfWithExtGStateSoftMask(int transparentMaskValue)
    {
        var content = "/GS1 gs\n20 20 60 60 re f\n";
        using var ms = new MemoryStream();
        using var writer = new StreamWriter(ms, System.Text.Encoding.ASCII, leaveOpen: true);
        writer.NewLine = "\n";

        writer.WriteLine("%PDF-1.4");
        writer.Flush();

        var offsets = new long[8];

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
        writer.WriteLine("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 100 100]");
        writer.WriteLine("   /Contents 4 0 R");
        writer.WriteLine("   /Resources << /ExtGState << /GS1 5 0 R >> >> >>");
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
        writer.WriteLine("<< /Type /ExtGState /SMask << /Type /Mask /S /Alpha /G 6 0 R >> >>");
        writer.WriteLine("endobj");
        writer.Flush();

        offsets[6] = ms.Position;
        writer.WriteLine("6 0 obj");
        writer.WriteLine("<< /Type /XObject /Subtype /Image /Width 1 /Height 1");
        writer.WriteLine("   /ColorSpace /DeviceGray /BitsPerComponent 8 /Length 1 >>");
        writer.WriteLine("stream");
        writer.Flush();
        ms.WriteByte((byte)transparentMaskValue);
        writer.WriteLine();
        writer.WriteLine("endstream");
        writer.WriteLine("endobj");
        writer.Flush();

        long xrefPos = ms.Position;
        writer.WriteLine("xref");
        writer.WriteLine("0 8");
        writer.WriteLine("0000000000 65535 f ");
        for (int i = 1; i <= 7; i++)
            writer.WriteLine($"{offsets[i]:D10} 00000 n ");
        writer.WriteLine("trailer");
        writer.WriteLine("<< /Size 8 /Root 1 0 R >>");
        writer.WriteLine("startxref");
        writer.WriteLine(xrefPos.ToString());
        writer.WriteLine("%%EOF");
        writer.Flush();

        return ms.ToArray();
    }

    internal static byte[] CreatePdfWithFormLocalExtGState()
    {
        const string pageContent = "/Fm1 Do\n0 0 1 rg\n60 10 30 30 re\nf\n";
        const string formContent = "/GS1 gs\n1 0 0 rg\n10 10 30 30 re\nf\n";

        using var ms = new MemoryStream();
        using var writer = new StreamWriter(ms, System.Text.Encoding.ASCII, leaveOpen: true);
        writer.NewLine = "\n";

        writer.WriteLine("%PDF-1.4");
        writer.Flush();

        var offsets = new long[8];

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
        writer.WriteLine(
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 100 100] " +
            "/Contents 4 0 R /Resources << /XObject << /Fm1 5 0 R >> >> >>");
        writer.WriteLine("endobj");
        writer.Flush();

        offsets[4] = ms.Position;
        writer.WriteLine("4 0 obj");
        writer.WriteLine($"<< /Length {pageContent.Length} >>");
        writer.WriteLine("stream");
        writer.Write(pageContent);
        writer.WriteLine("endstream");
        writer.WriteLine("endobj");
        writer.Flush();

        offsets[5] = ms.Position;
        writer.WriteLine("5 0 obj");
        writer.WriteLine(
            $"<< /Type /XObject /Subtype /Form /FormType 1 /BBox [0 0 100 100] " +
            $"/Resources << /ExtGState << /GS1 6 0 R >> >> /Length {formContent.Length} >>");
        writer.WriteLine("stream");
        writer.Write(formContent);
        writer.WriteLine("endstream");
        writer.WriteLine("endobj");
        writer.Flush();

        offsets[6] = ms.Position;
        writer.WriteLine("6 0 obj");
        writer.WriteLine("<< /Type /ExtGState /ca 0 >>");
        writer.WriteLine("endobj");
        writer.Flush();

        var xrefPos = ms.Position;
        writer.WriteLine("xref");
        writer.WriteLine("0 7");
        writer.WriteLine("0000000000 65535 f ");
        for (int i = 1; i <= 6; i++)
            writer.WriteLine($"{offsets[i]:D10} 00000 n ");
        writer.WriteLine("trailer");
        writer.WriteLine("<< /Size 7 /Root 1 0 R >>");
        writer.WriteLine("startxref");
        writer.WriteLine(xrefPos.ToString());
        writer.WriteLine("%%EOF");
        writer.Flush();

        return ms.ToArray();
    }

    internal static byte[] CreatePdfWithUnbalancedFormGraphicsStack()
    {
        const string pageContent = "q /GS1 gs /Fm1 Do Q\n0 0 1 rg\n60 10 30 30 re\nf\n";
        const string formContent = "q\n1 0 0 rg\n10 10 30 30 re\nf\n";

        using var ms = new MemoryStream();
        using var writer = new StreamWriter(ms, System.Text.Encoding.ASCII, leaveOpen: true);
        writer.NewLine = "\n";

        writer.WriteLine("%PDF-1.4");
        writer.Flush();

        var offsets = new long[8];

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
        writer.WriteLine(
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 100 100] " +
            "/Contents 4 0 R /Resources << /XObject << /Fm1 5 0 R >> /ExtGState << /GS1 6 0 R >> >> >>");
        writer.WriteLine("endobj");
        writer.Flush();

        offsets[4] = ms.Position;
        writer.WriteLine("4 0 obj");
        writer.WriteLine($"<< /Length {pageContent.Length} >>");
        writer.WriteLine("stream");
        writer.Write(pageContent);
        writer.WriteLine("endstream");
        writer.WriteLine("endobj");
        writer.Flush();

        offsets[5] = ms.Position;
        writer.WriteLine("5 0 obj");
        writer.WriteLine(
            $"<< /Type /XObject /Subtype /Form /FormType 1 /BBox [0 0 100 100] /Length {formContent.Length} >>");
        writer.WriteLine("stream");
        writer.Write(formContent);
        writer.WriteLine("endstream");
        writer.WriteLine("endobj");
        writer.Flush();

        offsets[6] = ms.Position;
        writer.WriteLine("6 0 obj");
        writer.WriteLine("<< /Type /ExtGState /CA .5 /ca .5 >>");
        writer.WriteLine("endobj");
        writer.Flush();

        var xrefPos = ms.Position;
        writer.WriteLine("xref");
        writer.WriteLine("0 7");
        writer.WriteLine("0000000000 65535 f ");
        for (int i = 1; i <= 6; i++)
            writer.WriteLine($"{offsets[i]:D10} 00000 n ");
        writer.WriteLine("trailer");
        writer.WriteLine("<< /Size 7 /Root 1 0 R >>");
        writer.WriteLine("startxref");
        writer.WriteLine(xrefPos.ToString());
        writer.WriteLine("%%EOF");
        writer.Flush();

        return ms.ToArray();
    }

    internal static byte[] CreatePdfWithContent(string content)
        => CreatePdfWithContentAndPageSize(content, width: 612, height: 792);

    internal static byte[] CreatePdfWithRunLengthOpaqueSoftMaskImage()
    {
        using var ms = new MemoryStream();
        var offsets = new long[7];

        void WriteAscii(string value)
        {
            var bytes = System.Text.Encoding.ASCII.GetBytes(value);
            ms.Write(bytes, 0, bytes.Length);
        }

        void WriteLine(string value) => WriteAscii(value + "\n");

        WriteLine("%PDF-1.4");

        offsets[1] = ms.Position;
        WriteLine("1 0 obj");
        WriteLine("<< /Type /Catalog /Pages 2 0 R >>");
        WriteLine("endobj");

        offsets[2] = ms.Position;
        WriteLine("2 0 obj");
        WriteLine("<< /Type /Pages /Kids [3 0 R] /Count 1 >>");
        WriteLine("endobj");

        offsets[3] = ms.Position;
        WriteLine("3 0 obj");
        WriteLine("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 100 100] /Contents 4 0 R /Resources << /XObject << /Im1 5 0 R >> >> >>");
        WriteLine("endobj");

        const string content = "q 80 0 0 80 10 10 cm /Im1 Do Q";
        offsets[4] = ms.Position;
        WriteLine("4 0 obj");
        WriteLine($"<< /Length {content.Length} >>");
        WriteLine("stream");
        WriteLine(content);
        WriteLine("endstream");
        WriteLine("endobj");

        var imageData = new byte[]
        {
            255, 0, 0, 0, 255, 0,
            0, 0, 255, 255, 255, 255
        };
        offsets[5] = ms.Position;
        WriteLine("5 0 obj");
        WriteLine($"<< /Type /XObject /Subtype /Image /Width 2 /Height 2 /ColorSpace /DeviceRGB /BitsPerComponent 8 /SMask 6 0 R /Length {imageData.Length} >>");
        WriteLine("stream");
        ms.Write(imageData, 0, imageData.Length);
        WriteLine("");
        WriteLine("endstream");
        WriteLine("endobj");

        var maskData = new byte[] { 253, 255, 128 };
        offsets[6] = ms.Position;
        WriteLine("6 0 obj");
        WriteLine($"<< /Type /XObject /Subtype /Image /Width 2 /Height 2 /ColorSpace /DeviceGray /BitsPerComponent 8 /Filter /RunLengthDecode /Length {maskData.Length} >>");
        WriteLine("stream");
        ms.Write(maskData, 0, maskData.Length);
        WriteLine("");
        WriteLine("endstream");
        WriteLine("endobj");

        var xrefPos = ms.Position;
        WriteLine("xref");
        WriteLine("0 7");
        WriteLine("0000000000 65535 f ");
        for (var i = 1; i <= 6; i++)
            WriteLine($"{offsets[i]:D10} 00000 n ");

        WriteLine("trailer");
        WriteLine("<< /Root 1 0 R /Size 7 >>");
        WriteLine("startxref");
        WriteLine(xrefPos.ToString());
        WriteLine("%%EOF");

        return ms.ToArray();
    }

    internal static byte[] CreatePdfWithDefaultCmykAndPattern()
    {
        using var ms = new MemoryStream();
        using var writer = new StreamWriter(ms, System.Text.Encoding.ASCII, leaveOpen: true);
        writer.NewLine = "\n";

        const string content = """
            /DeviceCMYK cs
            0 1 0.18 0.03 sc
            0 0 50 100 re f
            /CS0 cs
            0 1 0.18 0.03 /P0 scn
            50 0 50 100 re f
            """;
        const string patternContent = "0 0 10 10 re f";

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
        writer.WriteLine("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 100 100] /Contents 4 0 R /Resources << /ColorSpace << /DefaultCMYK [ /ICCBased 6 0 R ] /CS0 [ /Pattern /DeviceCMYK ] >> /Pattern << /P0 5 0 R >> >> >>");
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
        writer.WriteLine($"<< /Type /Pattern /PatternType 1 /PaintType 2 /TilingType 1 /BBox [0 0 10 10] /XStep 10 /YStep 10 /Length {patternContent.Length} >>");
        writer.WriteLine("stream");
        writer.Write(patternContent);
        writer.WriteLine();
        writer.WriteLine("endstream");
        writer.WriteLine("endobj");
        writer.Flush();

        offsets[6] = ms.Position;
        writer.WriteLine("6 0 obj");
        writer.WriteLine("<< /N 4 /Length 0 >>");
        writer.WriteLine("stream");
        writer.WriteLine();
        writer.WriteLine("endstream");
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

    internal static byte[] CreatePdfWithType3Glyph(
        string pageContent,
        string charProcContent,
        string fontMatrix = "[0.001 0 0 0.001 0 0]",
        string fontResources = "<< >>")
        => CreateType3FixturePdf(
            pageContent,
            new[] { ("A", charProcContent) },
            encodingDifferences: "65 /A",
            widthsClause: "/FirstChar 65 /LastChar 65 /Widths [500] ",
            fontMatrix: fontMatrix,
            fontResources: fontResources);

    /// <summary>
    /// Generated Type 3 fixture with an arbitrary CharProc set, /Encoding
    /// Differences, and an optional /Widths clause (pass "" to omit /Widths
    /// entirely — the d0/d1 metrics fallback case, #514). Internal so the
    /// Type3RenderingDifferentialTests can corroborate the same fixtures
    /// against reference renderers.
    /// </summary>
    internal static byte[] CreateType3FixturePdf(
        string pageContent,
        (string Name, string Content)[] charProcs,
        string encodingDifferences,
        string widthsClause,
        string fontMatrix = "[0.001 0 0 0.001 0 0]",
        string fontResources = "<< >>")
    {
        using var ms = new MemoryStream();
        using var writer = new StreamWriter(ms, System.Text.Encoding.ASCII, leaveOpen: true);
        writer.NewLine = "\n";

        writer.WriteLine("%PDF-1.4");
        writer.Flush();

        var objectCount = 5 + charProcs.Length;
        var offsets = new long[objectCount + 1];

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
        writer.WriteLine($"<< /Length {pageContent.Length} >>");
        writer.WriteLine("stream");
        writer.Write(pageContent);
        writer.WriteLine();
        writer.WriteLine("endstream");
        writer.WriteLine("endobj");
        writer.Flush();

        var charProcRefs = string.Join(" ",
            charProcs.Select((cp, i) => $"/{cp.Name} {6 + i} 0 R"));
        offsets[5] = ms.Position;
        writer.WriteLine("5 0 obj");
        writer.WriteLine(
            $"<< /Type /Font /Subtype /Type3 /Name /F1 /FontBBox [0 0 500 700] " +
            $"/FontMatrix {fontMatrix} /CharProcs << {charProcRefs} >> " +
            $"/Encoding << /Type /Encoding /Differences [{encodingDifferences}] >> " +
            $"{widthsClause}/Resources {fontResources} >>");
        writer.WriteLine("endobj");
        writer.Flush();

        for (int i = 0; i < charProcs.Length; i++)
        {
            offsets[6 + i] = ms.Position;
            writer.WriteLine($"{6 + i} 0 obj");
            writer.WriteLine($"<< /Length {charProcs[i].Content.Length} >>");
            writer.WriteLine("stream");
            writer.Write(charProcs[i].Content);
            writer.WriteLine();
            writer.WriteLine("endstream");
            writer.WriteLine("endobj");
            writer.Flush();
        }

        long xrefPos = ms.Position;
        writer.WriteLine("xref");
        writer.WriteLine($"0 {objectCount + 1}");
        writer.WriteLine("0000000000 65535 f ");
        for (int i = 1; i <= objectCount; i++)
            writer.WriteLine($"{offsets[i]:D10} 00000 n ");
        writer.Flush();

        writer.WriteLine("trailer");
        writer.WriteLine($"<< /Root 1 0 R /Size {objectCount + 1} >>");
        writer.WriteLine("startxref");
        writer.WriteLine(xrefPos.ToString());
        writer.WriteLine("%%EOF");
        writer.Flush();

        return ms.ToArray();
    }

    internal static byte[] CreatePdfWithType3ImageGlyph(
        string pageContent = "BT /F1 24 Tf 100 120 Td <41> Tj ET",
        string charProcContent = "500 0 0 0 500 500 d1 q 500 0 0 500 0 0 cm /Im1 Do Q",
        string imageDict = "<< /Type /XObject /Subtype /Image /Width 1 /Height 1 /ColorSpace /DeviceGray /BitsPerComponent 8 /Length 1 >>",
        byte imageByte = 0x00)
    {
        using var ms = new MemoryStream();
        using var writer = new StreamWriter(ms, System.Text.Encoding.ASCII, leaveOpen: true);
        writer.NewLine = "\n";

        writer.WriteLine("%PDF-1.4");
        writer.Flush();

        var offsets = new long[8];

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
        writer.WriteLine($"<< /Length {pageContent.Length} >>");
        writer.WriteLine("stream");
        writer.Write(pageContent);
        writer.WriteLine();
        writer.WriteLine("endstream");
        writer.WriteLine("endobj");
        writer.Flush();

        offsets[5] = ms.Position;
        writer.WriteLine("5 0 obj");
        writer.WriteLine("<< /Type /Font /Subtype /Type3 /Name /F1 /FontBBox [0 0 500 500] /FontMatrix [0.001 0 0 0.001 0 0] /CharProcs << /A 6 0 R >> /Encoding << /Type /Encoding /Differences [65 /A] >> /FirstChar 65 /LastChar 65 /Widths [500] /Resources << /XObject << /Im1 7 0 R >> >> >>");
        writer.WriteLine("endobj");
        writer.Flush();

        offsets[6] = ms.Position;
        writer.WriteLine("6 0 obj");
        writer.WriteLine($"<< /Length {charProcContent.Length} >>");
        writer.WriteLine("stream");
        writer.Write(charProcContent);
        writer.WriteLine();
        writer.WriteLine("endstream");
        writer.WriteLine("endobj");
        writer.Flush();

        offsets[7] = ms.Position;
        writer.WriteLine("7 0 obj");
        writer.WriteLine(imageDict);
        writer.WriteLine("stream");
        writer.Flush();
        ms.WriteByte(imageByte);
        writer.WriteLine();
        writer.WriteLine("endstream");
        writer.WriteLine("endobj");
        writer.Flush();

        long xrefPos = ms.Position;
        writer.WriteLine("xref");
        writer.WriteLine("0 8");
        writer.WriteLine("0000000000 65535 f ");
        for (int i = 1; i <= 7; i++)
            writer.WriteLine($"{offsets[i]:D10} 00000 n ");
        writer.Flush();

        writer.WriteLine("trailer");
        writer.WriteLine("<< /Root 1 0 R /Size 8 >>");
        writer.WriteLine("startxref");
        writer.WriteLine(xrefPos.ToString());
        writer.WriteLine("%%EOF");
        writer.Flush();

        return ms.ToArray();
    }

    internal static byte[] CreatePdfWithContentPageSizeAndCropBox(string content, int width, int height, string cropBox)
    {
        using var ms = new MemoryStream();
        using var writer = new StreamWriter(ms, System.Text.Encoding.ASCII, leaveOpen: true);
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
        writer.WriteLine($"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 {width} {height}] /CropBox {cropBox} /Contents 4 0 R /Resources << >> >>");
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
        writer.WriteLine("<< >>");
        writer.WriteLine("endobj");
        writer.Flush();

        var xrefPos = ms.Position;
        writer.WriteLine("xref");
        writer.WriteLine("0 6");
        writer.WriteLine("0000000000 65535 f ");
        for (int i = 1; i <= 5; i++)
            writer.WriteLine($"{offsets[i]:D10} 00000 n ");
        writer.WriteLine("trailer");
        writer.WriteLine("<< /Size 6 /Root 1 0 R >>");
        writer.WriteLine("startxref");
        writer.WriteLine(xrefPos.ToString());
        writer.WriteLine("%%EOF");
        writer.Flush();

        return ms.ToArray();
    }

    internal static byte[] CreatePdfWithMalformedFilteredContentAndPageSize(string content, int width, int height)
    {
        using var ms = new MemoryStream();
        using var writer = new StreamWriter(ms, System.Text.Encoding.ASCII, leaveOpen: true);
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
        writer.WriteLine($"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 {width} {height}] /Contents 4 0 R /Resources << >> >>");
        writer.WriteLine("endobj");
        writer.Flush();

        offsets[4] = ms.Position;
        writer.WriteLine("4 0 obj");
        writer.WriteLine($"<< /Filter /Flatedecode /Length {content.Length} >>");
        writer.WriteLine("stream");
        writer.Write(content);
        writer.WriteLine();
        writer.WriteLine("endstream");
        writer.WriteLine("endobj");
        writer.Flush();

        offsets[5] = ms.Position;
        writer.WriteLine("5 0 obj");
        writer.WriteLine("<< >>");
        writer.WriteLine("endobj");
        writer.Flush();

        var xrefPos = ms.Position;
        writer.WriteLine("xref");
        writer.WriteLine("0 6");
        writer.WriteLine("0000000000 65535 f ");
        for (int i = 1; i <= 5; i++)
            writer.WriteLine($"{offsets[i]:D10} 00000 n ");
        writer.WriteLine("trailer");
        writer.WriteLine("<< /Size 6 /Root 1 0 R >>");
        writer.WriteLine("startxref");
        writer.WriteLine(xrefPos.ToString());
        writer.WriteLine("%%EOF");
        writer.Flush();

        return ms.ToArray();
    }

    internal static byte[] CreatePdfWithImageOnlyJbig2ContentStream()
    {
        using var ms = new MemoryStream();
        using var writer = new StreamWriter(ms, System.Text.Encoding.ASCII, leaveOpen: true);
        writer.NewLine = "\n";

        writer.WriteLine("%PDF-1.4");
        writer.Flush();

        var offsets = new long[6];
        const string validContent = "0 0 20 20 re f";
        const string invalidContent = "NotPdfContent";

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
        writer.WriteLine("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 100 100] /Contents [4 0 R 5 0 R] /Resources << >> >>");
        writer.WriteLine("endobj");
        writer.Flush();

        offsets[4] = ms.Position;
        writer.WriteLine("4 0 obj");
        writer.WriteLine($"<< /Length {validContent.Length} >>");
        writer.WriteLine("stream");
        writer.Write(validContent);
        writer.WriteLine();
        writer.WriteLine("endstream");
        writer.WriteLine("endobj");
        writer.Flush();

        offsets[5] = ms.Position;
        writer.WriteLine("5 0 obj");
        writer.WriteLine($"<< /Filter /JBIG2Decode /Length {invalidContent.Length} >>");
        writer.WriteLine("stream");
        writer.Write(invalidContent);
        writer.WriteLine();
        writer.WriteLine("endstream");
        writer.WriteLine("endobj");
        writer.Flush();

        var xrefPos = ms.Position;
        writer.WriteLine("xref");
        writer.WriteLine("0 6");
        writer.WriteLine("0000000000 65535 f ");
        for (int i = 1; i <= 5; i++)
            writer.WriteLine($"{offsets[i]:D10} 00000 n ");
        writer.WriteLine("trailer");
        writer.WriteLine("<< /Size 6 /Root 1 0 R >>");
        writer.WriteLine("startxref");
        writer.WriteLine(xrefPos.ToString());
        writer.WriteLine("%%EOF");
        writer.Flush();

        return ms.ToArray();
    }

    internal static string? FindRepoFile(params string[] segments)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null)
        {
            var candidate = Path.Combine(new[] { dir.FullName }.Concat(segments).ToArray());
            if (File.Exists(candidate))
                return candidate;
            dir = dir.Parent;
        }

        return null;
    }

    internal static (double WhiteFraction, double DarkFraction) MeasureWhiteAndDarkPixels(SKBitmap bitmap)
    {
        long white = 0;
        long dark = 0;
        long total = (long)bitmap.Width * bitmap.Height;

        for (int y = 0; y < bitmap.Height; y++)
        {
            for (int x = 0; x < bitmap.Width; x++)
            {
                var pixel = bitmap.GetPixel(x, y);
                if (pixel.Red > 245 && pixel.Green > 245 && pixel.Blue > 245)
                    white++;
                if (pixel.Red < 32 && pixel.Green < 32 && pixel.Blue < 32)
                    dark++;
            }
        }

        return ((double)white / total, (double)dark / total);
    }

    internal static List<SKRectI> MeasureDarkConnectedComponents(SKBitmap bitmap, int minimumPixels)
    {
        var seen = new bool[bitmap.Width * bitmap.Height];
        var components = new List<SKRectI>();
        var stack = new Stack<(int X, int Y)>();

        for (int y = 0; y < bitmap.Height; y++)
        {
            for (int x = 0; x < bitmap.Width; x++)
            {
                var start = y * bitmap.Width + x;
                if (seen[start] || !IsDark(bitmap.GetPixel(x, y)))
                    continue;

                var left = x;
                var top = y;
                var right = x;
                var bottom = y;
                var pixels = 0;

                seen[start] = true;
                stack.Push((x, y));
                while (stack.Count > 0)
                {
                    var (currentX, currentY) = stack.Pop();
                    pixels++;
                    left = Math.Min(left, currentX);
                    top = Math.Min(top, currentY);
                    right = Math.Max(right, currentX);
                    bottom = Math.Max(bottom, currentY);

                    for (int nextY = currentY - 1; nextY <= currentY + 1; nextY++)
                    {
                        for (int nextX = currentX - 1; nextX <= currentX + 1; nextX++)
                        {
                            if (nextX < 0 || nextY < 0 || nextX >= bitmap.Width || nextY >= bitmap.Height)
                                continue;

                            var next = nextY * bitmap.Width + nextX;
                            if (seen[next] || !IsDark(bitmap.GetPixel(nextX, nextY)))
                                continue;

                            seen[next] = true;
                            stack.Push((nextX, nextY));
                        }
                    }
                }

                if (pixels >= minimumPixels)
                    components.Add(new SKRectI(left, top, right + 1, bottom + 1));
            }
        }

        return components;
    }

    internal static bool IsDark(SKColor pixel)
        => pixel.Red < 32 && pixel.Green < 32 && pixel.Blue < 32;

    internal static double MeasureDifferentPixelFraction(SKBitmap first, SKBitmap second)
    {
        first.Width.Should().Be(second.Width);
        first.Height.Should().Be(second.Height);

        long different = 0;
        long total = (long)first.Width * first.Height;
        for (int y = 0; y < first.Height; y++)
        {
            for (int x = 0; x < first.Width; x++)
            {
                var a = first.GetPixel(x, y);
                var b = second.GetPixel(x, y);
                var delta = Math.Abs(a.Red - b.Red)
                            + Math.Abs(a.Green - b.Green)
                            + Math.Abs(a.Blue - b.Blue)
                            + Math.Abs(a.Alpha - b.Alpha);
                if (delta > 32)
                    different++;
            }
        }

        return (double)different / total;
    }

    internal static double MeasureNeutralMidGrayFraction(SKBitmap bitmap)
    {
        long gray = 0;
        long total = (long)bitmap.Width * bitmap.Height;

        for (int y = 0; y < bitmap.Height; y++)
        {
            for (int x = 0; x < bitmap.Width; x++)
            {
                var pixel = bitmap.GetPixel(x, y);
                var max = Math.Max(pixel.Red, Math.Max(pixel.Green, pixel.Blue));
                var min = Math.Min(pixel.Red, Math.Min(pixel.Green, pixel.Blue));
                if (min >= 96 && max <= 224 && max - min <= 4)
                    gray++;
            }
        }

        return (double)gray / total;
    }

    internal static (double WhiteFraction, double BlueFraction) MeasureWhiteAndBluePixels(SKBitmap bitmap)
    {
        long white = 0;
        long blue = 0;
        long total = (long)bitmap.Width * bitmap.Height;

        for (int y = 0; y < bitmap.Height; y++)
        {
            for (int x = 0; x < bitmap.Width; x++)
            {
                var pixel = bitmap.GetPixel(x, y);
                if (pixel.Red > 245 && pixel.Green > 245 && pixel.Blue > 245)
                    white++;
                if (pixel.Blue > 120 && pixel.Red < 80 && pixel.Green < 80)
                    blue++;
            }
        }

        return ((double)white / total, (double)blue / total);
    }

    internal static (double SaturatedFraction, double DarkFraction) MeasureSaturatedAndDarkPixels(SKBitmap bitmap)
    {
        long saturated = 0;
        long dark = 0;
        long total = (long)bitmap.Width * bitmap.Height;

        for (int y = 0; y < bitmap.Height; y++)
        {
            for (int x = 0; x < bitmap.Width; x++)
            {
                var pixel = bitmap.GetPixel(x, y);
                var max = Math.Max(pixel.Red, Math.Max(pixel.Green, pixel.Blue));
                var min = Math.Min(pixel.Red, Math.Min(pixel.Green, pixel.Blue));
                if (max > 140 && max - min > 90)
                    saturated++;
                if (pixel.Red < 32 && pixel.Green < 32 && pixel.Blue < 32)
                    dark++;
            }
        }

        return ((double)saturated / total, (double)dark / total);
    }

    internal static (double WhiteFraction, double DarkFraction, double RedFraction) MeasureWhiteDarkAndRedPixels(SKBitmap bitmap)
    {
        long white = 0;
        long dark = 0;
        long red = 0;
        long total = (long)bitmap.Width * bitmap.Height;

        for (int y = 0; y < bitmap.Height; y++)
        {
            for (int x = 0; x < bitmap.Width; x++)
            {
                var pixel = bitmap.GetPixel(x, y);
                if (pixel.Red > 245 && pixel.Green > 245 && pixel.Blue > 245)
                    white++;
                if (pixel.Red < 32 && pixel.Green < 32 && pixel.Blue < 32)
                    dark++;
                if (pixel.Red > 160 && pixel.Green < 80 && pixel.Blue < 80)
                    red++;
            }
        }

        return ((double)white / total, (double)dark / total, (double)red / total);
    }

    internal static int CountRedPixels(SKBitmap bitmap, SKRectI region)
    {
        var left = Math.Clamp(region.Left, 0, bitmap.Width);
        var top = Math.Clamp(region.Top, 0, bitmap.Height);
        var right = Math.Clamp(region.Right, left, bitmap.Width);
        var bottom = Math.Clamp(region.Bottom, top, bitmap.Height);
        var count = 0;

        for (int y = top; y < bottom; y++)
        {
            for (int x = left; x < right; x++)
            {
                var pixel = bitmap.GetPixel(x, y);
                if (pixel.Red > 160 && pixel.Green < 80 && pixel.Blue < 80)
                    count++;
            }
        }

        return count;
    }

    internal static int CountDarkPixels(SKBitmap bitmap, SKRectI region)
    {
        var left = Math.Clamp(region.Left, 0, bitmap.Width);
        var top = Math.Clamp(region.Top, 0, bitmap.Height);
        var right = Math.Clamp(region.Right, left, bitmap.Width);
        var bottom = Math.Clamp(region.Bottom, top, bitmap.Height);
        var count = 0;

        for (int y = top; y < bottom; y++)
        {
            for (int x = left; x < right; x++)
            {
                var pixel = bitmap.GetPixel(x, y);
                if (pixel.Red < 32 && pixel.Green < 32 && pixel.Blue < 32)
                    count++;
            }
        }

        return count;
    }

    internal static int CountNearBlackPixels(SKBitmap bitmap, SKRectI region)
    {
        var left = Math.Clamp(region.Left, 0, bitmap.Width);
        var top = Math.Clamp(region.Top, 0, bitmap.Height);
        var right = Math.Clamp(region.Right, left, bitmap.Width);
        var bottom = Math.Clamp(region.Bottom, top, bitmap.Height);
        var count = 0;

        for (int y = top; y < bottom; y++)
        {
            for (int x = left; x < right; x++)
            {
                var pixel = bitmap.GetPixel(x, y);
                if (pixel.Red < 80 && pixel.Green < 80 && pixel.Blue < 80)
                    count++;
            }
        }

        return count;
    }

    internal static int CountNonWhitePixels(SKBitmap bitmap, SKRectI region)
    {
        var left = Math.Clamp(region.Left, 0, bitmap.Width);
        var top = Math.Clamp(region.Top, 0, bitmap.Height);
        var right = Math.Clamp(region.Right, left, bitmap.Width);
        var bottom = Math.Clamp(region.Bottom, top, bitmap.Height);
        var count = 0;

        for (int y = top; y < bottom; y++)
        {
            for (int x = left; x < right; x++)
            {
                var pixel = bitmap.GetPixel(x, y);
                if (pixel.Red < 245 || pixel.Green < 245 || pixel.Blue < 245)
                    count++;
            }
        }

        return count;
    }

    internal static int CountPixelsDifferentFromRegionCenter(SKBitmap bitmap, SKRectI region)
    {
        var left = Math.Clamp(region.Left, 0, bitmap.Width);
        var top = Math.Clamp(region.Top, 0, bitmap.Height);
        var right = Math.Clamp(region.Right, left, bitmap.Width);
        var bottom = Math.Clamp(region.Bottom, top, bitmap.Height);
        if (right <= left || bottom <= top)
            return 0;

        var reference = bitmap.GetPixel((left + right) / 2, (top + bottom) / 2);
        var count = 0;

        for (int y = top; y < bottom; y++)
        {
            for (int x = left; x < right; x++)
            {
                var pixel = bitmap.GetPixel(x, y);
                var delta = Math.Abs(pixel.Red - reference.Red) +
                            Math.Abs(pixel.Green - reference.Green) +
                            Math.Abs(pixel.Blue - reference.Blue);
                if (delta > 48)
                    count++;
            }
        }

        return count;
    }

    internal static int CountAdjacentColumnJumps(SKBitmap bitmap, SKRectI region, int threshold)
    {
        var left = Math.Clamp(region.Left, 0, bitmap.Width);
        var top = Math.Clamp(region.Top, 0, bitmap.Height);
        var right = Math.Clamp(region.Right, left, bitmap.Width);
        var bottom = Math.Clamp(region.Bottom, top, bitmap.Height);
        if (right - left < 2 || bottom <= top)
            return 0;

        var jumps = 0;
        var previous = MeanColumn(bitmap, left, top, bottom);
        for (var x = left + 1; x < right; x++)
        {
            var current = MeanColumn(bitmap, x, top, bottom);
            var delta = Math.Abs(current.Red - previous.Red) +
                        Math.Abs(current.Green - previous.Green) +
                        Math.Abs(current.Blue - previous.Blue);
            if (delta > threshold)
                jumps++;

            previous = current;
        }

        return jumps;
    }

    internal static (double Red, double Green, double Blue) MeanColumn(SKBitmap bitmap, int x, int top, int bottom)
    {
        long red = 0;
        long green = 0;
        long blue = 0;
        for (var y = top; y < bottom; y++)
        {
            var pixel = bitmap.GetPixel(x, y);
            red += pixel.Red;
            green += pixel.Green;
            blue += pixel.Blue;
        }

        var count = Math.Max(1, bottom - top);
        return (red / (double)count, green / (double)count, blue / (double)count);
    }

    internal static bool IsOpenJpegDecompressAvailable()
    {
        try
        {
            var configured = Environment.GetEnvironmentVariable("EXCISE_OPENJPEG_DECOMPRESS");
            if (!string.IsNullOrWhiteSpace(configured) && File.Exists(configured))
                return true;

            var path = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
            foreach (var dir in path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
            {
                var candidate = Path.Combine(dir, OperatingSystem.IsWindows() ? "opj_decompress.exe" : "opj_decompress");
                if (File.Exists(candidate))
                    return true;
            }
        }
        catch
        {
        }

        return false;
    }

    internal static (double Red, double Green, double Blue, double Luminance) MeanRgb(SKBitmap bitmap, SKRectI region)
    {
        var left = Math.Clamp(region.Left, 0, bitmap.Width);
        var top = Math.Clamp(region.Top, 0, bitmap.Height);
        var right = Math.Clamp(region.Right, left, bitmap.Width);
        var bottom = Math.Clamp(region.Bottom, top, bitmap.Height);
        long red = 0;
        long green = 0;
        long blue = 0;
        var count = 0;

        for (int y = top; y < bottom; y++)
        {
            for (int x = left; x < right; x++)
            {
                var pixel = bitmap.GetPixel(x, y);
                red += pixel.Red;
                green += pixel.Green;
                blue += pixel.Blue;
                count++;
            }
        }

        if (count == 0)
            return (0, 0, 0, 0);

        var r = red / (double)count;
        var g = green / (double)count;
        var b = blue / (double)count;
        return (r, g, b, 0.2126 * r + 0.7152 * g + 0.0722 * b);
    }

    internal static SKRectI PdfRectToPixelRegion(
        SKBitmap bitmap,
        double left,
        double bottom,
        double width,
        double height)
    {
        var scaleX = bitmap.Width / 595.0;
        var scaleY = bitmap.Height / 840.0;
        var x0 = (int)Math.Floor(left * scaleX);
        var x1 = (int)Math.Ceiling((left + width) * scaleX);
        var y0 = (int)Math.Floor((840.0 - bottom - height) * scaleY);
        var y1 = (int)Math.Ceiling((840.0 - bottom) * scaleY);
        return new SKRectI(x0, y0, x1, y1);
    }

    internal static int CountWarmPalePixels(SKBitmap bitmap, SKRectI region)
    {
        var left = Math.Clamp(region.Left, 0, bitmap.Width);
        var top = Math.Clamp(region.Top, 0, bitmap.Height);
        var right = Math.Clamp(region.Right, left, bitmap.Width);
        var bottom = Math.Clamp(region.Bottom, top, bitmap.Height);
        var count = 0;

        for (int y = top; y < bottom; y++)
        {
            for (int x = left; x < right; x++)
            {
                var pixel = bitmap.GetPixel(x, y);
                if (pixel.Red > 165 &&
                    pixel.Green > 160 &&
                    pixel.Blue < 185 &&
                    pixel.Red > pixel.Blue + 20 &&
                    pixel.Green > pixel.Blue + 10)
                {
                    count++;
                }
            }
        }

        return count;
    }

    internal static SKRectI? GetDarkPixelBounds(SKBitmap bitmap)
    {
        var left = bitmap.Width;
        var top = bitmap.Height;
        var right = -1;
        var bottom = -1;

        for (int y = 0; y < bitmap.Height; y++)
        {
            for (int x = 0; x < bitmap.Width; x++)
            {
                var pixel = bitmap.GetPixel(x, y);
                if (pixel.Red >= 32 || pixel.Green >= 32 || pixel.Blue >= 32)
                    continue;

                left = Math.Min(left, x);
                top = Math.Min(top, y);
                right = Math.Max(right, x + 1);
                bottom = Math.Max(bottom, y + 1);
            }
        }

        return right >= left && bottom >= top
            ? new SKRectI(left, top, right, bottom)
            : null;
    }

    internal static int CountBluePixels(SKBitmap bitmap, SKRectI region)
    {
        var left = Math.Clamp(region.Left, 0, bitmap.Width);
        var top = Math.Clamp(region.Top, 0, bitmap.Height);
        var right = Math.Clamp(region.Right, left, bitmap.Width);
        var bottom = Math.Clamp(region.Bottom, top, bitmap.Height);
        var count = 0;

        for (int y = top; y < bottom; y++)
        {
            for (int x = left; x < right; x++)
            {
                var pixel = bitmap.GetPixel(x, y);
                if (pixel.Blue > 120 && pixel.Green > 80 && pixel.Red < 80)
                    count++;
            }
        }

        return count;
    }

    internal static int CountBlueDominantPixels(SKBitmap bitmap, SKRectI region)
    {
        var left = Math.Clamp(region.Left, 0, bitmap.Width);
        var top = Math.Clamp(region.Top, 0, bitmap.Height);
        var right = Math.Clamp(region.Right, left, bitmap.Width);
        var bottom = Math.Clamp(region.Bottom, top, bitmap.Height);
        var count = 0;

        for (int y = top; y < bottom; y++)
        {
            for (int x = left; x < right; x++)
            {
                var pixel = bitmap.GetPixel(x, y);
                if (pixel.Blue > 120 && pixel.Blue > pixel.Green + 40 && pixel.Blue > pixel.Red + 40)
                    count++;
            }
        }

        return count;
    }

    internal static int CountGreenDominantPixels(SKBitmap bitmap, SKRectI region)
    {
        var left = Math.Clamp(region.Left, 0, bitmap.Width);
        var top = Math.Clamp(region.Top, 0, bitmap.Height);
        var right = Math.Clamp(region.Right, left, bitmap.Width);
        var bottom = Math.Clamp(region.Bottom, top, bitmap.Height);
        var count = 0;

        for (int y = top; y < bottom; y++)
        {
            for (int x = left; x < right; x++)
            {
                var pixel = bitmap.GetPixel(x, y);
                if (pixel.Green > 120 && pixel.Green > pixel.Red + 40 && pixel.Green > pixel.Blue + 40)
                    count++;
            }
        }

        return count;
    }

    internal static int CountPurplePixels(SKBitmap bitmap, SKRectI region)
    {
        var left = Math.Clamp(region.Left, 0, bitmap.Width);
        var top = Math.Clamp(region.Top, 0, bitmap.Height);
        var right = Math.Clamp(region.Right, left, bitmap.Width);
        var bottom = Math.Clamp(region.Bottom, top, bitmap.Height);
        var count = 0;

        for (int y = top; y < bottom; y++)
        {
            for (int x = left; x < right; x++)
            {
                var pixel = bitmap.GetPixel(x, y);
                if (pixel.Red > 70 && pixel.Blue > 100 && pixel.Green < 100)
                    count++;
            }
        }

        return count;
    }

    internal static int CountNeutralGrayPixels(SKBitmap bitmap, SKRectI region)
    {
        var left = Math.Clamp(region.Left, 0, bitmap.Width);
        var top = Math.Clamp(region.Top, 0, bitmap.Height);
        var right = Math.Clamp(region.Right, left, bitmap.Width);
        var bottom = Math.Clamp(region.Bottom, top, bitmap.Height);
        var count = 0;

        for (int y = top; y < bottom; y++)
        {
            for (int x = left; x < right; x++)
            {
                var pixel = bitmap.GetPixel(x, y);
                var max = Math.Max(pixel.Red, Math.Max(pixel.Green, pixel.Blue));
                var min = Math.Min(pixel.Red, Math.Min(pixel.Green, pixel.Blue));
                var luminance = 0.2126 * pixel.Red + 0.7152 * pixel.Green + 0.0722 * pixel.Blue;
                if (max - min <= 6 && luminance > 20 && luminance < 235)
                    count++;
            }
        }

        return count;
    }

    internal static int CountRowsWithBlueDominantPixels(SKBitmap bitmap, SKRectI region, int minimumBluePixels)
    {
        var left = Math.Clamp(region.Left, 0, bitmap.Width);
        var top = Math.Clamp(region.Top, 0, bitmap.Height);
        var right = Math.Clamp(region.Right, left, bitmap.Width);
        var bottom = Math.Clamp(region.Bottom, top, bitmap.Height);
        var rows = 0;

        for (int y = top; y < bottom; y++)
        {
            var blue = 0;
            for (int x = left; x < right; x++)
            {
                var pixel = bitmap.GetPixel(x, y);
                if (pixel.Blue > 120 && pixel.Blue > pixel.Green + 40 && pixel.Blue > pixel.Red + 40)
                    blue++;
            }

            if (blue >= minimumBluePixels)
                rows++;
        }

        return rows;
    }

    internal static (int RedDominant, int BlueDominant) CountRedAndBlueDominantPixels(SKBitmap bitmap, SKRectI region)
    {
        var left = Math.Clamp(region.Left, 0, bitmap.Width);
        var top = Math.Clamp(region.Top, 0, bitmap.Height);
        var right = Math.Clamp(region.Right, left, bitmap.Width);
        var bottom = Math.Clamp(region.Bottom, top, bitmap.Height);
        var red = 0;
        var blue = 0;

        for (int y = top; y < bottom; y++)
        {
            for (int x = left; x < right; x++)
            {
                var pixel = bitmap.GetPixel(x, y);
                if (pixel.Red > 150 && pixel.Red > pixel.Green + 40 && pixel.Red > pixel.Blue + 40)
                    red++;
                if (pixel.Blue > 150 && pixel.Blue > pixel.Red + 40 && pixel.Blue > pixel.Green + 40)
                    blue++;
            }
        }

        return (red, blue);
    }

    internal static byte[] CreatePdfWithContentAndPageSize(string content, int width, int height)
    {
        using var ms = new MemoryStream();
        using var writer = new StreamWriter(ms, System.Text.Encoding.ASCII, leaveOpen: true);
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
        writer.WriteLine($"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 {width} {height}] /Contents 4 0 R /Resources << /Font << /F1 5 0 R >> >> >>");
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
}
