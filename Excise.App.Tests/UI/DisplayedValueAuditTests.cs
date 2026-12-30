using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reactive.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia;
using Avalonia.Headless;
using Avalonia.LogicalTree;
using Avalonia.VisualTree;
using AwesomeAssertions;
using Excise.App.Automation;
using Excise.App.Tests.Utilities;
using Excise.App.ViewModels;
using Excise.App.Views;
using Excise.Avalonia.Controls;
using Excise.Rendering.Verification;
using Excise.ReferenceTools;
using Excise.App.Controls;
using Excise.App.Models;
using Excise.Core.Document;
using Excise.TestSupport;
using Xunit;

namespace Excise.App.Tests.UI;

/// <summary>
/// Automated QA of what the window SHOWS, not what it draws: every page count, page number,
/// page label, outline entry, attachment, field value, search count, zoom figure, restriction
/// notice and unsaved-change count the chrome displays must agree with the file, as qpdf and
/// mutool read it, and with what the reader sees. The fixture (<see cref="QaFixturePdf"/>) is
/// written byte by byte, not by excise, and qpdf confirms it says what the test expects before any
/// value excise shows is compared with it.
/// </summary>
public sealed class DisplayedValueAuditTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), $"excise-qa-{Guid.NewGuid():N}");

    public DisplayedValueAuditTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    // ── The opened document: counts, labels, outline, attachments, fields ─────────────

    [FixedAvaloniaFact(Timeout = 120000)]
    public async Task OpenedDocument_EveryCountAndLabelTheWindowShows_MatchesTheFile()
    {
        OracleTools.Require(QpdfReferenceTool.IsAvailable, "qpdf not installed");
        var pdf = QaFixturePdf.Write(Path.Combine(_dir, "qa.pdf"));
        AssertFixtureIsWhatTheTestExpects(pdf);

        var (vm, window, viewer) = await OpenAsync(pdf);
        try
        {
            vm.TotalPages.Should().Be(QaFixturePdf.PageCount);
            viewer.Document!.PageCount.Should().Be(QaFixturePdf.PageCount);
            vm.PageThumbnails.Should().HaveCount(QaFixturePdf.PageCount, "one thumbnail per page");
            vm.PageThumbnails.Select(t => t.PageNumber).Should().Equal(Enumerable.Range(1, QaFixturePdf.PageCount));
            vm.PageThumbnails.Select(t => t.PageIndex).Should().Equal(Enumerable.Range(0, QaFixturePdf.PageCount));

            // Page box and count on every page, reached with Next Page, and typed back in by label.
            foreach (var single in new[] { false, true })
            {
                vm.PageLayout.ApplyContinuousScrollPreference(!single);
                vm.Navigation.GoToFirstPage();
                await SettleAsync(window);
                for (var page = 1; page <= QaFixturePdf.PageCount; page++)
                {
                    var what = $"{(single ? "single-page" : "continuous")} view, page {page}";
                    vm.CurrentPage.Should().Be(page, what);
                    viewer.CurrentPage.Should().Be(page, $"{what}: the viewer and the window agree");
                    AssertPageBox(vm, page, what);
                    vm.Navigation.ResolvePageBoxText(QaFixturePdf.PageLabels[page - 1])
                        .Should().Be(page - 1, $"{what}: typing the label goes to the page");
                    vm.Navigation.NextPageCommand.Execute().Subscribe();
                    await SettleAsync(window);
                }

                vm.CurrentPage.Should().Be(QaFixturePdf.PageCount, "Next Page on the last page stays there");
            }

            // Outline: same entries, nesting and destinations as qpdf reads.
            var outline = Flatten(vm.Outline.Nodes).ToList();
            outline.Select(o => (o.Node.Title, o.Node.PageNumber ?? -1, o.Depth))
                .Should().Equal(QaFixturePdf.Outline);
            foreach (var (node, _) in outline)
            {
                vm.JumpToOutline(node);
                await SettleAsync(window);
                vm.CurrentPage.Should().Be(node.PageNumber, $"outline entry '{node.Title}' goes to its page");
                AssertPageBox(vm, node.PageNumber!.Value, $"after outline entry '{node.Title}'");
            }

            // Attachments: names and count beside the pane title.
            vm.AttachmentsPane.Attachments.Select(a => a.FileName).Should().BeEquivalentTo(QaFixturePdf.AttachmentNames);
            vm.AttachmentsPane.AttachmentsCountText.Should().Be(QaFixturePdf.AttachmentNames.Length.ToString(CultureInfo.InvariantCulture));
            vm.AttachmentsPane.AttachmentsSummary.Should().Contain($"{QaFixturePdf.AttachmentNames.Length} attachments");

            // Form fields: the values the viewer would show are the values qpdf reads.
            var qpdfFields = QpdfReferenceTool.AcroFormFieldValues(pdf)!;
            var fields = vm.FormFields.FormFieldsForPage(3);
            fields.Select(f => f.FullName).Should().BeEquivalentTo(qpdfFields.Keys);
            foreach (var field in fields)
                NormaliseName(field.Value).Should().Be(NormaliseName(qpdfFields[field.FullName]), $"field '{field.FullName}'");

            // Nothing is unsaved, no page is selected, nothing is restricted.
            vm.FileState.UnsavedEditCount.Should().Be(0);
            vm.EditingState.IsChangesIndicatorVisible.Should().BeFalse();
            vm.PageCommands.PageSelectionSummary.Should().Be("No pages selected");
            vm.Permissions.HasDocumentRestrictions.Should().BeFalse();
            vm.WindowTitle.Should().Contain("qa.pdf");

            // #2451: what the status line shows, not what the property would compute now: the
            // binding kept the mid-open word "Original" for the whole session.
            var status = window.FindControl<TextBlock>("StatusBarTextBlock")!;
            status.Text.Should().Be(vm.StatusBarText, "the status line must show the current state");
            status.Text.Should().Be("Ready");
        }
        finally
        {
            window.Close();
        }
    }

    // ── Scrolling: the page box names the page filling the window (#2438) ──────────────

    [FixedAvaloniaFact(Timeout = 180000)]
    public async Task ContinuousScroll_ThePageBox_AlwaysNamesThePageFillingTheViewport()
    {
        var pdf = TestPdfGenerator.CreateMultiPagePdf(Path.Combine(_dir, "twelve.pdf"), pageCount: 12);
        var (vm, window, viewer) = await OpenAsync(pdf);
        try
        {
            vm.PageLayout.ApplyContinuousScrollPreference(true);
            foreach (var zoom in new[] { 1.0, 0.5, 0.25 })
            {
                vm.ZoomLevel = zoom;
                await SettleAsync(window, passes: 10);
                var scroller = viewer.ContinuousPart.ContinuousScrollViewer!;
                var max = scroller.Extent.Height - scroller.Viewport.Height;
                max.Should().BeGreaterThan(0, $"zoom {zoom}: the document must scroll");

                var mismatches = new List<string>();
                for (var y = 0.0; y <= max; y += Math.Max(15, max / 80))
                {
                    scroller.Offset = new global::Avalonia.Vector(scroller.Offset.X, y);
                    await SettleAsync(window, passes: 3);

                    // A page cut off by one to two dips is a tie by one reckoning and not by the
                    // other (the rule allows a dip; a sample can land on the boundary), so either
                    // page is right there.
                    var slots = viewer.ContinuousPart.ContinuousSlots!;
                    var expected = PageFillingTheViewport(slots, scroller.Offset.Y, scroller.Viewport.Height, tieDips: 2);
                    var alsoRight = PageFillingTheViewport(slots, scroller.Offset.Y, scroller.Viewport.Height, tieDips: 1);
                    var shown = vm.Navigation.PageBoxText;
                    var shownPage = int.TryParse(shown, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) ? n : -1;
                    if ((shownPage != expected && shownPage != alsoRight)
                        || vm.CommandTargetPageIndex != shownPage - 1
                        || vm.Navigation.PageCountText != "of 12")
                    {
                        mismatches.Add($"y={scroller.Offset.Y:F0}: box {shown} {vm.Navigation.PageCountText}, " +
                                       $"command target {vm.CommandTargetPageIndex + 1}, filling the viewport {expected}");
                    }
                }

                mismatches.Should().BeEmpty($"at zoom {zoom:P0} the page box and the page commands name the page the reader sees");
            }
        }
        finally
        {
            window.Close();
        }
    }

    // ── The thumbnail strip follows the reader (#2440) ──────────────────────────────────

    [FixedAvaloniaFact(Timeout = 120000)]
    public async Task ThumbnailStrip_ScrollsTheCurrentPagesThumbnailIntoView()
    {
        var pdf = TestPdfGenerator.CreateMultiPagePdf(Path.Combine(_dir, "thirty.pdf"), pageCount: 30);
        var (vm, window, _) = await OpenAsync(pdf);
        try
        {
            vm.Sidebar.IsThumbnailsSidebarVisible = true;
            await SettleAsync(window, passes: 5);
            var strip = window.ThumbnailsPanel.ThumbnailsItemsControl;

            foreach (var pageIndex in new[] { 29, 14, 0, 22 })
            {
                vm.Navigation.GoToPage(pageIndex);
                await UiWait.UntilAsync(() => ThumbnailIsInView(strip, pageIndex), window, TimeSpan.FromSeconds(5));
                ThumbnailIsInView(strip, pageIndex).Should().BeTrue(
                    $"after going to page {pageIndex + 1}, its thumbnail is on screen in the strip");
                vm.PageThumbnails.Single(t => t.IsSelected).PageIndex.Should().Be(pageIndex,
                    "exactly one thumbnail is highlighted, the current page's");
            }
        }
        finally
        {
            window.Close();
        }
    }

    // ── Page edits: every count stays consistent, and undo returns to unchanged ────────

    [FixedAvaloniaFact(Timeout = 180000)]
    public async Task PageEdits_KeepEveryCountConsistent_AndUndoingThemAllLeavesNothingUnsaved()
    {
        OracleTools.Require(QpdfReferenceTool.IsAvailable, "qpdf not installed");
        var pdf = TestPdfGenerator.CreateMultiPagePdf(Path.Combine(_dir, "six.pdf"), pageCount: 6);
        var insert = TestPdfGenerator.CreateMultiPagePdf(Path.Combine(_dir, "two.pdf"), pageCount: 2);
        var (vm, window, viewer) = await OpenAsync(pdf);
        try
        {
            var expectedPages = 6;
            var expectedEdits = 0;

            async Task CheckAsync(string after)
            {
                await SettleAsync(window, passes: 6);
                vm.TotalPages.Should().Be(expectedPages, after);
                viewer.Document!.PageCount.Should().Be(expectedPages, $"{after}: the viewer shows the same document");
                vm.PageThumbnails.Should().HaveCount(expectedPages, $"{after}: one thumbnail per page");
                vm.PageThumbnails.Select(t => t.PageNumber).Should().Equal(Enumerable.Range(1, expectedPages), after);
                vm.Navigation.PageCountText.Should().Be($"of {expectedPages}", after);
                vm.CurrentPageIndex.Should().BeInRange(0, expectedPages - 1, after);
                vm.Navigation.PageBoxText.Should().Be(vm.CurrentPage.ToString(CultureInfo.InvariantCulture), after);
                vm.FileState.UnsavedEditCount.Should().Be(expectedEdits, $"{after}: the unsaved-change count");
                vm.EditingState.ChangesIndicatorText.Should().Be(expectedEdits switch
                {
                    0 => string.Empty,
                    1 => "1 unsaved change",
                    _ => $"{expectedEdits} unsaved changes",
                }, after);
                vm.FileState.HasUnsavedChanges.Should().Be(expectedEdits > 0, after);
            }

            await CheckAsync("open");

            vm.Navigation.GoToPage(2);
            await vm.PageOrganization.RotatePageRightCommand.Execute();
            expectedEdits++;
            await CheckAsync("rotate page 3");

            await vm.PageOrganization.RemovePagesCommand.Execute();
            expectedPages--; expectedEdits++;
            await CheckAsync("remove page 3");

            await vm.PageOrganization.MovePageAsync(0, 3);
            expectedEdits++;
            await CheckAsync("move page 1 to 4");

            await vm.InsertPagesFromFileAsync(insert, 1);
            expectedPages += 2; expectedEdits++;
            await CheckAsync("insert two pages after page 1");

            // Undo every edit: the document is as opened, with nothing unsaved (#2437).
            for (var i = 0; i < 4; i++)
                await vm.History.UndoCommand.Execute();
            expectedPages = 6; expectedEdits = 0;
            await CheckAsync("undo all four edits");

            await vm.History.RedoCommand.Execute();
            expectedEdits = 1;
            await CheckAsync("redo the rotate");

            // Save a copy: the file on disk has the pages the window counts.
            var saved = Path.Combine(_dir, "six-edited.pdf");
            await vm.SaveFileAsAsync(saved);
            QpdfReferenceTool.PageCount(saved).Should().Be(expectedPages, "qpdf counts the saved copy's pages");
        }
        finally
        {
            window.Close();
        }
    }

    // ── Move Earlier / Later are enabled only where the page can move (#2441) ──────────

    [FixedAvaloniaFact(Timeout = 120000)]
    public async Task MovePageEarlier_IsDisabledOnTheFirstPage_AndLaterOnTheLast()
    {
        var pdf = TestPdfGenerator.CreateMultiPagePdf(Path.Combine(_dir, "three.pdf"), pageCount: 3);
        var (vm, window, _) = await OpenAsync(pdf);
        try
        {
            var expected = new[] { (false, true), (true, true), (true, false) };
            for (var page = 0; page < 3; page++)
            {
                vm.Navigation.GoToPage(page);
                await SettleAsync(window);
                (vm.PageCommands.CanMovePagesEarlier, vm.PageCommands.CanMovePagesLater).Should().Be(expected[page], $"on page {page + 1}");
            }

            vm.PageSelection.Mark(0, true);
            vm.PageSelection.Mark(1, true);
            vm.PageCommands.CanMovePagesEarlier.Should().BeTrue("page 2 of the selection can move earlier");
            vm.PageCommands.PageSelectionSummary.Should().Be("2 selected");
            vm.PageCommands.PageCommandTarget.Should().Be("2 Pages");
        }
        finally
        {
            window.Close();
        }
    }

    // ── Search: the result count is what an independent extractor finds ─────────────────

    [FixedAvaloniaFact(Timeout = 120000)]
    public async Task Search_ResultCountAndPages_MatchMutool()
    {
        OracleTools.Require(Mutool.IsAvailable, "mutool not installed");
        var pdf = QaFixturePdf.Write(Path.Combine(_dir, "qa.pdf"));
        var expected = Enumerable.Range(1, QaFixturePdf.PageCount)
            .Select(p => (Page: p, Count: CountWord(MutoolTextExtractor.ExtractPage(pdf, p) ?? string.Empty, QaFixturePdf.SearchWord)))
            .Where(p => p.Count > 0)
            .ToList();
        expected.Should().Equal(
            QaFixturePdf.SearchWordCounts.OrderBy(kv => kv.Key).Select(kv => (kv.Key, kv.Value)),
            "mutool reads the fixture's search words where they were written");

        var (vm, window, _) = await OpenAsync(pdf);
        try
        {
            vm.Search.SearchText = QaFixturePdf.SearchWord;
            var total = expected.Sum(p => p.Count);
            await UiWait.UntilAsync(() => vm.Search.SearchMatches.Count == total && vm.Search.SearchResultText.Contains(" of ", StringComparison.Ordinal),
                window, TimeSpan.FromSeconds(10));
            vm.Search.SearchMatches.Should().HaveCount(total);
            vm.Search.SearchMatches.GroupBy(m => m.PageNumber).Select(g => (g.Key, g.Count()))
                .Should().Equal(expected);
            vm.Search.SearchResultText.Should().StartWith($"1 of {total}");
            await SettleAsync(window, passes: 6);
            vm.CurrentPage.Should().Be(expected[0].Page, "a find goes to the first match");
            AssertPageBox(vm, expected[0].Page, "after the find");
        }
        finally
        {
            window.Close();
        }
    }

    // ── Zoom: the figure is the zoom, and Fit Width fits the width ──────────────────────

    [FixedAvaloniaFact(Timeout = 120000)]
    public async Task Zoom_TheLabelIsTheViewersZoom_AndFitWidthFitsThePage()
    {
        var pdf = TestPdfGenerator.CreateMultiPagePdf(Path.Combine(_dir, "four.pdf"), pageCount: 4);
        var (vm, window, viewer) = await OpenAsync(pdf);
        try
        {
            vm.PageLayout.ApplyContinuousScrollPreference(true);
            foreach (var level in new[] { 0.5, 1.0, 2.0 })
            {
                vm.Navigation.ZoomToCommand.Execute(level).Subscribe();
                await SettleAsync(window);
                vm.ZoomLevel.Should().Be(level);
                viewer.ZoomLevel.Should().Be(level, "the viewer draws at the zoom the toolbar shows");
            }

            vm.Navigation.ZoomFitWidthCommand.Execute().Subscribe();
            await SettleAsync(window, passes: 8);
            viewer.ZoomLevel.Should().BeApproximately(vm.ZoomLevel, 1e-9);
            var slot = viewer.ContinuousPart.ContinuousSlots![0];
            var viewportWidth = viewer.ContinuousPart.ContinuousScrollViewer!.Viewport.Width;
            slot.DisplayWidth.Should().BeLessThanOrEqualTo(viewportWidth + 1, "Fit Width leaves no horizontal scroll");
            slot.DisplayWidth.Should().BeGreaterThan(viewportWidth * 0.85, "Fit Width fills the width, less its margins");
        }
        finally
        {
            window.Close();
        }
    }

    // ── Restrictions: the notice names what qpdf says the file denies ──────────────────

    [FixedAvaloniaFact(Timeout = 120000)]
    public async Task RestrictionsNotice_NamesWhatTheFileDenies_AsQpdfReadsIt()
    {
        OracleTools.Require(QpdfReferenceTool.IsAvailable, "qpdf not installed");
        // Everything allowed except printing (bit 3) and copying (bit 5): ISO 32000-2 Table 22.
        const long permissions = -1L & ~(1L << 2) & ~(1L << 4);
        var pdf = Path.Combine(_dir, "restricted.pdf");
        using (var doc = Excise.Core.Document.PdfDocument.CreateNew())
        {
            doc.Pages.AddBlank();
            doc.Save(pdf, new Excise.Objects.Encryption.PdfEncryptionOptions { UserPassword = "", OwnerPassword = "owner-qa", Permissions = permissions });
        }

        var qpdf = QpdfReferenceTool.ShowEncryption(pdf)!;
        qpdf.Should().Contain("print low resolution: not allowed").And.Contain("extract for any purpose: not allowed")
            .And.Contain("modify forms: allowed");

        var (vm, window, _) = await OpenAsync(pdf);
        try
        {
            vm.Permissions.HasDocumentRestrictions.Should().BeTrue("qpdf: the file restricts printing and copying");
            vm.Permissions.DocumentRestrictionsLabel.Should().MatchRegex("^(Restricted|Not enforced)");
            var tip = vm.Permissions.DocumentRestrictionsToolTip!.ToLowerInvariant();
            tip.Should().Contain("print", "qpdf: printing is denied").And.Contain("cop", "qpdf: copying is denied");
            tip.Should().NotContain("fill", "qpdf: form filling is allowed");
        }
        finally
        {
            window.Close();
        }
    }

    // ── helpers ──────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// The status bar names the view mode ("Single Page", "Continuous", "Two Pages"), never the
    /// vague "View Mode", and a click on it switches continuous scrolling like View > Continuous
    /// Scroll. While a tool is armed it names the tool and takes no clicks.
    /// </summary>
    [FixedAvaloniaFact(Timeout = 60000)]
    public async Task StatusBarViewMode_NamesTheMode_AndAClickSwitchesIt()
    {
        var pdf = TestPdfGenerator.CreateMultiPagePdf(Path.Combine(_dir, "modes.pdf"), pageCount: 3);
        var (vm, window, viewer) = await OpenAsync(pdf);
        try
        {
            var text = window.FindControl<TextBlock>("CurrentModeStatusText")!;
            var button = window.FindControl<Button>("ViewModeStatusButton")!;
            var menu = window.FindControl<MenuItem>("ViewContinuousMenuItem")!;

            async Task ExpectAsync(string label, bool continuous)
            {
                await SettleAsync(window);
                text.Text.Should().Be(label);
                vm.PageLayout.IsContinuousView.Should().Be(continuous, label);
                viewer.ViewMode.Should().Be(continuous ? PdfViewMode.Continuous : PdfViewMode.SinglePage, label);
                menu.IsChecked.Should().Be(continuous, $"{label}: View > Page Layout > Continuous Scroll agrees");
            }

            vm.PageLayout.ApplyContinuousScrollPreference(true);
            await ExpectAsync("Continuous", continuous: true);

            await ClickAsync(window, button);
            await ExpectAsync("Single Page", continuous: false);

            await ClickAsync(window, button);
            await ExpectAsync("Continuous", continuous: true);

            vm.PageLayout.ToggleTwoPageViewCommand.Execute().Subscribe();
            await ExpectAsync("Two Pages", continuous: true);
            vm.PageLayout.ToggleTwoPageViewCommand.Execute().Subscribe();
            await ExpectAsync("Continuous", continuous: true);

            vm.IsRedactionMode = true;
            await SettleAsync(window);
            text.Text.Should().Be("Redaction Mode");
            button.IsHitTestVisible.Should().BeFalse("a tool's name is not a switch");
            vm.IsRedactionMode = false;
            await SettleAsync(window);
            button.IsHitTestVisible.Should().BeTrue();
        }
        finally
        {
            window.Close();
        }
    }

    private static async Task ClickAsync(Window window, Control control)
    {
        var p = control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), window) ?? default;
        window.MouseDown(p, global::Avalonia.Input.MouseButton.Left);
        window.MouseUp(p, global::Avalonia.Input.MouseButton.Left);
        await KeyboardTestHelpers.FlushDispatcherAsync();
    }

    /// <summary>#2448: Save Flattened Copy is offered for a document with a form, and only then.</summary>
    [FixedAvaloniaFact(Timeout = 60000)]
    public async Task FlattenForm_IsOfferedOnlyForADocumentWithAForm()
    {
        var plain = TestPdfGenerator.CreateMultiPagePdf(Path.Combine(_dir, "plain.pdf"), pageCount: 2);
        var (vm, window, _) = await OpenAsync(plain);
        try
        {
            vm.FormFields.HasFormFields.Should().BeFalse("a document without an AcroForm has nothing to flatten");
            FlattenMenuItem(window).IsEnabled.Should().BeFalse("the menu item must be greyed out with no form");

            await vm.LoadDocumentAsync(QaFixturePdf.Write(Path.Combine(_dir, "form.pdf")));
            await SettleAsync(window);
            vm.FormFields.HasFormFields.Should().BeTrue("the fixture has two form fields");
            FlattenMenuItem(window).IsEnabled.Should().BeTrue("a document with a form can be flattened");
        }
        finally
        {
            window.Close();
        }
    }

    /// <summary>
    /// #2447: Ctrl+F (Cmd+F) puts the caret in the search field, also when the bar is already
    /// open; it used to close the bar on the second press.
    /// </summary>
    [FixedAvaloniaFact(Timeout = 60000)]
    public async Task Find_PutsTheCaretInTheSearchField_AndASecondFindKeepsItOpen()
    {
        var pdf = QaFixturePdf.Write(Path.Combine(_dir, "find.pdf"));
        var (vm, window, viewer) = await OpenAsync(pdf);
        try
        {
            var box = window.FindControl<TextBox>("SearchTextBox")!;
            for (var press = 1; press <= 2; press++)
            {
                viewer.Focus();
                await SettleAsync(window);
                await window.PressKeyAsync(global::Avalonia.Input.Key.F, global::Avalonia.Input.RawInputModifiers.Control);
                await SettleAsync(window);
                vm.Search.IsSearchVisible.Should().BeTrue($"Find press {press} must leave the search bar open");
                box.IsFocused.Should().BeTrue($"Find press {press} must put the caret in the search field");
            }

            viewer.Focus();
            await SettleAsync(window);
            vm.Search.ShowSearchCommand!.Execute().Subscribe();
            await SettleAsync(window);
            box.IsFocused.Should().BeTrue("Edit > Find (the command the macOS menu runs) must focus the field too");
        }
        finally
        {
            window.Close();
        }
    }

    // IsEnabled, not IsEffectivelyEnabled: a closed submenu's items are out of the visual tree,
    // so their effective state is only recomputed when the menu opens.
    private static MenuItem FlattenMenuItem(Window window) =>
        window.GetVisualDescendants().OfType<Menu>().SelectMany(m => m.GetLogicalDescendants().OfType<MenuItem>())
            .Single(i => CommandAccessibility.GetCommandId(i) == "form.saveFlattenedCopy");

    private static async Task<(MainWindowViewModel Vm, MainWindow Window, PdfViewerControl Viewer)> OpenAsync(string pdf)
    {
        var vm = MainWindowViewModelTestFactory.Create(thumbnailPrewarmEnabled: false);
        var window = new MainWindow { DataContext = vm, Width = 1280, Height = 900 };
        window.Show();
        await UiWait.WindowReadyAsync(window);
        await vm.LoadDocumentAsync(pdf);
        await UiWait.UntilAsync(() => vm.TotalPages > 0, window);
        await SettleAsync(window, passes: 6);
        return (vm, window, window.FindControl<PdfViewerControl>("PdfViewerControl")!);
    }

    private static async Task SettleAsync(Window window, int passes = 4)
    {
        for (var i = 0; i < passes; i++)
        {
            await KeyboardTestHelpers.FlushDispatcherAsync();
            window.UpdateLayout();
        }
    }

    private static void AssertPageBox(MainWindowViewModel vm, int page, string what)
    {
        var label = vm.TotalPages == QaFixturePdf.PageCount && vm.AttachmentsPane.Attachments.Count > 0
            ? QaFixturePdf.PageLabels[page - 1]
            : page.ToString(CultureInfo.InvariantCulture);
        vm.Navigation.PageBoxText.Should().Be(label, $"{what}: the page box shows the page's label");
        vm.Navigation.PageCountText.Should().Be(
            label == page.ToString(CultureInfo.InvariantCulture)
                ? $"of {vm.TotalPages}"
                : $"({page} of {vm.TotalPages})",
            what);
    }

    /// <summary>Check with qpdf that the fixture carries the pages, labels, outline and attachments the test expects.</summary>
    private static void AssertFixtureIsWhatTheTestExpects(string pdf)
    {
        var check = QpdfReferenceTool.Check(pdf)!.Value;
        check.Success.Should().BeTrue($"qpdf accepts the fixture: {check.Output}");
        QpdfReferenceTool.PageCount(pdf).Should().Be(QaFixturePdf.PageCount);

        var ranges = QpdfReferenceTool.JsonKey(pdf, "pagelabels")!.Value.EnumerateArray()
            .Select(r => (Index: r.GetProperty("index").GetInt32(), Label: r.GetProperty("label")))
            .ToList();
        var labels = Enumerable.Range(0, QaFixturePdf.PageCount).Select(i =>
        {
            var range = ranges.Last(r => r.Index <= i);
            var number = i - range.Index + (range.Label.TryGetProperty("/St", out var st) ? st.GetInt32() : 1);
            var prefix = range.Label.TryGetProperty("/P", out var p) ? p.GetString()!.Replace("u:", string.Empty, StringComparison.Ordinal) : string.Empty;
            var style = range.Label.TryGetProperty("/S", out var s) ? s.GetString() : null;
            return prefix + style switch
            {
                "/D" => number.ToString(CultureInfo.InvariantCulture),
                "/r" => Roman(number).ToLowerInvariant(),
                "/R" => Roman(number),
                "/a" => Letters(number).ToLowerInvariant(),
                "/A" => Letters(number),
                _ => string.Empty,
            };
        });
        labels.Should().Equal(QaFixturePdf.PageLabels, "qpdf reads the page labels the test expects");

        var outline = new List<(string, int, int)>();
        void Walk(JsonElement items, int depth)
        {
            foreach (var item in items.EnumerateArray())
            {
                outline.Add((item.GetProperty("title").GetString()!, item.GetProperty("destpageposfrom1").GetInt32(), depth));
                Walk(item.GetProperty("kids"), depth + 1);
            }
        }
        Walk(QpdfReferenceTool.JsonKey(pdf, "outlines")!.Value, 0);
        outline.Should().Equal(QaFixturePdf.Outline, "qpdf reads the outline the test expects");

        QpdfReferenceTool.JsonKey(pdf, "attachments")!.Value.EnumerateObject().Select(a => a.Name)
            .Should().BeEquivalentTo(QaFixturePdf.AttachmentNames, "qpdf reads the attachments the test expects");
    }

    private static string Roman(int n)
    {
        var map = new[] { (10, "X"), (9, "IX"), (5, "V"), (4, "IV"), (1, "I") };
        var result = string.Empty;
        foreach (var (value, symbol) in map)
        {
            while (n >= value)
            {
                result += symbol;
                n -= value;
            }
        }
        return result;
    }

    private static string Letters(int n) => new((char)('A' + ((n - 1) % 26)), ((n - 1) / 26) + 1);

    private static IEnumerable<(Excise.App.Models.OutlineNode Node, int Depth)> Flatten(
        IEnumerable<Excise.App.Models.OutlineNode> nodes, int depth = 0)
    {
        foreach (var node in nodes)
        {
            yield return (node, depth);
            foreach (var child in Flatten(node.Children, depth + 1))
                yield return child;
        }
    }

    private static string? NormaliseName(string? value) => value?.TrimStart('/');

    private static int CountWord(string text, string word)
    {
        var count = 0;
        for (var i = text.IndexOf(word, StringComparison.Ordinal); i >= 0; i = text.IndexOf(word, i + word.Length, StringComparison.Ordinal))
            count++;
        return count;
    }

    /// <summary>
    /// The page a reader would say they are on, worked out here from the slot geometry alone, the
    /// way pdf.js decides it: the page with the largest share of itself on screen, ties (within
    /// <paramref name="tieDips"/> dips) to the upper page.
    /// </summary>
    private static int PageFillingTheViewport(IReadOnlyList<PdfPageSlot> slots, double offsetY, double viewportHeight, double tieDips)
    {
        var best = 0;
        var bestShare = double.NegativeInfinity;
        for (var i = 0; i < slots.Count; i++)
        {
            var height = slots[i].RowHeightDip;
            var visible = Math.Min(slots[i].TopDip + height, offsetY + viewportHeight) - Math.Max(slots[i].TopDip, offsetY);
            var share = Math.Max(0, visible) / height;
            if (share > bestShare + (tieDips / height))
            {
                bestShare = share;
                best = i;
            }
        }
        return best + 1;
    }

    private static bool ThumbnailIsInView(ItemsControl strip, int pageIndex)
    {
        if (strip.ContainerFromIndex(pageIndex) is not Control container || !container.IsEffectivelyVisible)
            return false;
        var scroller = strip.FindDescendantOfType<ScrollViewer>() ?? strip.FindAncestorOfType<ScrollViewer>();
        if (scroller == null)
            return false;
        var topLeft = ((global::Avalonia.Visual)container).TranslatePoint(new global::Avalonia.Point(0, 0), scroller);
        if (topLeft is not { } p)
            return false;
        return p.Y >= -1 && p.Y + container.Bounds.Height <= scroller.Viewport.Height + 1;
    }
}
