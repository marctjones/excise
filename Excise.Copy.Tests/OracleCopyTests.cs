using System.Diagnostics;
using AwesomeAssertions;
using Excise.TestSupport;

namespace Excise.Copy.Tests;

/// <summary>
/// Converts copied HTML and RTF with LibreOffice, then scores the converted text.
/// Kind=Oracle: skipped when the converter is absent. Unit tests do not need it.
/// </summary>
[Trait("Kind", "Oracle")]
public class OracleCopyTests
{
    [Fact]
    public void LibreOffice_ConvertsCopiedHtmlAndRtf_WithoutDroppingTheWords()
    {
        var soffice = FindSoffice();
        Assert.SkipWhen(soffice == null, "LibreOffice (soffice) is not installed; HTML/RTF conversion is Kind=Oracle");

        var pdf = CopyDriver.Pdf(CopyDriver.Lines((72, 700, "The tenant signs the lease.")));
        var (html, rtf, _, selected) = CopyDriver.CopyPage(pdf);
        var source = CopyReaders.ReadPlain(selected);

        var htmlText = Convert(soffice!, html, "html");
        var rtfText = Convert(soffice!, rtf, "rtf");
        CopyScorer.Score(CopyFormat.Plain, htmlText, source).Words.Should().BeGreaterThan(0.8);
        CopyScorer.Score(CopyFormat.Plain, rtfText, source).Words.Should().BeGreaterThan(0.8);
    }

    private static string? FindSoffice()
    {
        foreach (var candidate in new[]
                 {
                     "soffice",
                     "/Applications/LibreOffice.app/Contents/MacOS/soffice",
                     "/usr/bin/soffice",
                     "/usr/lib/libreoffice/program/soffice",
                 })
        {
            if (candidate.Contains('/', StringComparison.Ordinal) || candidate.Contains('\\', StringComparison.Ordinal))
            {
                if (File.Exists(candidate)) return candidate;
                continue;
            }
            var path = Environment.GetEnvironmentVariable("PATH") ?? "";
            foreach (var dir in path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
            {
                var full = Path.Combine(dir, candidate);
                if (File.Exists(full)) return full;
            }
        }
        return null;
    }

    private static string Convert(string soffice, string payload, string extension)
    {
        var dir = Directory.CreateTempSubdirectory("excise-copy-oracle-");
        try
        {
            var input = Path.Combine(dir.FullName, "copy." + extension);
            File.WriteAllText(input, payload);
            var start = new ProcessStartInfo(soffice)
            {
                ArgumentList = { "--headless", "--norestore", "--convert-to", "txt:Text", "--outdir", dir.FullName, input },
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            using var process = Process.Start(start);
            process.Should().NotBeNull();
            process!.WaitForExit(60_000).Should().BeTrue("LibreOffice conversion timed out");
            process.ExitCode.Should().Be(0, process.StandardError.ReadToEnd());
            var output = Path.Combine(dir.FullName, "copy.txt");
            File.Exists(output).Should().BeTrue();
            return File.ReadAllText(output);
        }
        finally
        {
            dir.Delete(recursive: true);
        }
    }
}
