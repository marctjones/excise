using System;

namespace Excise.Avalonia.Controls;

/// <summary>Page turns and zoom on the viewer.</summary>
internal sealed class ViewerZoom
{
    private readonly PdfViewerControl _viewer;

    internal ViewerZoom(PdfViewerControl viewer) => _viewer = viewer;

    internal void OnZoomLevelChanged()
    {
        _viewer.SinglePagePart.OnZoomLevelChanged();
        if (_viewer.ViewMode == PdfViewMode.Continuous)
        {
            _viewer.ContinuousPart.ApplyContinuousZoom();
        }
        else
        {
            // Single-page: the ScaleTransform above gives instant visual zoom;
            // re-render at the new zoom's device resolution so text re-crisps
            // instead of upscaling the previous raster (#683). RenderCurrentPageAsync
            // cancels any in-flight render, so a fast zoom coalesces to the last
            // level; a cache hit at an already-seen zoom is instant. A pinch renders
            // once, when it ends (#2390).
            if (!_viewer.GestureZoom.PinchActive)
                _ = _viewer.RenderCurrentPageAsync();
        }
        _viewer.UpdateViewerAutomationProperties();
    }

    internal void NextPage()
    {
        if (_viewer.Document != null && _viewer.CurrentPage < _viewer.Document.PageCount)
            _viewer.CurrentPage++;
    }

    internal void PreviousPage()
    {
        if (_viewer.CurrentPage > 1)
            _viewer.CurrentPage--;
    }

    internal void ZoomIn()
    {
        _viewer.SetCurrentValue(PdfViewerControl.ZoomLevelProperty, Math.Min(_viewer.ZoomLevel * 1.25, 5.0));
        _viewer.UpdateViewerAutomationProperties();
    }

    internal void ZoomOut()
    {
        _viewer.SetCurrentValue(PdfViewerControl.ZoomLevelProperty, Math.Max(_viewer.ZoomLevel / 1.25, 0.1));
        _viewer.UpdateViewerAutomationProperties();
    }

    internal void ZoomToActualSize()
    {
        _viewer.SetCurrentValue(PdfViewerControl.ZoomLevelProperty, 1.0);
        _viewer.UpdateViewerAutomationProperties();
    }
}
