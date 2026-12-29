using System;
using System.Threading.Tasks;
using Excise.Core.Document;

namespace Excise.Avalonia.Controls;

/// <summary>
/// The viewer reacts to a new document, page, reading order or render version (#2814).
/// Class handlers stay on <see cref="PdfViewerControl"/> and forward here.
/// </summary>
internal sealed class ViewerDocumentReactions
{
    private readonly PdfViewerControl _viewer;

    internal ViewerDocumentReactions(PdfViewerControl viewer) => _viewer = viewer;

    // An exception escaping an async void handler is unhandled and ends the process,
    // so each one reports through the viewer's own error state instead (#2151).
    internal async void OnDocumentChanged() => await RunGuardedAsync(OnDocumentChangedCoreAsync);

    internal async Task RunGuardedAsync(Func<Task> action)
    {
        try
        {
            await action();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _viewer.SetHasErrorFromSinglePageView(true);
            _viewer.SetErrorMessageFromSinglePageView($"Failed to update the view: {ex.Message}");
        }
    }

    private async Task OnDocumentChangedCoreAsync()
    {
        // Drop cached bitmaps from the prior document (would render at wrong
        // pages otherwise) and cancel any render that was still finishing
        // for that document. Same for the page-letters cache used by
        // text-selection — if it referenced a page from the old document
        // we'd hit-test against stale glyphs.
        _viewer.InvalidatePageCache();
        _viewer.SinglePagePart.CancelRender();
        _viewer.SetIsLoadingFromSinglePageView(false);
        _viewer.SinglePagePart.ForgetPageLetters();
        _viewer.PageCaches.ClearLinks();
        _viewer.ClearSelectionHighlight();

        var keepPagesOnScreen = _viewer.ContinuousPart.TakeKeepPagesOnScreenRequest();
        _viewer.ContinuousPart.InvalidateContinuousCache(keepPagesOnScreen);
        if (_viewer.Document != null)
        {
            RefreshPageAnnotations();
            _viewer.RedrawTypewriterLayer();
            if (_viewer.ViewMode == PdfViewMode.Continuous)
            {
                // #1876: a save's reload renders into the slots it kept.
                if (keepPagesOnScreen)
                    _viewer.ContinuousPart.RenderVisibleContinuousTiles();
                else
                    _viewer.ContinuousPart.RebuildContinuous();
                // #1473: the single-page Image is hidden in continuous view, so
                // rendering it here was a full page render nobody saw, plus a
                // bitmap held in the single-page cache. OnViewModeChanged renders
                // the current page when single-page becomes visible. Drop the
                // hidden Image's Source: InvalidatePageCache above has disposed
                // it, and an Image measured with a disposed bitmap throws.
                _viewer.ClearDisplay();
            }
            else
            {
                await _viewer.RenderCurrentPageAsync();
            }
        }
        else
        {
            _viewer.Annotations = null;
            _viewer.RedrawTypewriterLayer();
            _viewer.ClearDisplay();
            _viewer.ContinuousPart.ClearContinuous();
        }

        _viewer.UpdateViewerAutomationProperties();
    }

    // Guards the scroll -> CurrentPage -> scroll feedback loop.
    private bool _pageFollowsScroll;

    /// <summary>The page is being named after what the view shows, not gone to.</summary>
    internal bool PageFollowsScroll => _pageFollowsScroll;

    /// <summary>The reader scrolled the continuous view to <paramref name="page"/>: name it, without scrolling to it.</summary>
    internal void FollowScroll(int page)
    {
        _pageFollowsScroll = true;
        try { _viewer.CurrentPage = page; }
        finally { _pageFollowsScroll = false; }
    }

    internal async void OnCurrentPageChanged() => await RunGuardedAsync(OnCurrentPageChangedCoreAsync);

    private async Task OnCurrentPageChangedCoreAsync()
    {
        _viewer._renderLoopWarmth.Touch();
        if (_viewer.Document != null && _viewer.CurrentPage >= 1 && _viewer.CurrentPage <= _viewer.Document.PageCount)
        {
            if (_viewer.ViewMode == PdfViewMode.Continuous)
            {
                if (!_pageFollowsScroll)
                {
                    _viewer.ContinuousPart.ScrollToPageContinuous(_viewer.CurrentPage);
                }

                _viewer.RaisePageChanged(_viewer.CurrentPage);
                _viewer.UpdateViewerAutomationProperties();
                return;
            }

            // Drop selection state from the previous page — the cached
            // letters won't match the new page's geometry and we'd
            // otherwise hit-test against stale glyphs.
            _viewer.SinglePagePart.ForgetPageLetters();
            _viewer.SinglePagePart.ForgetLetterSelection();
            _viewer.PageCaches.ClearLinks();
            _viewer.ClearSelectionHighlight();

            // Load annotations for the new page and refresh the overlay.
            RefreshPageAnnotations();
            _viewer.RedrawTypewriterLayer();

            await _viewer.RenderCurrentPageAsync();
            _viewer.RaisePageChanged(_viewer.CurrentPage);
            _viewer.UpdateViewerAutomationProperties();

            // A switch to continuous view that happened while this render awaited
            // already carried the reading fraction through OnViewModeChanged.
            // Do not replace it with a late page-top scroll (#1931).
        }
    }

    /// <summary>
    /// The reading-order strategy changed (#774): drop the cached per-page
    /// letter ordering (single-page and continuous) so the next selection
    /// re-sorts with the new strategy. Any in-flight selection endpoints are
    /// cleared because they reference letters from the stale ordering.
    /// </summary>
    internal void OnReadingOrderStrategyChanged()
    {
        _viewer.SinglePagePart.ForgetReadingOrder();
        _viewer.SinglePagePart.ForgetLetterSelection();
        _viewer.ContinuousPart.InvalidateContinuousCache();
    }

    internal void OnRenderVersionChanged()
    {
        if (_viewer.Document == null)
            return;
        _viewer.RememberFocusedFormField();
        ShowPagesAgain();

        // A RenderVersion bump means the page content was rewritten (e.g. a
        // redaction was applied) — the accessible page text must follow
        // (issue #631).
        _viewer.NotifyAutomationPageTextChangedIfNeeded();
    }

    /// <summary>Drop every drawn page and what was measured on it, and draw the pages on screen again.</summary>
    internal void ShowPagesAgain()
    {
        _viewer.InvalidatePageCache();
        _viewer.ContinuousPart.InvalidateContinuousCache();
        _viewer.SinglePagePart.ForgetPageLetters();
        _viewer.SinglePagePart.ForgetLetterSelection();
        _viewer.PageCaches.ClearLinks();
        _viewer.ClearSelectionHighlight();
        RefreshPageAnnotations();
        _viewer.RefreshSelectedAnnotation();
        _viewer.RedrawTypewriterLayer();

        if (_viewer.ViewMode == PdfViewMode.Continuous)
        {
            // #2266: a single-page render of the old content must not land after this.
            _viewer.SinglePagePart.CancelRender();
            _viewer.ContinuousPart.RebuildContinuous();
            _viewer.ContinuousPart.RenderVisibleContinuousTiles();
            // The hidden single-page Image must not keep the page as it was
            // before the change (#1473); InvalidatePageCache spared that bitmap
            // only while shown, and ClearDisplay releases it (#2289).
            _viewer.ClearDisplay();
        }
        else
        {
            _ = _viewer.RenderCurrentPageAsync();
        }
    }

    internal void RefreshPageAnnotations()
    {
        if (_viewer.Document == null || _viewer.CurrentPage < 1 || _viewer.CurrentPage > _viewer.Document.PageCount)
        {
            _viewer.Annotations = null;
            return;
        }
        try
        {
            var page = _viewer.Document.GetPage(_viewer.CurrentPage);
            _viewer.Annotations = page.GetAnnotations();
        }
        catch (Exception ex) when (Excise.Core.ExceptionPolicy.IsRecoverable(ex))
        {
            _viewer.Annotations = null;
        }
    }
}
