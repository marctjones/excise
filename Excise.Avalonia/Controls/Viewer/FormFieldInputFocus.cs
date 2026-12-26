using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.VisualTree;
using Excise.Core.Document;

namespace Excise.Avalonia.Controls;

/// <summary>
/// Capture and restore of the focused form input across a rebuild, including
/// uncommitted text and the first Tab stop on a page.
/// </summary>
internal static class FormFieldInputFocus
{
    internal static FormFieldInputFactory.FocusedInput? CaptureFocus(IEnumerable<Control> inputs)
    {
        foreach (var input in inputs)
        {
            if (!input.IsKeyboardFocusWithin || input.Tag is not PdfField field)
                continue;
            // Uncommitted means typed since the box's last commit (#2278). Compared with the field's value
            // instead, a box still showing an undone fill read as typing and the rebuild put it back.
            return FormFieldInputSupport.UncommittedText.TryGetValue(input, out var typing) && typing.Pending() is { } pending
                ? new FormFieldInputFactory.FocusedInput(field.FullName, pending, (input as TextBox)?.CaretIndex ?? pending.Length)
                : new FormFieldInputFactory.FocusedInput(field.FullName, null, 0, FormFieldInputSupport.StateOf(input));
        }
        return null;
    }

    internal static Control? InputOf(object? source) => source is Control control
        ? control.GetSelfAndVisualAncestors().OfType<Control>().FirstOrDefault(c => c.Tag is PdfField)
        : null;

    /// <summary>The first (or last) field on a page that Tab stops at, as a focus to give; null when it has none.</summary>
    internal static FormFieldInputFactory.FocusedInput? FirstStop(IEnumerable<PdfField> fields, int pageNumber, bool last)
    {
        var stops = FormFieldPlacement.Placements(fields, pageNumber).Where(p => FormFieldInputFactory.TakesInput(p.Field)).ToList();
        return stops.Count == 0 ? null : FocusOf(last ? stops[^1] : stops[0]);

        static FormFieldInputFactory.FocusedInput FocusOf(FormFieldInputFactory.Placement p) => new(p.Field.FullName, null, 0, p.Member?.State);
    }

    /// <returns>Whether an input of the field was found and given the focus.</returns>
    internal static bool RestoreFocus(IEnumerable<Control> inputs, FormFieldInputFactory.FocusedInput? focused)
    {
        if (focused is not { } f)
            return false;
        var input = inputs.FirstOrDefault(c => c.Tag is PdfField field && field.FullName == f.FieldName && c.IsEnabled
            && (f.State == null || FormFieldInputSupport.StateOf(c) == f.State));
        if (input == null)
            return false;
        if (f.PendingText != null && input is TextBox box)
        {
            box.Text = f.PendingText;
            box.CaretIndex = Math.Min(f.CaretIndex, f.PendingText.Length);
        }
        else if (f.PendingText != null && input is ComboBox { IsEditable: true } combo)
        {
            combo.Text = f.PendingText;
        }
        // The continuous view's inputs join the visual tree when their slot's items are realized,
        // after this returns; a focus request before that is dropped.
        if (input.IsAttachedToVisualTree())
            input.Focus();
        else
            global::Avalonia.Threading.Dispatcher.UIThread.Post(() => input.Focus(), global::Avalonia.Threading.DispatcherPriority.Loaded);
        return true;
    }

}
