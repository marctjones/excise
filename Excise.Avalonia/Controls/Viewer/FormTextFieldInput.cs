using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Excise.Content.Text;
using Excise.Core.Document;
using Excise.Objects.Primitives;

namespace Excise.Avalonia.Controls;

/// <summary>The input of a text field, including a box that looks like a checkbox (#1897).</summary>
internal static class FormTextFieldInput
{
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

    internal static TextBox Create(PdfField field, PdfRectangle? rect, double w, double h, IFormFieldEditSink sink)
    {
        // The shape test reads the whole field (#2275: an XFA input rectangle omits the caption, and a
        // date part's box would otherwise pass for a checkbox and centre its text).
        bool looksLikeCheckbox = field.Rect is { } r
            && r.Width <= CheckboxStyledFieldMaxWidthPt
            && r.Height <= CheckboxStyledFieldMaxHeightPt;

        var box = new TextBox
        {
            Text = FormFieldInputSupport.Shown(field),
            IsReadOnly = field.IsReadOnly,
            AcceptsReturn = field.IsMultiline,
            Background = new SolidColorBrush(Color.FromArgb(0x20, 0xFF, 0xFF, 0x80)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(0xFF, 0xCC, 0xAA, 0x00)),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(2),
            FontSize = FormFieldInputSupport.TextBoxFontSize(field, rect, h),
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
        // as note editing.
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
        // Before the box itself sees the key: it takes Ctrl+Enter in a multi-line field as a new line.
        box.AddHandler(InputElement.KeyDownEvent, (_, e) =>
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
                box.Text = FormFieldInputSupport.Edited(field);
                committedText = box.Text ?? string.Empty;
                e.Handled = true;
            }
        }, global::Avalonia.Interactivity.RoutingStrategies.Tunnel);
        // A field with a format (#2369), or one of a dynamic XFA form (#2033), shows its value formatted
        // ("$1,234.50") until it has the focus, then its stored value ("1234.5"), which a fill takes back.
        // Text restored into the box before the focus arrives (a rebuild after a Tab, RestoreFocus) is the
        // user's and stays.
        box.GotFocus += (_, _) =>
        {
            var shown = FormFieldInputSupport.Shown(field);
            if (shown == FormFieldInputSupport.Edited(field) || !string.Equals(box.Text ?? string.Empty, shown, StringComparison.Ordinal))
                return;
            box.Text = FormFieldInputSupport.Edited(field);
            committedText = box.Text;
        };
        box.LostFocus += (_, _) =>
        {
            CommitTextBox();
            if (!box.IsKeyboardFocusWithin)
                ShowStored();
        };
        FormFieldInputSupport.ShowsStoredValue.AddOrUpdate(box, ShowStored);
        FormFieldInputSupport.UncommittedText.AddOrUpdate(box, new FormFieldInputSupport.Typing(
            () => string.Equals(box.Text ?? string.Empty, committedText, StringComparison.Ordinal) ? null : box.Text,
            CommitTextBox));
        return box;

        void ShowStored()
        {
            box.Text = FormFieldInputSupport.Shown(field);
            committedText = box.Text ?? string.Empty;
        }

        // A refused value must not stay on screen as if it had been stored; an accepted one shows as it was
        // stored ("$1,234.50" as "1234.50"). A fill of a dynamic XFA form replaced this field: its text stays.
        void CommitTextBox()
        {
            if (string.Equals(box.Text ?? string.Empty, committedText, StringComparison.Ordinal))
                return;
            var isXfa = field.XfaEditInfo != null;
            if (!FormFieldInputSupport.CommitFieldEdit(field, box.Text, sink) || !isXfa)
                box.Text = FormFieldInputSupport.Edited(field);
            committedText = box.Text ?? string.Empty;
        }
    }

}
