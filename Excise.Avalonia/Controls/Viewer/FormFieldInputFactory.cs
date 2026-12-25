using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.VisualTree;
using Excise.Core.Document;
using Excise.Core.Primitives;
using Excise.Core.Text;

namespace Excise.Avalonia.Controls;

/// <summary>
/// The one place a field becomes an input control, shared by the single-page
/// overlay and the continuous view's per-slot overlay (#1807) so the two can
/// never fill a field differently. An input reports its edits to the
/// <see cref="IFormFieldEditSink"/> it was built with (#1842).
/// </summary>
internal static partial class FormFieldInputFactory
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
            PdfFieldType.Text => CreateTextFieldInput(field, rect, dipW, dipH, sink),
            PdfFieldType.Choice => CreateChoiceFieldInput(field, sink),
            PdfFieldType.Button => CreateButtonFieldInput(field, member, sink),
            _ => null,
        };
        if (input == null) return null;

        input.Width = dipW;
        input.Height = dipH;
        if (input is ComboBox combo)
            FitDropDown(combo);
        input.KeyDown += KeepArrowKeys;
        ApplyFormFieldChrome(input, field, member, tabIndex, xfa);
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
            box.FontSize = TextBoxFontSize(field, InputRect(field), dipH);
        else if (input is ComboBox combo && DropDownParts.TryGetValue(combo, out var parts))
            SizeDropDownParts(combo, parts);
    }

    /// <summary>
    /// An arrow key the input has no use for (a drop-down with no choices, a check box) goes no further: past it,
    /// the key turned the page and took the focus along (#2637). With Ctrl, Alt or Cmd it is a shortcut.
    /// </summary>
    private static void KeepArrowKeys(object? sender, KeyEventArgs e)
    {
        if (e.Key is Key.Up or Key.Down or Key.Left or Key.Right && (e.KeyModifiers & ~KeyModifiers.Shift) == 0)
            e.Handled = true;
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
    internal static List<Placement> Placements(IEnumerable<PdfField> fields, int pageNumber)
    {
        var placements = new List<Placement>();
        foreach (var field in fields)
        {
            if (field.FieldType == PdfFieldType.Button && !field.IsPushButton && field.Widgets.Count > 1
                && field.Widgets.All(w => w.ExportValue != null))
            {
                var group = new MemberGroup();
                foreach (var widget in field.Widgets)
                {
                    var flags = (PdfAnnotationFlags)(widget.Dictionary?.GetInt("F", 0) ?? 0);
                    if ((widget.PageNumber ?? field.PageNumber) != pageNumber
                        || (flags & (PdfAnnotationFlags.Hidden | PdfAnnotationFlags.NoView)) != 0)
                        continue;
                    var label = ReferenceEquals(widget.Dictionary, field.RawDictionary) ? null : widget.Dictionary?.GetStringOrNull("TU");
                    placements.Add(new Placement(field, widget.Rect, new Member(widget.ExportValue!, label, group)));
                }
            }
            else if (InputRect(field) is { } rect)
            {
                placements.Add(new Placement(field, rect, null));
            }
        }
        // The rows are read from the whole field, caption included, as OrderFormFieldsForTabbing does.
        return OrderForTabbing(placements, p => p.Member != null ? p.Rect : p.Field.Rect ?? p.Rect, p => p.Field.FullName);
    }

    /// <summary>
    /// Order fields the way a person reads a form: top to bottom, then left to right.
    /// </summary>
    /// <remarks>
    /// "Top to bottom" is by ROW, not by the exact top edge: two fields on one printed row whose
    /// tops differ by a few hundredths of a point (every real form has them) were visited right to
    /// left, Middle name before First name (#2056). A field joins the row of the highest field in
    /// it when the two overlap vertically by at least half of the smaller height; a row is then
    /// walked left to right. Measured against the order the form's author listed the widgets in
    /// (/Annots), this follows it on the passport forms where the exact-top sort followed a third.
    /// </remarks>
    internal static List<PdfField> OrderFormFieldsForTabbing(IEnumerable<PdfField> fields) =>
        OrderForTabbing(fields.Where(f => f.Rect.HasValue), f => f.Rect!.Value, f => f.FullName);

    private static List<T> OrderForTabbing<T>(IEnumerable<T> items, Func<T, PdfRectangle> rectOf, Func<T, string> nameOf)
    {
        var rows = new List<List<T>>();
        foreach (var item in items
                     .OrderByDescending(i => rectOf(i).Top)
                     .ThenBy(i => rectOf(i).Left)
                     .ThenBy(nameOf, StringComparer.Ordinal))
        {
            var rect = rectOf(item);
            var row = rows.FirstOrDefault(r =>
            {
                var anchor = rectOf(r[0]);
                var overlap = Math.Min(rect.Top, anchor.Top) - Math.Max(rect.Bottom, anchor.Bottom);
                return overlap >= 0.5 * Math.Min(rect.Height, anchor.Height);
            });
            if (row == null) rows.Add(new List<T> { item });
            else row.Add(item);
        }

        return rows
            .SelectMany(r => r
                .OrderBy(i => rectOf(i).Left)
                .ThenByDescending(i => rectOf(i).Top)
                .ThenBy(nameOf, StringComparer.Ordinal))
            .ToList();
    }

    /// <summary>
    /// Names, rectangles and field dictionaries: a typed value must not look like a changed page, but
    /// a field whose dictionary was replaced must (#2030: an XFA fill lays the form out again and
    /// replaces every generated field, keeping names and often rectangles, so inputs built on the old
    /// fields would set stale ones).
    /// </summary>
    internal static int FormFieldSetSignature(IEnumerable<PdfField> fields)
    {
        var hash = new HashCode();
        foreach (var field in fields)
        {
            hash.Add(field.FullName, StringComparer.Ordinal);
            hash.Add(field.Rect);
            hash.Add(System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(field.RawDictionary));
        }
        return hash.ToHashCode();
    }

    /// <summary>
    /// What a rebuild of an overlay must give back (#2030): the field whose input has the focus, and
    /// the text typed into it but not yet committed. An XFA fill commits on Tab, rebuilds every input
    /// on the page, and would otherwise drop the focus the Tab just moved.
    /// </summary>
    internal readonly record struct FocusedInput(string FieldName, string? PendingText, int CaretIndex, string? State = null);

    internal static FocusedInput? CaptureFocus(IEnumerable<Control> inputs)
    {
        foreach (var input in inputs)
        {
            if (!input.IsKeyboardFocusWithin || input.Tag is not PdfField field)
                continue;
            // Uncommitted means typed since the box's last commit (#2278). Compared with the field's value
            // instead, a box still showing an undone fill read as typing and the rebuild put it back.
            return UncommittedText.TryGetValue(input, out var typing) && typing.Pending() is { } pending
                ? new FocusedInput(field.FullName, pending, (input as TextBox)?.CaretIndex ?? pending.Length)
                : new FocusedInput(field.FullName, null, 0, StateOf(input));
        }
        return null;
    }

    /// <summary>Which widget of its field an input stands for, when the field has several.</summary>
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Control, Member> MemberOf = new();

    private static string? StateOf(Control input) => MemberOf.TryGetValue(input, out var member) ? member.State : null;

    /// <summary>An input's text not yet committed (#2278): what was typed since its last commit, or null, and how to commit it.</summary>
    private sealed record Typing(Func<string?> Pending, Action Commit);

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Control, Typing> UncommittedText = new();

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

    /// <summary>Puts the field's present value into a text box that is not being edited (#2369).</summary>
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<TextBox, Action> ShowsStoredValue = new();

    /// <summary>
    /// Show the new value of every field in <paramref name="changed"/> that has an input here: a total the form
    /// calculated from the field just filled (#2369). Each input updates in place, so the focus stays.
    /// </summary>
    internal static void ShowChangedValues(IEnumerable<Control> inputs, IReadOnlyList<PdfFieldLinkedChange> changed)
    {
        foreach (var input in inputs)
        {
            if (input is not TextBox box || box.Tag is not PdfField field || box.IsKeyboardFocusWithin
                || !changed.Any(c => ReferenceEquals(c.Field.RawDictionary, field.RawDictionary)))
                continue;
            if (ShowsStoredValue.TryGetValue(box, out var show))
                show();
        }
    }

    /// <summary>Whether the field's input can be typed in or set: the ones Tab stops at.</summary>
    internal static bool TakesInput(PdfField field) =>
        field.FieldType is PdfFieldType.Text or PdfFieldType.Choice or PdfFieldType.Button
        && !field.IsPushButton && !field.IsReadOnly && field.XfaEditInfo is not { Editable: false };

    /// <summary>The form input <paramref name="source"/> is, or is a part of; null when it is in none.</summary>
    internal static Control? InputOf(object? source) => source is Control control
        ? control.GetSelfAndVisualAncestors().OfType<Control>().FirstOrDefault(c => c.Tag is PdfField)
        : null;

    /// <summary>The first (or last) field on a page that Tab stops at, as a focus to give; null when it has none.</summary>
    internal static FocusedInput? FirstStop(IEnumerable<PdfField> fields, int pageNumber, bool last)
    {
        var stops = Placements(fields, pageNumber).Where(p => TakesInput(p.Field)).ToList();
        return stops.Count == 0 ? null : FocusOf(last ? stops[^1] : stops[0]);

        static FocusedInput FocusOf(Placement p) => new(p.Field.FullName, null, 0, p.Member?.State);
    }

    /// <returns>Whether an input of the field was found and given the focus.</returns>
    internal static bool RestoreFocus(IEnumerable<Control> inputs, FocusedInput? focused)
    {
        if (focused is not { } f)
            return false;
        var input = inputs.FirstOrDefault(c => c.Tag is PdfField field && field.FullName == f.FieldName && c.IsEnabled
            && (f.State == null || StateOf(c) == f.State));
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

    // #1897: a text field authored as a small box (a form designer's way of
    // drawing a checkbox the user fills with an "x") reads oddly when its
    // content sticks to the left edge. Thresholds are in PDF points (the
    // field's own /Rect, not the viewer's zoomed dip size, so the box shape
    // that decides this doesn't change as the user zooms) and were picked
    // from a real one: the IRS W-9's classification-letter box is 28.8x11pt.
    // A generous margin above that keeps ordinary short fields (SSN/EIN
    // comb cells run 24pt tall) out: 40pt wide, 20pt tall.
    private const double CheckboxStyledFieldMaxWidthPt = 40;
    private const double CheckboxStyledFieldMaxHeightPt = 20;

    // #1898: a genuinely multi-line field (e.g. the W-9's "Requester's name
    // and address", 186x38pt) was getting FontSize = h*0.6 — sized as if the
    // whole box were one line, so a 38pt-tall box got a ~23pt font — with no
    // TextWrapping, so it still scrolled instead of wrapping. A multi-line
    // field uses its own /DA point size (falling back to a plain 10pt, the
    // same floor single-line fields already use) and wraps; box-height
    // scaling stays for single-line fields, unaffected by this fix.
    // The point size is converted to the overlay's own units (w/h are layer
    // dips, zoom- and DPI-scaled), read off the field's /Rect: a raw point
    // value rendered at 60% of its size in single-page view and did not
    // follow zoom in continuous view.
    private const double DefaultMultilineFontSizePt = 10;

    private static double LayerUnitsPerPoint(PdfRectangle? rect, double layerHeight) =>
        rect is { Height: > 0 } r ? layerHeight / r.Height : 1.0;

    /// <summary>
    /// The text a text field's input shows without the focus: its value through the field's format
    /// (#2369), or, for a field of a dynamic XFA form, the text its page draws (#2033).
    /// </summary>
    internal static string Shown(PdfField field) => field.DisplayText ?? string.Empty;

    /// <summary>The text a text field's input shows while it is edited: its stored value.</summary>
    private static string Edited(PdfField field) => field.EditText ?? string.Empty;

    private static double TextBoxFontSize(PdfField field, PdfRectangle? rect, double h) => field.IsMultiline
        ? (field.DefaultAppearanceFontSize ?? DefaultMultilineFontSizePt) * LayerUnitsPerPoint(rect, h)
        : Math.Max(10, h * 0.6);

    /// <param name="rect">The rectangle the input was sized from (<see cref="InputRect"/>).</param>
    private static TextBox CreateTextFieldInput(PdfField field, PdfRectangle? rect, double w, double h, IFormFieldEditSink sink)
    {
        // The shape test reads the whole field (#2275: an XFA input rectangle omits the caption, and a
        // date part's box would otherwise pass for a checkbox and centre its text).
        bool looksLikeCheckbox = field.Rect is { } r
            && r.Width <= CheckboxStyledFieldMaxWidthPt
            && r.Height <= CheckboxStyledFieldMaxHeightPt;

        var box = new TextBox
        {
            Text = Shown(field),
            IsReadOnly = field.IsReadOnly,
            AcceptsReturn = field.IsMultiline,
            Background = new SolidColorBrush(Color.FromArgb(0x20, 0xFF, 0xFF, 0x80)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(0xFF, 0xCC, 0xAA, 0x00)),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(2),
            FontSize = TextBoxFontSize(field, rect, h),
            TextWrapping = field.IsMultiline ? TextWrapping.Wrap : TextWrapping.NoWrap,
            VerticalContentAlignment = field.IsMultiline
                ? global::Avalonia.Layout.VerticalAlignment.Top
                : global::Avalonia.Layout.VerticalAlignment.Center,
            HorizontalContentAlignment = looksLikeCheckbox
                ? global::Avalonia.Layout.HorizontalAlignment.Center
                : global::Avalonia.Layout.HorizontalAlignment.Left,
            TextAlignment = looksLikeCheckbox ? TextAlignment.Center : TextAlignment.Start,
        };

        // #1959: initial text, typing and rollback use the same paragraph policy
        // as note editing. This factory serves both single and continuous views.
        UpdateTextDirection();
        box.PropertyChanged += (_, e) =>
        {
            if (e.Property == TextBox.TextProperty) UpdateTextDirection();
        };

        void UpdateTextDirection() => box.FlowDirection = BidiReorderer.FirstStrongLetterIsRtl(box.Text)
            ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;

        // Commit on Enter (single-line), Ctrl+Enter (multiline), or focus loss.
        // Escape restores the last committed value.
        //
        // Focus loss commits only text the user changed since the last commit.
        // Without that, Undo (which rebuilds the page and so blurs the old box)
        // re-applied the box's stale text and undid the undo (#1660).
        var committedText = box.Text ?? string.Empty;
        box.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter && !field.IsMultiline)
            {
                CommitTextBox();
                e.Handled = true;
            }
            else if (e.Key == Key.Enter && field.IsMultiline && e.KeyModifiers.HasFlag(KeyModifiers.Control))
            {
                CommitTextBox();
                e.Handled = true;
            }
            else if (e.Key == Key.Escape)
            {
                box.Text = Edited(field);
                committedText = box.Text ?? string.Empty;
                e.Handled = true;
            }
        };
        // A field with a format (#2369), or one of a dynamic XFA form (#2033), shows its value formatted
        // ("$1,234.50") until it has the focus, then its stored value ("1234.5"), which a fill takes back.
        // Text restored into the box before the focus arrives (a rebuild after a Tab, RestoreFocus) is the
        // user's and stays.
        box.GotFocus += (_, _) =>
        {
            var shown = Shown(field);
            if (shown == Edited(field) || !string.Equals(box.Text ?? string.Empty, shown, StringComparison.Ordinal))
                return;
            box.Text = Edited(field);
            committedText = box.Text;
        };
        box.LostFocus += (_, _) =>
        {
            CommitTextBox();
            if (!box.IsKeyboardFocusWithin)
                ShowStored();
        };
        ShowsStoredValue.AddOrUpdate(box, ShowStored);
        UncommittedText.AddOrUpdate(box, new Typing(
            () => string.Equals(box.Text ?? string.Empty, committedText, StringComparison.Ordinal) ? null : box.Text,
            CommitTextBox));
        return box;

        void ShowStored()
        {
            box.Text = Shown(field);
            committedText = box.Text ?? string.Empty;
        }

        // A refused value must not stay on screen as if it had been stored; an accepted one shows as it was
        // stored ("$1,234.50" as "1234.50"). A fill of a dynamic XFA form replaced this field: its text stays.
        void CommitTextBox()
        {
            if (string.Equals(box.Text ?? string.Empty, committedText, StringComparison.Ordinal))
                return;
            var isXfa = field.XfaEditInfo != null;
            if (!CommitFieldEdit(field, box.Text, sink) || !isXfa)
                box.Text = Edited(field);
            committedText = box.Text ?? string.Empty;
        }
    }

    // #1446: an option is document-authored text. Show it escaped; SelectedItem stays the raw string.
    internal static readonly global::Avalonia.Controls.Templates.FuncDataTemplate<string> EscapedLabelTemplate =
        new((option, _) => new TextBlock { Text = UnicodeTextSafety.EscapeForDisplay(option) });

    private static Control CreateChoiceFieldInput(PdfField field, IFormFieldEditSink sink)
    {
        if (field.TakesTypedChoice)
            return CreateTypedChoiceInput(field, sink);
        var combo = new ComboBox
        {
            ItemsSource = field.Options,
            ItemTemplate = EscapedLabelTemplate,
            // #2030: a choice with [export, display] pairs stores the export value.
            SelectedItem = field.OptionShowing(field.Value),
            IsEnabled = !field.IsReadOnly,
            Background = new SolidColorBrush(Color.FromArgb(0x20, 0x80, 0xFF, 0xFF)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(0xFF, 0x00, 0x88, 0xAA)),
        };
        combo.SelectionChanged += (_, _) =>
        {
            if (combo.SelectedItem is string s && !CommitFieldEdit(field, s, sink))
                combo.SelectedItem = field.OptionShowing(field.Value);
        };
        combo.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
            {
                combo.SelectedItem = field.OptionShowing(field.Value);
                e.Handled = true;
            }
        };
        return combo;
    }

    /// <summary>
    /// Size what a closed drop-down shows to its field (#2736). The theme sets 14-unit text in a 32-unit control:
    /// of the value in a field as low as most forms have, only the top or nothing at all showed. The list keeps
    /// the theme's text size.
    /// </summary>
    private static void FitDropDown(ComboBox combo)
    {
        combo.Padding = new Thickness(2, 0);
        combo.VerticalContentAlignment = global::Avalonia.Layout.VerticalAlignment.Center;
        combo.TemplateApplied += (_, e) =>
        {
            DropDownParts.AddOrUpdate(combo, e.NameScope);
            SizeDropDownParts(combo, e.NameScope);
        };
    }

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<ComboBox, INameScope> DropDownParts = new();

    private static void SizeDropDownParts(ComboBox combo, INameScope parts)
    {
        // The names the Fluent and Fluent 2 templates give the value, the box to type in and the arrow.
        var h = combo.Height;
        var fontSize = Math.Max(1, h * 0.6);
        if (parts.Find<ContentControl>("ContentPresenter") is { } value)
            value.FontSize = fontSize;
        if (parts.Find<TextBox>("PART_EditableTextBox") is { } typed)
        {
            typed.FontSize = fontSize;
            typed.MinWidth = typed.MinHeight = 0;
        }
        // A field narrower than the theme's 64 units had its box drawn over the ones beside it.
        if (parts.Find<Border>("Background") is { } box)
            box.MinWidth = 0;
        if (parts.Find<Control>("DropDownGlyph") is not { } arrow)
            return;
        arrow.Width = arrow.Height = Math.Min(12, h * 0.6);
        arrow.Margin = new Thickness(0, 0, Math.Min(10, h * 0.2), 0);
        if (arrow.Parent is Grid { ColumnDefinitions: [_, var arrowColumn] })
            arrowColumn.Width = new GridLength(Math.Min(32, h));
    }

    /// <summary>
    /// A drop-down that also takes an answer not on its list (#2639). Its text commits as a text box's does, on
    /// Enter or on leaving it; picking from the list commits at once.
    /// </summary>
    private static ComboBox CreateTypedChoiceInput(PdfField field, IFormFieldEditSink sink)
    {
        string Stored() => field.OptionShowing(field.Value) ?? string.Empty;
        var combo = new ComboBox
        {
            IsEditable = true,
            ItemsSource = field.Options ?? [],
            ItemTemplate = EscapedLabelTemplate,
            Text = Stored(),
            IsEnabled = !field.IsReadOnly,
            Background = new SolidColorBrush(Color.FromArgb(0x20, 0x80, 0xFF, 0xFF)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(0xFF, 0x00, 0x88, 0xAA)),
        };
        var committed = Stored();
        combo.DropDownClosed += (_, _) => Commit();
        combo.LostFocus += (_, _) =>
        {
            if (!combo.IsKeyboardFocusWithin && !combo.IsDropDownOpen)
                Commit();
        };
        combo.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                Commit();
                e.Handled = true;
            }
            else if (e.Key == Key.Escape)
            {
                combo.Text = committed = Stored();
                e.Handled = true;
            }
        };
        UncommittedText.AddOrUpdate(combo, new Typing(
            () => string.Equals(combo.Text ?? string.Empty, committed, StringComparison.Ordinal) ? null : combo.Text,
            Commit));
        return combo;

        void Commit()
        {
            var text = combo.Text ?? string.Empty;
            if (string.Equals(text, committed, StringComparison.Ordinal))
                return;
            // Before the edit: storing it can take the focus, which commits again.
            var before = committed;
            committed = text;
            if (!CommitFieldEdit(field, text, sink))
                combo.Text = committed = before;
        }
    }

    /// <returns>Null for a push button: it holds no value, and what it runs, the page's own click handling runs.</returns>
    private static Control? CreateButtonFieldInput(PdfField field, Member? member, IFormFieldEditSink sink)
    {
        // A push button of a dynamic XFA form keeps an input that takes no value, so that its tooltip
        // can say why it does nothing.
        if (field.IsPushButton && field.XfaEditInfo == null)
            return null;

        // One input stands for the whole field: any value other than "Off" or none is on. Of several,
        // each is on for its own value.
        bool IsOn(string? value) => member != null
            ? value == member.State
            : !string.IsNullOrEmpty(value) && !string.Equals(value, "Off", StringComparison.OrdinalIgnoreCase);
        bool FieldIsOn() => IsOn(field.Value);
        // A radio button only takes its siblings' place when clicked, and a screen reader says so. The
        // group is ours (MemberGroup): Avalonia's own would take every radio on the page for one group.
        global::Avalonia.Controls.Primitives.ToggleButton checkBox = field.IsRadioButton
            ? new RadioButton { GroupName = Guid.NewGuid().ToString() }
            : new CheckBox();
        checkBox.IsChecked = FieldIsOn();
        checkBox.IsEnabled = !field.IsReadOnly;
        checkBox.Background = new SolidColorBrush(Color.FromArgb(0x20, 0x00, 0xAA, 0x44));
        if (member != null)
        {
            member.Group.Add(checkBox, member.State);
            MemberOf.AddOrUpdate(checkBox, member);
        }
        // #2286: the page draws the box and its mark, from the form's own appearance for the state
        // /AS names (the W-9 draws a ZapfDingbats check). The theme's check box is a 20 px rounded box
        // with its own glyph: squeezed into an 8 pt field it showed a clipped corner, and a green fill
        // for checked. The input is the field's square tint and border, and the click, Space key and
        // accessibility a CheckBox gives; the page is drawn again after an edit. While the viewer
        // hides field widgets the page draws no mark, so the input draws one then.
        global::Avalonia.Controls.Shapes.Path? mark = null;
        checkBox.Template = new global::Avalonia.Controls.Templates.FuncControlTemplate<global::Avalonia.Controls.Primitives.ToggleButton>((_, _) =>
        {
            mark = new global::Avalonia.Controls.Shapes.Path
            {
                Data = CheckMarkGeometry,
                Stretch = Stretch.Uniform,
                Margin = new Thickness(2),
                Stroke = new SolidColorBrush(PageTextColour(field)),
                StrokeThickness = 1.5,
                StrokeJoin = PenLineJoin.Round,
                StrokeLineCap = PenLineCap.Round,
            };
            return new Border
            {
                [!Border.BackgroundProperty] = new global::Avalonia.Data.TemplateBinding(global::Avalonia.Controls.Primitives.TemplatedControl.BackgroundProperty),
                [!Border.BorderBrushProperty] = new global::Avalonia.Data.TemplateBinding(global::Avalonia.Controls.Primitives.TemplatedControl.BorderBrushProperty),
                [!Border.BorderThicknessProperty] = new global::Avalonia.Data.TemplateBinding(global::Avalonia.Controls.Primitives.TemplatedControl.BorderThicknessProperty),
                Child = mark,
            };
        });
        checkBox.FocusAdorner = null;
        PdfViewerControl? viewer = null;
        void ShowMark()
        {
            if (mark == null) return;
            mark.IsVisible = checkBox.IsChecked == true && viewer is not { DrawsFieldWidgets: true };
        }
        void ViewerChanged(object? _, AvaloniaPropertyChangedEventArgs e)
        {
            if (e.Property == PdfViewerControl.ShowAnnotationsProperty
                || e.Property == PdfViewerControl.ShowFieldAndLinkAnnotationsProperty)
                ShowMark();
        }
        checkBox.TemplateApplied += (_, _) => ShowMark();
        checkBox.AttachedToVisualTree += (_, _) =>
        {
            viewer = checkBox.FindAncestorOfType<PdfViewerControl>();
            if (viewer != null) viewer.PropertyChanged += ViewerChanged;
            ShowMark();
        };
        checkBox.DetachedFromVisualTree += (_, _) =>
        {
            if (viewer != null) viewer.PropertyChanged -= ViewerChanged;
            viewer = null;
        };
        checkBox.IsCheckedChanged += (_, _) =>
        {
            ShowMark();
            // A refusal sets the box back, which raises this again with nothing to store.
            if (member?.Group.Showing == true || checkBox.IsChecked == FieldIsOn()) return;
            // #2051: checked is the widget's own on-state ("On", "1", ...), not
            // always "Yes": a name with no appearance draws the box unchecked.
            var onState = member?.State ?? (field.ButtonExportValues.Count > 0 ? field.ButtonExportValues[0] : "Yes");
            var value = checkBox.IsChecked == true ? onState : "Off";
            var stored = CommitFieldEdit(field, value, sink);
            // A fill of a dynamic XFA form replaced this field, whose own value is the old one.
            if (member != null)
                member.Group.Show(stored ? value : field.Value);
            else if (!stored)
                checkBox.IsChecked = FieldIsOn();
        };
        return checkBox;
    }

    /// <summary>The check mark an input draws when the page does not (#2286): the renderer's own shape.</summary>
    private static readonly Geometry CheckMarkGeometry = Geometry.Parse("M 1,5.5 L 4,8.5 L 9,1.5");

    /// <summary>
    /// How much of a field overlay's colour shows at rest. The tint and border colours are
    /// the ones the controls are built with; at rest they are faint so a dense form (an IRS
    /// 1040 has 128 fields on page 1) stays readable, the way Acrobat and Firefox draw a
    /// field. Hovering a field shows its full border, and focus shows the blue one.
    /// </summary>
    private const byte RestingTintAlpha = 0x0A;
    private const byte RestingBorderAlpha = 0x48;

    private static void ApplyFormFieldChrome(Control input, PdfField field, Member? member, int tabIndex, Excise.Core.Xfa.XfaFieldEditInfo? xfa)
    {
        input.TabIndex = tabIndex;
        input.IsEnabled = input.IsEnabled && !field.IsReadOnly && xfa is not { Editable: false };
        // #2030: the input remembers its field, so a rebuild after an XFA fill (which replaces every
        // generated field) can give the focus back to the same field's new input.
        input.Tag = field;
        // The theme gives TextBox, ComboBox and CheckBox a 32 x 64 minimum size. On a form
        // with 10 pt boxes that drew every overlay three times too tall and pushed its edge
        // over the fields around it, so the overlay must be exactly the field's rectangle.
        input.MinWidth = 0;
        input.MinHeight = 0;
        // #2478: the tooltip is the field's own description (/TU) and any XFA
        // notes, never its internal name (topmostSubform[0].Page1[0].f1_07[0]);
        // a field with neither has no tooltip. Display only (#1205, #1865).
        ToolTip.SetTip(input, FieldTooltip(field, xfa));
        // #2405: what a screen reader announces. Without a name it said only "edit" or "check box".
        AutomationProperties.SetName(input, AccessibleName(field, member));
        AutomationProperties.SetIsRequiredForForm(input, field.IsRequired);
        AutomationProperties.SetHelpText(input, AccessibleHelpText(field, xfa));
        // #2030: the reasons a field is read-only are only worth showing when they can be read.
        ToolTip.SetShowOnDisabled(input, true);

        var (tint, border) = FieldOverlayBrushes(input);
        var ink = xfa != null
            ? new FieldInk(() => Resting(input))
            : new FieldInk(() => TextOnPage(input, field));
        // The page of a dynamic XFA form draws the list's arrow; the input's own lay half over it.
        PinPageColours(input, PageTextColour(field), tint, border, ink, pageDrawsArrow: xfa != null,
            showsRed: xfa == null && field.Scripts.Format != null ? shown => shown == Shown(field) && field.IsDisplayedRed : null);
        var focused = false;
        var hovered = false;
        void Apply()
        {
            // The page still draws the text the field had when the page was last drawn. An input holding any
            // other (just typed, or a total calculated again, #2369) covers it until the page is drawn again.
            ink.Rests = !focused && ink.PageText != null && (xfa != null || Resting(input) == ink.PageText);
            var covers = !focused && ink.PageText != null && !ink.Rests;
            ink.Recolour?.Invoke();
            if (input is TextBox && xfa == null)
            {
                input.Resources["TextControlBackgroundDisabled"] = new SolidColorBrush(covers ? Colors.White : Colors.Transparent);
                input.Resources["TextControlBackgroundPointerOver"] = new SolidColorBrush(covers ? OnWhite(tint) : tint);
            }
            SetFormFieldChrome(input, focused, hovered, covers, tint, border);
        }
        void PageDrawn()
        {
            ink.PageText = ink.AskPage();
            Apply();
        }

        PageDrawn();
        if (input is TextBox or ComboBox)
        {
            WhenPageDrawn.AddOrUpdate(input, PageDrawn);
            PdfViewerControl? viewer = null;
            void ViewerChanged(object? _, AvaloniaPropertyChangedEventArgs e)
            {
                if (e.Property == PdfViewerControl.ShowAnnotationsProperty
                    || e.Property == PdfViewerControl.ShowFieldAndLinkAnnotationsProperty)
                    PageDrawn();
            }
            input.AttachedToVisualTree += (_, _) =>
            {
                viewer = input.FindAncestorOfType<PdfViewerControl>();
                if (viewer == null) return;
                viewer.PropertyChanged += ViewerChanged;
                if (!viewer.DrawsFieldWidgets) PageDrawn();
            };
            input.DetachedFromVisualTree += (_, _) =>
            {
                if (viewer != null) viewer.PropertyChanged -= ViewerChanged;
                viewer = null;
            };
            input.PropertyChanged += (_, e) =>
            {
                if (e.Property == TextBox.TextProperty || e.Property == ComboBox.TextProperty || e.Property == ComboBox.SelectedItemProperty) Apply();
            };
        }
        input.GotFocus += (_, _) => { focused = true; Apply(); };
        input.LostFocus += (_, _) => { focused = input is TextBox or ComboBox { IsEditable: true } && input.IsKeyboardFocusWithin; Apply(); };
        input.PointerEntered += (_, _) => { hovered = true; Apply(); };
        input.PointerExited += (_, _) => { hovered = false; Apply(); };
    }

    /// <summary>
    /// Who draws a field's text (#2537). The page draws it from the field's own appearance, in the form's
    /// font, alignment and comb, and the input lies over the page: an input drawing the text too showed
    /// every value twice, slightly offset. So an input at rest leaves the text to the page when the page
    /// draws it (<see cref="Rests"/>), and draws it itself while it is edited, while the page on screen
    /// still draws an older value, and for a field whose page draws no text at all.
    /// </summary>
    private sealed class FieldInk(Func<string?> askPage)
    {
        /// <summary>The text the page, drawn now, draws for the field; null when it draws none.</summary>
        internal Func<string?> AskPage { get; } = askPage;
        /// <summary>The text the page on screen draws for the field; null when it draws none.</summary>
        internal string? PageText { get; set; }
        /// <summary>The input draws no text: the page does.</summary>
        internal bool Rests { get; set; }
        /// <summary>Gives the input's text the colour it has now.</summary>
        internal Action? Recolour { get; set; }
    }

    private static string Resting(Control input) => input switch
    {
        TextBox box => box.Text ?? string.Empty,
        ComboBox { IsEditable: true } combo => combo.Text ?? string.Empty,
        ComboBox combo => combo.SelectedItem as string ?? string.Empty,
        _ => string.Empty,
    };

    private static string? TextOnPage(Control input, PdfField field)
    {
        if (input.FindAncestorOfType<PdfViewerControl>() is { } viewer && !viewer.DrawsFieldWidgets)
            return null;
        // A box being typed in shows neither the page's text nor, yet, the field's.
        var shown = input is TextBox ? Shown(field) : Resting(input);
        return shown.Length > 0 ? field.TextOnPage(shown) : null;
    }

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Control, Action> WhenPageDrawn = new();

    /// <summary>The page under these inputs was drawn again and shows their fields' present values (#2537).</summary>
    internal static void PageDrawnAgain(IEnumerable<Control> inputs)
    {
        foreach (var input in inputs)
        {
            if (WhenPageDrawn.TryGetValue(input, out var drawn))
                drawn();
        }
    }

    private static readonly Color FocusBorderColour = Color.FromArgb(0xFF, 0x00, 0x5F, 0xCC);

    /// <summary>
    /// The colour typed text is drawn in: the field's <c>/DA</c> colour, black by default (#2274). A
    /// colour too light to read on the white page an input is drawn over (a form that sets white text
    /// on a dark field background it draws itself) is drawn black instead.
    /// </summary>
    internal static Color PageTextColour(PdfField field)
    {
        var (r, g, b) = field.DefaultAppearanceTextColor;
        var luminance = 0.2126 * r + 0.7152 * g + 0.0722 * b;
        return luminance > 0.6
            ? Colors.Black
            : Color.FromRgb((byte)Math.Round(r * 255), (byte)Math.Round(g * 255), (byte)Math.Round(b * 255));
    }

    /// <summary>
    /// #2274: an input lies on the PAGE, not on the app's chrome, so its colours are the page's in
    /// either app theme. The Fluent and Fluent 2 templates colour a text box's and a combo box's
    /// focused, pointer-over and disabled states from theme resources set on template parts, which
    /// outrank the control's own Background and Foreground. In Dark appearance that drew the focused box
    /// dark grey and the text in the theme's light foreground, invisible on the white page. Defining
    /// those resources on the input itself makes every state resolve to page colours: the field's text
    /// colour, a white box while typing, the field's tint on hover, nothing over a read-only field.
    /// The drop-down list of a combo box is app chrome and keeps the theme.
    /// <para>
    /// The page draws the value as well, so the text shows only when <paramref name="ink"/> says the input
    /// is the one to draw it (#2280, #2537).
    /// </para>
    /// </summary>
    /// <param name="pageDrawsArrow">The page draws a choice list's arrow, so the input draws none.</param>
    /// <param name="showsRed">Whether a text box showing this text shows it red: a negative amount whose format says so (#2369).</param>
    private static void PinPageColours(Control input, Color text, Color tint, Color border, FieldInk ink, bool pageDrawsArrow, Func<string, bool>? showsRed)
    {
        var textBrush = new SolidColorBrush(text);
        var dimText = new SolidColorBrush(WithAlpha(text, 0x99));
        var placeholder = new SolidColorBrush(Color.FromArgb(0x99, 0x60, 0x60, 0x60));
        var tintBrush = new SolidColorBrush(tint);
        var white = new SolidColorBrush(Colors.White);
        var none = new SolidColorBrush(Colors.Transparent);
        var borderBrush = new SolidColorBrush(border);
        var restingBorder = new SolidColorBrush(WithAlpha(border, Math.Min(border.A, RestingBorderAlpha)));
        var focusBorder = new SolidColorBrush(FocusBorderColour);
        var r = input.Resources;
        switch (input)
        {
            case TextBox box:
                // One brush for every state, so a change of colour reaches the state being shown.
                box.Foreground = textBrush;
                box.CaretBrush = new SolidColorBrush(text);
                ink.Recolour = () =>
                {
                    var colour = showsRed?.Invoke(box.Text ?? string.Empty) == true ? Colors.Red : text;
                    textBrush.Color = ink.Rests ? Colors.Transparent : colour;
                    dimText.Color = ink.Rests ? Colors.Transparent : WithAlpha(colour, 0x99);
                };
                r["TextControlForeground"] = textBrush;
                r["TextControlForegroundPointerOver"] = textBrush;
                r["TextControlForegroundFocused"] = textBrush;
                r["TextControlForegroundDisabled"] = dimText;
                r["TextControlPlaceholderForeground"] = placeholder;
                r["TextControlPlaceholderForegroundPointerOver"] = placeholder;
                r["TextControlPlaceholderForegroundFocused"] = placeholder;
                r["TextControlPlaceholderForegroundDisabled"] = placeholder;
                r["TextControlBackground"] = tintBrush;
                r["TextControlBackgroundPointerOver"] = tintBrush;
                r["TextControlBackgroundFocused"] = white;
                r["TextControlBackgroundDisabled"] = none;
                r["TextControlBorderBrush"] = restingBorder;
                r["TextControlBorderBrushPointerOver"] = borderBrush;
                r["TextControlBorderBrushFocused"] = focusBorder;
                r["TextControlBorderBrushDisabled"] = restingBorder;
                break;
            case ComboBox combo:
                combo.Foreground = textBrush;
                var glyph = pageDrawsArrow ? none : new SolidColorBrush(text);
                ink.Recolour = () =>
                {
                    textBrush.Color = ink.Rests ? Colors.Transparent : text;
                    dimText.Color = ink.Rests ? Colors.Transparent : WithAlpha(text, 0x99);
                };
                foreach (var key in new[]
                         {
                             "ComboBoxForeground", "ComboBoxForegroundPointerOver", "ComboBoxForegroundPressed",
                             "ComboBoxForegroundFocused", "ComboBoxForegroundFocusedPressed",
                         })
                    r[key] = textBrush;
                foreach (var key in new[]
                         {
                             "ComboBoxDropDownGlyphForeground", "ComboBoxDropDownGlyphForegroundFocused",
                             "ComboBoxDropDownGlyphForegroundFocusedPressed",
                         })
                    r[key] = glyph;
                r["ComboBoxForegroundDisabled"] = dimText;
                r["ComboBoxDropDownGlyphForegroundDisabled"] = pageDrawsArrow ? none : new SolidColorBrush(WithAlpha(text, 0x99));
                r["ComboBoxPlaceHolderForeground"] = placeholder;
                r["ComboBoxBackground"] = tintBrush;
                r["ComboBoxBackgroundPointerOver"] = tintBrush;
                r["ComboBoxBackgroundPressed"] = tintBrush;
                r["ComboBoxBackgroundFocused"] = white;
                r["ComboBoxBackgroundUnfocused"] = tintBrush;
                r["ComboBoxBackgroundDisabled"] = none;
                r["ComboBoxBorderBrush"] = restingBorder;
                r["ComboBoxBorderBrushPointerOver"] = borderBrush;
                r["ComboBoxBorderBrushPressed"] = focusBorder;
                r["ComboBoxBorderBrushDisabled"] = restingBorder;
                if (!combo.IsEditable)
                    break;
                // The box inside a drop-down that takes typing (#2639): the page's text colour, on the drop-down's own ground.
                foreach (var state in new[] { "", "PointerOver", "Focused", "Disabled" })
                {
                    r["TextControlForeground" + state] = state == "Disabled" ? dimText : textBrush;
                    r["TextControlBackground" + state] = none;
                    r["TextControlBorderBrush" + state] = none;
                }
                break;
        }
    }

    /// <summary>
    /// The field's name, then (#2030, generated XFA fields) why it is read-only or what the form asks
    /// of its value. Every line is document text and is escaped.
    /// </summary>
    /// <summary>
    /// The tooltip: the field's label (<c>/TU</c>) when the document gives one, then its
    /// fully-qualified name, then for a dynamic XFA field why it is read-only and what the form asks, and
    /// for a field a signature locks who signed (#2616).
    /// </summary>
    internal static string? FieldTooltip(PdfField field, Excise.Core.Xfa.XfaFieldEditInfo? xfa)
    {
        var lines = new List<string>();
        if (Label(field) is { } label)
            lines.Add(label);
        lines.AddRange(Notes(field, xfa));
        return lines.Count == 0 ? null : string.Join("\n", lines);
    }

    /// <summary>
    /// #2405: the field's accessible name. The PDF's own label for assistive technology, the
    /// alternate field name <c>/TU</c> (ISO 32000-2 §12.7.4.1), when it has one; otherwise the
    /// field's partial name without its <c>[0]</c> indices, never the whole dotted path.
    /// </summary>
    internal static string AccessibleName(PdfField field)
    {
        if (Label(field) is { } label)
            return label;
        var name = string.IsNullOrWhiteSpace(field.PartialName) ? field.FullName : field.PartialName;
        var readable = ArrayIndex().Replace(name, string.Empty).Trim();
        return UnicodeTextSafety.EscapeForDisplay(readable.Length > 0 ? readable : name);
    }

    /// <summary>The name of one circle of a radio group: the field's, then the circle's own label or value.</summary>
    private static string AccessibleName(PdfField field, Member? member) => member == null
        ? AccessibleName(field)
        : AccessibleName(field) + ": " + UnicodeTextSafety.EscapeForDisplay(
            string.IsNullOrWhiteSpace(member.Label) ? member.State : member.Label.Trim());

    /// <summary>The read-only reasons and hints the tooltip shows, as help text; null for a field with none.</summary>
    internal static string? AccessibleHelpText(PdfField field, Excise.Core.Xfa.XfaFieldEditInfo? xfa)
    {
        var notes = Notes(field, xfa).ToList();
        return notes.Count == 0 ? null : string.Join(" ", notes);
    }

    private static string? Label(PdfField field) =>
        string.IsNullOrWhiteSpace(field.Tooltip) ? null : UnicodeTextSafety.EscapeForDisplay(field.Tooltip.Trim());

    private static IEnumerable<string> Notes(PdfField field, Excise.Core.Xfa.XfaFieldEditInfo? xfa)
    {
        string? locked = null;
        try { locked = field.SigningLock; }
        catch (Exception ex) when (Excise.Core.ExceptionPolicy.IsRecoverable(ex)) { /* A damaged signature must not cost the field its input. */ }
        if (locked != null)
            yield return UnicodeTextSafety.EscapeForDisplay(locked);
        if (xfa == null)
            yield break;
        if (!xfa.Editable)
            yield return "Read-only: " + string.Join("; ", xfa.ReadOnlyReasons.Select(UnicodeTextSafety.EscapeForDisplay)) + ".";
        foreach (var hint in xfa.Hints)
            yield return UnicodeTextSafety.EscapeForDisplay(hint);
    }

    [System.Text.RegularExpressions.GeneratedRegex(@"\[\d+\]")]
    private static partial System.Text.RegularExpressions.Regex ArrayIndex();

    private static (Color Tint, Color Border) FieldOverlayBrushes(Control input) => input switch
    {
        TextBox t => (ColorOf(t.Background), ColorOf(t.BorderBrush)),
        ComboBox c => (ColorOf(c.Background), ColorOf(c.BorderBrush)),
        global::Avalonia.Controls.Primitives.ToggleButton k => (ColorOf(k.Background), ColorOf(k.BorderBrush)),
        _ => (Colors.Transparent, Colors.Transparent),
    };

    private static Color ColorOf(IBrush? brush) =>
        brush is ISolidColorBrush solid ? solid.Color : Colors.Transparent;

    private static Color WithAlpha(Color c, byte alpha) => Color.FromArgb(alpha, c.R, c.G, c.B);

    /// <summary>The opaque colour <paramref name="c"/> has on white paper.</summary>
    private static Color OnWhite(Color c)
    {
        byte Mix(byte channel) => (byte)(255 - (255 - channel) * c.A / 255);
        return Color.FromRgb(Mix(c.R), Mix(c.G), Mix(c.B));
    }

    private static void SetFormFieldChrome(Control input, bool focused, bool hovered, bool covers, Color tint, Color border)
    {
        var loud = focused || hovered;
        var shownTint = loud ? tint : WithAlpha(tint, Math.Min(tint.A, RestingTintAlpha));
        var tintBrush = new SolidColorBrush(covers ? OnWhite(shownTint) : shownTint);
        var borderBrush = new SolidColorBrush(focused
            ? FocusBorderColour
            : hovered ? border : WithAlpha(border, Math.Min(border.A, RestingBorderAlpha)));
        var thickness = new Thickness(focused ? 2 : 1);

        switch (input)
        {
            case TextBox textBox:
                textBox.Background = tintBrush;
                textBox.BorderBrush = borderBrush;
                textBox.BorderThickness = thickness;
                break;
            case ComboBox comboBox:
                comboBox.Background = tintBrush;
                comboBox.BorderBrush = borderBrush;
                comboBox.BorderThickness = thickness;
                break;
            case global::Avalonia.Controls.Primitives.ToggleButton checkBox:
                checkBox.Background = tintBrush;
                checkBox.BorderBrush = borderBrush;
                checkBox.BorderThickness = thickness;
                break;
        }
    }

    /// <returns>
    /// False when the host or the field refused the value (the input should show
    /// the stored value again); true when it was stored or was already the value.
    /// </returns>
    private static bool CommitFieldEdit(PdfField field, string? newValue, IFormFieldEditSink sink)
    {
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
