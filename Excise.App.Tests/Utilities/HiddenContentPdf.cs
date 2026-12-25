using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace Excise.App.Tests.Utilities;

/// <summary>A three-page PDF with something in every group of the Hidden Content pane (#2687).</summary>
internal static class HiddenContentPdf
{
    public static byte[] Build()
    {
        const string resources = "/Resources << /Font << /F1 4 0 R /F2 24 0 R >> /Properties << /Draft 5 0 R /Paper 6 0 R >> >>";
        const string page = "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] " + resources;
        return Write(
        [
            "<< /Type /Catalog /Pages 2 0 R /OpenAction << /S /JavaScript /JS (app.alert\\(1\\)) >>"
                + " /AcroForm << /Fields [13 0 R 14 0 R 15 0 R 16 0 R] /DR << /Font << /Helv 4 0 R >> >> /DA (/Helv 11 Tf 0 g) >>"
                + " /OCProperties << /OCGs [5 0 R 6 0 R] /D << /OFF [5 0 R 6 0 R]"
                + " /AS [<< /Event /Print /Category [/Print] /OCGs [6 0 R] >>] >> >>"
                + " /Names << /EmbeddedFiles << /Names [(rates.xlsx) 20 0 R] >> >> >>",
            "<< /Type /Pages /Kids [7 0 R 8 0 R 9 0 R] /Count 3 >>",
            "<< /Author (Ann Example) /Title (Services Agreement) >>",
            "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>",
            "<< /Type /OCG /Name (Draft notes) >>",
            "<< /Type /OCG /Name (Paper stamp) /Usage << /Print << /PrintState /ON >> >> >>",
            page + " /Contents 10 0 R /Annots [13 0 R 14 0 R 15 0 R 16 0 R 17 0 R 18 0 R] >>",
            page + " /Contents 11 0 R >>",
            page + " /CropBox [0 0 612 700] /Contents 12 0 R >>",
            Stream("BT /F2 20 Tf 72 720 Td (Services Agreement) Tj ET\n"
                + "BT /F1 12 Tf 16 TL 72 684 Td (This agreement is between Northwind Trading and the client named below.) Tj"
                + " T* (It takes effect on the date of the last signature.) Tj ET\n"
                + "BT /F1 12 Tf 72 630 Td (Client:) Tj ET BT /F1 12 Tf 130 630 Td (Jane Doe, 14 Elm Street) Tj ET\n"
                + "0 g 126 625 160 18 re f\n"
                + "BT /F1 12 Tf 72 600 Td (Fee:) Tj ET BT /F1 12 Tf 130 600 Td (as agreed in Schedule B) Tj ET\n"
                + "1 g BT /F1 12 Tf 72 560 Td (Discount up to 30 percent) Tj ET 0 g\n"
                + "BT 3 Tr /F1 12 Tf 72 520 Td (internal reference 7731) Tj 0 Tr ET\n"
                + "BT /F1 12 Tf 72 480 Td (Reference number:) Tj ET 0.6 G 180 474 160 20 re S"),
            Stream("BT /F2 14 Tf 72 720 Td (Schedule B: Fees) Tj ET BT /F1 12 Tf 72 690 Td (Monthly fee, payable in advance.) Tj ET\n"
                + "/OC /Draft BDC BT /F1 12 Tf 72 650 Td (Legal has not approved this yet) Tj ET EMC\n"
                + "/OC /Paper BDC BT /F1 12 Tf 72 620 Td (Printed copy) Tj ET EMC"),
            Stream("BT /F2 14 Tf 72 660 Td (Signatures) Tj ET BT /F1 12 Tf 72 630 Td (Signed for both parties.) Tj ET\n"
                + "BT /F1 12 Tf 72 740 Td (Margin note: ask about the penalty) Tj ET"),
            Field("Reference", "NW-2041", "[182 476 338 492]", 4),
            Field("margin", "42 percent", "[72 440 200 456]", 2),
            Field("payroll", "880112", "[72 410 200 426]", 36),
            Field("Pin", "4711", "[72 380 200 396]", 2, "/Ff 8192"),
            "<< /Type /Annot /Subtype /Text /Rect [400 620 420 640] /T (Bob) /Contents (Can we raise this?) /F 2 >>",
            "<< /Type /Annot /Subtype /Square /Rect [400 560 440 580] /Contents (Old mark) /F 32 >>",
            "<< /Producer (none) >>",
            "<< /Type /Filespec /F (rates.xlsx) /UF (rates.xlsx) /EF << /F 21 0 R >> >>",
            Stream("abc", "/Type /EmbeddedFile"),
            "null", "null",
            "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica-Bold /Encoding /WinAnsiEncoding >>",
        ]);
    }

    /// <summary>This many pages of plain text, with nothing hidden.</summary>
    public static byte[] Plain(int pages = 1) => Write(
    [
        "<< /Type /Catalog /Pages 2 0 R >>",
        $"<< /Type /Pages /Kids [{string.Join(' ', Enumerable.Repeat(0, pages).Select((_, i) => $"{6 + i} 0 R"))}] /Count {pages} >>",
        "null",
        "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>",
        Stream("BT /F1 12 Tf 72 700 Td (Nothing to see here) Tj ET"),
        .. Enumerable.Repeat("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Resources << /Font << /F1 4 0 R >> >> /Contents 5 0 R >>", pages),
    ]);

    private static string Field(string name, string value, string rect, int flags, string more = "") =>
        $"<< /Type /Annot /Subtype /Widget /FT /Tx /T ({name}) /V ({value}) /Rect {rect} /F {flags} {more} >>";

    private static string Stream(string data, string dictionary = "") =>
        $"<< {dictionary} /Length {data.Length} >>\nstream\n{data}\nendstream";

    /// <summary>Object 1 is the catalog and object 3 the document information.</summary>
    private static byte[] Write(IReadOnlyList<string> objects)
    {
        var pdf = new StringBuilder("%PDF-1.7\n");
        var offsets = new List<int>();
        for (var i = 0; i < objects.Count; i++)
        {
            offsets.Add(pdf.Length);
            pdf.Append($"{i + 1} 0 obj\n{objects[i]}\nendobj\n");
        }
        var start = pdf.Length;
        pdf.Append($"xref\n0 {objects.Count + 1}\n0000000000 65535 f \n");
        foreach (var offset in offsets)
            pdf.Append($"{offset:0000000000} 00000 n \n");
        pdf.Append($"trailer\n<< /Size {objects.Count + 1} /Root 1 0 R{(objects[2] == "null" ? "" : " /Info 3 0 R")} >>\nstartxref\n{start}\n%%EOF\n");
        return Encoding.Latin1.GetBytes(pdf.ToString());
    }
}
