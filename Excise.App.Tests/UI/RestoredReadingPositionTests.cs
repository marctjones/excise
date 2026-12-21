using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls;
using AwesomeAssertions;
using Excise.App.Models;
using Excise.App.Tests.Utilities;
using Excise.App.Tests.Utilities.Fakes;
using Excise.App.Views;
using Excise.Avalonia.Controls;

namespace Excise.App.Tests.UI;

/// <summary>
/// #2393: reopening a document at its saved page and a deeper saved zoom must land on that
/// page and draw it. The restore applies the zoom and the page in one turn, before the
/// continuous view has laid out at the new zoom.
/// </summary>
public sealed class RestoredReadingPositionTests
{
    [FixedAvaloniaFact(Timeout = 60000)]
    public async Task Reopen_AtASavedDeepPageAndZoom_ScrollsToThatPage_AndDrawsIt()
    {
        var pdf = Path.Combine(Path.GetTempPath(), $"excise-restore-{Guid.NewGuid():N}.pdf");
        TestPdfGenerator.CreateMultiPagePdf(pdf, pageCount: 60);
        var settings = new WindowSettings();
        settings.DocumentStates.Add(new WindowSettings.DocumentState
        {
            FilePath = pdf,
            LastPageIndex = 40,
            ZoomLevel = 1.7108,
        });
        var vm = MainWindowViewModelTestFactory.Create(
            thumbnailPrewarmEnabled: false, settingsStore: new InMemorySettingsStore(settings));
        var window = new MainWindow { DataContext = vm, Width = 1280, Height = 900 };
        window.Show();
        try
        {
            await UiWait.WindowReadyAsync(window);
            vm.ApplyContinuousScrollPreference(true);
            await vm.LoadDocumentAsync(pdf);

            var viewer = window.FindControl<PdfViewerControl>("PdfViewerControl")!;
            var view = viewer.ContinuousPart;
            await UiWait.UntilAsync(() => view.ContinuousSlots is { Count: 60 }, window);
            await UiWait.UntilAsync(() => false, window, TimeSpan.FromSeconds(3));   // let the restore settle

            vm.CurrentPage.Should().Be(41);
            vm.ZoomLevel.Should().BeApproximately(1.7108, 1e-6);
            var slots = view.ContinuousSlots!;
            var offsetY = view.ContinuousScrollViewer.Offset.Y;
            PdfViewerControl.FindTopVisibleContinuousPage(slots, offsetY + 1)
                .Should().Be(41, $"the scroll position must show the restored page (offset {offsetY:F0}, page top {slots[40].TopDip:F0}, extent {view.ContinuousScrollViewer.Extent.Height:F0})");

            (await UiWait.UntilAsync(() => slots[40].Bitmap != null, window, TimeSpan.FromSeconds(10)))
                .Should().BeTrue("the restored page must draw without a scroll or zoom to nudge it");
        }
        finally
        {
            window.Close();
            TestPdfGenerator.CleanupTestFile(pdf);
        }
    }

    [FixedAvaloniaFact(Timeout = 60000)]
    public async Task PageJump_InASettledDocumentOfMixedPageSizes_LandsAtOnce()
    {
        // #2416: the #2393 fix deferred every jump by a dispatcher pass when the scroller's
        // extent differed from the slot sum, which it always does for mixed page sizes (the
        // panel estimates it). A jump in a settled layout must land in the same turn.
        var pdf = Path.Combine(Path.GetTempPath(), $"excise-mixed-{Guid.NewGuid():N}.pdf");
        File.WriteAllBytes(pdf, MixedSizePdf(40));
        var vm = MainWindowViewModelTestFactory.Create(thumbnailPrewarmEnabled: false);
        var window = new MainWindow { DataContext = vm, Width = 1280, Height = 900 };
        window.Show();
        try
        {
            await UiWait.WindowReadyAsync(window);
            vm.ApplyContinuousScrollPreference(true);
            await vm.LoadDocumentAsync(pdf);
            var view = window.FindControl<PdfViewerControl>("PdfViewerControl")!.ContinuousPart;
            await UiWait.UntilAsync(() => view.ContinuousSlots is { Count: 40 }, window);
            await UiWait.UntilAsync(() => false, window, TimeSpan.FromSeconds(1));

            foreach (var index in new[] { 9, 24, 3 })
            {
                vm.Navigation.GoToPage(index);
                view.ContinuousScrollViewer.Offset.Y.Should().BeApproximately(
                    view.ContinuousSlots![index].TopDip, 1.0, $"the jump to page {index + 1} lands without waiting for a layout pass");
                await UiWait.UntilAsync(() => false, window, TimeSpan.FromMilliseconds(200));
            }
        }
        finally
        {
            window.Close();
            TestPdfGenerator.CleanupTestFile(pdf);
        }
    }

    /// <summary>Pages alternating between letter, A4 landscape and a small card, each with a line of text.</summary>
    private static byte[] MixedSizePdf(int pages)
    {
        var sizes = new[] { (612, 792), (842, 595), (300, 420) };
        var objects = new System.Collections.Generic.List<string>();
        var kids = string.Join(" ", Enumerable.Range(0, pages).Select(i => $"{4 + (2 * i)} 0 R"));
        objects.Add("<< /Type /Catalog /Pages 2 0 R >>");
        objects.Add($"<< /Type /Pages /Kids [{kids}] /Count {pages} >>");
        objects.Add("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>");
        for (var i = 0; i < pages; i++)
        {
            var (w, h) = sizes[i % sizes.Length];
            objects.Add($"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 {w} {h}] /Resources << /Font << /F1 3 0 R >> >> /Contents {5 + (2 * i)} 0 R >>");
            var content = $"BT /F1 18 Tf 40 {h - 60} Td (Page {i + 1}) Tj ET";
            objects.Add($"<< /Length {content.Length} >>\nstream\n{content}\nendstream");
        }

        var sb = new System.Text.StringBuilder("%PDF-1.4\n");
        var offsets = new System.Collections.Generic.List<int>();
        for (var n = 0; n < objects.Count; n++)
        {
            offsets.Add(sb.Length);
            sb.Append($"{n + 1} 0 obj\n{objects[n]}\nendobj\n");
        }

        var xref = sb.Length;
        sb.Append($"xref\n0 {objects.Count + 1}\n0000000000 65535 f \n");
        foreach (var offset in offsets)
            sb.Append($"{offset:D10} 00000 n \n");
        sb.Append($"trailer\n<< /Size {objects.Count + 1} /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF\n");
        return System.Text.Encoding.ASCII.GetBytes(sb.ToString());
    }
}
