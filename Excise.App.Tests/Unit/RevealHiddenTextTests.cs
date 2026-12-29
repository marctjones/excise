using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using AwesomeAssertions;
using Excise.Core.Document;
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
/// <see cref="MainWindowViewModel.HiddenTextHighlights"/> when the
/// <see cref="MainWindowViewModel.RevealHiddenText"/> toggle is on.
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
        vm.RevealHiddenText.Should().BeFalse("default off");
        vm.HiddenTextHighlights.Should().BeEmpty("nothing populated until revealed");

        vm.RevealHiddenText = true;
        await WaitForHiddenTextScanAsync(vm, () => vm.HiddenTextHighlights.Count == 1);

        // Assert: the hidden text surfaces, with a non-zero on-screen
        // bounding box so the overlay can actually draw it.
        vm.HiddenTextHighlights.Should().HaveCount(1);
        var h = vm.HiddenTextHighlights[0];
        h.Text.Should().Be("SECRET INFO 12345");
        h.HiddenBy.Should().Contain("filled rectangle");
        h.Bounds.Space.Should().Be(PdfCoordinateSpace.ContentPoints,
            "hidden-text detection reports PDF content bounds; the viewer converts to screen coordinates");
        h.Bounds.UnitsPerPoint.Should().Be(1);
        h.Bounds.Width.Should().BeGreaterThan(0);
        h.Bounds.Height.Should().BeGreaterThan(0);

        // And: flipping off clears the overlay.
        vm.RevealHiddenText = false;
        vm.HiddenTextHighlights.Should().BeEmpty();
    }

    /// <summary>
    /// Excise.Redaction (the redact-a-file workflow and its confidence check) is a lazy
    /// dependency (#341, #1780): building the view model, opening a document and
    /// the structural reveal must not load it; reading the scripted redaction
    /// results must. The last step is the detector's own positive control: a
    /// probe that could not see Excise.Redaction load would make the absence checks
    /// vacuous.
    /// </summary>
    /// <remarks>
    /// "Not loaded" is process-wide state, so it can only be observed in a process
    /// that no earlier test has loaded Excise.Redaction in. The skip says so;
    /// scripts/verify-lazy-startup.sh runs this test alone and treats a skip as
    /// red. Every scan is awaited to completion: a load watch detached when the
    /// toggle returns misses the JIT on the scan's worker thread.
    /// </remarks>
    [FixedAvaloniaFact]
    public async Task ExciseRedaction_IsNotLoadedByStartupOrStructuralReveal_ButIsByScriptedRedactionResults()
    {
        Assert.SkipWhen(IsLoaded("Excise.Redaction"),
            "Excise.Redaction is already loaded by an earlier test in this process, so its absence cannot be " +
            "observed; scripts/verify-lazy-startup.sh runs this test alone in a fresh process and fails on a skip.");

        var path = Path.Combine(Path.GetTempPath(), $"lazy-ocr-{Guid.NewGuid():N}.pdf");
        _tempFiles.Add(path);
        File.WriteAllBytes(path, BuildBadRedactionPdf("SECRET INFO 12345"));

        var vm = MainWindowViewModelTestFactory.Create();
        AssertOcrNotLoaded("building the view model");

        await vm.LoadDocumentHeadlessAsync(path);
        vm.CurrentPageIndex = 0;
        AssertOcrNotLoaded("opening a document");

        vm.RevealHiddenText = true;
        await WaitForHiddenTextScanAsync(vm, () => vm.HiddenTextHighlights.Count == 1);
        AssertOcrNotLoaded("a completed structural hidden-text scan");

        ReadScriptedRedactionResults(vm);
        IsLoaded("Excise.Redaction").Should().BeTrue(
            "the scripted redaction results are typed in Excise.Redaction; if reading them does not " +
            "load it, the absence checks above cannot be trusted");
    }

    // Its own method: JIT-compiling the async test body would load Excise.Redaction
    // before the first absence check if the body named an Excise.Redaction type.
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static void ReadScriptedRedactionResults(MainWindowViewModel vm)
        => vm.LastTextRedactionResults.Should().BeEmpty();

    private static bool IsLoaded(string assemblyName)
        => AppDomain.CurrentDomain.GetAssemblies().Any(a => a.GetName().Name == assemblyName);

    private static void AssertOcrNotLoaded(string after)
    {
        IsLoaded("Excise.Redaction").Should().BeFalse($"{after} must not load Excise.Redaction");
    }

    private static async Task WaitForHiddenTextScanAsync(
        MainWindowViewModel vm,
        Func<bool> predicate)
    {
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (DateTime.UtcNow < deadline)
        {
            if (!vm.IsHiddenTextScanInProgress && predicate())
                return;
            await Task.Delay(25);
        }

        vm.IsHiddenTextScanInProgress.Should().BeFalse("hidden-text scan should complete");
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
