using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using AwesomeAssertions;
using Excise.Core.Document;
using Excise.TestSupport;
using Excise.App.Models;
using Excise.Avalonia.Controls;
using Excise.App.Tests.Utilities;
using Excise.App.ViewModels;
using Xunit;

namespace Excise.App.Tests.Unit;

/// <summary>
/// Integration test for the "Reveal Hidden Text" audit feature:
/// given a PDF with text occluded by a black rectangle (the classic
/// bad-redaction pattern), verify the ViewModel surfaces it through
/// <see cref="HiddenTextRevealViewModel.HiddenTextHighlights"/> when the
/// <see cref="HiddenTextRevealViewModel.RevealHiddenText"/> toggle is on.
/// </summary>
[Collection("AvaloniaTests")]
public class RevealHiddenTextTests : IDisposable
{
    private readonly List<string> _tempFiles = new();

    public void Dispose()
    {
        foreach (var f in _tempFiles)
            if (File.Exists(f)) try { File.Delete(f); } catch { }
    }

    [FixedAvaloniaFact]
    public async Task RevealToggle_FlushesHighlightsForHiddenText()
    {
        // Arrange: build a PDF with "SECRET INFO 12345" covered by a
        // black rectangle drawn on top (classic bad redaction).
        var path = Path.Combine(Path.GetTempPath(), $"reveal-test-{Guid.NewGuid():N}.pdf");
        _tempFiles.Add(path);
        File.WriteAllBytes(path, BuildBadRedactionPdf("SECRET INFO 12345"));

        var vm = MainWindowViewModelTestFactory.Create();

        // Act: simulate the user's workflow — load the PDF, flip the toggle.
        await vm.LoadDocumentHeadlessAsync(path);
        vm.CurrentPageIndex = 0;
        vm.HiddenText.RevealHiddenText.Should().BeFalse("default off");
        vm.HiddenText.HiddenTextHighlights.Should().BeEmpty("nothing populated until revealed");

        vm.HiddenText.RevealHiddenText = true;
        await WaitForHiddenTextScanAsync(vm, () => vm.HiddenText.HiddenTextHighlights.Count == 1);

        // Assert: the hidden text surfaces, with a non-zero on-screen
        // bounding box so the overlay can actually draw it.
        vm.HiddenText.HiddenTextHighlights.Should().HaveCount(1);
        var h = vm.HiddenText.HiddenTextHighlights[0];
        h.Text.Should().Be("SECRET INFO 12345");
        h.HiddenBy.Should().Contain("filled rectangle");
        h.Bounds.Space.Should().Be(PdfCoordinateSpace.ContentPoints,
            "hidden-text detection reports PDF content bounds; the viewer converts to screen coordinates");
        h.Bounds.UnitsPerPoint.Should().Be(1);
        h.Bounds.Width.Should().BeGreaterThan(0);
        h.Bounds.Height.Should().BeGreaterThan(0);

        // And: flipping off clears the overlay.
        vm.HiddenText.RevealHiddenText = false;
        vm.HiddenText.HiddenTextHighlights.Should().BeEmpty();
    }

    private static async Task WaitForHiddenTextScanAsync(
        MainWindowViewModel vm,
        Func<bool> predicate)
    {
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (DateTime.UtcNow < deadline)
        {
            if (!vm.HiddenText.IsHiddenTextScanInProgress && predicate())
                return;
            await Task.Delay(25);
        }

        vm.HiddenText.IsHiddenTextScanInProgress.Should().BeFalse("hidden-text scan should complete");
        predicate().Should().BeTrue("hidden-text scan should publish expected results");
    }

    /// <summary>
    /// Minimal PDF with a line of text plus a black rectangle drawn
    /// on top covering the text bbox. Serves as a deterministic bad-
    /// redaction fixture for the reveal test.
    /// </summary>
    internal static byte[] BuildBadRedactionPdf(string secretText)
    {
        double textX = 100, textY = 700;
        double rectLeft = textX - 4;
        double rectBottom = textY - 4;
        // The eight-point estimate is intentionally conservative for the
        // Helvetica text advance, so include a right-side margin as well as
        // the existing left-side margin.  The hidden-text detector now reports
        // the exact glyph run that the overlay covers; without this margin the
        // last glyph of this synthetic "whole secret" fixture is uncovered.
        double rectWidth = secretText.Length * 8 + 16;
        double rectHeight = 14;

        var body =
            $"BT /F1 14 Tf {textX} {textY} Td ({secretText}) Tj ET\n" +
            $"q 0 0 0 rg {rectLeft} {rectBottom} {rectWidth} {rectHeight} re f Q";

        return RawPdf.FromObjects([
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Contents 4 0 R /Resources << /Font << "
                + "/F1 5 0 R >> >> >>",
            RawPdf.Stream(body),
            "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>",
        ], version: "1.4");
    }
}
