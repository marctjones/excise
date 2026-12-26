using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using Excise.Core.Document;

namespace Excise.Avalonia.Controls;

/// <summary>
/// Form-field fill, Tab across pages, and redraw after a field changes (#1807, #2634, #2814).
/// The viewer keeps the public names and forwards here.
/// </summary>
internal sealed class ViewerFormFieldNavigation
{
    private readonly PdfViewerControl _viewer;

    internal ViewerFormFieldNavigation(PdfViewerControl viewer) => _viewer = viewer;

    internal void EditStored(PdfField field, string? newValue, string? oldValue)
    {
        if (field.LinkedChanges is { Count: > 0 } changed)
            FormFieldInputFactory.ShowChangedValues(_viewer.GetVisualDescendants().OfType<Control>(), changed);
        if (field.FieldType != PdfFieldType.Button && field.XfaEditInfo == null)
            RedrawPagesShowing(field);
        _viewer.RaiseFormFieldEdited(
            new FormFieldEditedEventArgs(field, newValue, field.PageNumber ?? _viewer.CurrentPage, oldValue));
    }

    internal void RedrawPagesShowing(PdfField field)
    {
        if (_viewer.Document == null) return;
        var pages = new HashSet<int>();
        foreach (var changed in field.LinkedChanges.Select(c => c.Field).Append(field))
        {
            foreach (var page in changed.WidgetPageNumbers.Append(changed.PageNumber))
            {
                if (page is { } number) pages.Add(number);
            }
        }
        if (_viewer.ViewMode == PdfViewMode.Continuous)
        {
            _viewer.SinglePagePart.CancelRender();
            _viewer.SinglePagePart.InvalidateCache(pages);
            _viewer.ClearDisplay();
            _viewer.ContinuousPart.RedrawFieldPages(pages);
        }
        else
        {
            _viewer.ContinuousPart.InvalidateContinuousCache();
            _viewer.SinglePagePart.RedrawFieldPages(pages);
        }
    }

    internal bool TabToAnotherPage(object? source, bool backward) =>
        MoveFromField(source, backward, onlyToAnotherPage: true);

    internal bool MoveToFormField(bool backward) =>
        MoveFromField(TopLevel.GetTopLevel(_viewer)?.FocusManager?.GetFocusedElement(), backward, onlyToAnotherPage: false);

    internal void ShowFocusedFormField(double minimumZoom = 0)
    {
        if (_viewer.ViewMode != PdfViewMode.Continuous
            || FormFieldInputFactory.InputOf(TopLevel.GetTopLevel(_viewer)?.FocusManager?.GetFocusedElement()) is not { Tag: PdfField field } input
            || !_viewer.IsVisualAncestorOf(input))
            return;
        var page = _viewer.ContinuousPart.PageOfInput(input);
        var focused = FormFieldInputFactory.CaptureFocus([input]);
        if (minimumZoom > _viewer.ZoomLevel && input.TranslatePoint(new Point(0, input.Bounds.Height / 2), _viewer) is { } at)
        {
            if (focused is { PendingText: null })
                HoldFocus();
            _viewer.ZoomAt(minimumZoom, at);
            _viewer.UpdateLayout();
        }
        _viewer.ContinuousPart.RevealField(field.FullName, page);
        if (focused is { } lost && !_viewer.ContinuousPart.InputsOnPage(page).Any(c => c.IsKeyboardFocusWithin))
            _viewer.ContinuousPart.FocusFieldOnPage(page, lost);
    }

    internal bool HoldFocus() =>
        _viewer.FocusHolder is { } holder
        && TopLevel.GetTopLevel(_viewer)?.FocusManager?.GetFocusedElement() is TextBox { Tag: PdfField }
        && holder.Focus();

    internal bool MoveFromField(object? source, bool backward, bool onlyToAnotherPage)
    {
        if (_viewer.Document is not { } doc || _viewer.PageFormFieldsProvider is not { } provider
            || FormFieldInputFactory.InputOf(source) is not { } input || input is ComboBox { IsDropDownOpen: true })
            return false;
        var continuous = _viewer.ViewMode == PdfViewMode.Continuous;
        if (!continuous && _viewer.TabbedToField?.Page == _viewer.CurrentPage)
            return true;
        var page = continuous ? _viewer.ContinuousPart.PageOfInput(input) : _viewer.CurrentPage;
        IEnumerable<Control> beside = continuous
            ? _viewer.ContinuousPart.InputsOnPage(page)
            : _viewer.SinglePagePart.FormFieldsLayer?.Children.OfType<Control>() ?? [];
        var stops = beside.Where(c => c.IsEffectivelyEnabled && c.Focusable).OrderBy(c => c.TabIndex).ToList();
        var at = stops.IndexOf(input);
        if (at < 0)
            return false;
        if (at != (backward ? 0 : stops.Count - 1))
            return !onlyToAnotherPage && stops[at + (backward ? -1 : 1)].Focus(NavigationMethod.Tab);

        var step = backward ? -1 : 1;
        for (var next = page + step; next >= 1 && next <= doc.PageCount; next += step)
        {
            FormFieldInputFactory.FocusedInput? target;
            try { target = FormFieldInputFactory.FirstStop(provider(next), next, last: backward); }
            catch (Exception ex) when (Excise.Core.ExceptionPolicy.IsRecoverable(ex)) { continue; }
            if (target is not { } field)
                continue;
            if (continuous)
            {
                if (HoldFocus())
                    _viewer.UpdateLayout();
                return _viewer.ContinuousPart.FocusFieldOnPage(next, field);
            }
            FormFieldInputFactory.CommitTyping(input);
            _viewer.TabbedToField = (next, field);
            _viewer.CurrentPage = next;
            return true;
        }
        return false;
    }

    internal void CommitFormFieldTyping()
    {
        var inputs = _viewer.GetVisualDescendants().OfType<Control>()
            .Where(c => c.Tag is PdfField).ToList();
        foreach (var input in inputs)
            FormFieldInputFactory.CommitTyping(input);
    }

    internal IReadOnlyList<(PdfField Field, string Text)> UncommittedFormFieldText()
    {
        var typed = new List<(PdfField, string)>();
        foreach (var input in _viewer.GetVisualDescendants().OfType<Control>())
        {
            if (input.Tag is PdfField field && FormFieldInputFactory.UncommittedTextOf(input) is { } text)
                typed.Add((field, text));
        }
        return typed;
    }

    internal void RememberFocusedFormField()
    {
        if (_viewer.PendingFormFieldFocus != null)
            return;
        var focused = FormFieldInputFactory.CaptureFocus(_viewer.GetVisualDescendants().OfType<Control>().Where(c => c.Tag is PdfField));
        if (focused == null)
            return;
        _viewer.PendingFormFieldFocus = focused;
        if (_viewer.ViewMode == PdfViewMode.Continuous)
            _viewer.ContinuousPart.KeepFieldInView(focused.Value);
        global::Avalonia.Threading.Dispatcher.UIThread.Post(() => _viewer.PendingFormFieldFocus = null, global::Avalonia.Threading.DispatcherPriority.ApplicationIdle);
    }
}
