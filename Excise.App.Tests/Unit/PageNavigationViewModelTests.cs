using System;
using System.Collections.Generic;
using AwesomeAssertions;
using Excise.App.Models;
using Excise.App.Tests.Utilities.Fakes;
using Excise.App.ViewModels;
using Microsoft.Extensions.Logging.Abstractions;
using Excise.Core.Document;
using Excise.Objects.Primitives;
using Xunit;
using PdfCoreDocument = Excise.Core.Document.PdfDocument;

namespace Excise.App.Tests.Unit;

/// <summary>Navigation and zoom without the main window (#2381).</summary>
public class PageNavigationViewModelTests
{
    internal sealed class FakeHost : IPageNavigationHost
    {
        public PdfCoreDocument? PdfCoreDocument { get; set; }
        public int TotalPages { get; set; }
        public int PagesAcross { get; set; } = 1;
        public int ShownViewRotation { get; set; }
        public List<string> Calls { get; } = new();
        public void OnCurrentPageIndexChanging() => Calls.Add("changing");
        public void OnCurrentPageIndexChanged() => Calls.Add("changed");
        public void OnZoomLevelChanged() => Calls.Add("zoom");
    }

    internal static (PageNavigationViewModel Nav, FakeHost Host, InMemorySettingsStore Store) Create(int pages = 5)
    {
        var host = new FakeHost { TotalPages = pages };
        var store = new InMemorySettingsStore();
        var nav = new PageNavigationViewModel(new DocumentViewportSession(), store, NullLogger.Instance, host);
        return (nav, host, store);
    }

    [Fact]
    public void NextAndPrevious_StopAtTheDocumentEnds()
    {
        var (nav, _, _) = Create(pages: 3);

        nav.PreviousPage();
        nav.CurrentPageIndex.Should().Be(0);
        nav.NextPage();
        nav.NextPage();
        nav.NextPage();
        nav.CurrentPageIndex.Should().Be(2);
        nav.CurrentPage.Should().Be(3);
        nav.DisplayPageNumber.Should().Be(3);
    }

    [Fact]
    public void GoToPage_IgnoresIndicesOutsideTheDocument()
    {
        var (nav, _, _) = Create(pages: 4);

        nav.GoToPage(2);
        nav.GoToPage(4);
        nav.GoToPage(-1);
        nav.CurrentPageIndex.Should().Be(2);

        nav.GoToLastPage();
        nav.CurrentPageIndex.Should().Be(3);
        nav.GoToFirstPage();
        nav.CurrentPageIndex.Should().Be(0);
    }

    [Fact]
    public void ALinkToAPlace_AsksForItOnceItsPageIsCurrent_AlsoOnTheSamePage()
    {
        var (nav, _, _) = Create(pages: 4);
        var asked = new List<(PagePlace Place, int CurrentPage)>();
        nav.PlaceRequested += (_, place) => asked.Add((place, nav.CurrentPage));

        nav.FollowInternalLink(3, left: 72, top: 400);
        nav.FollowInternalLink(3, top: 100);
        nav.FollowInternalLink(2);
        nav.FollowInternalLink(9, top: 100);

        asked.Should().Equal((new PagePlace(3, 72, 400), 3), (new PagePlace(3, null, 100), 3));
        nav.GoBackCommand.Execute().Subscribe();
        nav.CurrentPage.Should().Be(3);
        nav.GoBackCommand.Execute().Subscribe();
        nav.CurrentPage.Should().Be(1, "a place on the same page is not another page to go back to");
    }

    [Fact]
    public void FollowInternalLink_IsOneBasedAndIgnoresMissingPages()
    {
        var (nav, _, _) = Create(pages: 4);

        nav.FollowInternalLink(4);
        nav.CurrentPageIndex.Should().Be(3);
        nav.FollowInternalLink(5);
        nav.FollowInternalLink(0);
        nav.CurrentPageIndex.Should().Be(3);
    }

    [Fact]
    public void APageChange_TellsTheHostBeforeAndAfter_AndASamePageSetDoesNot()
    {
        var (nav, host, _) = Create();

        nav.CurrentPageIndex = 2;
        nav.CurrentPageIndex = 2;

        host.Calls.Should().Equal("changing", "changed");
    }

    [Fact]
    public void ZoomIn_ClampsAtTheMaximum_AndPersists()
    {
        var (nav, host, store) = Create();

        for (var i = 0; i < 20; i++)
            nav.ZoomInCommand.Execute().Subscribe();

        nav.ZoomLevel.Should().Be(DocumentViewportSession.MaximumZoom);
        nav.FitMode.Should().Be(ZoomFitMode.Manual);
        host.Calls.Should().Contain("zoom");
        store.LoadZoom().Should().Be(DocumentViewportSession.MaximumZoom);
    }

    [Fact]
    public void ResetZoomWithoutPersisting_DoesNotWriteThePreference()
    {
        var (nav, _, store) = Create();
        nav.ZoomLevel = 2.0;
        var saves = store.SaveZoomCount;

        nav.ResetZoomWithoutPersisting();

        nav.ZoomLevel.Should().Be(1.0);
        store.SaveZoomCount.Should().Be(saves);
    }

    [Fact]
    public void ZoomTo_SetsAManualZoom_ClampedToTheSupportedRange()
    {
        var (nav, _, _) = Create();

        nav.ZoomToCommand.Execute(1.5).Subscribe();
        nav.ZoomLevel.Should().Be(1.5);
        nav.FitMode.Should().Be(ZoomFitMode.Manual);

        nav.ZoomToCommand.Execute(40.0).Subscribe();
        nav.ZoomLevel.Should().Be(DocumentViewportSession.MaximumZoom);
    }

    /// <summary>Six pages: i, ii, iii, then 1, 2, 3 (#2315).</summary>
    private static PdfCoreDocument BookWithFrontMatter()
    {
        var doc = PdfCoreDocument.CreateNew();
        for (var i = 0; i < 6; i++)
            doc.Pages.AddBlank();
        var roman = new PdfDictionary();
        roman.SetName("S", "r");
        var body = new PdfDictionary();
        body.SetName("S", "D");
        var labels = new PdfDictionary();
        labels.Set("Nums", new PdfArray(new PdfInteger(0), roman, new PdfInteger(3), body));
        doc.Catalog.Set("PageLabels", labels);
        return doc;
    }

    [Fact]
    public void PageBox_ShowsTheLabel_AndThePhysicalPositionWhenTheyDiffer()
    {
        using var doc = BookWithFrontMatter();
        var (nav, host, _) = Create(pages: 6);
        host.PdfCoreDocument = doc;

        nav.RefreshPageBox();
        nav.PageBoxText.Should().Be("i");
        nav.PageCountText.Should().Be("(1 of 6)");

        nav.GoToPage(4);
        nav.PageBoxText.Should().Be("2");
        nav.PageCountText.Should().Be("(5 of 6)");
    }

    [Fact]
    public void FitWidthAndFitPage_InTheTwoPageView_FitBothPagesAndTheGap()
    {
        // #2313: two pages side by side must both fit, with the 12 dip gap between them.
        using var doc = BookWithFrontMatter();
        var (nav, host, _) = Create(pages: 6);
        host.PdfCoreDocument = doc;
        nav.ViewportHeight = 5000;
        nav.ViewportWidth = 1000;

        nav.ZoomFitWidth();
        var oneAcross = nav.ZoomLevel;
        host.PagesAcross = 2;
        nav.ZoomFitWidth();
        var twoAcross = nav.ZoomLevel;
        nav.ZoomFitPage();

        // one across: (1000 - 8) / w; two across: (1000 - 8 - 12) / (2 * w).
        twoAcross.Should().BeApproximately(oneAcross * 980.0 / (2 * 992.0), 1e-9);
        nav.ZoomLevel.Should().BeApproximately(twoAcross, 1e-9, "a tall viewport leaves width as the constraint");
    }

    [Fact]
    public void RemapHistory_RenumbersBackAndForward_InOrder()
    {
        // #2388: after a page move each entry follows its page.
        var (nav, _, _) = Create(pages: 10);
        nav.JumpTo(3);
        nav.JumpTo(6);
        nav.JumpTo(9);
        nav.GoBackCommand.Execute().Subscribe();   // at 6; back 0,3; forward 9

        nav.RemapHistory(page => page == 3 ? 8 : page);

        nav.GoForwardCommand.Execute().Subscribe();
        nav.CurrentPageIndex.Should().Be(9);
        nav.GoBackCommand.Execute().Subscribe();
        nav.GoBackCommand.Execute().Subscribe();
        nav.CurrentPageIndex.Should().Be(8, "page 3's entry followed it to 8");
        nav.GoBackCommand.Execute().Subscribe();
        nav.CurrentPageIndex.Should().Be(0);
    }

    [Fact]
    public void PageBox_WithoutLabels_ShowsTheNumberAndTheTotal()
    {
        var (nav, _, _) = Create(pages: 12);

        nav.GoToPage(4);

        nav.PageBoxText.Should().Be("5");
        nav.PageCountText.Should().Be("of 12");
    }

    [Theory]
    [InlineData("iii", 2)]
    [InlineData("III", 2)]   // labels compare without case
    [InlineData("1", 3)]     // a label wins over the physical page number
    [InlineData(" 3 ", 5)]
    [InlineData("6", 5)]     // no label "6": physical page 6
    public void PageBox_Enter_GoesToTheTypedLabelOrNumber(string typed, int expectedIndex)
    {
        using var doc = BookWithFrontMatter();
        var (nav, host, _) = Create(pages: 6);
        host.PdfCoreDocument = doc;

        nav.PageBoxText = typed;
        nav.CommitPageBoxCommand.Execute().Subscribe();

        nav.CurrentPageIndex.Should().Be(expectedIndex);
        nav.PageBoxText.Should().Be(nav.CurrentPageLabel);
    }

    [Theory]
    [InlineData("")]
    [InlineData("0")]
    [InlineData("7")]
    [InlineData("xyz")]
    public void PageBox_Enter_WithNoSuchPage_StaysAndShowsTheCurrentPage(string typed)
    {
        var (nav, _, _) = Create(pages: 6);
        nav.GoToPage(2);

        nav.PageBoxText = typed;
        nav.CommitPageBoxCommand.Execute().Subscribe();

        nav.CurrentPageIndex.Should().Be(2);
        nav.PageBoxText.Should().Be("3");
    }

    [Fact]
    public void GoBack_ReturnsToThePageBeforeALink_AndGoForwardReturnsToTheLinkTarget()
    {
        var (nav, _, _) = Create(pages: 10);
        nav.NextPage();              // page 2: paging is not a jump
        nav.FollowInternalLink(8);   // a link to page 8

        nav.CanGoBack.Should().BeTrue();
        nav.GoBackCommand.Execute().Subscribe();
        nav.CurrentPageIndex.Should().Be(1);
        nav.CanGoBack.Should().BeFalse("paging to page 2 was not recorded");
        nav.CanGoForward.Should().BeTrue();

        nav.GoForwardCommand.Execute().Subscribe();
        nav.CurrentPageIndex.Should().Be(7);
        nav.CanGoForward.Should().BeFalse();
    }

    [Fact]
    public void ANewJump_ClearsForward_AsInABrowser()
    {
        var (nav, _, _) = Create(pages: 10);
        nav.FollowInternalLink(5);
        nav.GoBackCommand.Execute().Subscribe();
        nav.FollowInternalLink(9);

        nav.CanGoForward.Should().BeFalse();
        nav.GoBackCommand.Execute().Subscribe();
        nav.CurrentPageIndex.Should().Be(0);
    }

    [Fact]
    public void ThePageBox_IsAJump()
    {
        var (nav, _, _) = Create(pages: 10);
        nav.PageBoxText = "7";
        nav.CommitPageBoxCommand.Execute().Subscribe();

        nav.GoBackCommand.Execute().Subscribe();
        nav.CurrentPageIndex.Should().Be(0);
    }

    [Fact]
    public void GoBack_SkipsPagesThatNoLongerExist_AndClearHistoryForgetsEverything()
    {
        var (nav, host, _) = Create(pages: 10);
        nav.FollowInternalLink(9);   // from page 1
        nav.FollowInternalLink(3);   // from page 9
        host.TotalPages = 5;         // pages removed: page 9 is gone

        nav.GoBackCommand.Execute().Subscribe();
        nav.CurrentPageIndex.Should().Be(0, "page 9 no longer exists, so Back goes to the entry before it");

        nav.FollowInternalLink(4);
        nav.ClearHistory();
        nav.CanGoBack.Should().BeFalse();
        nav.CanGoForward.Should().BeFalse();
    }
}
