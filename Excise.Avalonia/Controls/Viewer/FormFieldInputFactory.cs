using System;
using System.Collections.Generic;
using Avalonia.Controls;
using Avalonia.Media;
using Excise.Core.Document;
using Excise.Core.Primitives;
using Excise.Core.Text;

namespace Excise.Avalonia.Controls;

/// <summary>
/// The one place a field becomes an input control, shared by the single-page
/// overlay and the continuous view's per-slot overlay (#1807) so the two can
/// never fill a field differently. An input reports its edits to the
/// <see cref="IFormFieldEditSink"/> it was built with (#1842).
/// The factory only chooses the field kind. Text, choice and button inputs,
/// placement, focus, chrome and accessibility each live on their own type.
/// Signature fields have no overlay input here: a signature is placed, not typed.
/// </summary>
internal static class FormFieldInputFactory
{
    /// <summary>An input for <paramref name="field"/>, sized and dressed; null for a field type with no input.</summary>
    internal static Control? Build(PdfField field, double dipW, double dipH, int tabIndex, IFormFieldEditSink sink) =>
        Build(field, null, dipW, dipH, tabIndex, sink);

    /// <summary>The input of one <see cref="Placement"/>.</summary>
    internal static Control? Build(Placement placement, double dipW, double dipH, int tabIndex, IFormFieldEditSink sink) =>
        Build(placement.Field, placement.Member, dipW, dipH, tabIndex, sink);

    private static Control? Build(PdfField field, Member? member, double dipW, double dipH, int tabIndex, IFormFieldEditSink sink)
    {
        // #2030: a field excise generated for a dynamic XFA form says why it is read-only and what
        // the form asks of its value. Null for every other field.
        var xfa = field.XfaEditInfo;
        var rect = xfa?.InputRect ?? field.Rect;
        Control? input = field.FieldType switch
        {
            PdfFieldType.Text => FormTextFieldInput.Create(field, rect, dipW, dipH, sink),
            PdfFieldType.Choice => FormChoiceFieldInput.Create(field, sink),
            PdfFieldType.Button => FormButtonFieldInput.Create(field, member, sink),
            _ => null,
        };
        if (input == null) return null;

        input.Width = dipW;
        input.Height = dipH;
        if (input is ComboBox combo)
            FormChoiceFieldInput.FitDropDown(combo);
        input.KeyDown += FormFieldInputSupport.KeepArrowKeys;
        FormFieldInputChrome.Apply(input, field, member, tabIndex, xfa);
        return input;
    }

    /// <summary>
    /// Give an input the size of its field at another zoom (#2734). It stays the same input, so one being typed in
    /// keeps the focus, its text, the caret and what is selected.
    /// </summary>
    internal static void Resize(Control input, double dipW, double dipH)
    {
        input.Width = dipW;
        input.Height = dipH;
        if (input is TextBox { Tag: PdfField field } box)
            box.FontSize = FormFieldInputSupport.TextBoxFontSize(field, InputRect(field), dipH);
        else if (input is ComboBox combo)
            FormChoiceFieldInput.Resize(combo);
    }

    /// <summary>
    /// Where the field's input goes, in content-stream points: the field's rectangle, or (#2275) for a
    /// field excise generated for a dynamic XFA form, the widget box the form draws without its caption,
    /// which the generated widget's <c>/Rect</c> includes. Both views place and size inputs from this.
    /// </summary>
    internal static PdfRectangle? InputRect(PdfField field) => field.XfaEditInfo?.InputRect ?? field.Rect;

    /// <summary>Where one input goes: a field, or one circle of a radio group.</summary>
    internal readonly record struct Placement(PdfField Field, PdfRectangle Rect, Member? Member);

    /// <summary>One widget of a button field that has several, such as a radio group's "Yes" and "No".</summary>
    /// <param name="State">The value the field has when this widget is on.</param>
    /// <param name="Label">The widget's own <c>/TU</c>, when it has one.</param>
    internal sealed record Member(string State, string? Label, MemberGroup Group);

    /// <summary>The inputs of one such field on one page. An edit through one of them shows in all.</summary>
    internal sealed class MemberGroup
    {
        private readonly List<(global::Avalonia.Controls.Primitives.ToggleButton Input, string State)> _inputs = new();

        /// <summary>The inputs are being set to the field's value, which is no edit.</summary>
        internal bool Showing { get; private set; }

        internal void Add(global::Avalonia.Controls.Primitives.ToggleButton input, string state) => _inputs.Add((input, state));

        internal void Show(string? value)
        {
            Showing = true;
            foreach (var (input, state) in _inputs)
                input.IsChecked = state == value;
            Showing = false;
        }
    }

    /// <summary>
    /// The inputs <paramref name="fields"/> get on a page, in Tab order. A button field with several
    /// widgets gets one input on each of its widgets here, so every circle of a radio group answers a
    /// click; every other field gets one input.
    /// </summary>
    internal static List<Placement> Placements(IEnumerable<PdfField> fields, int pageNumber) =>
        FormFieldPlacement.Placements(fields, pageNumber);

    /// <summary>
    /// Order fields the way a person reads a form: top to bottom, then left to right.
    /// </summary>
    internal static List<PdfField> OrderFormFieldsForTabbing(IEnumerable<PdfField> fields) =>
        FormFieldPlacement.OrderFormFieldsForTabbing(fields);

    /// <summary>
    /// Names, rectangles and field dictionaries: a typed value must not look like a changed page, but
    /// a field whose dictionary was replaced must (#2030: an XFA fill lays the form out again and
    /// replaces every generated field, keeping names and often rectangles, so inputs built on the old
    /// fields would set stale ones).
    /// </summary>
    internal static int FormFieldSetSignature(IEnumerable<PdfField> fields) =>
        FormFieldPlacement.FormFieldSetSignature(fields);

    /// <summary>
    /// What a rebuild of an overlay must give back (#2030): the field whose input has the focus, and
    /// the text typed into it but not yet committed. An XFA fill commits on Tab, rebuilds every input
    /// on the page, and would otherwise drop the focus the Tab just moved.
    /// </summary>
    internal readonly record struct FocusedInput(string FieldName, string? PendingText, int CaretIndex, string? State = null);

    internal static FocusedInput? CaptureFocus(IEnumerable<Control> inputs) =>
        FormFieldInputFocus.CaptureFocus(inputs);

    /// <summary>
    /// Commit what is typed in an input and not yet committed, as leaving it does, but
    /// without moving the focus (#2284). A menu command or a window close does not take the focus
    /// from the field first.
    /// </summary>
    internal static void CommitTyping(Control input) => FormFieldInputSupport.CommitTyping(input);

    /// <summary>What is typed in an input and not yet committed, or null; the input is left as it is (#2664).</summary>
    internal static string? UncommittedTextOf(Control input) =>
        FormFieldInputSupport.UncommittedTextOf(input);

    /// <summary>
    /// Show the new value of every field in <paramref name="changed"/> that has an input here: a total the form
    /// calculated from the field just filled (#2369). Each input updates in place, so the focus stays.
    /// </summary>
    internal static void ShowChangedValues(IEnumerable<Control> inputs, IReadOnlyList<PdfFieldLinkedChange> changed) =>
        FormFieldInputSupport.ShowChangedValues(inputs, changed);

    /// <summary>Whether the field's input can be typed in or set: the ones Tab stops at.</summary>
    internal static bool TakesInput(PdfField field) =>
        field.FieldType is PdfFieldType.Text or PdfFieldType.Choice or PdfFieldType.Button
        && !field.IsPushButton && !field.IsReadOnly && field.XfaEditInfo is not { Editable: false };

    /// <summary>The form input <paramref name="source"/> is, or is a part of; null when it is in none.</summary>
    internal static Control? InputOf(object? source) => FormFieldInputFocus.InputOf(source);

    /// <summary>The first (or last) field on a page that Tab stops at, as a focus to give; null when it has none.</summary>
    internal static FocusedInput? FirstStop(IEnumerable<PdfField> fields, int pageNumber, bool last) =>
        FormFieldInputFocus.FirstStop(fields, pageNumber, last);

    /// <returns>Whether an input of the field was found and given the focus.</returns>
    internal static bool RestoreFocus(IEnumerable<Control> inputs, FocusedInput? focused) =>
        FormFieldInputFocus.RestoreFocus(inputs, focused);

    /// <summary>
    /// The text a text field's input shows without the focus: its value through the field's format
    /// (#2369), or, for a field of a dynamic XFA form, the text its page draws (#2033).
    /// </summary>
    internal static string Shown(PdfField field) => FormFieldInputSupport.Shown(field);

    // #1446: an option is document-authored text. Show it escaped; SelectedItem stays the raw string.
    internal static readonly global::Avalonia.Controls.Templates.FuncDataTemplate<string> EscapedLabelTemplate =
        new((option, _) => new TextBlock { Text = UnicodeTextSafety.EscapeForDisplay(option) });

    /// <summary>The page under these inputs was drawn again and shows their fields' present values (#2537).</summary>
    internal static void PageDrawnAgain(IEnumerable<Control> inputs) =>
        FormFieldInputChrome.PageDrawnAgain(inputs);

    /// <summary>
    /// The colour typed text is drawn in: the field's <c>/DA</c> colour, black by default (#2274). A
    /// colour too light to read on the white page an input is drawn over (a form that sets white text
    /// on a dark field background it draws itself) is drawn black instead.
    /// </summary>
    internal static Color PageTextColour(PdfField field) => FormFieldInputChrome.PageTextColour(field);

    /// <summary>
    /// The tooltip: the field's label (<c>/TU</c>) when the document gives one, then its
    /// fully-qualified name, then for a dynamic XFA field why it is read-only and what the form asks, and
    /// for a field a signature locks who signed (#2616).
    /// </summary>
    internal static string? FieldTooltip(PdfField field, Excise.Core.Xfa.XfaFieldEditInfo? xfa) =>
        FormFieldAccessibility.FieldTooltip(field, xfa);

    /// <summary>
    /// #2405: the field's accessible name. The PDF's own label for assistive technology, the
    /// alternate field name <c>/TU</c> (ISO 32000-2 §12.7.4.1), when it has one; otherwise the
    /// field's partial name without its <c>[0]</c> indices, never the whole dotted path.
    /// </summary>
    internal static string AccessibleName(PdfField field) => FormFieldAccessibility.AccessibleName(field);

    /// <summary>The read-only reasons and hints the tooltip shows, as help text; null for a field with none.</summary>
    internal static string? AccessibleHelpText(PdfField field, Excise.Core.Xfa.XfaFieldEditInfo? xfa) =>
        FormFieldAccessibility.AccessibleHelpText(field, xfa);
}
