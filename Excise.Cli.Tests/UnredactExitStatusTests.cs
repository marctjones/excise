using System.IO;
using System.Linq;
using System.Text;
using AwesomeAssertions;
using Excise.Cli.Commands;
using Excise.TestSupport;
using Excise.Unredact;
using Xunit;

namespace Excise.Cli.Tests;

/// <summary>
/// #1592 — the exit status and the all-clear must reflect EVERY channel.
///
/// <para><b>Why this file exists.</b> The channels added in #1587/#1592 —
/// prior revision, marked content, form fields, thumbnails, attachments —
/// report into the recovery model and not into the two legacy Certain/Residue
/// lists. The exit code, the "0 RECOVERED" headline and the green tick were all
/// computed from those legacy lists, so on an incremental-update fixture whose
/// redacted name the prior-revision channel HAD recovered, `excise unredact`
/// printed "✓ No recoverable text or measurable residue found." and exited 0.
/// A script checking the exit code would have called that document clean.</para>
///
/// <para>That is the precise failure this tool exists to prevent, committed by
/// the tool itself, so it gets its own gate rather than a line in a larger
/// test. A channel added later that forgets to feed the status will fail
/// here.</para>
/// </summary>
public class UnredactExitStatusTests
{
    [Fact]
    public void AModelOnlyChannelRecovery_ExitsRecoveredNotClean()
    {
        var path = WriteIncrementalUpdate("MANAFORT", "REDACTED");
        try
        {
            var outcome = UnredactCommandHandler.Execute(Input(path), TestContext.Current.CancellationToken);

            outcome.Report!.Recovery!.Unlinked
                .Concat(outcome.Report.Recovery.Linked)
                .Should().Contain(f => f.Channel == "prior-revision" && f.Text == "MANAFORT");

            // ⚠️ This used to assert `Certain` was EMPTY — "that is the whole
            // point" — because the prior-revision channel existed only in the
            // recovery model. It is not empty any more: the carrier scan gained
            // its own revision coverage (feat/unredact-carriers), so both paths
            // now see this leak and they AGREE. That is strictly better, and the
            // property under test was never "one path is blind"; it is that the
            // status is read from EVERY channel. Asserting the agreement is the
            // honest version of the same test.
            outcome.Report.Certain.Should().Contain(f => f.Text == "MANAFORT",
                "the carrier scan sees the prior revision too, and the two paths must not disagree");
            outcome.Report.Residue.Should().BeEmpty();

            outcome.ExitCode.Should().Be(3,
                "3 means text was recovered; a status read from the legacy lists alone returned 0");
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void AModelOnlyChannelRecovery_DoesNotPrintTheAllClear()
    {
        var path = WriteIncrementalUpdate("MANAFORT", "REDACTED");
        try
        {
            var outcome = UnredactCommandHandler.Execute(Input(path), TestContext.Current.CancellationToken);
            var writer = new StringWriter();
            UnredactCommandOutput.Write(outcome, json: false, writer, TextWriter.Null);
            var text = writer.ToString();

            text.Should().NotContain("No recoverable text",
                "the green tick over a recovered name is the exact false reassurance " +
                "this tool exists to remove");
            text.Should().Contain("RECOVERED");
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void ALegacyChannelRecovery_IsCountedOnceNotTwice()
    {
        // hidden-text reports into BOTH the legacy list and the model, so the
        // headline must not double it.
        var path = WriteBoxOverText("MANAFORT");
        try
        {
            var outcome = UnredactCommandHandler.Execute(Input(path), TestContext.Current.CancellationToken);

            outcome.Report!.Quantification.Findings.Should().Be(1);
            outcome.Report.Quantification.FullyRecoverable.Should().Be(1);
            outcome.ExitCode.Should().Be(3);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void ADocumentWithNothingToFind_StillExitsClean()
    {
        // The negative control. Without it, a status that returned 3
        // unconditionally would pass every test above.
        var path = WriteBoxOverText("VISIBLE", drawBox: false);
        try
        {
            var outcome = UnredactCommandHandler.Execute(Input(path), TestContext.Current.CancellationToken);
            outcome.ExitCode.Should().Be(0);

            var writer = new StringWriter();
            UnredactCommandOutput.Write(outcome, json: false, writer, TextWriter.Null);
            writer.ToString().Should().Contain("No recoverable text");
        }
        finally { File.Delete(path); }
    }

    /// <summary>#1669: the text of a searchable scan is listed apart, and shortened. It sets the code only when the picture couldn't be checked.</summary>
    [Theory]
    [InlineData(false, 0)]
    [InlineData(true, 3)]
    public void TheTextOfAScan_IsListedApart_AndExitsCleanOnceThePictureIsChecked(bool isPictureDamaged, int code)
    {
        var lines = string.Concat(Enumerable.Range(0, 30).Select(i => $"BT /F1 9 Tf 60 {40 + 20 * i} Td (Line {i} of the scan) Tj ET\n"));
        var picture = UnredactFixtures.ImageUnderBox();
        var scan = picture with
        {
            Content = "q 612 0 0 792 0 0 cm /Im0 Do Q 3 Tr\n" + lines,
            ExtraObject = picture.ExtraObject!.Replace("\x00\x40\x80", "\u00FF\u00FF\u00FF", StringComparison.Ordinal) // white paper
                .Replace("/Width", isPictureDamaged ? "/Filter /DCTDecode /Width" : "/Width", StringComparison.Ordinal),
        };
        var path = WriteFile(UnredactFixtures.Build(scan));
        try
        {
            var outcome = UnredactCommandHandler.Execute(Input(path), TestContext.Current.CancellationToken);

            outcome.ExitCode.Should().Be(code);
            outcome.Report!.Certain.Should().NotBeEmpty().And.OnlyContain(f => f.Class == RecoveryFindingClass.ScanText);
            outcome.Report.Recovery!.ChannelsSkipped.ContainsKey("scan-box (partial)").Should().Be(isPictureDamaged);
            var writer = new StringWriter();
            UnredactCommandOutput.Write(outcome, json: false, writer, TextWriter.Null);
            writer.ToString().Should().Contain("0 finding(s) indicate a failed redaction").And.Contain("TEXT OF SCANNED PAGES").And.Contain("words covered in white or a light color are missed")
                .And.NotContain("HIDDEN")
                .And.Contain($"{outcome.Report.Certain.Count} finding(s), 0 RECOVERED").And.NotContain("a leak where nothing was redacted");
            outcome.Report.Quantification.Should().Match<UnredactQuantification>(q => q.Recovered == 0 && q.FullyRecoverable == 0);
        }
        finally { File.Delete(path); }
    }

    /// <summary>#1704: almost every file has metadata, so it is listed and doesn't set the code.</summary>
    [Fact]
    public void OrdinaryMetadata_IsListed_AndExitsClean()
    {
        var (code, report, text) = RunWithAuthor("Jane Doe", BoxAlone, words: null);

        code.Should().Be(0);
        report.Certain.Should().ContainSingle(f => f.Text == "Jane Doe").Which.Class.Should().Be(RecoveryFindingClass.DocumentFurniture);
        text.Should().Contain("Jane Doe").And.Contain("ordinary document metadata").And.Contain(" 0 RECOVERED");
    }

    [Fact]
    public void ARedactedTermInTheMetadata_ExitsRecovered()
    {
        var (code, _, text) = RunWithAuthor("Notes on Manafort", BoxAlone, words: "MANAFORT");

        code.Should().Be(3, "the word fits the mark, and the metadata still holds it");
        text.Should().Contain("The metadata still holds \"MANAFORT\"").And.Contain(" 1 RECOVERED");
    }

    [Fact]
    public void AWordOfTheListThatFitsNoMark_DoesNotCount()
    {
        RunWithAuthor("Notes on Manafort", BoxAlone, words: "NOTES ON MANAFORT AND EVERYBODY ELSE\nTHE").Code.Should().Be(0);
        RunWithAuthor("Notes on Manafort", "", words: "MANAFORT").Code.Should().Be(0, "nothing was redacted");
    }

    /// <summary>The box that covered MANAFORT, whose letters are gone, on a page with other text to measure the font by.</summary>
    private const string BoxAlone = "q 0 0 0 rg 70 697 83 17 re f Q\n";

    private static (int Code, UnredactReport Report, string Text) RunWithAuthor(string author, string box, string? words)
    {
        var path = WriteFile(BuildPdf("BT /F1 14 Tf 72 660 Td (The rest of the page) Tj ET\n" + box, $"/Info << /Author ({author}) >>"));
        var list = words == null ? null : path + ".txt";
        if (list != null) File.WriteAllText(list, words);
        try
        {
            var outcome = UnredactCommandHandler.Execute(Input(path) with { DictionaryPath = list }, TestContext.Current.CancellationToken);
            var writer = new StringWriter();
            UnredactCommandOutput.Write(outcome, json: false, writer, TextWriter.Null);
            return (outcome.ExitCode, outcome.Report!, writer.ToString());
        }
        finally
        {
            File.Delete(path);
            if (list != null) File.Delete(list);
        }
    }

    private static UnredactCommandInput Input(string path) => new(
        path, "certain", DictionaryPath: null, Tolerance: 0.5,
        MaxCandidates: 200);

    private static string WriteBoxOverText(string text, bool drawBox = true)
    {
        var width = text.Length * 14 * 0.78 + 6;
        var content = $"BT /F1 14 Tf 72 700 Td ({text}) Tj ET\n";
        if (drawBox)
        {
            content += "q 0 0 0 rg 70 697 " +
                width.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture) +
                " 17 re f Q\n";
        }
        return WriteFile(BuildPdf(content));
    }

    /// <summary>
    /// A PDF whose first revision shows <paramref name="original"/> and whose
    /// appended revision replaces the content stream with
    /// <paramref name="replacement"/>. The original revision stays whole at the
    /// front of the file (§7.5.6).
    /// </summary>
    private static string WriteIncrementalUpdate(string original, string replacement)
    {
        var first = BuildPdf($"BT /F1 14 Tf 72 700 Td ({original}) Tj ET\n");
        var newContent = Encoding.Latin1.GetBytes($"BT /F1 14 Tf 72 700 Td ({replacement}) Tj ET\n");

        using var ms = new MemoryStream();
        ms.Write(first);
        var offset = ms.Position;
        void Write(string s) => ms.Write(Encoding.Latin1.GetBytes(s));

        Write($"4 0 obj\n<< /Length {newContent.Length} >>\nstream\n");
        ms.Write(newContent);
        Write("\nendstream\nendobj\n");

        var xref = ms.Position;
        var firstText = Encoding.Latin1.GetString(first);
        var idx = firstText.LastIndexOf("startxref", System.StringComparison.Ordinal);
        var prev = new string(firstText[(idx + 9)..]
            .SkipWhile(c => !char.IsDigit(c)).TakeWhile(char.IsDigit).ToArray());

        Write($"xref\n4 1\n{offset:D10} 00000 n \n");
        Write($"trailer\n<< /Size 6 /Root 1 0 R /Prev {prev} >>\nstartxref\n{xref}\n%%EOF\n");
        return WriteFile(ms.ToArray());
    }

    private static byte[] BuildPdf(string content, string trailer = "")
    {
        return RawPdf.FromObjects([
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] " +
            "/Resources << /Font << /F1 5 0 R >> >> /Contents 4 0 R >>",
            RawPdf.Stream(content),
            "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>"
        ], trailer);
    }

    private static string WriteFile(byte[] bytes)
    {
        var path = Path.Combine(Path.GetTempPath(), $"excise-exit-{System.Guid.NewGuid():N}.pdf");
        File.WriteAllBytes(path, bytes);
        return path;
    }
}
