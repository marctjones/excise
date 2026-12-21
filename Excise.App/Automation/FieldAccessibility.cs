using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;

namespace Excise.App.Automation;

/// <summary>
/// The help text of an input field that can be refused (#2475). Avalonia's automation peer reads a
/// field's data-validation error as its help text only when the field has no help text of its own,
/// so a field that sets <c>AutomationProperties.HelpText</c> would hide its error from screen
/// readers. Set the help here instead: the field's help text is its error, when it has one,
/// followed by this help.
/// </summary>
internal static class FieldAccessibility
{
    public static readonly AttachedProperty<string?> HelpTextProperty =
        AvaloniaProperty.RegisterAttached<Control, string?>("HelpText", typeof(FieldAccessibility));

    static FieldAccessibility()
    {
        HelpTextProperty.Changed.AddClassHandler<Control>((control, _) => Update(control));
        DataValidationErrors.ErrorsProperty.Changed.AddClassHandler<Control>((control, _) =>
        {
            if (control.IsSet(HelpTextProperty))
                Update(control);
        });
    }

    public static void SetHelpText(AvaloniaObject element, string? value) => element.SetValue(HelpTextProperty, value);

    public static string? GetHelpText(AvaloniaObject element) => element.GetValue(HelpTextProperty);

    /// <summary>What a screen reader hears as the field's description: its error first, then its help.</summary>
    internal static string? Describe(IEnumerable<object>? errors, string? help)
    {
        var error = errors == null
            ? string.Empty
            : string.Join(" ", errors.Select(e => e?.ToString()).Where(e => !string.IsNullOrWhiteSpace(e)));
        if (error.Length == 0)
            return help;
        return string.IsNullOrWhiteSpace(help) ? error : $"{error} {help}";
    }

    private static void Update(Control control) =>
        AutomationProperties.SetHelpText(control, Describe(DataValidationErrors.GetErrors(control), GetHelpText(control)));
}
