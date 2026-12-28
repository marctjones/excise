using Avalonia.Controls;
using Excise.Core.Document;
using Excise.Core.Primitives;
using static Excise.Avalonia.Controls.PdfViewerControl;

namespace Excise.Avalonia.Controls;

/// <summary>Form-field inputs over the single-page view.</summary>
internal sealed class SinglePageFormOverlay
{
    private readonly SinglePageView _view;

    internal SinglePageFormOverlay(SinglePageView view) => _view = view;

    internal void RedrawFormFieldsLayer()
    {
        var layer = _view.FormFieldsLayer;
        if (layer == null) return;
        // The hidden single-page layer is redrawn in continuous view too; it must not take the
        // viewer's focus memo, which belongs to the continuous slot's inputs then (#2030).
        var focused = FormFieldInputFactory.CaptureFocus(layer.Children)
            ?? (_view.ViewMode != PdfViewMode.Continuous ? _view.Viewer.PendingFormFieldFocus : null);
        // A Tab across pages is on its way here (#2634), unless the focus has gone elsewhere meanwhile.
        if (_view.Viewer.TabbedToField is { } tabbed && tabbed.Page == _view.CurrentPage && focused != null)
            focused = tabbed.Field;
        _view.Viewer.TabbedToField = null;
        layer.Children.Clear();

        var fields = _view.FormFields;
        if (fields == null || _view.Document == null || fields.Count == 0) return;

        var placements = FormFieldInputFactory.Placements(fields, _view.CurrentPage);

        for (var tabIndex = 0; tabIndex < placements.Count; tabIndex++)
        {
            var placement = placements[tabIndex];
            var viewerRect = ToAvaloniaRect(_view.ToViewerDips(ContentRect(placement.Rect, _view.CurrentPage)));
            double dipW = Math.Max(viewerRect.Width, 4);
            double dipH = Math.Max(viewerRect.Height, 4);

            var input = FormFieldInputFactory.Build(placement, dipW, dipH, tabIndex, _view.Viewer);
            if (input == null) continue;

            Canvas.SetLeft(input, viewerRect.X);
            Canvas.SetTop(input, viewerRect.Y);
            layer.Children.Add(input);
        }

        if (FormFieldInputFactory.RestoreFocus(layer.Children, focused))
            _view.Viewer.PendingFormFieldFocus = null;
    }

    internal static PdfPageRect ContentRect(PdfRectangle rect, int pageNumber) =>
        PdfPageRect.FromPdfRectangle(pageNumber, rect, PdfCoordinateSpace.ContentPoints);
}
