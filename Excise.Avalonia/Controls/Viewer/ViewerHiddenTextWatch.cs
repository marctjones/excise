using System.Collections.Generic;
using System.Collections.Specialized;

namespace Excise.Avalonia.Controls;

/// <summary>
/// Hidden-text highlights follow the bound collection (#2814). Drawing stays on the single-page view.
/// </summary>
internal sealed class ViewerHiddenTextWatch
{
    private readonly PdfViewerControl _viewer;
    private INotifyCollectionChanged? _watched;

    internal ViewerHiddenTextWatch(PdfViewerControl viewer) => _viewer = viewer;

    internal void OnHighlightsChanged(
        IEnumerable<HiddenTextHighlight>? oldValue,
        IEnumerable<HiddenTextHighlight>? newValue)
    {
        // If the bound value is an ObservableCollection, subscribe to its
        // changes so the overlay repaints when the VM adds/removes hits.
        if (_watched != null)
        {
            _watched.CollectionChanged -= OnCollectionChanged;
            _watched = null;
        }
        if (newValue is INotifyCollectionChanged notify)
        {
            _watched = notify;
            notify.CollectionChanged += OnCollectionChanged;
        }
        _viewer.RedrawHiddenTextOverlays();
    }

    private void OnCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
        => _viewer.RedrawHiddenTextOverlays();
}
