using System;
using Excise.Core.Document;
using Excise.Core.Localization;
using Excise.Objects.Localization;

namespace Excise.Avalonia.Controls;

/// <summary>
/// The viewer reacts to a new document, page, reading order or render version (#2814).
/// Class handlers stay on <see cref="PdfViewerControl"/> and forward here.
/// </summary>
internal sealed class ViewerDocumentReactions
{
    private readonly PdfViewerControl _viewer;

    internal ViewerDocumentReactions(PdfViewerControl viewer) => _viewer = viewer;

    /// <summary>A page that can't be read shows an error over the pages instead of ending the process (#2151).</summary>
    private void RunGuarded(Action action)
    {
        try
        {
            action();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _viewer.SetError(MessageText.Format(Messages.FailedToUpdateTheView, ex.Message));
        }
    }

    internal void OnDocumentChanged() => RunGuarded(() =>
    {
        // Everything read from or drawn of the prior document would be wrong for this one.
        _viewer.InvalidatePageCache();
        _viewer.PageCaches.ClearLinks();
        _viewer.ClearSelectionHighlight();

        var keepPagesOnScreen = _viewer.ContinuousPart.TakeKeepPagesOnScreenRequest();
        _viewer.ContinuousPart.InvalidateContinuousCache(keepPagesOnScreen);
        if (_viewer.Document != null)
        {
            RefreshPageAnnotations();
            _viewer.RedrawPageOverlays();
            // #1876: a save's reload renders into the slots it kept.
            if (keepPagesOnScreen)
                _viewer.ContinuousPart.RenderVisibleContinuousTiles();
            else
                _viewer.ContinuousPart.RebuildContinuous();
        }
        else
        {
            _viewer.Annotations = null;
            _viewer.RedrawPageOverlays();
            _viewer.ContinuousPart.ClearContinuous();
        }

        _viewer.UpdateViewerAutomationProperties();
    });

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

    internal void OnCurrentPageChanged() => RunGuarded(() =>
    {
        _viewer._renderLoopWarmth.Touch();
        if (_viewer.Document == null || _viewer.CurrentPage < 1 || _viewer.CurrentPage > _viewer.Document.PageCount)
            return;

        if (_viewer.ViewMode == PdfViewMode.SinglePage)
        {
            // A selection belongs to the page that leaves the screen.
            _viewer.ClearSelectionHighlight();
            RefreshPageAnnotations();
            _viewer.ContinuousPart.ScrollToPageContinuous(_viewer.CurrentPage);
        }
        else if (!_pageFollowsScroll)
        {
            _viewer.ContinuousPart.ScrollToPageContinuous(_viewer.CurrentPage);
        }

        _viewer.RaisePageChanged(_viewer.CurrentPage);
        _viewer.UpdateViewerAutomationProperties();
    });

    /// <summary>
    /// The reading-order strategy changed (#774): the next selection sorts the letters again, and one in
    /// progress goes, because its ends are letters of the old order.
    /// </summary>
    internal void OnReadingOrderStrategyChanged() => _viewer.ContinuousPart.InvalidateContinuousCache();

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
        _viewer.PageCaches.ClearLinks();
        _viewer.ClearSelectionHighlight();
        RefreshPageAnnotations();
        _viewer.RefreshSelectedAnnotation();
        _viewer.RedrawPageOverlays();
        _viewer.ContinuousPart.RebuildContinuous();
        _viewer.ContinuousPart.RenderVisibleContinuousTiles();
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
        catch (Exception ex) when (Excise.Objects.ExceptionPolicy.IsRecoverable(ex))
        {
            _viewer.Annotations = null;
        }
    }
}
