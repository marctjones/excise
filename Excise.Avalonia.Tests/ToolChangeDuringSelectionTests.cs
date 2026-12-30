using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using AwesomeAssertions;
using Excise.Avalonia.Controls;
using Excise.Core.Document;
using Excise.Drawing;
using Excise.Fonts;

namespace Excise.Avalonia.Tests;

/// <summary>
/// A shortcut can change the tool while text is being selected with no tool active. The drag's release
/// then belongs to neither tool, and the next drag is the new tool's alone.
/// </summary>
public class ToolChangeDuringSelectionTests
{
    [Fact]
    public async Task TheNextToolsDrag_DoesNotSelectText() =>
        await HeadlessSessionGuard.Session().Dispatch(() =>
        {
            using var document = PdfDocument.Open(LinesOfText());
            var viewer = new PdfViewerControl { ZoomLevel = 1, ViewMode = PdfViewMode.Continuous };
            var window = new Window { Width = 800, Height = 600, Content = viewer };
            window.Show();
            viewer.Document = document;
            WaitForPage(window, viewer);
            var marked = 0;
            viewer.RedactionDrawn += (_, _) => marked++;
            var onText = new Point(200, 66);
            var moved = new Vector(100, 90);

            window.MouseDown(onText, MouseButton.Left);
            window.MouseMove(onText + moved);
            viewer.ContinuousPart.SelectionEnds().Should().NotBeNull("the press has to land on text for this test to mean anything");
            viewer.InteractionMode = InteractionMode.Redaction;
            window.MouseUp(onText + moved, MouseButton.Left);
            WaitForPage(window, viewer);
            viewer.ViewMode.Should().Be(PdfViewMode.Continuous, "marking works in the scrolling view");
            var selected = viewer.ContinuousPart.SelectionEnds();

            window.MouseDown(onText, MouseButton.Left);
            window.MouseMove(onText + moved);
            window.MouseUp(onText + moved, MouseButton.Left);

            marked.Should().Be(1);
            viewer.ContinuousPart.SelectionEnds().Should().Be(selected, "a drag with a tool selects no text");
            window.Close();
            return true;
        }, TestContext.Current.CancellationToken);

    private static byte[] LinesOfText()
    {
        using var document = PdfDocument.CreateNew();
        var page = document.Pages.AddBlank(612, 792);
        using (var graphics = page.GetGraphics())
        {
            for (var line = 0; line < 30; line++)
                graphics.DrawString("many words to select on this line here", PdfFont.Helvetica(14), PdfBrush.Black, 72, 740 - (line * 20));
            graphics.Flush();
        }
        return document.SaveToBytes();
    }

    private static void WaitForPage(Window window, PdfViewerControl viewer)
    {
        var waited = Stopwatch.StartNew();
        do
        {
            window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            Thread.Sleep(5);
        }
        while (viewer.IsLoading && waited.Elapsed < TimeSpan.FromSeconds(10));
        viewer.IsLoading.Should().BeFalse();
    }
}
