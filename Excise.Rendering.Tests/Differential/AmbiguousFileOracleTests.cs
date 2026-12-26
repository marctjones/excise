using AwesomeAssertions;
using AwesomeAssertions.Execution;
using Excise.Core.Document;
using Excise.Core.Redaction;
using Excise.ReferenceTools;
using Excise.Rendering.Verification;
using Excise.TestSupport;
using SkiaSharp;

namespace Excise.Rendering.Tests.Differential;

/// <summary>
/// #2705: PDFs that can be read in more than one way (<see cref="AmbiguousFileFixtures"/>). Excise's
/// picture, text and redaction must agree on one reading, and where other readers show something else,
/// it is written down here.
/// </summary>
/// <remarks>Seen with mutool 1.23.10, Poppler and PDFium on Linux, 24 December 2026.</remarks>
[Trait("Kind", "Oracle")]
public sealed class AmbiguousFileOracleTests : IDisposable
{
    private const string A = AmbiguousFileFixtures.First;
    private const string B = AmbiguousFileFixtures.Second;
    private const int Dpi = 72;

    private readonly string _path = Path.Combine(Path.GetTempPath(), $"excise-ambiguous-{Guid.NewGuid():N}.pdf");

    public void Dispose() => File.Delete(_path);

    /// <summary>File, what Excise shows, and what the readers that differ show.</summary>
    public static TheoryData<string, string, string> Readings => new()
    {
        { "stream-length-too-short", "Alpha Bravo", "" },
        // The standard says to trust the length. MuPDF stops at the first end marker.
        { "stream-length-too-long", "Alpha Bravo", "mutool: Alpha" },
        { "stream-with-two-lengths", "Alpha Bravo", "" },
        { "object-number-used-twice", A, "" },
        // Not in the table means null (7.3.10). Poppler searches the file for it.
        { "object-missing-from-the-table", A, "Poppler: Alpha Bravo" },
        { "two-page-trees-last-table-wins", B, "" },
        { "two-page-trees-end-points-at-the-first", A, "" },
        { "complete-pdf-in-a-stream", A, "" },
        { "two-pdfs-one-after-the-other", A, "" },
        { "object-before-the-header", A, "" },
        // An object after a complete file is ignored, as the other readers ignore it (#2745).
        { "object-after-the-end", A, "" },
    };

    [Theory]
    [MemberData(nameof(Readings))]
    public void PictureAndTextAgree_AndDifferencesFromOtherReadersAreKnown(string name, string excise, string others)
    {
        OracleTools.Require(MutoolReferenceRenderer.IsAvailable, "mutool not installed [requires: tool:mutool]");
        OracleTools.Require(PdftocairoReferenceRenderer.IsAvailable, "pdftocairo not installed [requires: tool:pdftocairo]");
        OracleTools.Require(PdfiumNativeReferenceRenderer.IsAvailable, PdfiumNativeReferenceRenderer.UnavailableReason ?? "PDFium not found");
        var bytes = Build(name);
        File.WriteAllBytes(_path, bytes);

        using (var document = PdfDocument.Open(bytes))
        using (new AssertionScope())
        {
            var page = document.GetPage(1);
            Shown(Draw(page)).Should().Be(excise, "of the picture");
            Words(page.Text).Should().Be(excise, "of the text, which search and redaction use");
            document.LoadWarnings.Any().Should().Be(name == "object-after-the-end", "of the warning");
            if (name == "object-after-the-end")
                document.LoadWarnings.Should().ContainSingle().Which.Should().Contain("after the end");
        }

        var readings = new[]
        {
            ("mutool", Shown(MutoolReferenceRenderer.RenderPage(_path, 1, Dpi)!)),
            ("Poppler", Shown(PdftocairoReferenceRenderer.RenderPage(_path, 1, Dpi)!)),
            ("PDFium", Shown(PdfiumNativeReferenceRenderer.RenderPage(_path, 1, Dpi)!)),
        };
        string.Join(", ", readings.Where(r => r.Item2 != excise).Select(r => $"{r.Item1}: {r.Item2}"))
            .Should().Be(others, "a new difference has to be looked at");
    }

    /// <summary>Each word Excise shows, with the word that is left when it is redacted.</summary>
    public static TheoryData<string, string, string> ShownWords
    {
        get
        {
            var data = new TheoryData<string, string, string>();
            foreach (var (name, shown, _) in Readings.Select(row => row.Data))
            foreach (var word in shown.Split(' '))
                data.Add(name, word, shown.Replace(word, "").Trim());
            return data;
        }
    }

    /// <summary>A redacted word is gone from the whole file, also from a version Excise does not show.</summary>
    [Theory]
    [MemberData(nameof(ShownWords))]
    public void ARedactedWord_IsInNoVersionOfTheSavedFile(string name, string word, string rest)
    {
        OracleTools.Require(PdftotextTextExtractor.IsAvailable, "pdftotext not installed [requires: tool:pdftotext]");
        using var document = PdfDocument.Open(Build(name));

        document.RedactText(word, RedactionOptions.Default);

        var saved = document.SaveToBytes();
        SavedPdfLeakScanner.FindTerm(saved, word).Should().BeEmpty();
        File.WriteAllBytes(_path, saved);
        // Poppler, because MuPDF still stops at the end marker inside "stream-length-too-long".
        Words(PdftotextTextExtractor.ExtractPage(_path, 1)!).Should().Be(rest, "the rest of what was shown stays");
    }

    private static byte[] Build(string name) => AmbiguousFileFixtures.All.Single(f => f.Name == name).Build();

    private static SKBitmap Draw(PdfPage page) =>
        new SkiaRenderer().RenderPage(page, new RenderOptions { Dpi = Dpi, BackgroundColor = SKColors.White });

    private static string Words(string text) => string.Join(' ', new[] { A, B }.Where(text.Contains));

    /// <summary>The words in the picture: the first is drawn near the top, the second below the middle.</summary>
    private static string Shown(SKBitmap picture)
    {
        using (picture)
        {
            var half = picture.Height / 2;
            return string.Join(' ', new[] { (A, 0, half), (B, half, picture.Height) }
                .Where(part => HasInk(picture, part.Item2, part.Item3)).Select(part => part.Item1));
        }
    }

    private static bool HasInk(SKBitmap picture, int top, int bottom)
    {
        for (var y = top; y < bottom; y++)
        for (var x = 0; x < picture.Width; x++)
            if (picture.GetPixel(x, y).Red < 128)
                return true;
        return false;
    }
}
