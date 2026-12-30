using AwesomeAssertions;
using Excise.Core.Document;
using Excise.Core.Redaction.Recovery;
using Excise.TestSupport;
using Xunit;

namespace Excise.Core.Tests.Redaction.Recovery;

/// <summary>What the Redactions pane needs from a scan (#2962): how far it is, and stopping on the way.</summary>
public sealed class RecoveryScanProgressTests
{
    private const int Pages = 40;

    private static byte[] LongDocument() => RawPdf.FromObjects(
    [
        "<< /Type /Catalog /Pages 2 0 R >>",
        $"<< /Type /Pages /Kids [{string.Join(' ', Enumerable.Range(5, Pages).Select(i => $"{i} 0 R"))}] /Count {Pages} >>",
        "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>",
        RawPdf.Stream("BT /F1 12 Tf 72 700 Td (Text) Tj ET 0 g 72 600 50 12 re f"),
        .. Enumerable.Repeat("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Resources << /Font << /F1 3 0 R >> >> /Contents 4 0 R >>", Pages),
    ]);

    [Fact]
    public void Progress_OnlyGrows_AndEndsAtAHundred()
    {
        var seen = new Seen(_ => { });
        using var document = PdfDocument.Open(LongDocument());

        RecoveryScanner.ScanInto(document, new RecoveryReportBuilder(), options: RecoveryScanOptions.Default with { Progress = seen });

        seen.Values.Should().BeInAscendingOrder();
        seen.Values[0].Should().Be(0);
        seen.Values[^1].Should().Be(100);
        seen.Values.Distinct().Count().Should().BeGreaterThan(20, "it moves within a step too");
    }

    [Fact]
    public void AScan_CanBeStoppedInTheMiddleOfAStep()
    {
        using var stop = new CancellationTokenSource();
        var seen = new Seen(percent => { if (percent == 10) stop.Cancel(); });
        using var document = PdfDocument.Open(LongDocument());

        var scan = () => RecoveryScanner.ScanInto(document, new RecoveryReportBuilder(), cancellationToken: stop.Token,
            options: RecoveryScanOptions.Default with { Progress = seen });

        scan.Should().Throw<OperationCanceledException>();
        seen.Values[^1].Should().Be(10);
    }

    private sealed class Seen(Action<int> then) : IProgress<int>
    {
        public List<int> Values { get; } = [];

        public void Report(int value)
        {
            Values.Add(value);
            then(value);
        }
    }
}
