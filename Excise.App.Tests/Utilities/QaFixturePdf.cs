using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace Excise.App.Tests.Utilities;

/// <summary>
/// A hand-written PDF for the displayed-value QA sweep (<c>DisplayedValueAuditTests</c>): six pages
/// of three sizes, one rotated, page labels in three styles, a nested outline, two document-level
/// attachments, a filled text field and a checked box, and a search word on known pages. Written
/// byte by byte rather than by excise's writer, so a value excise shows is compared against a file
/// excise did not make; qpdf reads the same file as the independent oracle.
/// </summary>
internal static class QaFixturePdf
{
    /// <summary>The word the sweep searches for, and how often each page carries it (1-based page, count).</summary>
    internal const string SearchWord = "needle";

    internal static readonly IReadOnlyDictionary<int, int> SearchWordCounts = new Dictionary<int, int>
    {
        [2] = 1,
        [4] = 2,
        [6] = 1,
    };

    /// <summary>The labels the /PageLabels tree gives pages 1 to 6 (ISO 32000-2 §12.4.2).</summary>
    internal static readonly string[] PageLabels = { "i", "ii", "1", "2", "3", "App-A" };

    internal const int PageCount = 6;

    /// <summary>MediaBox width and height of each page, in points; page 4 also has /Rotate 90.</summary>
    internal static readonly (double Width, double Height)[] PageSizes =
    {
        (612, 792), (612, 792), (842, 595), (612, 792), (300, 400), (612, 792),
    };

    internal const int RotatedPage = 4;

    /// <summary>Outline: title, 1-based destination page, depth.</summary>
    internal static readonly (string Title, int Page, int Depth)[] Outline =
    {
        ("Front matter", 1, 0),
        ("Chapter 1", 3, 0),
        ("Section 1.1", 4, 1),
        ("Appendix", 6, 0),
    };

    internal static readonly string[] AttachmentNames = { "notes.txt", "data.csv" };

    internal const string TextFieldName = "Name";
    internal const string TextFieldValue = "Ada Lovelace";
    internal const string CheckBoxName = "Agree";

    internal static string Write(string path)
    {
        var objects = new SortedDictionary<int, string>();

        string Stream(string dict, string data) =>
            $"<< {dict} /Length {Encoding.Latin1.GetByteCount(data)} >>\nstream\n{data}\nendstream";

        objects[1] = "<< /Type /Catalog /Pages 2 0 R /Outlines 3 0 R /PageMode /UseOutlines"
            + " /PageLabels << /Nums [ 0 << /S /r >> 2 << /S /D >> 5 << /S /A /P (App-) >> ] >>"
            + " /Names << /EmbeddedFiles << /Names [ (notes.txt) 20 0 R (data.csv) 22 0 R ] >> >>"
            + " /AcroForm << /Fields [ 30 0 R 31 0 R ] /DR << /Font << /Helv 5 0 R >> >> /DA (/Helv 0 Tf 0 g) >> >>";
        objects[2] = "<< /Type /Pages /Kids [ 10 0 R 11 0 R 12 0 R 13 0 R 14 0 R 15 0 R ] /Count 6 >>";
        objects[5] = "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>";

        for (var i = 0; i < PageCount; i++)
        {
            var pageNumber = i + 1;
            var (w, h) = PageSizes[i];
            var extra = pageNumber == RotatedPage ? " /Rotate 90" : string.Empty;
            var annots = pageNumber == 3 ? " /Annots [ 30 0 R 31 0 R ]" : string.Empty;
            objects[10 + i] = string.Create(CultureInfo.InvariantCulture,
                $"<< /Type /Page /Parent 2 0 R /MediaBox [ 0 0 {w} {h} ]{extra}{annots}"
                + $" /Resources << /Font << /F1 5 0 R >> >> /Contents {40 + i} 0 R >>");

            var content = new StringBuilder();
            content.Append(CultureInfo.InvariantCulture, $"BT /F1 14 Tf 40 {h - 60} Td (Page {pageNumber} body text) Tj ET\n");
            var needles = SearchWordCounts.TryGetValue(pageNumber, out var n) ? n : 0;
            for (var k = 0; k < needles; k++)
                content.Append(CultureInfo.InvariantCulture, $"BT /F1 12 Tf 40 {h - 100 - (k * 30)} Td (a {SearchWord} in the hay) Tj ET\n");
            objects[40 + i] = Stream(string.Empty, content.ToString().TrimEnd('\n'));
        }

        // Outline: Front matter, Chapter 1 (open, with Section 1.1), Appendix.
        objects[3] = "<< /Type /Outlines /First 50 0 R /Last 52 0 R /Count 4 >>";
        objects[50] = "<< /Title (Front matter) /Parent 3 0 R /Next 51 0 R /Dest [ 10 0 R /Fit ] >>";
        objects[51] = "<< /Title (Chapter 1) /Parent 3 0 R /Prev 50 0 R /Next 52 0 R /First 53 0 R /Last 53 0 R /Count 1 /Dest [ 12 0 R /XYZ null null null ] >>";
        objects[53] = "<< /Title (Section 1.1) /Parent 51 0 R /Dest [ 13 0 R /Fit ] >>";
        objects[52] = "<< /Title (Appendix) /Parent 3 0 R /Prev 51 0 R /Dest [ 15 0 R /Fit ] >>";

        objects[20] = "<< /Type /Filespec /F (notes.txt) /UF (notes.txt) /EF << /F 21 0 R >> >>";
        objects[21] = Stream("/Type /EmbeddedFile /Params << /Size 18 >>", "first attachment!!");
        objects[22] = "<< /Type /Filespec /F (data.csv) /UF (data.csv) /EF << /F 23 0 R >> >>";
        objects[23] = Stream("/Type /EmbeddedFile /Params << /Size 7 >>", "a,b\n1,2");

        objects[30] = "<< /Type /Annot /Subtype /Widget /FT /Tx /T (Name) /V (Ada Lovelace) /F 4"
            + " /Rect [ 100 600 340 624 ] /P 12 0 R /DA (/Helv 12 Tf 0 g) /AP << /N 32 0 R >> >>";
        objects[31] = "<< /Type /Annot /Subtype /Widget /FT /Btn /T (Agree) /V /Yes /AS /Yes /F 4"
            + " /Rect [ 100 560 116 576 ] /P 12 0 R /AP << /N << /Yes 33 0 R /Off 34 0 R >> >> >>";
        objects[32] = Stream("/Type /XObject /Subtype /Form /BBox [ 0 0 240 24 ] /Resources << /Font << /Helv 5 0 R >> >>",
            "/Tx BMC BT /Helv 12 Tf 0 g 2 7 Td (Ada Lovelace) Tj ET EMC");
        objects[33] = Stream("/Type /XObject /Subtype /Form /BBox [ 0 0 16 16 ]", "0 g 3 3 10 10 re f");
        objects[34] = Stream("/Type /XObject /Subtype /Form /BBox [ 0 0 16 16 ]", "0 G 0.5 0.5 15 15 re S");

        var output = new MemoryStream();
        void Emit(string s)
        {
            var bytes = Encoding.Latin1.GetBytes(s);
            output.Write(bytes, 0, bytes.Length);
        }

        Emit("%PDF-1.7\n%\u00e2\u00e3\u00cf\u00d3\n");
        var offsets = new SortedDictionary<int, long>();
        foreach (var (number, body) in objects)
        {
            offsets[number] = output.Position;
            Emit($"{number} 0 obj\n{body}\nendobj\n");
        }

        var size = 0;
        foreach (var number in objects.Keys)
            size = number + 1;
        var xref = output.Position;
        var table = new StringBuilder();
        table.Append(CultureInfo.InvariantCulture, $"xref\n0 {size}\n0000000000 65535 f \n");
        for (var number = 1; number < size; number++)
        {
            table.Append(offsets.TryGetValue(number, out var offset)
                ? string.Create(CultureInfo.InvariantCulture, $"{offset:D10} 00000 n \n")
                : "0000000000 65535 f \n");
        }

        Emit(table.ToString());
        Emit(string.Create(CultureInfo.InvariantCulture, $"trailer\n<< /Size {size} /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF\n"));
        File.WriteAllBytes(path, output.ToArray());
        return path;
    }
}
