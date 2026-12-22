using System.Linq;
using System.Reactive.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using Avalonia.Styling;
using Avalonia.VisualTree;
using AwesomeAssertions;
using Excise.App.Tests.Utilities;
using Excise.App.Views;
using Excise.Avalonia.Controls;
using Xunit;

namespace Excise.App.Tests.UI;

/// <summary>
/// The toast, XFA and attachments notice bars must open below the toolbar, which
/// itself sits directly under the system title bar (#1664). Before that the window
/// drew its own title row, and a bar placed above it was drawn under the macOS
/// window buttons (#1547).
/// </summary>
[Collection("AvaloniaTests")]
public class NoticeBarPlacementTests
{
    [FixedAvaloniaFact]
    public async Task OpeningANoticeBar_FloatsOverTheDocument_AndDoesNotMoveIt()
    {
        // #1646, reported live: "All notification banners should pop over the
        // content, not push the window content down." They used to be a layout
        // row, so every open and close re-laid out the window and moved the
        // page under the reader — #1619 was that exact defect, three seconds
        // after a document had settled.
        //
        // Both halves matter and the second is the one a naive fix misses: a
        // banner that does not move the document but sits ABOVE it has just
        // become a thinner layout row.
        var vm = MainWindowViewModelTestFactory.Create(thumbnailPrewarmEnabled: false);
        var window = new MainWindow { DataContext = vm, Width = 1200, Height = 800 };
        window.Show();
        try
        {
            await Settle(window);
            // The document AREA, not the viewer control: with no document open
            // the viewer collapses to nothing while the area it lives in is
            // what the banner must not displace.
            var documentArea = window.FindControl<Border>("DocumentArea")!;
            var bars = new[]
            {
                window.FindControl<Excise.App.Controls.NoticeBar>("ToastInfoBar")!,
                window.FindControl<Excise.App.Controls.NoticeBar>("XfaFormInfoBar")!,
                window.FindControl<Excise.App.Controls.NoticeBar>("AttachmentsInfoBar")!,
            };

            var documentTopBefore = documentArea.TranslatePoint(new Point(0, 0), window)!.Value.Y;
            var documentHeightBefore = documentArea.Bounds.Height;

            foreach (var bar in bars)
            {
                bar.Title = "notice";
                bar.Message = "something worth saying about this document";
                bar.IsOpen = true;
            }
            await Settle(window);

            documentArea.TranslatePoint(new Point(0, 0), window)!.Value.Y.Should().Be(documentTopBefore,
                "a banner must not push the document down");
            documentArea.Bounds.Height.Should().Be(documentHeightBefore,
                "nor shrink it — that re-lays out the page just as visibly");

            foreach (var bar in bars)
            {
                var barTop = bar.TranslatePoint(new Point(0, 0), window)!.Value.Y;
                barTop.Should().BeGreaterThanOrEqualTo(documentTopBefore,
                    $"{bar.Name} must be OVER the document, not above it");
                barTop.Should().BeLessThan(documentTopBefore + documentHeightBefore,
                    $"{bar.Name} must overlap the document area");
            }

            foreach (var bar in bars)
                bar.IsOpen = false;
            await Settle(window);
            documentArea.TranslatePoint(new Point(0, 0), window)!.Value.Y.Should().Be(documentTopBefore,
                "closing them must not move it either");
        }
        finally
        {
            window.Close();
        }
    }

    [FixedAvaloniaFact]
    public async Task NoticeBars_OpenBelowTheToolbar()
    {
        var vm = MainWindowViewModelTestFactory.Create(thumbnailPrewarmEnabled: false);
        var window = new MainWindow { DataContext = vm, Width = 1200, Height = 800 };
        window.Show();
        try
        {
            var toolbar = window.FindControl<Border>("ToolbarBorder")!;
            var toast = window.FindControl<Excise.App.Controls.NoticeBar>("ToastInfoBar")!;
            var xfa = window.FindControl<Excise.App.Controls.NoticeBar>("XfaFormInfoBar")!;
            // #1619: the attachments warning is a bar in this row too, not a toast.
            var attachments = window.FindControl<Excise.App.Controls.NoticeBar>("AttachmentsInfoBar")!;
            toast.Title = "toast";
            toast.IsOpen = true;
            xfa.IsOpen = true;
            attachments.IsOpen = true;
            await Settle(window);

            var toolbarTop = toolbar.TranslatePoint(new Point(0, 0), window)!.Value.Y;
            var toolbarBottom = toolbarTop + toolbar.Bounds.Height;

            foreach (var bar in new[] { toast, xfa, attachments })
            {
                var top = bar.TranslatePoint(new Point(0, 0), window)!.Value.Y;
                top.Should().BeGreaterThanOrEqualTo(toolbarBottom,
                    $"{bar.Name} must not sit above the toolbar");
            }

            // Opening the bars must not move the toolbar down.
            toast.IsOpen = false;
            xfa.IsOpen = false;
            attachments.IsOpen = false;
            await Settle(window);
            toolbar.TranslatePoint(new Point(0, 0), window)!.Value.Y.Should().Be(toolbarTop);
        }
        finally
        {
            window.Close();
        }
    }

    [FixedAvaloniaFact(Timeout = 60000)]
    public async Task ALastingNotice_LeavesRoomAboveThePage_AndDoesNotMoveAPageBeingRead()
    {
        // #2524 (and #2404): the XFA notice floated over the top of the page, hiding a note icon
        // and the title line that held search match 1 until it was closed.
        var path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"excise-2524-inset-{System.Guid.NewGuid():N}.pdf");
        TestPdfGenerator.CreateMultiPagePdf(path, pageCount: 3);
        var vm = MainWindowViewModelTestFactory.Create(thumbnailPrewarmEnabled: false);
        // The app's theme and styles: a notice only templates, and so takes room, with them.
        var theme = new Styles
        {
            new global::Avalonia.Themes.Fluent2.Fluent2Theme(),
            new global::Avalonia.Markup.Xaml.Styling.StyleInclude(new System.Uri("avares://Excise.App/"))
            { Source = new System.Uri("avares://Excise.App/Styles/Controls.axaml") },
        };
        Application.Current!.Styles.Add(theme);
        var window = new MainWindow { DataContext = vm, Width = 1200, Height = 800 };
        window.Show();
        try
        {
            await vm.LoadDocumentAsync(path);
            vm.ZoomLevel = 1.0;
            await Settle(window);
            var viewer = window.FindControl<PdfViewerControl>("PdfViewerControl")!;
            var xfa = window.FindControl<Excise.App.Controls.NoticeBar>("XfaFormInfoBar")!;

            Border PageBorder(int page) => viewer.ContinuousPart.ContinuousItems!.GetVisualDescendants()
                .OfType<Border>().First(b => b.DataContext is PdfPageSlot slot && slot.PageNumber == page);
            double TopInWindow(Visual v) => v.TranslatePoint(new Point(0, 0), window)!.Value.Y;

            xfa.Title = "This form also contains XFA data";
            xfa.Message = "something worth saying about this document";
            xfa.IsOpen = true;
            await Settle(window);
            await Settle(window);

            xfa.Bounds.Height.Should().BeGreaterThan(20, "the notice is drawn");
            var noticeBottom = TopInWindow(xfa) + xfa.Bounds.Height;
            TopInWindow(PageBorder(1)).Should().BeGreaterThanOrEqualTo(noticeBottom,
                "at the top of the document the page starts below the notice, not under it");
            viewer.GetVisibleViewportSize().Height.Should().BeLessThan(
                viewer.ContinuousPart.ContinuousScrollViewer!.Viewport.Height,
                "the fit zooms fit the page into the room below the notice (#2404)");

            // Reading further down: closing the notice leaves the page where it is.
            var scroller = viewer.ContinuousPart.ContinuousScrollViewer!;
            scroller.Offset = new Vector(0, 600);
            await Settle(window);
            var page2Top = TopInWindow(PageBorder(2));
            xfa.IsOpen = false;
            await Settle(window);
            await Settle(window);
            viewer.TopContentInset.Should().Be(0, "no lasting notice, no room");
            TopInWindow(PageBorder(2)).Should().BeApproximately(page2Top, 1,
                "closing a notice must not move the page under the reader (#1619)");
        }
        finally
        {
            window.Close();
            Application.Current!.Styles.Remove(theme);
            await vm.CloseDocumentCommand.Execute();
            TestPdfGenerator.CleanupTestFile(path);
        }
    }

    private static async Task Settle(Window window)
    {
        for (var i = 0; i < 3; i++)
        {
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            await Task.Delay(10);
        }
    }
}
