using System.Collections.Generic;
using System.Collections.Specialized;
using Excise.Authoring.Editing;

namespace Excise.Avalonia.Controls;

/// <summary>
/// The typewriter layer follows the bound operations collection (#1648, #2814).
/// </summary>
internal sealed class ViewerTypewriterWatch
{
    private readonly PdfViewerControl _viewer;
    private INotifyCollectionChanged? _watched;

    internal ViewerTypewriterWatch(PdfViewerControl viewer) => _viewer = viewer;

    internal void OnOperationsChanged(
        IEnumerable<PdfTypewriterTextOperation>? oldValue,
        IEnumerable<PdfTypewriterTextOperation>? newValue)
    {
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

        _viewer.TypewriterBoxes.Redraw();
    }

    private void OnCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.Action is NotifyCollectionChangedAction.Add
            or NotifyCollectionChangedAction.Remove
            or NotifyCollectionChangedAction.Reset)
        {
            // #1648: placing a box abandons any earlier one nobody typed in.
            // The new box is exempt — it is empty by definition.
            if (e.Action is NotifyCollectionChangedAction.Add
                && e.NewItems?.Count == 1
                && e.NewItems[0] is PdfTypewriterTextOperation added)
            {
                _viewer.DiscardEmptyPendingTypewriterText(except: added.Id);
            }

            _viewer.TypewriterBoxes.Redraw();
        }
    }
}
