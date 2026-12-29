using System;
using System.IO;
using AwesomeAssertions;
using Excise.Cli.Commands;
using Excise.TestSupport;
using Xunit;

namespace Excise.Cli.Tests;

/// <summary>A scan with invisible searchable text, whose picture has a word blacked out, from file to report.</summary>
public class UnredactScanBoxTests
{
    [Theory]
    [InlineData(0)]
    [InlineData(90)]
    public void AWordBlackedOutInThePicture_IsReadFromTheScansText(int rotation)
    {
        var report = Unredact(rotation, withBox: true);

        var mark = report.Recovery!.MarkSummaries.Should().ContainSingle().Subject;
        mark.Kind.Should().Be("picture-box");
        mark.Outcome.Should().Be("recovered");
        var finding = report.Recovery.Linked.Should().ContainSingle().Subject;
        finding.Channel.Should().Be("scan-box");
        finding.Confidence.Should().Be("certain");
        finding.Text.Should().Be("Holloway");
    }

    [Fact]
    public void TheSameScanWithoutABox_HasNoMark()
    {
        var report = Unredact(rotation: 0, withBox: false);

        report.Recovery!.MarkSummaries.Should().BeEmpty();
        report.Recovery.ChannelsRun.Should().Contain("scan-box");
    }

    private static UnredactReport Unredact(int rotation, bool withBox)
    {
        var path = Path.Combine(Path.GetTempPath(), $"excise-unredact-{Guid.NewGuid():N}.pdf");
        File.WriteAllBytes(path, BlackedOutScanPdf.Build(rotation, withBox));
        try
        {
            var outcome = UnredactCommandHandler.Execute(
                new UnredactCommandInput(path, "certain", DictionaryPath: null, Tolerance: 0.5, MaxCandidates: 200),
                TestContext.Current.CancellationToken);
            outcome.Error.Should().BeNull();
            return outcome.Report!;
        }
        finally
        {
            File.Delete(path);
        }
    }
}
