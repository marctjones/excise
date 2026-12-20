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
}
