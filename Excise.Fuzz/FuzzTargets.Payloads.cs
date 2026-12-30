using System.Text;
using Excise.App.Services;
using Excise.Content.Text;
using Excise.Core.Document;
using Excise.Fonts;
using Excise.Redaction;
using Excise.Xfa;
using Excise.Formats.DjVu;
using Excise.Formats.Pictures;

namespace Excise.Fuzz;

// Targets whose input is one embedded payload (an image, a font program, an XFA packet) placed in
// a fixed document. Mutating a whole PDF seldom reaches these decoders: the payload is usually
// compressed, and a changed length breaks the file around it first.
internal static partial class FuzzTargets
{
    internal static readonly byte[] PayloadMark = "\nstream\n"u8.ToArray();

    /// <summary>Input: the image dictionary's entries as PDF text, "\nstream\n", the encoded bytes.</summary>
    private static void DrawImage(byte[] data)
    {
        int mark = data.AsSpan().IndexOf(PayloadMark);
        if (mark < 0) return;
        var entries = Encoding.Latin1.GetString(data, 0, mark);
        var pdf = BuildPdf(
            Ascii("<< /Type /Catalog /Pages 2 0 R >>"),
            Ascii("<< /Type /Pages /Kids [3 0 R] /Count 1 >>"),
            Ascii("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 100 100] /Contents 4 0 R /Resources << /XObject << /Im 5 0 R >> >> >>"),
            StreamBody("", Ascii("100 0 0 100 0 0 cm /Im Do")),
            StreamBody("/Type /XObject /Subtype /Image " + entries, data[(mark + PayloadMark.Length)..]));
        using var doc = PdfDocument.Open(pdf);
        RenderPages(doc);
    }

    /// <summary>Input: a whole TIFF file.</summary>
    private static void TiffPages(byte[] data)
    {
        var tiff = new TiffFile(data);
        for (int page = 0; page < Math.Min(tiff.PageCount, MaxPages); page++)
        {
            _ = tiff.Density(page);
            _ = tiff.Orientation(page);
            _ = tiff.Image(page);
        }
    }

    /// <summary>Input: a whole DjVu file. A page that names another file finds none.</summary>
    private static void DjVuPages(byte[] data)
    {
        var file = Read(() => DjVuDocument.Open(data, _ => null));
        foreach (var page in file?.Pages.Take(MaxPages) ?? [])
        {
            _ = Read(page.ReadLinks);
            if (Read(() => DjVuPageLayers.Read(page)) != null)
                continue;
            _ = Read(page.DecodeMask);
            _ = Read(page.DecodeBackground);
            _ = Read(page.DecodeForeground);
            _ = Read(page.ReadPalette);
            _ = Read(page.ReadText);
        }

        // One damaged part must not keep the others from being read.
        static T? Read<T>(Func<T?> read) where T : class
        {
            try { return read(); }
            catch (DjVuFormatException) { return null; }
        }
    }

    /// <summary>Input: a CMap when it says so, otherwise a font program, sniffed by its first bytes.</summary>
    private static void FontProgram(byte[] data)
    {
        if (data.AsSpan().IndexOf("begincmap"u8) >= 0)
        {
            _ = ToUnicodeCMapParser.Parse(data);
            _ = CidCMap.Parse(data).DecodeDetailed([0x00, 0x41, 0x42, 0x81, 0x40, 0xFF]);
            _ = ToUnicodeCMapEditor.RemoveCodes(data, new HashSet<int> { 0x41 }, out _);
            return;
        }

        var (font, descendant, file) = data switch
        {
            [0x01, 0x00, ..] => (
                "<< /Type /Font /Subtype /Type0 /BaseFont /F /Encoding /Identity-H /DescendantFonts [6 0 R] >>",
                "<< /Type /Font /Subtype /CIDFontType0 /BaseFont /F /CIDSystemInfo << /Registry (Adobe) /Ordering (Identity) /Supplement 0 >> /FontDescriptor 7 0 R >>",
                "/FontFile3"),
            [(byte)'%' or 0x80, ..] => (
                "<< /Type /Font /Subtype /Type1 /BaseFont /F /FontDescriptor 7 0 R >>", "null", "/FontFile"),
            _ => (
                "<< /Type /Font /Subtype /TrueType /BaseFont /F /Encoding /WinAnsiEncoding /FontDescriptor 7 0 R >>", "null", "/FontFile2"),
        };
        var pdf = BuildPdf(
            Ascii("<< /Type /Catalog /Pages 2 0 R >>"),
            Ascii("<< /Type /Pages /Kids [3 0 R] /Count 1 >>"),
            Ascii("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 100] /Contents 4 0 R /Resources << /Font << /F1 5 0 R >> >> >>"),
            StreamBody("", Ascii("BT /F1 12 Tf 10 50 Td (Secret word 0123) Tj ET")),
            Ascii(font),
            Ascii(descendant),
            Ascii($"<< /Type /FontDescriptor /FontName /F /Flags 32 /FontBBox [0 0 1000 1000] /Ascent 800 /Descent -200 /StemV 80 {file} 8 0 R >>"),
            StreamBody(file == "/FontFile3" ? "/Subtype /CIDFontType0C" : "", data));
        using var doc = PdfDocument.Open(pdf);
        RenderPages(doc);
        var text = new TextExtractor(doc.GetPage(1)).ExtractText();
        if (text.Trim() is { Length: > 3 } shown)
            _ = doc.RedactText(shown[..3], RedactionOptions.Default);
        _ = doc.SaveToBytes();
    }

    /// <summary>Input: a whole XDP document, held in a single /XFA stream of a dynamic form.</summary>
    private static void XfaForm(byte[] data)
    {
        var pdf = BuildPdf(
            Ascii("<< /Type /Catalog /Pages 2 0 R /NeedsRendering true /AcroForm << /Fields [] /XFA 4 0 R >> >>"),
            Ascii("<< /Type /Pages /Kids [3 0 R] /Count 1 >>"),
            Ascii("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] >>"),
            StreamBody("", data));
        using var doc = PdfDocument.Open(pdf);
        _ = doc.ApplyXfaLayout(new XfaLayoutOptions { TimeLimit = TimeSpan.FromSeconds(5) });
        FillFields(doc);
        _ = doc.SaveToBytes();
    }
}
