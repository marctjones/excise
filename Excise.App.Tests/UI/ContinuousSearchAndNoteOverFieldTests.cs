using System.Collections.ObjectModel;
using System.Reactive.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using AwesomeAssertions;
using Excise.Annotations;
using Excise.App.Models;
using Excise.App.Tests.Utilities;
using Excise.App.ViewModels;
using Excise.App.Views;
using Excise.Avalonia.Controls;
using Excise.Core.Document;
using Excise.Forms;
using Excise.Objects.Primitives;
using Xunit;

namespace Excise.App.Tests.UI;

/// <summary>
/// Search highlights and Find Next in the default continuous view (#2523), and a sticky note
/// whose icon sits over a form field (#2524), driven through the real MainWindow.
/// </summary>
[Collection("AvaloniaTests")]
public class ContinuousSearchAndNoteOverFieldTests
{
    [FixedAvaloniaFact(Timeout = 90000)]
    public async Task Continuous_DrawsTheMatches_AndFindNextScrollsToAMatchLowerOnTheSamePage()
    {
        var path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"excise-2523-{Guid.NewGuid():N}.pdf");
        TestPdfGenerator.CreateMultiPagePdf(path, pageCount: 3);
        var vm = MainWindowViewModelTestFactory.Create(thumbnailPrewarmEnabled: false);
        var window = new MainWindow { DataContext = vm, Width = 1280, Height = 800 };
        window.Show();
        try
        {
            await vm.LoadDocumentAsync(path);
            vm.PageLayout.ViewMode.Should().Be(PdfViewMode.Continuous, "the default view, where #2523 drew nothing");
            vm.ZoomLevel = 1.5;
            await SettleAsync(window);
            var viewer = window.FindControl<PdfViewerControl>("PdfViewerControl")!;
            var scroller = viewer.ContinuousPart.ContinuousScrollViewer!;

            // Two matches on page 1, near its top and near its bottom: the W-9's "certification"
            // in the Part II heading and again lower down.
            vm.Search.IsSearchVisible = true;
            vm.Search.SearchMatches = new ObservableCollection<SearchMatch>
            {
                Match(pageIndex: 0, y: 740),
                Match(pageIndex: 0, y: 60),
            };
            vm.Search.CurrentSearchMatchIndex = 0;
            await SettleAsync(window);

            var slot = viewer.ContinuousPart.ContinuousSlots![0];
            await WaitAsync(window, () => slot.SearchRects.Count == 2, "page 1's two matches are drawn");
            slot.SearchRects.Count(r => r.IsCurrent).Should().Be(1);
            slot.SearchRects.Single(r => r.IsCurrent).Y.Should().BeLessThan(slot.DisplayHeight / 2,
                "the first match, near the top, is the current one");
            viewer.GetVisualDescendants().OfType<SearchHighlightLayer>()
                .Where(l => l.IsEffectivelyVisible).Sum(l => l.Highlights.Count)
                .Should().Be(2, "the page's highlight layer draws both matches (#2516)");

            var before = scroller.Offset.Y;
            await vm.Search.FindNextCommand!.Execute();
            await SettleAsync(window);
            await WaitAsync(window, () => slot.SearchRects.Count == 2 && slot.SearchRects.Single(r => r.IsCurrent).Y > slot.DisplayHeight / 2,
                "the lower match becomes the current one");

            var current = slot.SearchRects.Single(r => r.IsCurrent);
            await WaitAsync(window, () =>
            {
                var top = slot.TopDip + current.Y;
                return top >= scroller.Offset.Y && top + current.Height <= scroller.Offset.Y + scroller.Viewport.Height;
            }, "Find Next scrolls the match on the same page into view");
            scroller.Offset.Y.Should().BeGreaterThan(before);

            vm.Search.ClearSearch();
            await SettleAsync(window);
            slot.SearchRects.Should().BeEmpty("clearing the search clears the highlights");
        }
        finally
        {
            window.Close();
            await vm.CloseDocumentCommand.Execute();
            TestPdfGenerator.CleanupTestFile(path);
        }
    }

    [FixedAvaloniaFact(Timeout = 120000)]
    public async Task ClickingANoteIconOverAFormField_OpensTheNote_AndLeavesTheFieldUnfocused()
    {
        var path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"excise-2524-{Guid.NewGuid():N}.pdf");
        var noteRect = new PdfRectangle(100, 600, 124, 624);
        using (var doc = PdfDocument.CreateNew())
        {
            doc.Pages.AddBlank();
            doc.AddTextField(1, new PdfRectangle(72, 600, 300, 624), "line1");
            // After the widget in /Annots, so it is drawn over the field.
            doc.AddTextAnnotation(1, noteRect, "Read me", popupRect: noteRect);
            doc.Save(path);
        }

        var vm = MainWindowViewModelTestFactory.Create();
        var window = new MainWindow { DataContext = vm, Width = 1280, Height = 900 };
        window.Show();
        try
        {
            await vm.LoadDocumentAsync(path);
            var viewer = window.FindControl<PdfViewerControl>("PdfViewerControl")!;
            var box = await ContinuousFormFillTests.WaitForFieldOnPageAsync<TextBox>(window, viewer, "line1");

            var icon = viewer.GetViewerPositionForPageRect(1, noteRect);
            icon.Should().NotBeNull();
            var centre = viewer.TranslatePoint(icon!.Value.Center, window)!.Value;
            box.TranslatePoint(new Point(0, 0), window)!.Value.X.Should().BeLessThan(centre.X, "the icon lies over the field");

            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                window.MouseDown(centre, MouseButton.Left);
                window.MouseUp(centre, MouseButton.Left);
            });
            await SettleAsync(window);

            vm.StickyNotes.StickyNotePopup.Should().NotBeNull("a click on the note's icon opens the note");
            vm.StickyNotes.StickyNotePopup!.Text.Should().Be("Read me");
            box.IsFocused.Should().BeFalse("the field under the icon does not take the click");
            vm.FileState.HasUnsavedChanges.Should().BeFalse("opening a note is not an edit");
        }
        finally
        {
            window.Close();
            await vm.CloseDocumentCommand.Execute();
            TestPdfGenerator.CleanupTestFile(path);
        }
    }

    private static SearchMatch Match(int pageIndex, double y) => new()
    {
        PageIndex = pageIndex,
        MatchedText = "certification",
        Context = "certification",
        X = 72,
        Y = y,
        Width = 80,
        Height = 12,
    };

    private static async Task WaitAsync(Window window, Func<bool> condition, string what)
    {
        var deadline = DateTime.UtcNow.AddSeconds(15);
        while (!condition() && DateTime.UtcNow < deadline)
        {
            window.UpdateLayout();
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            await Task.Delay(50);
        }
        condition().Should().BeTrue(what);
    }

    private static async Task SettleAsync(Window window)
    {
        for (var pass = 0; pass < 3; pass++)
        {
            window.UpdateLayout();
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
        }
    }
}
