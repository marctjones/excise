using System.Collections.Generic;
using System.Linq;
using System.Text;
using AwesomeAssertions;
using Excise.Core.Document;
using Excise.Core.Primitives;
using Excise.Core.Redaction;
using Excise.Core.Tests.Content;
using Xunit;

namespace Excise.Core.Tests.Text.Segmentation;

/// <summary>
/// #2167: a Type3 font keeps a drawing of each character in /CharProcs. When a
/// redaction takes the last use of a character, its procedure, name and width go
/// too; what other text still draws stays.
/// </summary>
public sealed class Type3GlyphProcedureScrubTests
{
    [Fact]
    public void ARemovedCharacter_LosesItsProcedureNameAndWidth()
    {
        var (report, procs, differences, widths, saved) = Redact("0 0 502 700 re f");

        report.Carriers.Should().NotContain(c => c.Carrier.StartsWith("font "));
        procs.Should().BeEquivalentTo("a", "d");
        differences.Should().BeEquivalentTo("a", "d");
        widths.Should().Equal(500, 0, 0, 500);
        // b's square is 501 wide and c's 502: the procedures themselves left the file.
        saved.Should().Contain("0 0 499 700 re").And.NotContain("0 0 501 700 re").And.NotContain("0 0 502 700 re");
    }

    [Fact]
    public void APictureOnlyTheRemovedCharacterDrew_GoesWithIt()
    {
        var (report, procs, _, _, saved) = Redact("/Im0 Do", "/XObject<</Im0 10 0 R/Im1 11 0 R>>", dProcedure: "/Im1 Do");

        report.Carriers.Should().NotContain(c => c.Carrier.StartsWith("font "));
        procs.Should().BeEquivalentTo("a", "d");
        saved.Should().NotContain("picture zero").And.Contain("picture one");
    }

    [Fact]
    public void APictureAnotherCharacterDraws_Stays()
    {
        var (report, procs, _, _, saved) = Redact("/Im0 Do", "/XObject<</Im0 10 0 R/Im1 11 0 R>>", dProcedure: "/Im0 Do");

        report.Carriers.Should().NotContain(c => c.Carrier.StartsWith("font "));
        procs.Should().BeEquivalentTo("a", "d");
        saved.Should().Contain("picture zero");
    }

    [Fact]
    public void APictureListedOutsideTheFont_IsReported_AndTheFontIsLeftWhole()
    {
        var (report, procs, _, _, _) = Redact("/Im0 Do", resources: null);

        report.Carriers.Should().ContainSingle(c => c.Carrier.StartsWith("font ") && !c.Scrubbed)
            .Which.RefusedReason.Should().Contain("outside the font");
        report.IsCleanSuccess.Should().BeFalse();
        procs.Should().BeEquivalentTo("a", "b", "c", "d");
    }

    [Fact]
    public void TextInAnotherFontThatOnlyTheRemovedCharacterDrew_LeavesThatFontToo()
    {
        // The other font is a Type 3 one as well, so that the glyphs it loses can be seen.
        const string other = "/Font<</G 12 0 R>>";
        var (report, procs, _, _, saved) = Redact("BT /G 1 Tf (x) Tj ET", other, dProcedure: "BT /G 1 Tf (y) Tj ET");

        report.Carriers.Should().NotContain(c => c.Carrier.StartsWith("font "));
        procs.Should().BeEquivalentTo("a", "d");
        saved.Should().NotContain("0 0 601 700 re").And.Contain("0 0 602 700 re", "d still draws the other letter");
    }

    /// <summary>One page drawing "ad bcb" in a four-glyph Type3 font; "bcb" is redacted.</summary>
    private static (RedactionReport, List<string>, List<string>, List<int>, string) Redact(string cProcedure, string? resources = "", string dProcedure = "0 0 503 700 re f")
    {
        using var doc = PdfDocument.Open(ContentStreamFixture.Build(
            "BT /F1 20 Tf 20 100 Td (ad) Tj 100 0 Td (bcb) Tj ET",
            fontObject: "5 0 obj\n<</Type/Font/Subtype/Type3/FontBBox[0 0 500 700]/FontMatrix[.001 0 0 .001 0 0]"
                + "/FirstChar 97/LastChar 100/Widths[500 500 500 500]/Encoding<</Differences[97/a/b/c/d]>>" + (resources == null ? "" : $"/Resources<<{resources}>>")
                + "/CharProcs<</a 6 0 R/b 7 0 R/c 8 0 R/d 9 0 R>>>>\nendobj\n",
            extraObjects: Procedure(6, "0 0 499 700 re f") + Procedure(7, "0 0 501 700 re f")
                + Procedure(8, cProcedure) + Procedure(9, dProcedure)
                + Picture(10, "picture zero") + Picture(11, "picture one")
                + "12 0 obj\n<</Type/Font/Subtype/Type3/FontBBox[0 0 500 700]/FontMatrix[.001 0 0 .001 0 0]/FirstChar 120/LastChar 121/Widths[500 500]"
                + "/Encoding<</Differences[120/x/y]>>/Resources<<>>/CharProcs<</x 13 0 R/y 14 0 R>>>>\nendobj\n"
                + Procedure(13, "0 0 601 700 re f") + Procedure(14, "0 0 602 700 re f")));
        var report = doc.RedactText("bcb", RedactionOptions.Default with { DrawBox = false });
        report.VerifiedRemovals.Should().Be(1, "anti-vacuity: the term is found and removed");
        var bytes = doc.SaveToBytes();

        using var after = PdfDocument.Open(bytes);
        var fonts = (PdfDictionary)after.Resolve(after.GetPage(1).Resources!.GetOptional("Font")!);
        var font = (PdfDictionary)after.Resolve(fonts.GetOptional("F1")!);
        var encoding = (PdfDictionary)after.Resolve(font.GetOptional("Encoding")!);
        return (report,
            ((PdfDictionary)after.Resolve(font.GetOptional("CharProcs")!)).Keys.Select(k => k.Value).ToList(),
            ((PdfArray)after.Resolve(encoding.GetOptional("Differences")!)).OfType<PdfName>().Select(n => n.Value).ToList(),
            ((PdfArray)after.Resolve(font.GetOptional("Widths")!)).Select(w => w.TryGetNumber(out var n) ? (int)n : -1).ToList(),
            string.Join("\n", Enumerable.Range(1, 40).Select(n => after.GetObject(n)).OfType<PdfStream>()
                .Select(s => Encoding.Latin1.GetString(s.DecodedData))));
    }

    private static string Procedure(int number, string drawing)
    {
        var content = "500 0 0 0 500 700 d1 " + drawing;
        return $"{number} 0 obj\n<</Length {content.Length}>>\nstream\n{content}\nendstream\nendobj\n";
    }

    private static string Picture(int number, string data) =>
        $"{number} 0 obj\n<</Type/XObject/Subtype/Image/Width {data.Length}/Height 1/BitsPerComponent 8/ColorSpace/DeviceGray/Length {data.Length}>>\nstream\n{data}\nendstream\nendobj\n";
}
