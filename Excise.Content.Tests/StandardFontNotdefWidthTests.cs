using System.Linq;
using AwesomeAssertions;
using Excise.Content.Text;
using Excise.Core.Document;
using Excise.TestSupport.Content;
using Xunit;

namespace Excise.Content.Tests;

/// <summary>
/// #2208: in a non-embedded standard-14 font with no /Widths, a code that
/// names no glyph (code 0 here) is .notdef. The AFMs give .notdef no width;
/// mutool and Ghostscript advance it by their face's .notdef, the space width
/// (measured on pdfium bug_425244539.pdf, Times-Roman 12pt: "hello" at
/// 20 + 22 x 3 = 86pt; pdfjs issue18059.pdf, Helvetica 10pt: "D" at 52.78).
/// The walker gave 556 or 600, shifting every later selection and redaction
/// box on the line.
/// </summary>
public class StandardFontNotdefWidthTests
{
    [Theory]
    [InlineData("Helvetica", 278)]
    [InlineData("Helvetica-Bold", 278)]
    [InlineData("Times-Roman", 250)]
    [InlineData("Times-Bold", 250)]
    [InlineData("Courier", 600)]
    public void UnencodedCode_AdvancesByTheFacesNotdef(string baseFont, double notdefWidth)
    {
        var font = $"5 0 obj\n<< /Type /Font /Subtype /Type1 /BaseFont /{baseFont} >>\nendobj\n";
        var content = "BT /F1 10 Tf 1 0 0 1 72 700 Tm <0000> Tj (H) Tj ET";
        var page = PdfDocument.Open(ContentStreamFixture.Build(content, fontObject: font)).GetPage(1);

        var h = ContentStreamFixture.ExtractLetters(page).Single(l => l.Value == "H");

        h.StartX.Should().BeApproximately(72 + 2 * notdefWidth / 1000 * 10, 0.01,
            "two .notdef codes advance by the face's .notdef width, as mutool and Ghostscript do");
    }
}
