using System;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using AwesomeAssertions;
using Excise.Avalonia.Controls;
using Excise.App.Tests.Utilities;
using Xunit;

namespace Excise.App.Tests.Controls;

/// <summary>
/// #2289: in single-page view a content change (a <c>RenderVersion</c> bump: an XFA fill, a
/// check box edit) invalidated the page cache and disposed the bitmap the page Image still
/// showed. A layout pass before the new render landed (the user's next click) measured it and
/// threw <see cref="ObjectDisposedException"/> from <c>Image.MeasureOverride</c>.
/// </summary>
[Collection("AvaloniaTests")]
public class SinglePageRedrawTests
{
    [FixedAvaloniaFact]
    public async Task ARedraw_LeavesThePageImageMeasurable_ThenReleasesTheOldBitmapWhenTheNewOneLands()
    {
        var path = Path.Combine(Path.GetTempPath(), $"excise-redraw-{Guid.NewGuid():N}.pdf");
        TestPdfGenerator.CreateMultiPagePdf(path, pageCount: 2);
        var bytes = File.ReadAllBytes(path);
        File.Delete(path);

        var viewer = new PdfViewerControl { ViewMode = PdfViewMode.SinglePage };
        var window = new Window { Content = viewer, Width = 900, Height = 700 };
        window.Show();
        try
        {
            viewer.Document = Excise.Core.Document.PdfDocument.Open(bytes);
            var view = viewer.SinglePagePart;
            var image = view.PdfImage!;
            // The real render, not the composite placeholder: only a cached bitmap is invalidated.
            await PumpUntilAsync(window, () => view.SinglePagePublishCount > 0 && !viewer.IsLoading);
            var before = (WriteableBitmap)image.Source!;
            view.CacheDiagnostics().EntryCount.Should().BeGreaterThan(0, "fixture sanity: the shown page is cached");
            var published = view.SinglePagePublishCount;

            // No await in between: the new render cannot land before the layout pass.
            viewer.RenderVersion++;
            image.InvalidateMeasure();
            var layout = () => window.UpdateLayout();
            layout.Should().NotThrow("the image still shows the page as it was, and must be able to measure it");
            image.Source.Should().BeSameAs(before, "the old page stays on screen until the new render lands");

            await PumpUntilAsync(window, () => view.SinglePagePublishCount > published && !viewer.IsLoading);
            image.Source.Should().NotBeSameAs(before, "the redraw renders the page again rather than serving the old bitmap");
            IsDisposed(before).Should().BeTrue("once off screen the old bitmap is released, not left to the finalizer");
        }
        finally
        {
            window.Close();
        }
    }

    private static bool IsDisposed(Bitmap bitmap)
    {
        try
        {
            _ = bitmap.PixelSize;
            return false;
        }
        catch (ObjectDisposedException)
        {
            return true;
        }
    }

    private static async Task PumpUntilAsync(Window window, Func<bool> condition)
    {
        var sw = Stopwatch.StartNew();
        while (!condition())
        {
            if (sw.Elapsed > TimeSpan.FromSeconds(30))
                throw new TimeoutException("condition not met within 30 s");
            window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            await Task.Delay(25);
        }
    }
}
