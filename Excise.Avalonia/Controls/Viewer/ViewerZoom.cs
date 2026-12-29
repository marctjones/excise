using System;

namespace Excise.Avalonia.Controls;

/// <summary>Page turns and zoom on the viewer.</summary>
internal sealed class ViewerZoom
{
    private readonly PdfViewerControl _viewer;

    internal ViewerZoom(PdfViewerControl viewer) => _viewer = viewer;

    internal void OnZoomLevelChanged()
    {
        _viewer.ContinuousPart.ApplyContinuousZoom();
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
