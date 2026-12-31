using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Excise.Core.Document;
using Excise.Forms;
using Excise.Objects.Primitives;

namespace Excise.Avalonia.Controls;

/// <summary>
/// Shared state every form-field input kind uses: uncommitted typing, which
/// widget a radio input stands for, the stored-value restore, commit, and the
/// text a text box shows. The factory and each kind call it; none of the kinds
/// own this table.
/// </summary>
internal static class FormFieldInputSupport
{
    internal static void KeepArrowKeys(object? sender, KeyEventArgs e)
    {
        if (e.Key is Key.Up or Key.Down or Key.Left or Key.Right && (e.KeyModifiers & ~KeyModifiers.Shift) == 0)
            e.Handled = true;
    }

    internal static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Control, FormFieldInputFactory.Member> MemberOf = new();

    internal static string? StateOf(Control input) => MemberOf.TryGetValue(input, out var member) ? member.State : null;

    internal sealed record Typing(Func<string?> Pending, Action Commit);

    internal static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Control, Typing> UncommittedText = new();

    /// <summary>
    /// Commit what is typed in an input and not yet committed, as leaving it does, but
    /// without moving the focus (#2284). A menu command or a window close does not take the focus
    /// from the field first.
    /// </summary>
    internal static void CommitTyping(Control input)
    {
        if (UncommittedText.TryGetValue(input, out var typing))
            typing.Commit();
    }

    /// <summary>What is typed in an input and not yet committed, or null; the input is left as it is (#2664).</summary>
    internal static string? UncommittedTextOf(Control input) =>
        UncommittedText.TryGetValue(input, out var typing) ? typing.Pending() : null;

    internal static readonly System.Runtime.CompilerServices.ConditionalWeakTable<TextBox, Action> ShowsStoredValue = new();

    /// <summary>
    /// Show the new value of every field in <paramref name="changed"/> that has an input here: a total the form
    /// calculated from the field just filled (#2369), or a box a static XFA form binds to the same value (#2285).
    /// Each input updates in place, so the focus stays.
    /// </summary>
    internal static void ShowChangedValues(IEnumerable<Control> inputs, IReadOnlyList<PdfFieldLinkedChange> changed)
    {
        foreach (var input in inputs)
        {
            if (input.Tag is not PdfField field || input.IsKeyboardFocusWithin
                || !changed.Any(c => ReferenceEquals(c.Field.RawDictionary, field.RawDictionary)))
                continue;
            if (input is TextBox box && ShowsStoredValue.TryGetValue(box, out var show))
                show();
            else if (input is ToggleButton button)
            {
                var value = Value(field);
                var state = StateOf(button);
                button.IsChecked = state != null
                    ? value == state
                    : !string.IsNullOrEmpty(value) && !string.Equals(value, "Off", StringComparison.OrdinalIgnoreCase);
            }
        }
    }

    // #1898: a genuinely multi-line field (e.g. the W-9's "Requester's name
    // and address", 186x38pt) was getting FontSize = h*0.6 — sized as if the
    // whole box were one line, so a 38pt-tall box got a ~23pt font — with no
    // TextWrapping, so it still scrolled instead of wrapping. A multi-line
    // field uses its own /DA point size (falling back to a plain 10pt, the
    // same floor single-line fields already use) and wraps; box-height
    // scaling stays for single-line fields, unaffected by this fix.
    // The point size is converted to the overlay's own units (w/h are layer
    // dips, zoom- and DPI-scaled), read off the field's /Rect: a raw point
    // value did not follow the zoom.
    private const double DefaultMultilineFontSizePt = 10;

    private static double LayerUnitsPerPoint(PdfRectangle? rect, double layerHeight) =>
        rect is { Height: > 0 } r ? layerHeight / r.Height : 1.0;

    /// <summary>
    /// The text a text field's input shows without the focus: its value through the field's format
    /// (#2369), or, for a field of a dynamic XFA form, the text its page draws (#2033).
    /// </summary>
    internal static string Shown(PdfField field) => Taken.TryGetValue(field, out var taken) ? taken ?? string.Empty : field.DisplayText ?? string.Empty;

    /// <summary>The text a text field's input shows while it is edited: its stored value.</summary>
    internal static string Edited(PdfField field) => Taken.TryGetValue(field, out var taken) ? taken ?? string.Empty : field.EditText ?? string.Empty;

    /// <summary>The field's value, or the one a host took and has not stored yet.</summary>
    internal static string? Value(PdfField field) => Taken.TryGetValue(field, out var taken) ? taken : field.Value;

    /// <summary>Values a host took to store itself (#2754), until it is done; the input shows them meanwhile.</summary>
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<PdfField, string?> Taken = new();

    private static bool StoredInHost(PdfField field, string? value, System.Threading.Tasks.Task storing)
    {
        if (storing.IsCompleted)
            return false;
        Taken.AddOrUpdate(field, value);
        _ = ForgetWhenStored();
        return true;

        async System.Threading.Tasks.Task ForgetWhenStored()
        {
            await storing.ConfigureAwait(System.Threading.Tasks.ConfigureAwaitOptions.SuppressThrowing
                | System.Threading.Tasks.ConfigureAwaitOptions.ContinueOnCapturedContext);
            // Typed again meanwhile: that value is on its way too.
            if (Taken.TryGetValue(field, out var taken) && ReferenceEquals(taken, value))
                Taken.Remove(field);
        }
    }

    internal static double TextBoxFontSize(PdfField field, PdfRectangle? rect, double h) => field.IsMultiline
        ? (field.DefaultAppearanceFontSize ?? DefaultMultilineFontSizePt) * LayerUnitsPerPoint(rect, h)
        : Math.Max(10, h * 0.6);


    /// <returns>
    /// False when the host or the field refused the value (the input should show
    /// the stored value again); true when it was stored or was already the value.
    /// </returns>
    internal static bool CommitFieldEdit(PdfField field, string? newValue, IFormFieldEditSink sink)
    {
        try
        {
            if (sink.StoreInHost(field, newValue) is { } storing)
                return StoredInHost(field, newValue, storing);
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException)
        {
            sink.EditRejected(field.FullName, ex.Message);
            return false;
        }

        // Skip a no-op assignment so we don't fire spurious re-render events. A choice may show its
        // value by display text (#2030).
        if (string.Equals(field.Value, newValue, StringComparison.Ordinal)
            || (field.FieldType == PdfFieldType.Choice && newValue != null
                && string.Equals(field.OptionShowing(field.Value), newValue, StringComparison.Ordinal)))
        {
            return true;
        }
        if (!sink.AdmitEdit()) return false;
        if (sink.RefusalFor(field) is { } refusal)
        {
            sink.EditRejected(field.FullName, refusal);
            return false;
        }
        var oldValue = field.Value;
        var xfa = field.XfaEditInfo != null;
        try
        {
            field.Fill(newValue);
        }
        catch (InvalidOperationException ex)
        {
            // Read-only or signature fields never get here (their inputs are disabled). A field of
            // a dynamic XFA form refuses with a reason the user must read (#2030): it was replaced by
            // a fill, the re-layout would move annotations, the form was saved by excise (#2031).
            sink.EditRejected(field.FullName, ex.Message);
            return false;
        }
        catch (ArgumentException ex)
        {
            // Choice value not in /Opt, or (#1671) text the field's font cannot
            // represent. Either way the value was not stored: say so.
            sink.EditRejected(field.FullName, ex.Message);
            return false;
        }

        // The format may have stored another text than was typed (#2369); an XFA fill replaced the field.
        sink.EditStored(field, xfa ? newValue : field.Value, oldValue);
        return true;
    }

}
