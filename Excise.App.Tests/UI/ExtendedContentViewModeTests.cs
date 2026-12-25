using System.IO;
using System.Linq;
using System.Threading.Tasks;
using AwesomeAssertions;
using Avalonia.LogicalTree;
using Excise.App.ViewModels;
using Excise.App.Views;
using Excise.Avalonia.Controls;
using Excise.Core.Document;
using Excise.Rendering;
using Excise.TestSupport;
using SkiaSharp;
using Xunit;

namespace Excise.App.Tests.UI;

/// <summary>
/// #2088: the default view follows ISO 32000-2 §14.6, View ▸ Show Extended Layer Content also
/// paints what MuPDF and Ghostscript paint, and redaction mode ALWAYS paints the extended view,
/// whatever the toggle says. The fixture's form opens with a stray <c>EMC</c>, so HIDDENSECRET
/// is hidden under §14.6 and painted by MuPDF. A reviewer marking redactions must see it.
/// Checked through the real window: the viewer's own single-page render options, as bound
/// from the view model, rendered and measured.
/// </summary>
public sealed class ExtendedContentViewModeTests : IDisposable
{
    private const int Dpi = 72;
    private readonly ShownWindowTracker _windows = new();
    private readonly string _path = Path.Combine(Path.GetTempPath(), $"excise-2088-{Guid.NewGuid():N}.pdf");

    public void Dispose()
    {
        _windows.Dispose();
        File.Delete(_path);
    }

    private async Task<(MainWindow Window, MainWindowViewModel Vm, PdfViewerControl Viewer)> OpenAsync()
    {
        File.WriteAllBytes(_path, UnbalancedFormMarkedContentFixtures.StrayEmc());
        var vm = MainWindowViewModelTestFactory.Create(thumbnailPrewarmEnabled: false);
        var window = _windows.Show(new MainWindow { DataContext = vm, Width = 1280, Height = 900 });
        await vm.LoadDocumentAsync(_path);
        window.UpdateLayout();
        var viewer = window.GetLogicalDescendants().OfType<PdfViewerControl>().Single();
        return (window, vm, viewer);
    }

    /// <summary>Ink in the HIDDENSECRET row, rendered with the options the viewer would use.</summary>
    private int HiddenSecretInk(PdfViewerControl viewer)
    {
        var row = UnbalancedFormMarkedContentFixtures.StrayEmcRows.Single(r => r.Text == "HIDDENSECRET");
        var options = viewer.SinglePagePart.SinglePageRenderOptionsForTests(Dpi) with { AntiAlias = false };
        using var doc = PdfDocument.Open(File.ReadAllBytes(_path));
        using var bitmap = new SkiaRenderer().RenderPage(doc.GetPage(1), options);
        int top = (int)(792 - row.PdfY - 11), bottom = (int)(792 - row.PdfY + 3), ink = 0;
        for (var y = top; y < bottom; y++)
            for (var x = 95; x < 260; x++)
            {
                var p = bitmap.GetPixel(x, y);
                if (p.Red < 128 && p.Green < 128 && p.Blue < 128) ink++;
            }
        return ink;
    }

    [FixedAvaloniaFact(Timeout = 30000)]
    public async Task RedactionMode_RendersTheExtendedView_EvenWithTheToggleOff()
    {
        var (window, vm, viewer) = await OpenAsync();

        vm.IsExtendedContentViewEnabled.Should().BeFalse("the default view is the spec reading");
        viewer.ShowExtendedOptionalContent.Should().BeFalse();
        HiddenSecretInk(viewer).Should().Be(0, "§14.6 ignores the form's stray EMC, so the span stays hidden");

        vm.ToggleRedactionModeCommand.Execute().Subscribe();
        window.UpdateLayout();
        vm.IsRedactionMode.Should().BeTrue();
        vm.IsExtendedContentViewEnabled.Should().BeFalse("redaction mode does not change the user's choice");
        viewer.ShowExtendedOptionalContent.Should().BeTrue("redaction mode forces the extended view");
        HiddenSecretInk(viewer).Should().BeGreaterThan(50,
            "a reviewer marking redactions must see text MuPDF and Ghostscript show a recipient");

        vm.ToggleRedactionModeCommand.Execute().Subscribe();
        window.UpdateLayout();
        viewer.ShowExtendedOptionalContent.Should().BeFalse("leaving redaction mode returns to the user's choice");
        HiddenSecretInk(viewer).Should().Be(0);
    }

    /// <summary>Ink in the HIDDENSECRET row of the bitmap the single-page view is SHOWING.</summary>
    private static int DisplayedHiddenSecretInk(PdfViewerControl viewer) => DisplayedInk(viewer, "HIDDENSECRET");

    private static int DisplayedInk(PdfViewerControl viewer, string text)
    {
        if (viewer.SinglePagePart.PdfImage?.Source is not global::Avalonia.Media.Imaging.WriteableBitmap shown)
            return -1;
        var row = UnbalancedFormMarkedContentFixtures.StrayEmcRows.Single(r => r.Text == text);
        global::Avalonia.Platform.ILockedFramebuffer fb;
        try { fb = shown.Lock(); }
        // A settings change drops the single-page cache, the shown bitmap with it, before the
        // new render is published (as OnRenderVersionChanged does): not re-rendered yet.
        catch (ObjectDisposedException) { return -1; }
        using var _ = fb;
        var scale = fb.Size.Height / 792.0;
        int top = (int)((792 - row.PdfY - 11) * scale), bottom = (int)((792 - row.PdfY + 3) * scale);
        int left = (int)(95 * scale), right = Math.Min(fb.Size.Width, (int)(260 * scale)), ink = 0;
        var line = new byte[fb.RowBytes];
        for (var y = Math.Max(0, top); y < Math.Min(fb.Size.Height, bottom); y++)
        {
            System.Runtime.InteropServices.Marshal.Copy(fb.Address + y * fb.RowBytes, line, 0, fb.RowBytes);
            for (var x = left; x < right; x++)
                if (line[x * 4] < 128 && line[x * 4 + 1] < 128 && line[x * 4 + 2] < 128) ink++;
        }
        return ink;
    }

    private static async Task<int> ShownInkOnceSettledAsync(
        MainWindow window, PdfViewerControl viewer, Func<int, bool> until)
    {
        var deadline = Environment.TickCount64 + 15000;
        int ink;
        while (true)
        {
            window.UpdateLayout();
            ink = DisplayedHiddenSecretInk(viewer);
            if (ink >= 0 && !viewer.IsLoading && until(ink))
                return ink;
            if (Environment.TickCount64 > deadline)
                return ink;
            await Task.Delay(50);
        }
    }

    [FixedAvaloniaFact(Timeout = 60000)]
    public async Task TheDisplayedPage_ShowsTheExtendedView_OnceRedactionModeIsEntered()
    {
        // The page is first shown (and cached) in single-page view under the spec reading.
        // Entering redaction mode must re-render it, not reuse that cached bitmap.
        var (window, vm, viewer) = await OpenAsync();
        vm.ViewMode = PdfViewMode.SinglePage;
        (await ShownInkOnceSettledAsync(window, viewer, _ => DisplayedInk(viewer, "VISIBLE") > 20)).Should().Be(0,
            "the default view hides HIDDENSECRET (§14.6)");
        DisplayedInk(viewer, "VISIBLE").Should().BeGreaterThan(20, "the measurement must see the row that always paints");

        vm.ToggleRedactionModeCommand.Execute().Subscribe();
        (await ShownInkOnceSettledAsync(window, viewer, ink => ink > 20)).Should().BeGreaterThan(20,
            "in redaction mode the page on screen must show what MuPDF shows a recipient");

        vm.ToggleRedactionModeCommand.Execute().Subscribe();
        vm.ViewMode = PdfViewMode.SinglePage;
        (await ShownInkOnceSettledAsync(window, viewer, ink => ink == 0)).Should().Be(0,
            "leaving redaction mode returns the page on screen to the spec reading");
    }

    [FixedAvaloniaFact(Timeout = 30000)]
    public async Task APendingMark_ForcesTheExtendedView_OutsideRedactionMode()
    {
        // Redact Selection marks without entering redaction mode, and marks outlive the
        // mode: while any mark is pending, it is under review.
        var (window, vm, viewer) = await OpenAsync();
        vm.IsRedactionMode.Should().BeFalse();
        vm.RedactionWorkflow.MarkArea(PdfPageRect.VisualPoints(1, 100, 88, 100, 14), "HIDDENSECRET");
        window.UpdateLayout();
        viewer.ShowExtendedOptionalContent.Should().BeTrue("a pending mark is a redaction under review");
        HiddenSecretInk(viewer).Should().BeGreaterThan(50);

        vm.RedactionWorkflow.ClearPending();
        window.UpdateLayout();
        viewer.ShowExtendedOptionalContent.Should().BeFalse("with no mark pending, the user's choice decides");
    }

    [FixedAvaloniaFact(Timeout = 30000)]
    public async Task AFirstMark_DrawsTheContinuousPagesAgain()
    {
        // #2738: the change of view threw the drawn pages away, and nothing asked for new ones.
        var (window, vm, viewer) = await OpenAsync();
        viewer.ViewMode.Should().Be(PdfViewMode.Continuous);
        var pages = viewer.ContinuousPart;
        (await UiWait.UntilAsync(() => pages.ContinuousRenderCompletedCount > 0 && pages.ContinuousInFlightCount == 0, window))
            .Should().BeTrue();
        var before = pages.ContinuousRenderCompletedCount;

        vm.RedactionWorkflow.MarkArea(PdfPageRect.VisualPoints(1, 100, 88, 100, 14), "HIDDENSECRET");

        (await UiWait.UntilAsync(() => pages.ContinuousRenderCompletedCount > before, window)).Should().BeTrue();
    }

    [FixedAvaloniaFact(Timeout = 30000)]
    public async Task TheViewMenuToggle_RendersTheExtendedView_AndRedactionModeKeepsIt()
    {
        var (window, vm, viewer) = await OpenAsync();
        var item = window.GetLogicalDescendants().OfType<global::Avalonia.Controls.MenuItem>()
            .Single(m => m.Name == "ViewExtendedContentMenuItem");

        item.Command!.Execute(null);
        window.UpdateLayout();
        vm.IsExtendedContentViewEnabled.Should().BeTrue();
        viewer.ShowExtendedOptionalContent.Should().BeTrue("the toggle must reach the viewer");
        HiddenSecretInk(viewer).Should().BeGreaterThan(50);

        vm.ToggleRedactionModeCommand.Execute().Subscribe();
        vm.ToggleRedactionModeCommand.Execute().Subscribe();
        window.UpdateLayout();
        viewer.ShowExtendedOptionalContent.Should().BeTrue("entering and leaving redaction mode keeps the user's choice");
    }
}
