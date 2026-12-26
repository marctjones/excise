using System.IO.Compression;
using System.Text;

namespace Excise.TestSupport;

/// <summary>
/// Small PDFs built to keep a reader busy for ever or to use up its memory (#2704). They follow the
/// denial-of-service list of the 2021 study "Insecure Features in PDFs"
/// (https://pdf-insecurity.org/pdf-dangerous-paths/attacks.html), with files that add several costs together.
/// </summary>
internal static class HangingFileFixtures
{
    /// <summary>Text on the first page of every file whose page can be read.</summary>
    public const string PageText = "Ordinary page text";

    private const int Megabyte = 1024 * 1024;

    /// <summary>Every file: its name, whether its text can still be read, and how to build it.</summary>
    public static readonly (string Name, bool TextIsReadable, Func<byte[]> Build)[] All =
    [
        ("action-loop", true, ActionLoop),
        ("outline-loop", true, OutlineLoop),
        ("object-streams-extend-each-other", true, ObjectStreamsExtendEachOther),
        ("object-streams-inside-each-other", true, ObjectStreamsInsideEachOther),
        ("endless-script", true, EndlessScript),
        ("long-calculator-function", true, LongCalculatorFunction),
        ("compression-inside-compression", false, CompressionInsideCompression),
        ("one-large-stream-drawn-often", false, OneLargeStreamDrawnOften),
        ("large-streams-on-one-page", false, LargeStreamsOnOnePage),
        ("large-streams-on-many-pages", false, LargeStreamsOnManyPages),
    ];

    /// <summary>Actions that name each other as the next one (12.6.2), run on opening and by a link.</summary>
    public static byte[] ActionLoop()
    {
        var pdf = new RawPdf();
        pdf.Set(1, "<< /Type /Catalog /Pages 2 0 R /OpenAction 10 0 R >>");
        pdf.Set(3, Page("/AA << /O 10 0 R >> /Annots [<< /Type /Annot /Subtype /Link /Rect [72 600 272 630] /A 10 0 R >>]"));
        pdf.Set(10, "<< /S /GoTo /D [3 0 R /Fit] /Next 11 0 R >>");
        pdf.Set(11, "<< /S /GoTo /D [3 0 R /Fit] /Next [10 0 R 11 0 R] >>");
        return pdf.Build();
    }

    /// <summary>Bookmarks that come after and inside each other (12.3.3).</summary>
    public static byte[] OutlineLoop()
    {
        var pdf = new RawPdf();
        pdf.Set(1, "<< /Type /Catalog /Pages 2 0 R /Outlines 10 0 R >>");
        pdf.Set(10, "<< /Type /Outlines /First 11 0 R /Last 12 0 R /Count 2 >>");
        pdf.Set(11, "<< /Title (One) /Parent 10 0 R /Next 12 0 R /First 12 0 R /Last 12 0 R /Count 1 /Dest [3 0 R /Fit] >>");
        pdf.Set(12, "<< /Title (Two) /Parent 11 0 R /Next 11 0 R /First 11 0 R /Last 11 0 R /Count 1 /Dest [3 0 R /Fit] >>");
        return pdf.Build();
    }

    /// <summary>Two object streams, each an extension of the other (7.5.7); the page is in the first.</summary>
    public static byte[] ObjectStreamsExtendEachOther()
    {
        var pdf = new RawPdf();
        pdf.Remove(3);
        pdf.SetObjectStream(10, "/Extends 11 0 R", (3, Page()));
        pdf.SetObjectStream(11, "/Extends 10 0 R", (12, "null"));
        return pdf.Build();
    }

    /// <summary>
    /// The file table says each of two object streams is inside the other, and a comment on the page is
    /// inside one of them.
    /// </summary>
    public static byte[] ObjectStreamsInsideEachOther()
    {
        var pdf = new RawPdf();
        pdf.Set(3, Page("/Annots [12 0 R 13 0 R]"));
        pdf.Set(13, "<< /Type /Annot /Subtype /Link /Rect [72 700 200 720] /Border [0 0 0] /A << /S /URI /URI (https://example.com/) >> >>");
        pdf.SetObjectStream(10, "", (12, "<< /Type /Annot /Subtype /Text /Rect [0 0 20 20] /Contents (Lost) >>"));
        pdf.SetObjectStream(11, "", (10, "null"));
        pdf.ClaimInsideObjectStream(10, 11);
        pdf.ClaimInsideObjectStream(11, 10);
        return pdf.Build();
    }

    public static byte[] EndlessScript()
    {
        var pdf = new RawPdf();
        pdf.Set(1, "<< /Type /Catalog /Pages 2 0 R /OpenAction << /S /JavaScript /JS (while \\(true\\) {}) >> >>");
        return pdf.Build();
    }

    /// <summary>A page-wide shading (8.7.4.5.2) whose colour at each point takes a very long formula (7.10.5).</summary>
    public static byte[] LongCalculatorFunction()
    {
        var program = new StringBuilder("{ ");
        for (var i = 0; i < 100_000; i++)
            program.Append("sin cos ");
        program.Append("exch pop }");
        var pdf = new RawPdf();
        pdf.Set(3, Page("", "/Shading << /S1 10 0 R >>"));
        pdf.SetStream(5, "", $"{ShowText} /S1 sh");
        pdf.Set(10, "<< /ShadingType 1 /ColorSpace /DeviceGray /Domain [0 612 0 792] /Function 11 0 R >>");
        pdf.SetStream(11, "/FunctionType 4 /Domain [0 612 0 792] /Range [0 1] /Filter /FlateDecode",
            Deflate(Encoding.Latin1.GetBytes(program.ToString())));
        return pdf.Build();
    }

    /// <summary>Page content compressed twice: a few kilobytes that become four gigabytes of spaces.</summary>
    public static byte[] CompressionInsideCompression()
    {
        var pdf = new RawPdf();
        pdf.SetStream(5, "/Filter [/FlateDecode /FlateDecode]", Deflate(DeflatedSpaces(4096)));
        return pdf.Build();
    }

    /// <summary>One stream of 64 MB, listed 200 times as the content of a page.</summary>
    public static byte[] OneLargeStreamDrawnOften()
    {
        var pdf = new RawPdf();
        pdf.Set(3, Page(contents: $"[{string.Join(' ', Enumerable.Repeat("5 0 R", 200))}]"));
        pdf.SetStream(5, "/Filter /FlateDecode", DeflatedSpaces(64));
        return pdf.Build();
    }

    /// <summary>40 streams of 400 MB each, all under the limit for one stream, as the content of one page.</summary>
    public static byte[] LargeStreamsOnOnePage()
    {
        var pdf = new RawPdf();
        var large = DeflatedSpaces(400);
        for (var i = 0; i < 40; i++)
            pdf.SetStream(20 + i, "/Filter /FlateDecode", large);
        pdf.Set(3, Page(contents: $"[{string.Join(' ', Enumerable.Range(20, 40).Select(n => $"{n} 0 R"))}]"));
        return pdf.Build();
    }

    /// <summary>40 pages, each with a stream of 400 MB.</summary>
    public static byte[] LargeStreamsOnManyPages()
    {
        var pdf = new RawPdf();
        var large = DeflatedSpaces(400);
        for (var i = 0; i < 40; i++)
        {
            pdf.SetStream(20 + i, "/Filter /FlateDecode", large);
            pdf.Set(80 + i, Page(contents: $"{20 + i} 0 R"));
        }
        pdf.Set(2, $"<< /Type /Pages /Count 40 /Kids [{string.Join(' ', Enumerable.Range(80, 40).Select(n => $"{n} 0 R"))}] >>");
        return pdf.Build();
    }

    private const string ShowText = $"BT /F1 12 Tf 72 720 Td ({PageText}) Tj ET";

    private static string Page(string entries = "", string resources = "", string contents = "5 0 R") =>
        RawPdf.Page(entries, resources, contents);

    private static byte[] DeflatedSpaces(int megabytes)
    {
        var spaces = new byte[Megabyte];
        spaces.AsSpan().Fill((byte)' ');
        using var output = new MemoryStream();
        using (var deflate = new ZLibStream(output, CompressionLevel.Optimal, leaveOpen: true))
        {
            for (var i = 0; i < megabytes; i++)
                deflate.Write(spaces);
        }
        return output.ToArray();
    }

    private static byte[] Deflate(byte[] data)
    {
        using var output = new MemoryStream();
        using (var deflate = new ZLibStream(output, CompressionLevel.Optimal, leaveOpen: true))
            deflate.Write(data);
        return output.ToArray();
    }
}
