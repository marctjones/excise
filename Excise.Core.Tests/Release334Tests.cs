using System.Diagnostics;
using System.Text;
using AwesomeAssertions;
using Excise.Core.Document;
using Excise.Redaction;
using Excise.TestSupport;
using Excise.TestSupport.Content;
using Excise.TestSupport.Redaction.Recovery;
using Xunit;

namespace Excise.Core.Tests;

/// <summary>Release 3.34.0: a removed layer's name, and Hebrew lines drawn in pieces.</summary>
public class Release334Tests
{
    [Fact]
    public void ARemovedHiddenLayer_DoesNotLeaveItsName_WhenOrderNestsIt()
    {
        var form = Encoding.ASCII.GetBytes("BT /F1 12 Tf 72 500 Td (HIDDENFORM) Tj ET");
        var pdf = RecoveryFixtureBuilder.Build(
            "BT /F1 12 Tf 72 700 Td (VISIBLE) Tj ET\n/OC /MC0 BDC q /Fx0 Do Q EMC\n",
            extraObjects:
            [
                new("<< /Type /OCG /Name (Draft for Smith) >>"),
                new($"<< /Type /XObject /Subtype /Form /BBox [0 0 612 792] /Resources << /Font << /F1 5 0 R >> >> /Length {form.Length} >>",
                    form),
            ],
            catalogExtra: "/OCProperties << /OCGs [7 0 R] /D << /OFF [7 0 R] /Order [[7 0 R]] >> >>",
            resourcesExtra: "/Properties << /MC0 7 0 R >> /XObject << /Fx0 8 0 R >>");

        SavedPdfLeakScanner.FindTerm(pdf, "Draft for Smith").Should().NotBeEmpty("the fixture carries the name");

        using var doc = PdfDocument.Open(pdf);
        doc.RedactText("VISIBLE", RedactionOptions.Default);
        var saved = doc.SaveToBytes();
        SavedPdfLeakScanner.FindTerm(saved, "Draft for Smith").Should().BeEmpty();
        SavedPdfLeakScanner.FindTerm(saved, "HIDDENFORM").Should().BeEmpty();
        MutoolText(saved).Should().NotContain("Draft for Smith");
    }

    // A = alef, B = bet, C = gimel. Visual left to right of אבג is גבא.
    private static byte[] HebrewPage(string content)
    {
        const string map = "/CIDInit /ProcSet findresource begin 12 dict begin begincmap /CMapName /T def /CMapType 2 def "
            + "1 begincodespacerange <00> <FF> endcodespacerange 3 beginbfchar "
            + "<41> <05D0> <42> <05D1> <43> <05D2> endbfchar endcmap end end";
        return ContentStreamFixture.Build(
            $"BT /F1 20 Tf {content} ET",
            fontObject: "5 0 obj\n<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /ToUnicode 6 0 R >>\nendobj\n",
            extraObjects: $"6 0 obj\n<< /Length {map.Length} >>\nstream\n{map}\nendstream\nendobj\n");
    }

    [Fact]
    public void AHebrewWordDrawnInPiecesFromTheRight_IsFoundAndRemoved()
    {
        // Pieces drawn from the right: alef, then gimel and bet. Each piece is left to right.
        var pdf = HebrewPage("1 0 0 1 220 700 Tm (A) Tj 1 0 0 1 192 700 Tm (CB) Tj");
        using var doc = PdfDocument.Open(pdf);
        doc.GetPage(1).Text.Should().Contain("אבג");
        var report = doc.RedactText("אבג", RedactionOptions.Default);
        report.VerifiedRemovals.Should().Be(1);
        var saved = doc.SaveToBytes();
        MutoolText(saved).Should().NotContain("אבג");
        MutoolText(saved).Should().NotContain("א");
    }

    [Fact]
    public void AnArabicPhraseWhoseLastWordWasDrawnLate_IsRemovedAcrossTheLineBreak()
    {
        // First line ends at the left with the late word; the next line starts at the right.
        // Mapping: A-E as in the wrap tests, here Arabic letters via the same codes.
        const string map = "/CIDInit /ProcSet findresource begin 12 dict begin begincmap /CMapName /T def /CMapType 2 def "
            + "1 begincodespacerange <00> <FF> endcodespacerange 6 beginbfchar <20> <0020> "
            + "<41> <0627> <42> <0628> <43> <062C> <44> <062F> <45> <0647> <58> <0648> endbfchar endcmap end end";
        // Line 1 visual: ه then the rest, and و drawn after at the left end of the line.
        // Keep the wrap fixture's geometry: two lines, phrase over the break.
        var content =
            "1 0 0 1 214 700 Tm (BBB AAA) Tj 1 0 0 1 180 700 Tm (X) Tj " +
            "1 0 0 1 208 676 Tm (DDD CCC) Tj";
        var pdf = ContentStreamFixture.Build(
            $"BT /F1 20 Tf {content} ET",
            fontObject: "5 0 obj\n<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /ToUnicode 6 0 R >>\nendobj\n",
            extraObjects: $"6 0 obj\n<< /Length {map.Length} >>\nstream\n{map}\nendstream\nendobj\n");

        using var doc = PdfDocument.Open(pdf);
        var text = doc.GetPage(1).Text;
        text.Should().Contain("و");
        // The late letter stands at the left end of the first line, so the wrap phrase includes it.
        var report = doc.RedactText("و ججج", RedactionOptions.Default);
        report.Survived.Should().Be(0);
        MutoolText(doc.SaveToBytes()).Should().NotContain("و");
    }

    private static string MutoolText(byte[] pdf)
    {
        OracleTools.Require(MutoolTextOracle.IsAvailable, "mutool is not on PATH");
        var path = Path.Combine(Path.GetTempPath(), "excise-334-" + Guid.NewGuid().ToString("N") + ".pdf");
        File.WriteAllBytes(path, pdf);
        try
        {
            var start = new ProcessStartInfo("mutool", $"draw -F txt -o - \"{path}\"")
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            using var process = Process.Start(start)!;
            var output = process.StandardOutput.ReadToEnd();
            process.WaitForExit(15000).Should().BeTrue();
            process.ExitCode.Should().Be(0, process.StandardError.ReadToEnd());
            return output;
        }
        finally
        {
            File.Delete(path);
        }
    }
}
