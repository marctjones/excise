using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using AwesomeAssertions;
using Excise.Core.Document;
using Excise.Core.Redaction;
using Excise.Core.Text;
using Excise.ReferenceTools;
using Excise.Rendering.Verification;
using Excise.TestSupport;
using SkiaSharp;
using Xunit;

namespace Excise.Rendering.Tests.Differential;

/// <summary>
/// #2265 on the files the #2194 damaged-recovery benchmark found it in. The damage is the
/// benchmark's own (<c>bench/make-damaged-copies.py</c>): the last 1% cut off, or every
/// <c>startxref</c> value overwritten with 99999999. Both files carry an incremental
/// update; with its tail gone excise opened the previous revision and drew a fraction of
/// the page (ink 340000 -> 1399 ppm, 62536 -> 2994 ppm) with no error.
///
/// <para>The judge is MuPDF, which repairs both files. pdftocairo and PDFium fail the
/// truncated cases the same way excise did, so they cannot be the reference here.
/// Excise's text is no witness: the lost revisions changed a CropBox and annotations,
/// not the page's text, so text was equal before the fix.</para>
/// </summary>
[Trait("Kind", "Oracle")]
public class DamagedFileRecoveryOracleTests
{
    private const int Dpi = 50;
    private const string Ligatures = "copy_paste_ligatures.pdf";
    private const string Annotations = "annotation-square-circle-without-appearance.pdf";

    public static TheoryData<string, string> Cases => new()
    {
        { Ligatures, "startxref" },
        { Ligatures, "trunc1" },
        { Annotations, "trunc1" },
    };

    [Theory]
    [MemberData(nameof(Cases))]
    public void DamagedCopy_DrawsWhatMuPdfRecovers_AndSaysItWasRepaired(string name, string damage)
    {
        OracleTools.Require(MutoolReferenceRenderer.IsAvailable, "mutool not installed [requires: tool:mutool]");
        var path = WriteDamaged(name, damage);
        try
        {
            var reference = Ink(MutoolReferenceRenderer.RenderPage(path, 1, Dpi)!);
            reference.Should().BeGreaterThan(0.05, "fixture sanity: MuPDF repairs the file and draws the page");

            using var doc = PdfDocument.Open(path);
            var excise = new SkiaRenderer().RenderPage(doc.GetPage(1),
                new RenderOptions { Dpi = Dpi, BackgroundColor = SKColors.White });

            Ink(excise).Should().BeInRange(reference * 0.75, reference * 1.25,
                "excise must recover the newest revision MuPDF draws, not an older one");
            doc.LoadWarnings.Should().NotBeEmpty("a repaired open must say so, never succeed silently");
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void TruncatedCopy_ReadsEveryWordMuPdfReads()
    {
        OracleTools.Require(MutoolReferenceRenderer.IsAvailable, "mutool not installed [requires: tool:mutool]");
        var path = WriteDamaged(Annotations, "trunc1");
        try
        {
            var mutool = Words(MutoolTextExtractor.ExtractPage(path, 1)!);
            mutool.Should().Contain("appearance", "fixture sanity: MuPDF reads the page");

            using var doc = PdfDocument.Open(path);
            Words(new TextExtractor(doc.GetPage(1)).ExtractText()).Should().Contain(mutool);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void RedactingOnTheRepairedFile_RemovesTheWord_PerMuPdfAndTheLeakScanner()
    {
        OracleTools.Require(MutoolReferenceRenderer.IsAvailable, "mutool not installed [requires: tool:mutool]");
        const string term = "appearance";
        var path = WriteDamaged(Annotations, "trunc1");
        var output = Path.Combine(Path.GetTempPath(), $"excise-2265-redacted-{Guid.NewGuid():N}.pdf");
        try
        {
            byte[] saved;
            using (var doc = PdfDocument.Open(path))
            {
                doc.LoadWarnings.Should().NotBeEmpty();
                doc.GetPage(1).GetAnnotations().Should().HaveCount(4, "the lost revision's annotations are recovered");
                var report = doc.RedactText(term, RedactionOptions.Default);
                report.MatchesLocated.Should().Be(2, report.ToString());
                report.Survived.Should().Be(0);
                saved = doc.SaveToBytes();
            }

            File.WriteAllBytes(output, saved);
            SavedPdfLeakScanner.FindTerm(saved, term).Should().BeEmpty();
            var text = MutoolTextExtractor.ExtractPage(output, 1)!;
            text.Should().NotContain(term);
            text.Should().Contain("Square", "only the marked word is removed");
        }
        finally
        {
            File.Delete(path);
            File.Delete(output);
        }
    }

    /// <summary>The benchmark's damage, applied to a copy of the corpus file.</summary>
    private static string WriteDamaged(string name, string damage)
    {
        var source = TestRepoLayout.FindFile("test-pdfs", "pdfjs", name);
        Assert.SkipWhen(source == null, TestRepoLayout.AbsenceReason(name, $"test-pdfs/pdfjs/{name}")); // [requires: corpus:pdfjs]
        var bytes = File.ReadAllBytes(source!);
        var damaged = damage switch
        {
            "trunc1" => bytes[..(int)(bytes.Length * 0.99)],
            "startxref" => System.Text.Encoding.Latin1.GetBytes(Regex.Replace(
                System.Text.Encoding.Latin1.GetString(bytes), @"startxref\s+\d+", "startxref\n99999999")),
            _ => throw new ArgumentOutOfRangeException(nameof(damage)),
        };
        var path = Path.Combine(Path.GetTempPath(), $"excise-2265-{damage}-{Guid.NewGuid():N}-{name}");
        File.WriteAllBytes(path, damaged);
        return path;
    }

    private static string[] Words(string text) =>
        Regex.Split(text, @"\W+").Where(w => w.Length > 0).Distinct().ToArray();

    private static double Ink(SKBitmap bmp)
    {
        using (bmp)
        {
            long ink = 0;
            for (var y = 0; y < bmp.Height; y++)
                for (var x = 0; x < bmp.Width; x++)
                {
                    var c = bmp.GetPixel(x, y);
                    if (c.Red < 245 || c.Green < 245 || c.Blue < 245) ink++;
                }

            return (double)ink / ((long)bmp.Width * bmp.Height);
        }
    }
}
