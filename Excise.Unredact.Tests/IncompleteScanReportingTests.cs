using System.Globalization;
using System.Text;
using AwesomeAssertions;
using Excise.Core.Document;
using Excise.TestSupport.Redaction.Recovery;
using Xunit;

namespace Excise.Unredact.Tests;

/// <summary>
/// #2151: a recovery channel that could not finish must say so. An empty result
/// from a scan that threw reads as "nothing recoverable", which is a claim about
/// the file the scan never earned.
/// </summary>
public sealed class IncompleteScanReportingTests
{
    // A content stream whose Flate data is garbage: text extraction throws on it.
    private static byte[] UnreadableContent(string text = "MANAFORT") =>
        RecoveryFixtureBuilder.Build($"BT /F1 14 Tf 72 700 Td ({text}) Tj ET",
            new[] { new RecoveryFixtureBuilder.Obj("<< /Length 8 /Filter /FlateDecode >>", new byte[] { 1, 2, 3, 4, 5, 6, 7, 8 }) },
            pageExtra: "/Contents 7 0 R");

    // The page tree lists page 2, which resolves to nothing.
    private static byte[] PageTreeWithADanglingKid() =>
        RecoveryFixtureBuilder.Build("BT ET", extraPages: new[] { 99 });

    // A second revision that points the page back at a readable content stream
    // (object 4), so only the EARLIER revision's page is unreadable.
    private static byte[] RepairedInUpdate(byte[] original, string content)
    {
        var text = Encoding.Latin1.GetString(original);
        var prev = long.Parse(text[(text.LastIndexOf("startxref\n", StringComparison.Ordinal) + 10)..].Split('\n')[0],
            CultureInfo.InvariantCulture);
        using var ms = new MemoryStream();
        ms.Write(original);
        void Write(string s) => ms.Write(Encoding.Latin1.GetBytes(s));
        var page = ms.Position;
        Write("3 0 obj\n<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Contents 4 0 R " +
              "/Resources << /Font << /F1 5 0 R >> >> >>\nendobj\n");
        var body = ms.Position;
        Write($"4 0 obj\n<< /Length {Encoding.Latin1.GetByteCount(content)} >>\nstream\n{content}\nendstream\nendobj\n");
        var xref = ms.Position;
        Write($"xref\n3 2\n{page:D10} 00000 n \n{body:D10} 00000 n \n");
        Write($"trailer\n<< /Size 9 /Root 1 0 R /Prev {prev} >>\nstartxref\n{xref}\n%%EOF\n");
        return ms.ToArray();
    }

    [Fact]
    public void PriorRevision_PageThatWillNotLayOut_IsCountedNotSwallowed()
    {
        var original = UnreadableContent();
        var updated = RepairedInUpdate(original, "BT /F1 14 Tf 72 700 Td (REDACTED) Tj ET");

        var (_, summary) = PriorRevisionRecovery.Scan(updated);

        summary.RevisionsParsed.Should().BeGreaterThan(0, "the earlier revision opens; only its page cannot be read");
        summary.PagesUnreadable.Should().BeGreaterThan(0,
            "a page whose words were never compared must not read as clean");
    }

    [Fact]
    public void PriorRevision_UnreadablePage_ReachesTheReportAsAPartialChannel()
    {
        var updated = RepairedInUpdate(UnreadableContent(), "BT /F1 14 Tf 72 700 Td (REDACTED) Tj ET");

        var report = RecoveryScanner.Scan(updated);

        report.ChannelsSkipped.Should().ContainSingle(kv => kv.Key.EndsWith("(partial)") && kv.Key.Contains("prior"))
            .Which.Value.Should().Contain("would not lay out");
    }

    [Fact]
    public void PriorRevision_ReadableRevisions_ReportNothingPartial()
    {
        // Negative control: without it a scanner that always said "partial" would pass.
        var updated = RecoveryFixtureBuilder.IncrementalUpdate(
            RecoveryFixtureBuilder.TextUnderBox("MANAFORT", drawBox: false), "BT /F1 14 Tf 72 700 Td (REDACTED) Tj ET\n");

        PriorRevisionRecovery.Scan(updated).Summary.PagesUnreadable.Should().Be(0);
        RecoveryScanner.Scan(updated).ChannelsSkipped.Keys.Should().NotContain(k => k.Contains("(partial)"));
    }

    [Fact]
    public void Thumbnails_PageThatWillNotResolve_IsReportedIncomplete()
    {
        using var document = Excise.Core.Document.PdfDocument.Open(PageTreeWithADanglingKid());
        string? reason = null;

        ResidualArtefactRecovery.Scan(document, r => reason = r);

        reason.Should().NotBeNull().And.Contain("would not resolve");
    }

    [Fact]
    public void Thumbnails_ResolvablePages_ReportNothingIncomplete()
    {
        using var document = Excise.Core.Document.PdfDocument.Open(RecoveryFixtureBuilder.PageWithThumbnail());
        string? reason = null;

        var found = ResidualArtefactRecovery.Scan(document, r => reason = r);

        found.Should().ContainSingle(a => a.Kind == "thumbnail");
        reason.Should().BeNull();
    }
}
