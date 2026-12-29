using System.Collections.Generic;
using Excise.TestSupport;

namespace Excise.App.Tests.Utilities;

/// <summary>A two-page PDF for the Redactions pane (#2962): boxes that hide text and a box that hides none.</summary>
internal static class RedactionAuditPdf
{
    public static byte[] Build() => RawPdf.FromObjects(
    [
        "<< /Type /Catalog /Pages 2 0 R >>",
        "<< /Type /Pages /Kids [5 0 R 6 0 R] /Count 2 >>",
        "<< /Author (Ann Example) /Title (Settlement) >>",
        "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>",
        Page + " /Contents 7 0 R >>",
        Page + " /Contents 8 0 R /Annots [9 0 R 10 0 R] >>",
        RawPdf.Stream("BT /F1 20 Tf 72 720 Td (Settlement) Tj ET\n"
            + "BT /F1 12 Tf 72 680 Td (The claimant is) Tj ET BT /F1 12 Tf 156 680 Td (Jane Doe) Tj ET BT /F1 12 Tf 212 680 Td (of Springfield.) Tj ET\n"
            + "0 g 154 676 54 15 re f\n"
            + "BT /F1 12 Tf 72 650 Td (The amount is) Tj ET BT /F1 12 Tf 212 650 Td (dollars, paid in one sum.) Tj ET\n"
            + "0 g 150 646 58 15 re f\n"
            + "BT 3 Tr /F1 12 Tf 72 600 Td (draft for counsel) Tj 0 Tr ET"),
        RawPdf.Stream("BT /F1 12 Tf 72 720 Td (Paid to account) Tj ET BT /F1 12 Tf 164 720 Td (4417 2208) Tj ET"),
        "<< /Type /Annot /Subtype /Redact /Rect [162 716 222 732] /IC [0 0 0] >>",
        "<< /Type /Annot /Subtype /Text /Rect [400 700 420 720] /F 2 /Contents (Ask for more) >>",
    ], "/Info 3 0 R");

    private const string Page = "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Resources << /Font << /F1 4 0 R >> >>";
}
