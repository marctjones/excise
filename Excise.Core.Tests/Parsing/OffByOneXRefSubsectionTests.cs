using System.Text;
using AwesomeAssertions;
using Excise.Core.Document;
using Xunit;

namespace Excise.Core.Tests.Parsing;

/// <summary>
/// #2233: a classic xref section numbered from 1 whose first entry is the free-list head
/// (offset 0, generation 65535). The head is object 0; read literally, object 1 is free and
/// every later entry points at its neighbour's offset. mutool, pdfium and pdf.js renumber it.
/// The fixture is authored here, so it does not depend on the gitignored producer-sample corpus
/// (the real files are safedocs 0042374 and 0029902: a full-page scan drawn as object 1).
/// </summary>
public class OffByOneXRefSubsectionTests
{
    [Fact]
    public void SectionStartingAtOneWithFreeHead_IsRenumberedFromZero()
    {
        var bodies = new[]
        {
            "1 0 obj\r<< /Type /Catalog /Pages 2 0 R >>\rendobj\r",
            "2 0 obj\r<< /Type /Pages /Kids [3 0 R] /Count 1 >>\rendobj\r",
            "3 0 obj\r<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 100] >>\rendobj\r",
        };

        var sb = new StringBuilder("%PDF-1.3\r");
        var offsets = new List<int>();
        foreach (var body in bodies)
        {
            offsets.Add(sb.Length);
            sb.Append(body);
        }

        var xrefOffset = sb.Length;
        // Wrong: "1 4" (should be "0 4"). The offsets themselves are correct for objects 1..3.
        sb.Append("xref\r1 4\r0000000000 65535 f \r");
        foreach (var o in offsets)
            sb.Append($"{o:D10} 00000 n \r");
        sb.Append("trailer\r<< /Size 4 /Root 1 0 R >>\rstartxref\r").Append(xrefOffset).Append("\r%%EOF\r");

        using var doc = PdfDocument.Open(Encoding.Latin1.GetBytes(sb.ToString()));

        doc.PageCount.Should().Be(1, "object 1 is the catalog; it must not be read as free");
        doc.GetPage(1).Width.Should().Be(200);
    }
}
