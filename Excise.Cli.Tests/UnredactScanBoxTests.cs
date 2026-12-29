using System;
using System.IO;
using System.Linq;
using System.Text;
using AwesomeAssertions;
using Excise.Cli.Commands;
using Excise.TestSupport;
using Xunit;

namespace Excise.Cli.Tests;

/// <summary>A scan with invisible searchable text, whose picture has a word blacked out, from file to report.</summary>
public class UnredactScanBoxTests
{
    private const int Width = 400, Height = 300;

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
        File.WriteAllBytes(path, Scan(rotation, withBox));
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

    /// <summary>A gray picture of one pixel a point, in which every letter is a thin stroke, under six lines of text.</summary>
    private static byte[] Scan(int rotation, bool withBox)
    {
        var gray = Enumerable.Repeat((char)250, Width * Height).ToArray();
        var content = new StringBuilder($"q {Width} 0 0 {Height} 0 0 cm /Im0 Do Q\nBT /F1 10 Tf 3 Tr\n");
        for (var line = 0; line < 6; line++)
        {
            var x = 20;
            var y = 260 - line * 30;
            foreach (var word in "Left at noon for Margaret Holloway on Monday".Split(' '))
            {
                var width = word.Length * 6;
                content.Append($"1 0 0 1 {x} {y} Tm ({word}) Tj\n");
                for (var stroke = x + 1; stroke < x + width; stroke += 4)
                    Paint(stroke, y, stroke + 1, y + 7, 20);
                if (withBox && line == 2 && word == "Holloway")
                    Paint(x - 1, y - 3, x + width + 2, y + 9, 5);
                x += width + 5;
            }
        }
        content.Append("ET\n");
        return RawPdf.FromObjects(
        [
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            $"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 {Width} {Height}] /Rotate {rotation} "
                + "/Resources << /Font << /F1 5 0 R >> /XObject << /Im0 6 0 R >> >> /Contents 4 0 R >>",
            $"<< /Length {content.Length} >>\nstream\n{content}endstream",
            "<< /Type /Font /Subtype /Type1 /BaseFont /Courier /Encoding /WinAnsiEncoding >>",
            $"<< /Type /XObject /Subtype /Image /Width {Width} /Height {Height} /ColorSpace /DeviceGray /BitsPerComponent 8 "
                + $"/Length {gray.Length} >>\nstream\n{new string(gray)}\nendstream",
        ]);

        void Paint(int left, int bottom, int right, int top, int shade)
        {
            for (var row = Height - top; row < Height - bottom; row++)
                for (var x = left; x < right; x++)
                    gray[row * Width + x] = (char)shade;
        }
    }
}
