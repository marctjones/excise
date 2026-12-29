using System.Collections.Generic;
using System.Collections.Specialized;

namespace Excise.Avalonia.Controls;

/// <summary>
/// Hidden-text highlights follow the bound collection (#2814). <see cref="ViewerPageBoxes"/> draws them.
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
        _viewer.PageBoxes.Redraw();
    }

    private void OnCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
        => _viewer.PageBoxes.Redraw();
}
