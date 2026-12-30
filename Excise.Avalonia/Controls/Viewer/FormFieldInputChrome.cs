using System;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.VisualTree;
using Excise.Core.Document;
using Excise.Forms;

namespace Excise.Avalonia.Controls;

/// <summary>
/// Tint, border, page colours and who draws a field's text. Applied to every
/// input after its kind has built the control.
/// </summary>
internal static class FormFieldInputChrome
{
    /// <summary>
    /// How much of a field overlay's colour shows at rest. The tint and border colours are
    /// the ones the controls are built with; at rest they are faint so a dense form (an IRS
    /// 1040 has 128 fields on page 1) stays readable, the way Acrobat and Firefox draw a
    /// field. Hovering a field shows its full border, and focus shows the blue one.
    /// </summary>
    private const byte RestingTintAlpha = 0x0A;
    private const byte RestingBorderAlpha = 0x48;

    internal static void Apply(Control input, PdfField field, FormFieldInputFactory.Member? member, int tabIndex, Excise.Core.Document.XfaFieldEditInfo? xfa)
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
        ToolTip.SetTip(input, FormFieldAccessibility.FieldTooltip(field, xfa));
        // #2405: what a screen reader announces. Without a name it said only "edit" or "check box".
        AutomationProperties.SetName(input, FormFieldAccessibility.AccessibleName(field, member));
        AutomationProperties.SetIsRequiredForForm(input, field.IsRequired);
        AutomationProperties.SetHelpText(input, FormFieldAccessibility.AccessibleHelpText(field, xfa));
        // #2030: the reasons a field is read-only are only worth showing when they can be read.
        ToolTip.SetShowOnDisabled(input, true);

        var (tint, border) = FieldOverlayBrushes(input);
        var ink = xfa != null
            ? new FieldInk(() => Resting(input))
            : new FieldInk(() => TextOnPage(input, field));
        // The page of a dynamic XFA form draws the list's arrow; the input's own lay half over it.
        PinPageColours(input, PageTextColour(field), tint, border, ink, pageDrawsArrow: xfa != null,
            showsRed: xfa == null && field.Scripts.Format != null ? shown => shown == FormFieldInputSupport.Shown(field) && field.IsDisplayedRed : null);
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
        var shown = input is TextBox ? FormFieldInputSupport.Shown(field) : Resting(input);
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

}
