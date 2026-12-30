using System.Linq;
using System.Text;
using AwesomeAssertions;
using Excise.Core.Document;
using Excise.Core.Primitives;
using Excise.Core.Redaction;
using Excise.Core.Tests.Content;
using Excise.TestSupport;
using Xunit;

namespace Excise.Core.Tests.Text.Segmentation;

/// <summary>
/// Redaction of damaged files: the term is removed, or the report says where it may
/// still be (#2572, #2573, #2574, #2575). Never clean over a word another tool can read.
/// </summary>
public class DamagedFileRedactionTests
{
    private const string Term = "KESTREL";
    private const string Shown = "BT /F1 12 Tf 72 700 Td (The KESTREL flies) Tj ET";
    private static readonly RedactionOptions NoBox = RedactionOptions.Default with { DrawBox = false };

    private static string Stream(int number, string body, string entries = "", string end = "endstream") =>
        $"{number} 0 obj\n<< /Length {body.Length} {entries}>>\nstream\n{body}\n{end}\nendobj\n";

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AStreamWithADamagedEnd_StopsAtItsOwnObject(bool lengthIsRight)
    {
        var picture = Stream(6, "0123456789abcdef", end: "endstrQam");
        if (!lengthIsRight) picture = picture.Replace("/Length 16", "/Length 9999");
        var pdf = ContentStreamFixture.Build(Shown, extraPageEntries: "/Extra [6 0 R 7 0 R]",
            extraObjects: picture + "7 0 obj\n<< /Note (KESTREL) >>\nendobj\n" + Stream(8, "tail"));

        using var document = PdfDocument.Open(pdf);

        var bytes = document.GetObject(6).Should().BeOfType<PdfStream>().Subject.EncodedData;
        Encoding.Latin1.GetString(bytes).Should().StartWith("0123456789abcdef").And.NotContain(Term);
        if (lengthIsRight) bytes.Length.Should().Be(16);
    }

    [Fact]
    public void ObjectsInsideAStream_ThatHoldTheTerm_AreReported()
    {
        var swallowed = "0123\nendstrQam\nendobj\n8 0 obj\n<< /Note (KESTREL) >>\nendobj\n9 0 obj\n<< /Length 4 >>\nstream\ntail";
        var pdf = ContentStreamFixture.Build(Shown, extraPageEntries: "/Extra 6 0 R", extraObjects: Stream(6, swallowed));

        Refusals(pdf).Should().ContainSingle(r => r.Contains("damaged stream 6 0 R") && r.Contains("hold the term"));
    }

    [Fact]
    public void AContentStreamNoPageUses_ThatHoldsTheTerm_IsReported()
    {
        var pdf = ContentStreamFixture.Build(Shown, extraPageEntries: "/Contqnts 6 0 R",
            extraObjects: Stream(6, "BT /F1 12 Tf 72 700 Td [(KES) -20 (TREL)] TJ ET"));
        var other = ContentStreamFixture.Build(Shown, extraPageEntries: "/Contqnts 6 0 R",
            extraObjects: Stream(6, "BT /F1 12 Tf 72 700 Td (Something else) Tj ET"));

        Refusals(pdf).Should().ContainSingle(r => r.Contains("content stream 6 0 R that no page uses"));
        Refusals(other).Should().BeEmpty();
    }

    // K E S T R L and a space, as codes a to g; the text is "KESTREL KESTREL".
    private static readonly string[] Entries =
        ["<61> <004B>", "<62> <0045>", "<63> <0053>", "<64> <0054>", "<65> <0052>", "<66> <004C>", "<67> <0020>"];

    private static byte[] MappedFont(params string[] entries) => ContentStreamFixture.Build(
        "BT /F1 12 Tf 72 700 Td (abcdebfgabcdebf) Tj ET",
        fontObject: "5 0 obj\n<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /ToUnicode 6 0 R >>\nendobj\n",
        extraObjects: Stream(6, "/CIDInit /ProcSet findresource begin 12 dict begin begincmap\n"
            + "1 begincodespacerange <00> <FF> endcodespacerange\n"
            + $"{entries.Length} beginbfchar\n{string.Join("\n", entries)}\nendbfchar\nendcmap end end"));

    [Fact]
    public void ADamagedToUnicodeEntry_DoesNotHideTheEntriesAfterIt_AndIsReported()
    {
        using (var document = PdfDocument.Open(MappedFont(["21> <0021>", .. Entries])))
            document.GetPage(1).Text.Should().Be("KESTREL KESTREL");

        var pdf = MappedFont(["21> <0021>", .. Entries]);
        Refusals(pdf).Should().Contain(r => r.Contains("/ToUnicode map is damaged"));
        using (var document = PdfDocument.Open(pdf))
        {
            document.RedactText(Term, NoBox).VerifiedRemovals.Should().Be(2);
            if (MutoolTextOracle.IsAvailable)
                MutoolTextOracle.ExtractAllPages(document.SaveToBytes()).Should().NotContain(Term);
        }

        Refusals(MappedFont(Entries)).Should().BeEmpty("a sound map is no finding");
    }

    [Fact]
    public void ATermSplitByUnprintableCodes_IsReported()
    {
        var split = ContentStreamFixture.Build("BT /F1 12 Tf 72 700 Td (The K\\002E\\002STREL flies) Tj ET");
        var beside = ContentStreamFixture.Build("BT /F1 12 Tf 72 700 Td (The \\002KESTREL\\002 flies) Tj ET");

        Refusals(split).Should().ContainSingle(r => r.Contains("unprintable characters on page 1"));
        Refusals(beside).Should().BeEmpty("the codes are outside the term, which is removed");
    }

    [Fact]
    public void AnAreaRedaction_WarnsOfTheSameLeftovers()
    {
        var pdf = ContentStreamFixture.Build(Shown, extraPageEntries: "/Contqnts 6 0 R",
            extraObjects: Stream(6, Shown));
        using var document = PdfDocument.Open(pdf);

        var report = RedactedCopySafetyPolicy.Evaluate(document,
            RedactedCopySafetyRequest.ForTerms([Term], NoBox, new RedactedCopySafetyOptions()));

        report.Warnings.Should().Contain(w => w.Contains("that no page uses"));
    }

    private static string[] Refusals(byte[] pdf)
    {
        using var document = PdfDocument.Open(pdf);
        var report = document.RedactText(Term, NoBox);
        var refusals = report.Carriers.Where(c => c.RefusedReason != null).Select(c => $"{c.Carrier}: {c.RefusedReason}").ToArray();
        report.IsCleanSuccess.Should().Be(refusals.Length == 0);
        return refusals;
    }
}
