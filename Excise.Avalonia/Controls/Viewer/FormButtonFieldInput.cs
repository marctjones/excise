using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.VisualTree;
using Excise.Core.Document;

namespace Excise.Avalonia.Controls;

/// <summary>The input of a checkbox or a radio group, and of a push button of a dynamic XFA form. Any other push button has none.</summary>
internal static class FormButtonFieldInput
{
    internal static Control? Create(PdfField field, FormFieldInputFactory.Member? member, IFormFieldEditSink sink)
    {
        if (field.IsPushButton)
            return field.XfaEditInfo == null ? null : CreatePushButton(field, sink);

        // One input stands for the whole field: any value other than "Off" or none is on. Of several,
        // each is on for its own value.
        bool IsOn(string? value) => member != null
            ? value == member.State
            : !string.IsNullOrEmpty(value) && !string.Equals(value, "Off", StringComparison.OrdinalIgnoreCase);
        bool FieldIsOn() => IsOn(FormFieldInputSupport.Value(field));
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
            FormFieldInputSupport.MemberOf.AddOrUpdate(checkBox, member);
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
                Stroke = new SolidColorBrush(FormFieldInputChrome.PageTextColour(field)),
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
            var stored = FormFieldInputSupport.CommitFieldEdit(field, value, sink);
            // A fill of a dynamic XFA form replaced this field, whose own value is the old one.
            if (member != null)
                member.Group.Show(stored ? value : FormFieldInputSupport.Value(field));
            else if (!stored)
                checkBox.IsChecked = FieldIsOn();
        };
        return checkBox;
    }

    /// <summary>
    /// A button over the one the page draws, for the host to run its script (#2878). One that does nothing here is
    /// disabled, and its tooltip says why.
    /// </summary>
    private static Button CreatePushButton(PdfField field, IFormFieldEditSink sink)
    {
        var button = new Button
        {
            Background = new SolidColorBrush(Color.FromArgb(0x20, 0x00, 0xAA, 0x44)),
            Padding = default,
            FocusAdorner = null,
            Template = new global::Avalonia.Controls.Templates.FuncControlTemplate<Button>((_, _) => new Border
            {
                [!Border.BackgroundProperty] = new global::Avalonia.Data.TemplateBinding(global::Avalonia.Controls.Primitives.TemplatedControl.BackgroundProperty),
                [!Border.BorderBrushProperty] = new global::Avalonia.Data.TemplateBinding(global::Avalonia.Controls.Primitives.TemplatedControl.BorderBrushProperty),
                [!Border.BorderThicknessProperty] = new global::Avalonia.Data.TemplateBinding(global::Avalonia.Controls.Primitives.TemplatedControl.BorderThicknessProperty),
            }),
        };
        button.Click += (_, _) =>
        {
            try
            {
                sink.StoreInHost(field, null);
            }
            catch (Exception ex) when (ex is InvalidOperationException or ArgumentException)
            {
                sink.EditRejected(field.FullName, ex.Message);
            }
        };
        return button;
    }

    /// <summary>The check mark an input draws when the page does not (#2286): the renderer's own shape.</summary>
    private static readonly Geometry CheckMarkGeometry = Geometry.Parse("M 1,5.5 L 4,8.5 L 9,1.5");

}
