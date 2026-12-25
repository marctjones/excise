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
/// AcroForm fill in the continuous view (#1807).
/// </summary>
/// <remarks>
/// <para>
/// Continuous view used to be read-only by design ("editing always happens in
/// single-page mode", #371), and it is the DEFAULT view: a form opened there
/// looked like a plain page and silently took no input. Each realized page slot
/// now carries its own field inputs, built by the same
/// <see cref="FormFieldInputFactory.Build"/> the single-page overlay uses, so the two
/// views cannot fill a field differently, and positioned through the same
/// <see cref="PdfCoordinateMapper"/> the continuous selection highlight uses,
/// so there is one continuous transform, not a second one.
/// </para>
/// <para>
/// Only realized slots hold inputs; they are dropped when the page scrolls out
/// of the realized window (like the page composite, #1466), so a 400-page form
/// never keeps 400 pages of text boxes.
/// </para>
/// </remarks>
internal sealed partial class ContinuousPageView
{
    private const string ContinuousFormFieldClass = "continuous-form-field";

    /// <summary>Room for one page's inputs in the document's tab order; no page has this many fields.</summary>
    private const int TabIndexesPerPage = 10_000;

    /// <summary>Build (or keep) the inputs of one realized page slot at the current zoom.</summary>
    private void SyncContinuousSlotFormFields(PdfPageSlot slot)
    {
        var provider = PageFormFieldsProvider;
        var doc = Document;
        if (provider == null || doc == null || ZoomLevel <= 0)
        {
            ClearContinuousFormFields(slot);
            return;
        }

        // Built means "asked the provider at this zoom", even when the page has no
        // fields, so a fieldless page does not re-ask on every scroll.
        if (slot.FormFieldsBuiltForZoom == ZoomLevel) return;

        IReadOnlyList<PdfField> fields;
        PdfPage page;
        try
        {
            fields = provider(slot.PageNumber);
            page = _state.ShownPage(doc, slot.PageNumber);
        }
        catch (Exception ex) when (Excise.Core.ExceptionPolicy.IsRecoverable(ex))
        {
            ClearContinuousFormFields(slot);
            return;
        }

        var signature = FormFieldInputFactory.FormFieldSetSignature(FormFieldInputFactory.OrderFormFieldsForTabbing(fields));
        var unitsPerPoint = PointsToDip * ZoomLevel;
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
            slot.FormFieldsBuiltForZoom = ZoomLevel;
            return;
        }

        var focused = FormFieldInputFactory.CaptureFocus(slot.FormFieldControls) ?? _viewer.PendingFormFieldFocus;
        if (focused is { PendingText: null } && slot.FormFieldControls.Any(c => c.IsKeyboardFocusWithin))
            _viewer.HoldFocus();
        slot.FormFieldControls.Clear();
        for (var tabIndex = 0; tabIndex < placements.Count; tabIndex++)
        {
            var place = Place(placements[tabIndex]);

            // Tab order runs through the whole document (#2280): a page numbering its inputs from 0
            // shared indexes with the pages around it, and Tab from page 2's first field went to page 1's
            // second, which focusing scrolled into view.
            var input = FormFieldInputFactory.Build(
                placements[tabIndex], place.Width, place.Height,
                (slot.PageNumber - 1) * TabIndexesPerPage + tabIndex, _viewer);
            if (input == null) continue;

            input.Classes.Add(ContinuousFormFieldClass);
            if (_viewer.OnlyScrolls)
                input.IsHitTestVisible = false;
            Canvas.SetLeft(input, place.X);
            Canvas.SetTop(input, place.Y);
            slot.FormFieldControls.Add(input);
        }

        slot.FormFieldsBuiltForZoom = ZoomLevel;
        slot.FormFieldsSignature = signature;
        if (FormFieldInputFactory.RestoreFocus(slot.FormFieldControls, focused))
            _viewer.PendingFormFieldFocus = null;
    }

    /// <summary>
    /// A field on <paramref name="pages"/> (null: any page) has a new value: draw those pages again. Each
    /// stays on screen, and its inputs keep showing the value themselves, until the new drawing replaces it
    /// (#2537). Unlike <see cref="InvalidateContinuousCache"/> it keeps the inputs, so the focus stays, and
    /// every other page's tiles.
    /// </summary>
    internal void RedrawFieldPages(IReadOnlySet<int>? pages)
    {
        if (_continuousSlots == null) return;
        CancelContinuousCellRenders();
        for (var node = _continuousCache.First; node != null;)
        {
            var next = node.Next;
            if (pages?.Contains(node.Value.Key.Page) != false)
            {
                _continuousCache.Remove(node);
                _continuousLookAheadTiles.Remove(node.Value.Key);
                node.Value.Bitmap.Dispose();
            }
            node = next;
        }
        RefreshContinuousByteMirrors();
        foreach (var slot in _continuousSlots)
        {
            if (pages?.Contains(slot.PageNumber) == false) continue;
            slot.MarkCompositeStale();
            slot.FieldsAwaitDrawing = true;
        }
        RenderVisibleContinuousTiles();
    }

    internal void LetFieldsTakePresses(bool take)
    {
        foreach (var input in (_continuousSlots ?? []).SelectMany(slot => slot.FormFieldControls))
            input.IsHitTestVisible = take;
    }

    /// <summary>
    /// The page list keeps the page of the field being filled in, also while that page is out of view (#2734). A
    /// zoom puts it out of view for a moment, before the scroll position follows, and a page that leaves the list
    /// takes the focus of its field along.
    /// </summary>
    private void KeepPageOfFocusedField(object? sender, FocusChangedEventArgs e)
    {
        if (ContinuousItems == null)
            return;
        var page = FormFieldInputFactory.InputOf(e.NewFocusedElement)?.GetVisualAncestors().OfType<Control>()
            .FirstOrDefault(c => ContinuousItems.IndexFromContainer(c) >= 0);
        KeyboardNavigation.SetTabOnceActiveElement(ContinuousItems, page);
    }

    private static void ClearContinuousFormFields(PdfPageSlot slot)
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
        if (ViewMode != PdfViewMode.Continuous || ContinuousItems == null || _continuousSlots == null)
            return;

        var provider = PageFormFieldsProvider;
        foreach (var slot in RealizedSlots())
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
            catch (Exception ex) when (Excise.Core.ExceptionPolicy.IsRecoverable(ex)) { slot.FormFieldsBuiltForZoom = double.NaN; }
            SyncContinuousSlotFormFields(slot);
        }
    }

    /// <summary>The page of a form input, from the tab order its page gives it.</summary>
    internal int PageOfInput(Control input) => (input.TabIndex / TabIndexesPerPage) + 1;

    /// <summary>The form inputs built for a page; none while it is out of view.</summary>
    internal IEnumerable<Control> InputsOnPage(int pageNumber) =>
        _continuousSlots is { } slots && pageNumber >= 1 && pageNumber <= slots.Count
            ? slots[pageNumber - 1].FormFieldControls
            : [];

    /// <summary>
    /// Scroll to a field and give it the focus, building its page's inputs first when the page was out of view
    /// (#2634). All in one turn, so what is typed next goes to that field.
    /// </summary>
    internal bool FocusFieldOnPage(int pageNumber, FormFieldInputFactory.FocusedInput field)
    {
        if (ContinuousScrollViewer == null || _continuousSlots == null || pageNumber > _continuousSlots.Count
            || _slotLayoutAwaitingMeasure)
            return false;
        var slot = _continuousSlots[pageNumber - 1];
        if (!RevealField(field.FieldName, pageNumber))
            ScrollToPageContinuous(pageNumber);
        UpdateLayout();
        if (!IsSlotRealized(slot))
            return false;
        SyncContinuousSlotFormFields(slot);
        UpdateLayout();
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
        if (ContinuousScrollViewer is not { } scroller)
            return;
        foreach (var slot in RealizedSlots())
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
    private void ShowKeptField()
    {
        if (_fieldToKeepInView is not { } kept || _slotLayoutAwaitingMeasure || _pendingZoomAnchorPage > 0)
            return;
        _fieldToKeepInView = null;
        var (field, page) = kept;
        // The entry can have moved the field to another page.
        if (PageFormFieldsProvider?.Invoke(page).Any(f => f.FullName == field.FieldName) != true)
        {
            if (Document?.GetAcroForm()?.FindField(field.FieldName)?.PageNumber is not { } moved)
                return;
            page = moved;
        }
        if (InputsOnPage(page).Any(c => c.IsKeyboardFocusWithin))
            RevealField(field.FieldName, page);
        else if (TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() is not Visual elsewhere
                 || elsewhere is TopLevel || _viewer.IsVisualAncestorOf(elsewhere))
            FocusFieldOnPage(page, field);
    }

    internal bool RevealField(string name, int pageNumber)
    {
        if (PageFormFieldsProvider?.Invoke(pageNumber).FirstOrDefault(f => f.FullName == name) is not { } field
            || FormFieldInputFactory.InputRect(field) is not { } rect)
            return false;
        RevealAreaContinuous(PdfPageRect.FromContentPoints(pageNumber, rect));
        return true;
    }
}
