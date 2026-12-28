namespace Excise.Avalonia.Controls;

/// <summary>Switches the viewer between continuous and single-page, keeping the reading position.</summary>
internal sealed class ViewerViewModeSwitch
{
    private readonly PdfViewerControl _viewer;

    internal ViewerViewModeSwitch(PdfViewerControl viewer) => _viewer = viewer;

    internal void WireSinglePageView()
    {
        _viewer.SinglePagePart.TextSelected += (_, e) => _viewer.RaiseTextSelected(e);
        _viewer.SinglePagePart.TypewriterTextCreated += (_, e) => _viewer.RaiseTypewriterTextCreated(e);
        _viewer.SinglePagePart.TypewriterTextEdited += (_, e) => _viewer.RaiseTypewriterTextEdited(e);
        _viewer.SinglePagePart.TypewriterTextBoundsChanged += (_, e) => _viewer.RaiseTypewriterTextBoundsChanged(e);
        _viewer.SinglePagePart.TypewriterTextDeleted += (_, e) => _viewer.RaiseTypewriterTextDeleted(e);
        _viewer.SinglePagePart.Attach(_viewer, _viewer.ContinuousPart);
    }

    internal void WireContinuousView()
    {
        _viewer.ContinuousPart.AnchorPageChanged += OnContinuousAnchorPageChanged;
        _viewer.ContinuousPart.ViewportChanged += _viewer.OnScrollViewerViewportChanged;
        _viewer.ContinuousPart.TextSelected += (_, e) => _viewer.RaiseTextSelected(e);
        _viewer.ContinuousPart.CachesInvalidated += () =>
        {
            _viewer.PageCaches.Clear();
            _viewer.Photos.PagesChanged();
            _viewer.Pointer.Annotations.ForgetHoveredAnnotation();
        };
        _viewer.ContinuousPart.Attach(_viewer);
    }

    internal void OnViewModeChanged()
    {
        bool continuous = _viewer.ViewMode == PdfViewMode.Continuous;
        PdfViewerControl.Trace($"ViewMode -> {_viewer.ViewMode} page={_viewer.CurrentPage} zoom={_viewer.ZoomLevel:F3} " +
              $"contOffset={_viewer.ContinuousPart.ContinuousScrollViewer?.Offset.Y:F0}/{_viewer.ContinuousPart.ContinuousScrollViewer?.Extent.Height:F0} " +
              $"singleOffset={_viewer.SinglePagePart.PdfScrollViewer?.Offset.Y:F0}/{_viewer.SinglePagePart.PdfScrollViewer?.Extent.Height:F0}");

        IReadingPositionSource outgoing = continuous ? _viewer.SinglePagePart : _viewer.ContinuousPart;
        double fraction = outgoing.CaptureIntraPageFraction();

        if (_viewer.ContinuousPart.ContinuousScrollViewer != null) _viewer.ContinuousPart.ContinuousScrollViewer.IsVisible = continuous;
        if (_viewer.SinglePagePart.PdfScrollViewer != null) _viewer.SinglePagePart.PdfScrollViewer.IsVisible = !continuous;

        if (continuous)
        {
            _viewer.SinglePagePart.CancelSinglePageLookAhead();
            _viewer.SinglePagePart.CancelRender();
            _viewer.SetIsLoadingFromSinglePageView(false);
        }
        else _viewer.ContinuousPart.CancelContinuousLookAhead();

        if (continuous)
        {
            _viewer.ContinuousPart.ShowAt(fraction);
            _viewer.ReportActiveViewport();
        }
        else
        {
            _viewer.ReportActiveViewport();
            _viewer.SinglePagePart.ShowAt(fraction);
        }

        _viewer.UpdateViewerAutomationProperties();
    }

    private void OnContinuousAnchorPageChanged(int page)
    {
        _viewer.SyncingPageFromScroll = true;
        try { _viewer.CurrentPage = page; }
        finally { _viewer.SyncingPageFromScroll = false; }
    }
}
