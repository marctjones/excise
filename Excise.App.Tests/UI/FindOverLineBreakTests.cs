using System.Text;
using Excise.App.ViewModels;
using Excise.Content.Text;
using Excise.Core.Document;
using Excise.Redaction;
using Excise.TestSupport;
using AwesomeAssertions;
using Excise.App.Models;
using Excise.App.Services;
using Excise.App.Tests.Utilities;
using Excise.App.Views;
using Excise.Avalonia.Controls;
using Microsoft.Extensions.Logging.Abstractions;
using Avalonia.Controls;
using Xunit;

namespace Excise.App.Tests.UI;

/// <summary>
/// Find over a line break and in right-to-left text: where the highlight lies (#2612), and the
/// phrases that were missed (#2613).
/// </summary>
/// <remarks>
/// The expected places are sums of Helvetica's published widths at 20 pt: A, B, E and X 13.34,
/// C and D 14.44, the space 5.56. A to E are mapped to alef, bet, gimel, dalet and he, and X to
/// U+FFFF, which XeLaTeX writes for a glyph its font lacks.
/// </remarks>
public sealed class FindOverLineBreakTests : IDisposable
{
    private readonly ShownWindowTracker _windows = new();
    private readonly string _path = Path.Combine(Path.GetTempPath(), $"excise-2612-{Guid.NewGuid():N}.pdf");

    public void Dispose()
    {
        _windows.Dispose();
        File.Delete(_path);
    }

    [Fact]
    public void AWrappedPhrase_HasABoxOnEachLine()
    {
        var hit = Find("1 0 0 1 72 700 Tm (AAA BBB) Tj 1 0 0 1 72 676 Tm (CCC DDD) Tj", "BBB CCC", hebrew: false);
        Boxes(hit).Should().Equal((118, 158, 700), (72, 115, 676));
    }

    [Fact]
    public void AHebrewPhraseOnOneLine_IsCoveredFromEndToEnd()
    {
        Boxes(Find(TwoLines, "אאא בבב")).Should().Equal((214, 300, 700));
    }

    [Fact]
    public void AWrappedHebrewPhrase_HasABoxOnEachLine()
    {
        Boxes(Find(TwoLines, "בבב גגג")).Should().Equal((214, 254, 700), (257, 300, 676));
    }

    [Theory]
    [InlineData("1 0 0 1 214 700 Tm (BBB AAA) Tj 1 0 0 1 208 676 Tm (XDDD CCC) Tj", "בבב גגג")] // the full stop of the second line
    [InlineData("1 0 0 1 200 700 Tm (XBBB AAA) Tj 1 0 0 1 208 676 Tm (DDD CCC) Tj", "בבב גגג")] // of the first
    [InlineData("1 0 0 1 200 700 Tm (BBB XAAA) Tj", "אאא בבב")]
    public void AGlyphTheFontLacks_DoesNotPartAPhrase(string content, string phrase)
    {
        Find(content, phrase);
    }

    [Fact]
    public void AWordEndDrawnAfterTheRestOfItsLine_DoesNotPartAPhrase()
    {
        // LibreOffice draws an accented word's end last: "אאא", "גג", and then the "ה" of "אאאה".
        const string content = "1 0 0 1 300 700 Tm (AAA) Tj 1 0 0 1 252 700 Tm (CC) Tj 1 0 0 1 286.66 700 Tm (E) Tj "
            + "1 0 0 1 296.68 676 Tm (DDD) Tj";
        Boxes(Find(content, "גג דדד")).Should().Equal((252, 281, 700), (297, 340, 676));
        Boxes(Find(content, "אאאה גג")).Should().Equal((252, 340, 700));

        // What Find shows is what redaction removes.
        using var doc = PdfDocument.Open(new MemoryStream(Page(content, hebrew: true)));
        doc.RedactText("אאאה גג", RedactionOptions.Default);
        var left = Encoding.Latin1.GetString(doc.GetPage(1).GetContentStreamBytes());
        left.Should().Contain("DDD").And.NotContainAny("AAA", "CC", "(E)");
        var saved = string.Concat(SavedPdfLeakScanner.StreamBodies(doc.SaveToBytes()));
        saved.Should().Contain("DDD").And.NotContainAny("AAA", "(CC)", "(E)");
    }

    [FixedAvaloniaFact]
    public async Task TheCurrentMatch_IsMarkedOnBothLinesInTheWindow()
    {
        File.WriteAllBytes(_path, Page(TwoLines, hebrew: true));
        var vm = MainWindowViewModelTestFactory.Create();
        var window = _windows.Show(new MainWindow { DataContext = vm, Width = 1280, Height = 900 });
        await vm.LoadDocumentAsync(_path);
        var viewer = window.FindControl<PdfViewerControl>("PdfViewerControl")!;
        vm.Search.SearchText = "בבב גגג";

        var deadline = DateTime.UtcNow.AddSeconds(20);
        IReadOnlyList<PdfSearchHighlight> Continuous() => viewer.ContinuousPart.ContinuousSlots?[0].SearchRects ?? [];
        while (DateTime.UtcNow < deadline && Continuous().Count < 2)
            await Task.Delay(50);

        var shown = Continuous();
        shown.Should().HaveCount(2).And.OnlyContain(h => h.IsCurrent);
        shown[1].Y.Should().BeGreaterThan(shown[0].Y + shown[0].Height * 0.5, "the second line is below the first");
        shown[1].X.Should().BeGreaterThan(shown[0].X, "it starts at the right");
    }

    // Drawn from left to right, both ending at the right at about x = 300: "אאא בבב", "גגג דדד".
    private const string TwoLines = "1 0 0 1 214 700 Tm (BBB AAA) Tj 1 0 0 1 208 676 Tm (DDD CCC) Tj";

    private static SearchMatch Find(string content, string phrase, bool hebrew = true)
    {
        using var doc = PdfDocument.Open(new MemoryStream(Page(content, hebrew)));
        return new PdfSearchService(NullLogger<PdfSearchService>.Instance)
            .SearchInPage(doc.GetPage(1), phrase, MatchRules.Default).Should().ContainSingle().Subject;
    }

    /// <summary>Each line's left, right and baseline, which lies inside its box.</summary>
    private static IEnumerable<(int Left, int Right, int Baseline)> Boxes(SearchMatch hit) =>
        hit.FurtherLines.Select(b => (b.Left, b.Right, b.Bottom, b.Top))
            .Prepend((Left: hit.X, Right: hit.X + hit.Width, Bottom: hit.Y, Top: hit.Y + hit.Height))
            .Select(b => ((int)Math.Round(b.Left), (int)Math.Round(b.Right),
                new[] { 700, 676 }.Single(y => b.Bottom <= y && y + 5 < b.Top)));

    private static byte[] Page(string content, bool hebrew)
    {
        const string map = "/CIDInit /ProcSet findresource begin 12 dict begin begincmap /CMapName /T def /CMapType 2 def "
            + "1 begincodespacerange <00> <FF> endcodespacerange 7 beginbfchar <20> <0020> "
            + "<41> <05D0> <42> <05D1> <43> <05D2> <44> <05D3> <45> <05D4> <58> <FFFF> endbfchar endcmap end end";
        content = $"BT /F1 20 Tf {content} ET";
        return RawPdf.FromObjects([
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Contents 4 0 R /Resources << /Font << "
                + "/F1 5 0 R >> >> >>",
            RawPdf.Stream(content),
            $"<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica {(hebrew ? "/ToUnicode 6 0 R" : "")} >>",
            RawPdf.Stream(map),
        ], version: "1.4");
    }
}
