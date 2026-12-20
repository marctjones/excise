using System;
using System.Collections.Generic;
using AwesomeAssertions;
using Excise.App.Tests.Utilities.Fakes;
using Excise.App.ViewModels;
using Microsoft.Extensions.Logging.Abstractions;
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
}
