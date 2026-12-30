using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using Excise.Core.Document;

using static Excise.Avalonia.Controls.PdfViewerControl;

namespace Excise.Avalonia.Controls;

/// <summary>
/// AcroForm fill in the continuous view (#1807, #2814). Each realized page slot
/// carries its own field inputs; the continuous view forwards here.
/// </summary>
internal sealed class ContinuousFormFieldOverlay
{
    private readonly ContinuousPageView _view;

    internal ContinuousFormFieldOverlay(ContinuousPageView view) => _view = view;

    internal void ClearKeptField() => _fieldToKeepInView = null;

    /// <summary>Room for one page's inputs in the document's tab order; no page has this many fields.</summary>
    private const int TabIndexesPerPage = 10_000;

    /// <summary>Build (or keep) the inputs of one realized page slot at the current zoom.</summary>
    internal void SyncContinuousSlotFormFields(PdfPageSlot slot)
    {
        var provider = _view.PageFormFieldsProvider;
        var doc = _view.Document;
        if (provider == null || doc == null || _view.ZoomLevel <= 0)
        {
            ClearContinuousFormFields(slot);
            return;
        }

        // Built means "asked the provider at this zoom", even when the page has no
        // fields, so a fieldless page does not re-ask on every scroll.
        if (slot.FormFieldsBuiltForZoom == _view.ZoomLevel) return;

        IReadOnlyList<PdfField> fields;
        PdfPage page;
        try
        {
            fields = provider(slot.PageNumber);
            page = _view.State.ShownPage(doc, slot.PageNumber);
        }
        catch (Exception ex) when (Excise.Objects.ExceptionPolicy.IsRecoverable(ex))
        {
            ClearContinuousFormFields(slot);
            return;
        }

        var signature = FormFieldInputFactory.FormFieldSetSignature(FormFieldInputFactory.OrderFormFieldsForTabbing(fields));
        var unitsPerPoint = PointsToDip * _view.ZoomLevel;
        var placements = FormFieldInputFactory.Placements(fields, slot.PageNumber);
        Rect Place(FormFieldInputFactory.Placement placement)
        {
            var dips = PdfCoordinateMapper.ToContinuousDips(
                page, PdfPageRect.FromContentPoints(page.PageNumber, placement.Rect), unitsPerPoint);
            return new Rect(dips.X, dips.Y, Math.Max(dips.Width, 4), Math.Max(dips.Height, 4));
        }

        if (!double.IsNaN(slot.FormFieldsBuiltForZoom) && slot.FormFieldsSignature == signature)
        {
            // Only the zoom changed.
            foreach (var input in slot.FormFieldControls)
            {
                var place = Place(placements[input.TabIndex % TabIndexesPerPage]);
                FormFieldInputFactory.Resize(input, place.Width, place.Height);
                Canvas.SetLeft(input, place.X);
                Canvas.SetTop(input, place.Y);
            }
            slot.FormFieldsBuiltForZoom = _view.ZoomLevel;
            return;
        }

        var focused = FormFieldInputFactory.CaptureFocus(slot.FormFieldControls) ?? _view.Viewer.PendingFormFieldFocus;
        if (focused is { PendingText: null } && slot.FormFieldControls.Any(c => c.IsKeyboardFocusWithin))
            _view.Viewer.HoldFocus();
        slot.FormFieldControls.Clear();
        for (var tabIndex = 0; tabIndex < placements.Count; tabIndex++)
        {
            var place = Place(placements[tabIndex]);

            // Tab order runs through the whole document (#2280): a page numbering its inputs from 0
            // shared indexes with the pages around it, and Tab from page 2's first field went to page 1's
            // second, which focusing scrolled into view.
            var input = FormFieldInputFactory.Build(
                placements[tabIndex], place.Width, place.Height,
                (slot.PageNumber - 1) * TabIndexesPerPage + tabIndex, _view.Viewer);
            if (input == null) continue;

            input.Classes.Add(ContinuousPageView.ContinuousFormFieldClass);
            if (_view.Viewer.OnlyScrolls)
                input.IsHitTestVisible = false;
            Canvas.SetLeft(input, place.X);
            Canvas.SetTop(input, place.Y);
            slot.FormFieldControls.Add(input);
        }

        slot.FormFieldsBuiltForZoom = _view.ZoomLevel;
        slot.FormFieldsSignature = signature;
        if (FormFieldInputFactory.RestoreFocus(slot.FormFieldControls, focused))
            _view.Viewer.PendingFormFieldFocus = null;
    }

    /// <summary>
    /// A field on <paramref name="pages"/> (null: any page) has a new value: draw those pages again. Each
    /// stays on screen, and its inputs keep showing the value themselves, until the new drawing replaces it
    /// (#2537). Unlike <see cref="InvalidateContinuousCache"/> it keeps the inputs, so the focus stays, and
    /// every other page's tiles.
    /// </summary>
    internal void RedrawFieldPages(IReadOnlySet<int>? pages)
    {
        if (_view.Slots == null) return;
        _view.CancelContinuousCellRenders();
        _view.Tiles.Drop(pages);
        _view.RefreshContinuousByteMirrors();
        foreach (var slot in _view.Slots)
        {
            if (pages?.Contains(slot.PageNumber) == false) continue;
            slot.MarkCompositeStale();
            slot.FieldsAwaitDrawing = true;
        }
        _view.RenderVisibleContinuousTiles();
    }

    internal void LetFieldsTakePresses(bool take)
    {
        foreach (var input in (_view.Slots ?? []).SelectMany(slot => slot.FormFieldControls))
            input.IsHitTestVisible = take;
    }

    /// <summary>
    /// The page list keeps the page of the field being filled in, also while that page is out of view (#2734). A
    /// zoom puts it out of view for a moment, before the scroll position follows, and a page that leaves the list
    /// takes the focus of its field along.
    /// </summary>
    internal void KeepPageOfFocusedField(object? sender, FocusChangedEventArgs e)
    {
        if (_view.ContinuousItems == null)
            return;
        var page = FormFieldInputFactory.InputOf(e.NewFocusedElement)?.GetVisualAncestors().OfType<Control>()
            .FirstOrDefault(c => _view.ContinuousItems.IndexFromContainer(c) >= 0);
        KeyboardNavigation.SetTabOnceActiveElement(_view.ContinuousItems, page);
    }

    internal static void ClearContinuousFormFields(PdfPageSlot slot)
    {
        if (slot.FormFieldControls.Count > 0) slot.FormFieldControls.Clear();
        slot.FormFieldsBuiltForZoom = double.NaN;
        slot.FormFieldsSignature = 0;
    }

    /// <summary>
    /// A page's field set changed (a field was added, the document was edited): rebuild the
    /// slots whose signature no longer matches. Slots whose fields are unchanged keep their
    /// inputs, so scrolling, which re-raises <see cref="FormFields"/>, never steals the
    /// focus from a box being typed in.
    /// </summary>
    internal void RefreshContinuousFormFieldsIfChanged()
    {
        if (_view.ContinuousItems == null || _view.Slots == null)
            return;

        var provider = _view.PageFormFieldsProvider;
        foreach (var slot in _view.RealizedSlots())
        {
            if (provider == null) { ClearContinuousFormFields(slot); continue; }
            try
            {
                if (FormFieldInputFactory.FormFieldSetSignature(
                        FormFieldInputFactory.OrderFormFieldsForTabbing(provider(slot.PageNumber)))
                    != slot.FormFieldsSignature)
                {
                    slot.FormFieldsBuiltForZoom = double.NaN;
                }
            }
            catch (Exception ex) when (Excise.Objects.ExceptionPolicy.IsRecoverable(ex)) { slot.FormFieldsBuiltForZoom = double.NaN; }
            SyncContinuousSlotFormFields(slot);
        }
    }

    /// <summary>The page of a form input, from the tab order its page gives it.</summary>
    internal int PageOfInput(Control input) => (input.TabIndex / TabIndexesPerPage) + 1;

    /// <summary>The form inputs built for a page; none while it is out of view.</summary>
    internal IEnumerable<Control> InputsOnPage(int pageNumber) =>
        _view.Slots is { } slots && pageNumber >= 1 && pageNumber <= slots.Count
            ? slots[pageNumber - 1].FormFieldControls
            : [];

    /// <summary>
    /// Scroll to a field and give it the focus, building its page's inputs first when the page was out of view
    /// (#2634). All in one turn, so what is typed next goes to that field.
    /// </summary>
    internal bool FocusFieldOnPage(int pageNumber, FormFieldInputFactory.FocusedInput field)
    {
        if (_view.ContinuousScrollViewer == null || _view.Slots == null || pageNumber > _view.Slots.Count
            || _view.SlotLayoutAwaitingMeasure)
            return false;
        var slot = _view.Slots[pageNumber - 1];
        if (!RevealField(field.FieldName, pageNumber))
            _view.ScrollToPageContinuous(pageNumber);
        _view.Turn.Show(); // what is typed next goes to that field, so its page can't wait
        _view.UpdateLayout();
        if (!_view.IsSlotRealized(slot))
            return false;
        SyncContinuousSlotFormFields(slot);
        _view.UpdateLayout();
        return FormFieldInputFactory.RestoreFocus(slot.FormFieldControls, field);
    }

    /// <summary>The field with the focus when the page list was last rebuilt, until it is known to be in view.</summary>
    private (FormFieldInputFactory.FocusedInput Field, int Page)? _fieldToKeepInView;

    /// <summary>
    /// The pages are about to be laid out again (an entry in a dynamic XFA form): afterwards the field with the
    /// focus must still be on screen (#2635). Not when it was off screen already: the reader scrolled away.
    /// </summary>
    internal void KeepFieldInView(FormFieldInputFactory.FocusedInput field)
    {
        if (_view.ContinuousScrollViewer is not { } scroller)
            return;
        foreach (var slot in _view.RealizedSlots())
        {
            if (slot.FormFieldControls.FirstOrDefault(c => c.IsKeyboardFocusWithin) is not { } input)
                continue;
            // From the offset, not from where the input is arranged: Tab has scrolled, but no layout has run since.
            var top = slot.TopDip + Canvas.GetTop(input) - scroller.Offset.Y;
            if (top + input.Height > 0 && top < scroller.Viewport.Height)
                _fieldToKeepInView = (field, slot.PageNumber);
            return;
        }
    }

    /// <summary>The rebuilt page list has its position: show the kept field again, and give it back the focus.</summary>
    internal void ShowKeptField()
    {
        if (_fieldToKeepInView is not { } kept || _view.SlotLayoutAwaitingMeasure || _view.PendingZoomAnchorPage > 0)
            return;
        _fieldToKeepInView = null;
        var (field, page) = kept;
        // The entry can have moved the field to another page.
        if (_view.PageFormFieldsProvider?.Invoke(page).Any(f => f.FullName == field.FieldName) != true)
        {
            if (_view.Document?.GetAcroForm()?.FindField(field.FieldName)?.PageNumber is not { } moved)
                return;
            page = moved;
        }
        if (InputsOnPage(page).Any(c => c.IsKeyboardFocusWithin))
            RevealField(field.FieldName, page);
        else if (TopLevel.GetTopLevel(_view)?.FocusManager?.GetFocusedElement() is not Visual elsewhere
                 || elsewhere is TopLevel || _view.Viewer.IsVisualAncestorOf(elsewhere))
            FocusFieldOnPage(page, field);
    }

    internal bool RevealField(string name, int pageNumber)
    {
        if (_view.PageFormFieldsProvider?.Invoke(pageNumber).FirstOrDefault(f => f.FullName == name) is not { } field
            || FormFieldInputFactory.InputRect(field) is not { } rect)
            return false;
        _view.RevealAreaContinuous(PdfPageRect.FromContentPoints(pageNumber, rect));
        return true;
    }
}
