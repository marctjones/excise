using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using AwesomeAssertions;
using Excise.App.Tests.Utilities;
using Excise.App.Views;
using Xunit;
using Excise.App.Models;
using Excise.App.ViewModels;
using Excise.Avalonia.Controls;

namespace Excise.App.Tests.UI;

/// <summary>
/// The window's reading chrome: the page box with Go to Page (#2315), the zoom presets
/// (#2322) and Go Back after a link (#2314), driven through the real window.
/// </summary>
public sealed class ReadingNavigationChromeTests
{
    private static async Task<(Excise.App.ViewModels.MainWindowViewModel Vm, MainWindow Window, string Pdf)> OpenAsync()
    {
        var pdf = Path.Combine(Path.GetTempPath(), $"excise-reading-chrome-{Guid.NewGuid():N}.pdf");
        TestPdfGenerator.CreateMultiPagePdf(pdf, pageCount: 8);
        var vm = MainWindowViewModelTestFactory.Create(thumbnailPrewarmEnabled: false);
        var window = new MainWindow { DataContext = vm, Width = 1280, Height = 900 };
        window.Show();
        await UiWait.WindowReadyAsync(window);
        await vm.LoadDocumentAsync(pdf);
        await UiWait.UntilAsync(() => vm.TotalPages == 8, window);
        return (vm, window, pdf);
    }

    [FixedAvaloniaFact]
    public async Task CtrlG_FocusesThePageBox_AndEnterGoesToTheTypedPage_WhichBackReturnsFrom()
    {
        var (vm, window, pdf) = await OpenAsync();
        try
        {
            var box = window.FindControl<TextBox>("PageNumberBox")!;
            box.Text.Should().Be("1");
            vm.Navigation.PageCountText.Should().Be("of 8");

            window.KeyPress(Key.G, RawInputModifiers.Control, PhysicalKey.G, "g");
            await UiWait.UntilAsync(() => box.IsFocused, window);
            box.IsFocused.Should().BeTrue("Ctrl+G is Go to Page");

            box.Text = "6";
            window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, "\r");
            await UiWait.UntilAsync(() => vm.CurrentPageIndex == 5, window);
            vm.CurrentPageIndex.Should().Be(5);
            box.Text.Should().Be("6");

            vm.Navigation.GoBackCommand.Execute().Subscribe();
            vm.CurrentPageIndex.Should().Be(0, "Go Back returns from a typed page");
            box.Text.Should().Be("1");
        }
        finally
        {
            window.Close();
            TestPdfGenerator.CleanupTestFile(pdf);
        }
    }

    [FixedAvaloniaFact]
    public async Task TwoPages_FromSinglePage_TurnsOnContinuous_LaysOutRows_AndIsRemembered()
    {
        // #2313: View > Page Layout > Two Pages and Show Cover Page Alone, through the window's viewer.
        var (vm, window, pdf) = await OpenAsync();
        try
        {
            vm.PageLayout.ApplyContinuousScrollPreference(false);
            var viewer = window.FindControl<Excise.Avalonia.Controls.PdfViewerControl>("PdfViewerControl")!;

            vm.PageLayout.ToggleTwoPageViewCommand.Execute().Subscribe();
            vm.PageLayout.IsContinuousView.Should().BeTrue("two pages is a continuous-view layout");
            viewer.PageSpread.Should().Be(Excise.Avalonia.Controls.PdfPageSpread.TwoPages);
            await UiWait.UntilAsync(() => viewer.ContinuousPart.ContinuousItems.ItemsSource is System.Collections.Generic.IReadOnlyList<Excise.Avalonia.Controls.PdfSpreadRow>, window);
            var rows = (System.Collections.Generic.IReadOnlyList<Excise.Avalonia.Controls.PdfSpreadRow>)viewer.ContinuousPart.ContinuousItems.ItemsSource!;
            rows.Should().HaveCount(4);
            rows[0].Left!.PageNumber.Should().Be(1);

            vm.PageLayout.ToggleCoverPageCommand.Execute().Subscribe();
            viewer.PageSpread.Should().Be(Excise.Avalonia.Controls.PdfPageSpread.TwoPagesWithCover);

            var settings = new Excise.App.Models.WindowSettings();
            vm.PerformancePrefs.WriteWindowStateTo(settings);
            settings.TwoPageView.Should().BeTrue();
            settings.CoverPageAlone.Should().BeTrue();

            vm.PageLayout.ToggleTwoPageViewCommand.Execute().Subscribe();
            viewer.PageSpread.Should().Be(Excise.Avalonia.Controls.PdfPageSpread.Single);
            vm.PageLayout.ShowCoverPageAlone.Should().BeTrue("the cover choice is kept for the next time two pages is on");
        }
        finally
        {
            window.Close();
            TestPdfGenerator.CleanupTestFile(pdf);
        }
    }

    [FixedAvaloniaFact]
    public async Task GoBack_AfterAPageMove_ReturnsToTheMovedPage_AndUndoMovesItBack()
    {
        // #2388: a page move renumbers the history instead of clearing it, so Back still
        // returns to the page the reader left, wherever it went.
        var (vm, window, pdf) = await OpenAsync();
        try
        {
            vm.Navigation.JumpTo(5);
            vm.CurrentPageIndex.Should().Be(5);

            await vm.PageOrganization.MovePageAsync(0, 7);   // the page Back returns to moves to the end
            vm.CurrentPageIndex.Should().Be(4, "the reader's page moved up one");
            vm.Navigation.CanGoBack.Should().BeTrue("a move keeps the history");

            vm.Navigation.GoBackCommand.Execute().Subscribe();
            vm.CurrentPageIndex.Should().Be(7, "Back follows the page it left to its new place");

            vm.History.UndoCommand.Execute().Subscribe();
            await UiWait.UntilAsync(() => vm.CurrentPageIndex == 0, window);
            vm.CurrentPageIndex.Should().Be(0, "undoing the move takes the page, and the reader, back");
            vm.Navigation.CanGoForward.Should().BeTrue("the undo kept the history too");
        }
        finally
        {
            window.Close();
            TestPdfGenerator.CleanupTestFile(pdf);
        }
    }

    [FixedAvaloniaFact]
    public async Task TheSidebarHasAToolbarButton_AndExportIsUnderFile()
    {
        // #2321: the Attachments pane and page export were hard to find. #2452: one toolbar
        // button for the one sidebar, whose switcher offers Attachments when there are some.
        var (vm, window, pdf) = await OpenAsync();
        try
        {
            var button = window.FindControl<Button>("ToolbarSidebarButton")!;
            var shown = vm.Sidebar.IsSidebarOpen;
            button.Command!.Execute(null);
            vm.Sidebar.IsSidebarOpen.Should().Be(!shown);

            var menu = window.GetVisualDescendants().OfType<Menu>().First();
            var file = menu.Items.OfType<MenuItem>().Single(m => (m.Header as string) == "_File");
            var export = file.Items.OfType<MenuItem>().Single(m => (m.Header as string) == "_Export");
            export.Items.OfType<MenuItem>().Select(m => m.Command).Should().Equal(
                vm.PageImageExport.ExportCurrentPageCommand, vm.PageImageExport.ExportPagesCommand, vm.FormsData.ExportCommentsCommand, vm.FormsData.ExportFormDataCommand);
        }
        finally
        {
            window.Close();
            TestPdfGenerator.CleanupTestFile(pdf);
        }
    }

    [FixedAvaloniaFact]
    public async Task ALongOutlineEntry_EndsInsideThePane_WithTheFullTitleInItsTooltip()
    {
        // The Mac pass found long outline entries cut off at the pane's edge with no "…":
        // the tree sat in a horizontally scrolling viewer, so trimming never applied.
        var dir = Path.Combine(Path.GetTempPath(), $"excise-outline-trim-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        var vm = MainWindowViewModelTestFactory.Create(thumbnailPrewarmEnabled: false);
        var window = new MainWindow { DataContext = vm, Width = 1280, Height = 900 };
        window.Show();
        try
        {
            await UiWait.WindowReadyAsync(window);
            await vm.LoadDocumentAsync(QaFixturePdf.Write(Path.Combine(dir, "qa.pdf")));
            const string longTitle = "Chapter 1: A title long enough that no reasonable sidebar width can show all of it on one line";
            vm.Outline.Nodes[0] = new Excise.App.Models.OutlineNode(longTitle, 1, []);
            vm.Sidebar.IsOutlineSidebarVisible = true;
            await UiWait.UntilAsync(() => FindOutlineRow(window, longTitle) != null, window);

            var tree = window.OutlinePanel.OutlineTree;
            var row = FindOutlineRow(window, longTitle)!;
            var rowRight = global::Avalonia.VisualExtensions.TranslatePoint(row, new global::Avalonia.Point(row.Bounds.Width, 0), tree)!.Value.X;
            rowRight.Should().BeLessThanOrEqualTo(tree.Bounds.Width + 0.5, "the entry is trimmed inside the pane, not run past it");
            row.TextTrimming.Should().Be(global::Avalonia.Media.TextTrimming.CharacterEllipsis);
            ToolTip.GetTip(row).Should().Be(row.Text, "the tooltip shows the whole entry");
        }
        finally
        {
            window.Close();
            try { Directory.Delete(dir, recursive: true); } catch (IOException) { }
        }
    }

    private static TextBlock? FindOutlineRow(MainWindow window, string startsWith) =>
        window.OutlinePanel.OutlineTree.GetVisualDescendants().OfType<TextBlock>()
            .FirstOrDefault(t => t.Text?.StartsWith(startsWith, StringComparison.Ordinal) == true && t.Bounds.Width > 0);

    [FixedAvaloniaFact]
    public async Task ZoomPresets_OfferFitAndLevels_AndALevelSetsTheZoom()
    {
        var (vm, window, pdf) = await OpenAsync();
        try
        {
            var button = window.FindControl<Button>("ZoomPresetsButton")!;
            var flyout = (MenuFlyout)button.Flyout!;
            var items = flyout.Items.OfType<MenuItem>().ToList();
            items.Select(i => i.Header?.ToString()?.Replace("_", ""))
                .Should().StartWith(new[] { "Fit Width", "Fit Page", "Actual Size" });

            flyout.ShowAt(button);
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
            var twoHundred = items.Single(i => (string?)i.Header == "200%");
            twoHundred.Command!.Execute(twoHundred.CommandParameter);
            flyout.Hide();

            vm.ZoomLevel.Should().Be(2.0);
        }
        finally
        {
            window.Close();
            TestPdfGenerator.CleanupTestFile(pdf);
        }
    }
}
