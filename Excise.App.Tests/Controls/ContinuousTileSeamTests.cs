using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.VisualTree;
using AwesomeAssertions;
using Excise.Avalonia.Controls;
using Excise.Content;
using Excise.Core.Document;
using Excise.Core.Graphics;
using Xunit;

namespace Excise.App.Tests.Controls;

/// <summary>
/// A page scrolled into view piece by piece is put together from pieces drawn at different times. Where two of
/// them meet, nothing of the page may be missing (#2751).
/// </summary>
[Collection("AvaloniaTests")]
public class ContinuousTileSeamTests
{
    [FixedAvaloniaTheory(Timeout = 90000)]
    [InlineData(96.4 / 96)] // no whole number of dots per inch
    [InlineData(2.6)] // past the highest resolution, where a piece of 256 is 246.15 pixels high
    public async Task ScrollingDownATallPage_LeavesNoStripOut(double zoom)
    {
        const double every = 9, height = 167 * every; // points between two lines, and of the page
        using var stream = new MemoryStream();
        using (var document = PdfDocument.CreateNew())
        {
            using (var g = document.Pages.AddBlank(612, height).GetGraphics())
                for (var y = every; y < height; y += every)
                    g.DrawLine(0, y, 612, y, new PdfPen(PdfColor.Black, 1));
            document.Save(stream);
        }
        var (window, viewer, items) =
            ContinuousTileEvictionCompositeTests.ShowContinuousViewerWithoutSinglePageRender(stream.ToArray());
        try
        {
            viewer.ZoomLevel = zoom;
            await ContinuousTileEvictionCompositeTests.WaitForSettledCompositeAsync(window, viewer, items, 1);
            var slot = items.ItemsSource!.Cast<PdfPageSlot>().Single();
            var apart = every / 72 * 96;
            var pixelsApart = apart * zoom;
            for (var top = 0; top <= height / 72 * 96 * zoom; top += 150)
            {
                viewer.ContinuousPart.ContinuousScrollViewer!.Offset = new Vector(0, top);
                var bitmap = await ContinuousTileEvictionCompositeTests.WaitForSettledCompositeAsync(window, viewer, items, 1);
                var pixels = ContinuousTileEvictionCompositeTests.PixelCopy.Of(bitmap);
                bool Dark(int y) => pixels.Bgra[((y * pixels.Width) + (pixels.Width / 2)) * 4] < 128;
                var lines = Enumerable.Range(1, pixels.Height - 1).Where(y => Dark(y) && !Dark(y - 1)).ToList();
                lines.Count.Should().BeGreaterThan(10);
                lines.Zip(lines.Skip(1), (a, b) => (double)(b - a)).Should()
                    .OnlyContain(gap => Math.Abs(gap - pixelsApart) < 2, "scrolled to {0}", top);

                // And the picture is where the page has it.
                var firstLine = (slot.TileDisplayY + (lines[0] * slot.TileDisplayHeight / pixels.Height)) / zoom;
                (Math.Abs(firstLine - (Math.Round(firstLine / apart) * apart))).Should().BeLessThan(2, "scrolled to {0}", top);
            }
        }
        finally
        {
            window.Close();
            viewer.Document?.Dispose();
        }
    }

    [FixedAvaloniaTheory(Timeout = 90000)]
    [InlineData(1, 1)]
    [InlineData(1.337, 1)]
    [InlineData(1.337, 2)]
    [InlineData(1.337, 1.25)]
    [InlineData(0.62, 2)]
    public async Task ThePicture_IsShownPixelForPixel(double zoom, double scaling)
    {
        var (window, viewer, items) = ContinuousTileEvictionCompositeTests.ShowContinuousViewer(pageCount: 1);
        try
        {
            window.SetRenderScaling(scaling);
            viewer.ZoomLevel = zoom;
            var bitmap = await ContinuousTileEvictionCompositeTests.WaitForSettledCompositeAsync(window, viewer, items, 1);
            var slot = items.ItemsSource!.Cast<PdfPageSlot>().Single();
            (slot.TileDisplayWidth * scaling).Should().BeApproximately(bitmap.PixelSize.Width, 1e-6);
            (slot.TileDisplayHeight * scaling).Should().BeApproximately(bitmap.PixelSize.Height, 1e-6);
            var image = items.GetVisualDescendants().OfType<Image>().Single(i => ReferenceEquals(i.Source, bitmap));
            (image.Bounds.Width * scaling).Should().BeApproximately(bitmap.PixelSize.Width, 1e-6);
            (image.Bounds.Height * scaling).Should().BeApproximately(bitmap.PixelSize.Height, 1e-6);
        }
        finally
        {
            window.Close();
            viewer.Document?.Dispose();
        }
    }

    [FixedAvaloniaTheory(Timeout = 90000)]
    [InlineData(96.4 / 96)]
    [InlineData(1.337)]
    [InlineData(0.75)]
    [InlineData(2.6)]
    public async Task ADarkPage_HasNoLighterRowWherePiecesMeet(double zoom)
    {
        using var stream = new MemoryStream();
        using (var document = PdfDocument.CreateNew())
        {
            using (var g = document.Pages.AddBlank(612, 3000).GetGraphics())
                g.DrawRectangle(-10, -10, 632, 3020, PdfBrush.Black);
            document.Save(stream);
        }
        var (window, viewer, items) =
            ContinuousTileEvictionCompositeTests.ShowContinuousViewerWithoutSinglePageRender(stream.ToArray());
        try
        {
            viewer.ZoomLevel = zoom;
            await ContinuousTileEvictionCompositeTests.WaitForSettledCompositeAsync(window, viewer, items, 1);
            for (var top = 0; top <= 3000 * zoom; top += 150)
            {
                viewer.ContinuousPart.ContinuousScrollViewer!.Offset = new Vector(0, top);
                var bitmap = await ContinuousTileEvictionCompositeTests.WaitForSettledCompositeAsync(window, viewer, items, 1);
                var pixels = ContinuousTileEvictionCompositeTests.PixelCopy.Of(bitmap);
                // The page's own last row may be part paper.
                Enumerable.Range(0, pixels.Height - 1)
                    .Select(y => (Row: y, Blue: pixels.Bgra[((y * pixels.Width) + (pixels.Width / 2)) * 4], Alpha: pixels.Bgra[(((y * pixels.Width) + (pixels.Width / 2)) * 4) + 3]))
                    .Where(pixel => pixel.Blue > 8 || pixel.Alpha < 247).Should().BeEmpty("scrolled to {0}", top);
            }
        }
        finally
        {
            window.Close();
            viewer.Document?.Dispose();
        }
    }
}
