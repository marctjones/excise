using System.Diagnostics;
using System.Globalization;
using System.Text;
using AwesomeAssertions;
using Excise.Core.Document;
using Excise.Objects.Primitives;
using Excise.TestSupport;
using Xunit;

namespace Excise.Redaction.Tests;

/// <summary>
/// Words redacted in a scan with searchable text. The scans are drawn here, one bar per letter and a tail below g, j,
/// p, q and y, and mutool draws the saved file, so what is left of a word is not judged by Excise.
/// </summary>
public class ScanWordInkTests
{
    private const int Width = 300, Height = 100;   // points
    private const int Scale = 4;                   // pixels per point
    private const double Size = 12, Advance = 0.6 * Size, Left = 20, Baseline = 50;
    private const byte InkGray = 90;
    private const string Line = "said Quigley then left";

    [Theory]
    [InlineData(0, 0, 1)]
    [InlineData(1, 1.5, 1)]
    [InlineData(-1, -1.5, 1)]
    [InlineData(2.5, 0, 1)]
    [InlineData(0, 3, 1)]
    [InlineData(0, 0, 0.9)]
    [InlineData(0, 0, 1.1)]
    public void AllInkOfTheWordGoes(double right, double up, double size)
    {
        foreach (var bits in new[] { 1, 8 })
        {
            using var document = PdfDocument.Open(Scan(Line, right, up, size, bits));
            InkLeft(DrawnByMutool(document), "Quigley", bits).Should().Be(1, "guard: the scan shows the word");

            document.RedactText("Quigley", RedactionOptions.Default with { DrawBox = false });

            InkLeft(DrawnByMutool(document), "Quigley", bits).Should().Be(0, $"{bits} bits per pixel");
        }
    }

    [Fact]
    public void WhenTextAndInkFit_TheOtherWordsStayWhole()
    {
        using var document = PdfDocument.Open(Scan(Line));

        var report = document.RedactText("Quigley", RedactionOptions.Default with { DrawBox = false });

        var page = DrawnByMutool(document);
        foreach (var word in new[] { "said", "then", "left" })
            InkLeft(page, word).Should().Be(1, word);
        report.Carriers.Should().NotContain(c => c.Carrier == "scanned page");
        report.ImagesDroppedWhole.Should().Be(0);
    }

    [Fact]
    public void ASelectedWord_GoesWithAllItsInk()
    {
        using var document = PdfDocument.Open(Scan(Line, 1, 1.5));
        var box = new Excise.Objects.Primitives.PdfRectangle(
            Left + 5 * Advance + 1, Baseline + 1.5, Left + 12 * Advance + 1, Baseline + Size + 1.5);

        document.GetPage(1).RedactTextRunsWithReport([box], RedactionOptions.Default with { DrawBox = false });

        InkLeft(DrawnByMutool(document), "Quigley").Should().Be(0);
    }

    [Fact]
    public void PartOfAWord_LeavesTheRest()
    {
        using var document = PdfDocument.Open(Scan(Line));

        document.RedactText("Quig", RedactionOptions.Default with { DrawBox = false });

        var page = DrawnByMutool(document);
        InkLeft(page, "Quig").Should().Be(0);
        InkLeft(page, "ley").Should().Be(1);
    }

    [Theory]
    [InlineData(0.7, 0)]      // the text of the word lies on the word before
    [InlineData(1, 30)]       // the text lies above the ink
    public void TextThatIsNotWhereTheInkIs_IsReported(double size, double up)
    {
        using var document = PdfDocument.Open(Scan(Line, 0, up, size));

        var report = document.RedactText("Quigley", RedactionOptions.Default);

        report.Carriers.Should().ContainSingle(c => c.Carrier == "scanned page" && !c.Scrubbed)
            .Which.RefusedReason.Should().Contain("page 1");
        report.IsCleanSuccess.Should().BeFalse();
        // guard: nothing else went wrong with the text, by a scanner that isn't Excise's reader
        SavedPdfLeakScanner.FindTerm(document.SaveToBytes(), "Quigley").Should().BeEmpty();
    }

    [Fact]
    public void ATableLineStays_BesideTheWord()
    {
        using var document = PdfDocument.Open(Scan(Line, line: true));

        var report = document.RedactText("Quigley", RedactionOptions.Default with { DrawBox = false });

        var page = DrawnByMutool(document);
        InkLeft(page, "Quigley").Should().Be(0);
        InkLeft(page, "then").Should().Be(1);
        page[LineRow, Scale * 25].Should().Be(InkGray);
        page[LineRow, Scale * 250].Should().Be(InkGray);
        report.Carriers.Should().NotContain(c => c.Carrier == "scanned page");
    }

    [Fact]
    public void TextDrawnOnAPicture_IsNoScan()
    {
        // The letters are text, not ink: the picture loses the letter boxes and nothing below them.
        using var document = PdfDocument.Open(Scan(Line, mode: 0));

        document.RedactText("Quigley", RedactionOptions.Default with { DrawBox = false });

        InkLeft(DrawnByMutool(document), "Quigley").Should().BeInRange(0.01, 0.4, "the tails drawn in the picture");
    }

    private const int LineRow = (int)((Height - Baseline + 0.27 * Size) * Scale);

    private static int Start(string word) => Line.IndexOf(word, StringComparison.Ordinal);

    /// <summary>The bars of <paramref name="text"/> beginning at letter <paramref name="first"/> of the line, as pixels.</summary>
    private static IEnumerable<(int Row, int Column)> Ink(string text, int first = 0)
    {
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] == ' ') continue;
            var x = Left + (first + i) * Advance;
            var (low, high) = ("gjpqy".Contains(text[i]) ? -0.2 : 0, "gjpqyaen".Contains(text[i]) ? 0.45 : 0.65);
            for (var row = (int)((Height - Baseline - high * Size) * Scale); row < (int)((Height - Baseline - low * Size) * Scale); row++)
                for (var column = (int)((x + 1) * Scale); column < (int)((x + Advance - 1) * Scale); column++)
                    yield return (row, column);
        }
    }

    /// <summary>The share of a word's ink that the page still shows. Blanked pixels are black, and ink is gray or, at one bit, seen by the paper around it.</summary>
    private static double InkLeft(byte[,] page, string word, int bits = 8)
    {
        var ink = Ink(word, Start(word)).ToList();
        if (bits == 8) return ink.Count(p => page[p.Row, p.Column] == InkGray) / (double)ink.Count;
        // Black on black shows nothing, so a pixel is left when the paper beside its bar is still white.
        return ink.Count(p => page[p.Row, p.Column] == 0
            && Enumerable.Range(1, 4 * Scale).Any(d => page[p.Row, p.Column - d] == 255 || page[p.Row, p.Column + d] == 255)
            && page[p.Row + Scale, Column(p.Column)] == 255) / (double)ink.Count;

        // The space between two letters, where no ink is.
        static int Column(int column) => (int)((Left + Math.Floor((column / (double)Scale - Left) / Advance) * Advance) * Scale) + 1;
    }

    private static byte[] Scan(
        string text, double right = 0, double up = 0, double size = 1, int bits = 8, bool line = false, int mode = 3)
    {
        int width = Width * Scale, height = Height * Scale;
        var pixels = new byte[width * height];
        Array.Fill(pixels, (byte)255);
        foreach (var (row, column) in Ink(text)) pixels[row * width + column] = InkGray;
        if (line) Array.Fill(pixels, InkGray, LineRow * width, 2 * width);
        var data = bits == 8 ? pixels
            : pixels.Chunk(8).Select(eight => (byte)eight.Select((p, i) => p == 255 ? 0x80 >> i : 0).Sum()).ToArray();
        return RawPdf.FromObjects([
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            $"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 {Width} {Height}] /Contents 4 0 R " +
                "/Resources << /Font << /F1 5 0 R >> /XObject << /Im 6 0 R >> >> >>",
            RawPdf.Stream(string.Create(CultureInfo.InvariantCulture,
                $"q {Width} 0 0 {Height} 0 0 cm /Im Do Q BT {mode} Tr /F1 {Size * size} Tf {Left + right} {Baseline + up} Td ({text}) Tj ET")),
            "<< /Type /Font /Subtype /Type1 /BaseFont /Courier >>",
            RawPdf.Stream(data, $"/Type /XObject /Subtype /Image /Width {width} /Height {height} /ColorSpace /DeviceGray /BitsPerComponent {bits}")]);
    }

    /// <summary>The saved page as mutool draws it, one gray value per pixel of the scan.</summary>
    private static byte[,] DrawnByMutool(PdfDocument document)
    {
        OracleTools.Require(MutoolTextOracle.IsAvailable, "mutool is not on PATH");
        var folder = Directory.CreateTempSubdirectory("excise-scan-ink-");
        try
        {
            string pdf = Path.Combine(folder.FullName, "page.pdf"), picture = Path.Combine(folder.FullName, "page.pgm");
            File.WriteAllBytes(pdf, document.SaveToBytes());
            using var mutool = Process.Start(new ProcessStartInfo("mutool", ["draw", "-q", "-A", "0", "-r", $"{72 * Scale}", "-o", picture, pdf, "1"]) { RedirectStandardError = true })!;
            mutool.StandardError.ReadToEnd();
            mutool.WaitForExit();
            mutool.ExitCode.Should().Be(0);
            var file = File.ReadAllBytes(picture);
            var page = new byte[Height * Scale, Width * Scale];
            Encoding.ASCII.GetString(file, 0, 40).Should().Contain($"{Width * Scale} {Height * Scale}");
            Buffer.BlockCopy(file, file.Length - page.Length, page, 0, page.Length);
            return page;
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }
}
