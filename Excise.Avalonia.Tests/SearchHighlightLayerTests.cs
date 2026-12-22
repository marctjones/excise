using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Threading;
using Avalonia.VisualTree;
using AwesomeAssertions;
using Excise.Avalonia.Controls;
using Excise.Core.Document;
using Excise.Core.Primitives;
using Xunit;

namespace Excise.Avalonia.Tests;

/// <summary>
/// #2516: thousands of search matches on the page shown stalled the viewer, because each
/// match was its own control (and the single-page view rebuilt them all once per match).
/// Both views now hand the page's matches to one <see cref="SearchHighlightLayer"/>.
/// </summary>
public class SearchHighlightLayerTests
{
    // A dense page of 8-pt text holds a few thousand letters; "e" hits a large share of them.
    private const int Hits = 5000;

    private static Task<T> OnUiThread<T>(Func<T> body) =>
        HeadlessSessionGuard.Session().Dispatch(body, CancellationToken.None);

    private static void Settle(Window window)
    {
        for (int i = 0; i < 4; i++)
        {
            window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
        }
    }

    /// <summary>A grid of <paramref name="count"/> one-letter boxes over page 1, like an "e" search.</summary>
    private static PdfPageRect[] DenseHits(int count)
    {
        var hits = new PdfPageRect[count];
        for (int i = 0; i < count; i++)
        {
            double x = 36 + (i % 100) * 5.4, y = 36 + (i / 100) * 14;
            hits[i] = PdfPageRect.FromContentPoints(1, new PdfRectangle(x, y, x + 4, y + 8));
        }
        return hits;
    }

    [Fact]
    public async Task ContinuousView_ThousandsOfHitsOnThePageShown_AreOneLayer_NotOneControlEach()
    {
        await OnUiThread(() =>
        {
            var viewer = new PdfViewerControl { ViewMode = PdfViewMode.Continuous };
            var window = new Window { Width = 900, Height = 700, Content = viewer };
            window.Show();
            viewer.Document = PdfDocument.Open(PdfViewerLinkCommentA11yTests.LinksAndCommentsPdf());
            Settle(window);
            var items = viewer.ContinuousPart.ContinuousItems;
            var before = items.GetVisualDescendants().Count();
            var hits = DenseHits(Hits);

            var clock = Stopwatch.StartNew();
            viewer.SetSearchHighlights(page => page == 1 ? hits : Array.Empty<PdfPageRect>(), hits[17]);
            Settle(window);
            clock.Stop();

            var slot = viewer.ContinuousPart.ContinuousSlots![0];
            slot.SearchRects.Should().HaveCount(Hits, "every match on the page shown is drawn");
            slot.SearchRects.Count(r => r.IsCurrent).Should().Be(1, "the current match is drawn stronger");
            var layers = items.GetVisualDescendants().OfType<SearchHighlightLayer>().ToList();
            layers.Should().Contain(l => l.Highlights.Count == Hits, "page 1's layer holds its matches");
            items.GetVisualDescendants().Count().Should().Be(before,
                "the matches add no controls: one layer per page draws them all");
            items.GetVisualDescendants().OfType<Rectangle>().Should().BeEmpty("no Rectangle per match");
            clock.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(5),
                $"{Hits} matches used to keep the viewer busy for tens of seconds");

            viewer.SetSearchHighlights(null, null);
            Settle(window);
            slot.SearchRects.Should().BeEmpty("clearing the search clears the page's highlights");
            window.Close();
            return true;
        });
    }

    /// <summary>#2568: redaction marks are drawn on every page shown, also in the continuous view.</summary>
    [Fact]
    public async Task ContinuousView_DrawsTheRedactionMarksOfThePagesShown()
    {
        await OnUiThread(() =>
        {
            var viewer = new PdfViewerControl { ViewMode = PdfViewMode.Continuous };
            var window = new Window { Width = 900, Height = 700, Content = viewer };
            window.Show();
            viewer.Document = PdfDocument.Open(PdfViewerLinkCommentA11yTests.LinksAndCommentsPdf());
            Settle(window);
            var marks = DenseHits(3);

            viewer.SetRedactionMarks(page => page == 1 ? marks : Array.Empty<PdfPageRect>());
            Settle(window);

            var slot = viewer.ContinuousPart.ContinuousSlots![0];
            slot.RedactionMarks.Should().HaveCount(3);
            slot.RedactionMarks.Should().OnlyContain(r => r.Width > 0 && r.Height > 0);

            viewer.SetRedactionMarks(null);
            Settle(window);
            slot.RedactionMarks.Should().BeEmpty();
            window.Close();
            return true;
        });
    }

    [Fact]
    public async Task SinglePageView_ThousandsOfHits_ReplaceInOnePass()
    {
        await OnUiThread(() =>
        {
            var viewer = new PdfViewerControl { ViewMode = PdfViewMode.SinglePage };
            var window = new Window { Width = 900, Height = 700, Content = viewer };
            window.Show();
            viewer.Document = PdfDocument.Open(PdfViewerLinkCommentA11yTests.LinksAndCommentsPdf());
            Settle(window);
            var layer = viewer.SinglePagePart.SearchHighlightsLayer;
            var hits = DenseHits(Hits);

            var clock = Stopwatch.StartNew();
            viewer.SetCurrentPageSearchHighlights(hits, hits[^1]);
            Settle(window);
            clock.Stop();

            layer.Highlights.Should().HaveCount(Hits);
            layer.Highlights.Single(h => h.IsCurrent).Should().BeSameAs(layer.Highlights[^1],
                "the current match is the one named");
            layer.GetVisualChildren().Should().BeEmpty("the layer draws; it holds no child per match");
            clock.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(5));

            // A second page's worth replaces, never appends.
            viewer.SetCurrentPageSearchHighlights(hits.Take(3).ToArray(), null);
            layer.Highlights.Should().HaveCount(3);
            layer.Highlights.Should().NotContain(h => h.IsCurrent);

            viewer.AddSearchHighlight(hits[5], isCurrent: true);
            layer.Highlights.Should().HaveCount(4, "AddSearchHighlight still appends one");
            layer.Highlights[^1].IsCurrent.Should().BeTrue();

            viewer.SetCurrentPageSearchHighlights(Array.Empty<PdfPageRect>(), null);
            layer.Highlights.Should().BeEmpty();
            viewer.AddSearchHighlight(hits[0]);
            viewer.ClearSearchHighlights();
            layer.Highlights.Should().BeEmpty();
            window.Close();
            return true;
        });
    }

    [Fact]
    public void Layer_TakesNoPointer_AndTreatsNullAsEmpty()
    {
        var layer = new SearchHighlightLayer();
        layer.IsHitTestVisible.Should().BeFalse("the highlights never take the selection or link gestures");
        layer.Highlights = null!;
        layer.Highlights.Should().BeEmpty();
    }
}
