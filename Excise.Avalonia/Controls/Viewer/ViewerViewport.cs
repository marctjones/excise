using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Reactive;

namespace Excise.Avalonia.Controls;

/// <summary>The inside-the-scrollbars viewport of the view on screen.</summary>
internal sealed class ViewerViewport
{
    private readonly PdfViewerControl _viewer;
    private Size _lastReported;
    private IDisposable? _subscription;

    internal ViewerViewport(PdfViewerControl viewer) => _viewer = viewer;

    internal void SubscribeSinglePage()
    {
        if (_subscription != null || _viewer.SinglePagePart.PdfScrollViewer == null) return;

        // AnonymousObserver (Avalonia.Reactive) rather than a Subscribe(Action<T>)
        // overload — the latter comes from System.Reactive (Rx), which this
        // library deliberately does NOT depend on (the app got it transitively
        // via ReactiveUI). Avalonia ships AnonymousObserver for exactly this. (#365)
        _subscription = _viewer.SinglePagePart.PdfScrollViewer
            .GetObservable(ScrollViewer.ViewportProperty)
            .Subscribe(new AnonymousObserver<Size>(_viewer.OnScrollViewerViewportChanged));
    }

    internal void Unsubscribe()
    {
        _subscription?.Dispose();
        _subscription = null;
    }

    internal Size GetVisibleViewportSize()
    {
        if (_viewer.ViewMode == PdfViewMode.Continuous && _viewer.ContinuousPart.ContinuousScrollViewer != null)
        {
            var cv = _viewer.ContinuousPart.ContinuousScrollViewer.Viewport;
            if (cv.Width > 0 && cv.Height > 0) return cv;
        }

        if (_viewer.SinglePagePart.PdfScrollViewer != null)
        {
            var v = _viewer.SinglePagePart.PdfScrollViewer.Viewport;
            if (v.Width > 0 && v.Height > 0) return v;
        }
        return _viewer.Bounds.Size;
    }

    internal void OnScrollViewerViewportChanged(Size newViewport)
    {
        if (newViewport.Width <= 0 || newViewport.Height <= 0) return;
        if (Math.Abs(newViewport.Width - _lastReported.Width) < 0.5 &&
            Math.Abs(newViewport.Height - _lastReported.Height) < 0.5) return;
        _lastReported = newViewport;
        _viewer.RaiseVisibleViewportChanged(newViewport);
    }

    internal void ReportActiveViewport()
    {
        var viewport = GetVisibleViewportSize();
        if (viewport.Width > 0 && viewport.Height > 0)
            OnScrollViewerViewportChanged(viewport);
    }
}
