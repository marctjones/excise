using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Excise.Core.Document;
using Excise.Forms;

namespace Excise.Avalonia.Controls;

/// <summary>The input of a choice field: a drop-down, or one that also takes a typed answer (#2639).</summary>
internal static class FormChoiceFieldInput
{
    internal static readonly System.Runtime.CompilerServices.ConditionalWeakTable<ComboBox, INameScope> DropDownParts = new();

    internal static Control Create(PdfField field, IFormFieldEditSink sink)
    {
        if (field.TakesTypedChoice)
            return CreateTypedChoiceInput(field, sink);
        var combo = new ComboBox
        {
            ItemsSource = field.Options,
            ItemTemplate = FormFieldInputFactory.EscapedLabelTemplate,
            // #2030: a choice with [export, display] pairs stores the export value.
            SelectedItem = field.OptionShowing(field.Value),
            IsEnabled = !field.IsReadOnly,
            Background = new SolidColorBrush(Color.FromArgb(0x20, 0x80, 0xFF, 0xFF)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(0xFF, 0x00, 0x88, 0xAA)),
        };
        combo.SelectionChanged += (_, _) =>
        {
            if (combo.SelectedItem is string s && !FormFieldInputSupport.CommitFieldEdit(field, s, sink))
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
    internal static void FitDropDown(ComboBox combo)
    {
        combo.Padding = new Thickness(2, 0);
        combo.VerticalContentAlignment = global::Avalonia.Layout.VerticalAlignment.Center;
        combo.TemplateApplied += (_, e) =>
        {
            DropDownParts.AddOrUpdate(combo, e.NameScope);
            SizeDropDownParts(combo, e.NameScope);
        };
    }

    internal static void SizeDropDownParts(ComboBox combo, INameScope parts)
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
            ItemTemplate = FormFieldInputFactory.EscapedLabelTemplate,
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
        FormFieldInputSupport.UncommittedText.AddOrUpdate(combo, new FormFieldInputSupport.Typing(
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
            if (!FormFieldInputSupport.CommitFieldEdit(field, text, sink))
                combo.Text = committed = before;
        }
    }

    internal static void Resize(ComboBox combo)
    {
        if (DropDownParts.TryGetValue(combo, out var parts))
            SizeDropDownParts(combo, parts);
    }
}
