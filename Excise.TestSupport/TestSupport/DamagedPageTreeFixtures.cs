using System.Text;

namespace Excise.TestSupport;

/// <summary>
/// #2185: a one-page text document whose only cross-reference section is an
/// xref stream (object 6), so a damaged Catalog /Pages or /Kids entry can name
/// that stream. Object 7 is a second /Type /Page dictionary whose xref entry is
/// FREE: a recovery that read raw bytes instead of the live objects would bring
/// it back.
/// </summary>
public static class DamagedPageTreeFixtures
{
    public const string PageText = "RECOVERED SECRET PAGE";
    public const string Secret = "SECRET";
    public const string FreedPageText = "GHOST";

    /// <param name="pagesTarget">The Catalog's /Pages: <c>2 0 R</c> is intact, <c>6 0 R</c> the xref stream.</param>
    /// <param name="kidsTarget">The /Pages node's only kid: <c>3 0 R</c> is the page, <c>6 0 R</c> the xref stream.</param>
    /// <param name="content">Page content; the default shows <see cref="PageText"/>.</param>
    public static byte[] Build(string pagesTarget = "2 0 R", string kidsTarget = "3 0 R", byte[]? content = null)
    {
        content ??= Encoding.ASCII.GetBytes($"BT /F1 18 Tf 20 100 Td ({PageText}) Tj ET");
        var ghost = Encoding.ASCII.GetBytes($"BT /F1 18 Tf 20 60 Td ({FreedPageText}) Tj ET");

        var ms = new MemoryStream();
        void W(string s) => ms.Write(Encoding.Latin1.GetBytes(s));
        var offsets = new long[9];

        W("%PDF-1.5\n");
        offsets[1] = ms.Position; W($"1 0 obj\n<< /Type /Catalog /Pages {pagesTarget} >>\nendobj\n");
        offsets[2] = ms.Position; W($"2 0 obj\n<< /Type /Pages /MediaBox [0 0 300 200] /Count 1 /Kids [{kidsTarget}] >>\nendobj\n");
        offsets[3] = ms.Position; W("3 0 obj\n<< /Type /Page /Parent 2 0 R /Contents 4 0 R /Resources << /Font << /F1 5 0 R >> >> >>\nendobj\n");
        offsets[4] = ms.Position; W($"4 0 obj\n<< /Length {content.Length} >>\nstream\n"); ms.Write(content); W("\nendstream\nendobj\n");
        offsets[5] = ms.Position; W("5 0 obj\n<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>\nendobj\n");
        offsets[7] = ms.Position; W("7 0 obj\n<< /Type /Page /Parent 2 0 R /Contents 8 0 R /Resources << /Font << /F1 5 0 R >> >> >>\nendobj\n");
        offsets[8] = ms.Position; W($"8 0 obj\n<< /Length {ghost.Length} >>\nstream\n"); ms.Write(ghost); W("\nendstream\nendobj\n");
        offsets[6] = ms.Position;

        // /W [1 4 2]: type, offset, generation. 0, 7 and 8 are free.
        var rows = new StringBuilder();
        for (int i = 0; i <= 8; i++)
        {
            rows.Append(i is 0 or 7 or 8
                ? $"00 00000000 {(i == 0 ? "FFFF" : "0001")}\n"
                : $"01 {offsets[i]:X8} 0000\n");
        }
        var hex = rows.ToString();
        W($"6 0 obj\n<< /Type /XRef /Size 9 /W [1 4 2] /Root 1 0 R /Filter /ASCIIHexDecode /Length {hex.Length} >>\nstream\n");
        W(hex);
        W($"endstream\nendobj\nstartxref\n{offsets[6]}\n%%EOF\n");
        return ms.ToArray();
    }
}
