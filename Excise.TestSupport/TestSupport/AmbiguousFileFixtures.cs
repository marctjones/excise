using System.Globalization;
using System.Text;

namespace Excise.TestSupport;

/// <summary>
/// PDFs that can be read in more than one way (#2705), after the four kinds of confusion in the 2021 study
/// "Insecure Features in PDFs" (https://pdf-insecurity.org/pdf-dangerous-paths/attacks.html). One way
/// shows <see cref="First"/> near the top of the page, the other shows <see cref="Second"/> lower down.
/// </summary>
internal static class AmbiguousFileFixtures
{
    public const string First = "Alpha";
    public const string Second = "Bravo";

    public static readonly (string Name, Func<byte[]> Build)[] All =
    [
        ("stream-length-too-short", LengthTooShort),
        ("stream-length-too-long", LengthTooLong),
        ("stream-with-two-lengths", TwoLengths),
        ("object-number-used-twice", ObjectNumberUsedTwice),
        ("object-missing-from-the-table", ObjectMissingFromTheTable),
        ("two-page-trees-last-table-wins", TwoPageTrees),
        ("two-page-trees-end-points-at-the-first", TwoPageTreesEndPointsAtTheFirst),
        ("complete-pdf-in-a-stream", CompletePdfInAStream),
        ("two-pdfs-one-after-the-other", TwoPdfsOneAfterTheOther),
        ("object-before-the-header", ObjectBeforeTheHeader),
        ("object-after-the-end", ObjectAfterTheEnd),
    ];

    private static string ShowFirst => RawPdf.ShowText(First);
    private static string ShowSecond => RawPdf.ShowText(Second, 300);

    /// <summary>The stated length ends after the first text; the end marker comes after the second.</summary>
    private static byte[] LengthTooShort() => WithContent(
        $"<< /Length {ShowFirst.Length} >>\nstream\n{ShowFirst}\n{ShowSecond}\nendstream");

    /// <summary>An end marker inside the stated length.</summary>
    private static byte[] LengthTooLong()
    {
        var data = $"{ShowFirst}\nendstream\n{ShowSecond}";
        return WithContent($"<< /Length {data.Length} >>\nstream\n{data}\nendstream");
    }

    private static byte[] TwoLengths()
    {
        var data = $"{ShowFirst}\n{ShowSecond}";
        return WithContent($"<< /Length {ShowFirst.Length} /Length {data.Length} >>\nstream\n{data}\nendstream");
    }

    /// <summary>The table points at the first object 5; another follows it in the file.</summary>
    private static byte[] ObjectNumberUsedTwice()
    {
        var pdf = new RawPdf(First);
        pdf.Set(7, $"null\nendobj\n5 0 obj\n{Stream(ShowSecond)}");
        return pdf.Build();
    }

    /// <summary>The page also draws object 8, which is in the file but not in the table.</summary>
    private static byte[] ObjectMissingFromTheTable()
    {
        var pdf = new RawPdf(First);
        pdf.Set(3, RawPdf.Page(contents: "[5 0 R 8 0 R]"));
        pdf.Set(7, $"null\nendobj\n8 0 obj\n{Stream(ShowSecond)}");
        return pdf.Build();
    }

    /// <summary>An update (7.5.6) that adds a second catalog with its own pages.</summary>
    private static byte[] TwoPageTrees()
    {
        var first = new RawPdf(First).Build();
        return [.. first, .. SecondDocument(first.Length, StartOfTable(first))];
    }

    /// <summary>The same, but the file ends by naming the first table again.</summary>
    private static byte[] TwoPageTreesEndPointsAtTheFirst()
    {
        var file = TwoPageTrees();
        return [.. file, .. RawPdf.Latin1($"startxref\n{StartOfTable(new RawPdf(First).Build())}\n%%EOF\n")];
    }

    private static byte[] CompletePdfInAStream()
    {
        var pdf = new RawPdf(First);
        pdf.Set(1, "<< /Type /Catalog /Pages 2 0 R /Names << /EmbeddedFiles << /Names [(inner.pdf) 8 0 R] >> >> >>");
        pdf.SetStream(7, "/Type /EmbeddedFile", SecondPdf());
        pdf.Set(8, "<< /Type /Filespec /F (inner.pdf) /UF (inner.pdf) /EF << /F 7 0 R >> >>");
        return pdf.Build();
    }

    private static byte[] TwoPdfsOneAfterTheOther() => [.. new RawPdf(First).Build(), .. SecondPdf()];

    /// <summary>A second object 5 in front of the header; the table's offsets count from the header.</summary>
    private static byte[] ObjectBeforeTheHeader() =>
        [.. RawPdf.Latin1($"5 0 obj\n{Stream(ShowSecond)}\nendobj\n"), .. new RawPdf(First).Build()];

    private static byte[] ObjectAfterTheEnd() =>
        [.. new RawPdf(First).Build(), .. RawPdf.Latin1($"5 0 obj\n{Stream(ShowSecond)}\nendobj\n")];

    private static byte[] SecondPdf()
    {
        var pdf = new RawPdf();
        pdf.SetStream(5, "", ShowSecond);
        return pdf.Build();
    }

    private static byte[] WithContent(string content)
    {
        var pdf = new RawPdf();
        pdf.Set(5, content);
        return pdf.Build();
    }

    private static string Stream(string data) => $"<< /Length {data.Length} >>\nstream\n{data}\nendstream";

    private static byte[] SecondDocument(int start, long previousTable)
    {
        var update = new StringBuilder();
        var rows = new StringBuilder();
        void Add(int number, string body)
        {
            rows.Append(CultureInfo.InvariantCulture, $"{start + update.Length:D10} 00000 n \n");
            update.Append(CultureInfo.InvariantCulture, $"{number} 0 obj\n{body}\nendobj\n");
        }
        Add(10, "<< /Type /Catalog /Pages 11 0 R >>");
        Add(11, "<< /Type /Pages /Kids [12 0 R] /Count 1 >>");
        Add(12, RawPdf.Page(contents: "13 0 R").Replace("/Parent 2 0 R", "/Parent 11 0 R", StringComparison.Ordinal));
        Add(13, Stream(ShowSecond));
        var table = start + update.Length;
        update.Append(CultureInfo.InvariantCulture,
            $"xref\n10 4\n{rows}trailer\n<< /Size 14 /Root 10 0 R /Prev {previousTable} >>\nstartxref\n{table}\n%%EOF\n");
        return RawPdf.Latin1(update.ToString());
    }

    private static long StartOfTable(byte[] pdf)
    {
        var text = Encoding.Latin1.GetString(pdf);
        var at = text.LastIndexOf("startxref\n", StringComparison.Ordinal) + "startxref\n".Length;
        return long.Parse(text.AsSpan(at, text.IndexOf('\n', at) - at), CultureInfo.InvariantCulture);
    }
}
