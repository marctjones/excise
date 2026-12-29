using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using Excise.Core.Automation;
using System;

namespace Excise.App.Automation;

internal static class CommandAccessibility
{
    public static readonly AttachedProperty<string?> CommandIdProperty =
        AvaloniaProperty.RegisterAttached<Control, string?>(
            "CommandId",
            typeof(CommandAccessibility));

    public static readonly AttachedProperty<bool> ShowToolTipProperty =
        AvaloniaProperty.RegisterAttached<Control, bool>(
            "ShowToolTip",
            typeof(CommandAccessibility),
            defaultValue: true);

    /// <summary>
    /// The item binds its own <c>ToolTip.Tip</c> (a permission reason, #1816), so the command's
    /// generic "Label (Shortcut)" tooltip must not replace it. ApplyMetadata re-runs once the control
    /// is attached and would otherwise overwrite the binding with a plain string.
    /// </summary>
    public static readonly AttachedProperty<bool> KeepToolTipProperty =
        AvaloniaProperty.RegisterAttached<Control, bool>(
            "KeepToolTip",
            typeof(CommandAccessibility),
            defaultValue: false);

    /// <summary>
    /// #1988: the control is the selected member of a radio-like group (the
    /// toolbar's Tools). Announced as "selected" through ItemStatus, which this
    /// class otherwise owns ("Available" / "Unavailable. …"), so the state is
    /// heard and not only seen as a filled, outlined button.
    /// </summary>
    public static readonly AttachedProperty<bool> IsSelectedProperty =
        AvaloniaProperty.RegisterAttached<Control, bool>(
            "IsSelected",
            typeof(CommandAccessibility),
            defaultValue: false);

    /// <summary>
    /// #1989: a label that names what the command will do right now ("Undo
    /// Add highlight"), used instead of the registry's fixed label for the
    /// accessible name and the tooltip. Null or empty falls back to the registry.
    /// </summary>
    public static readonly AttachedProperty<string?> LabelOverrideProperty =
        AvaloniaProperty.RegisterAttached<Control, string?>(
            "LabelOverride",
            typeof(CommandAccessibility));

    internal static string SelectedItemStatus => Strings.Selected;

    static CommandAccessibility()
    {
        IsSelectedProperty.Changed.AddClassHandler<Control>((control, _) => Reapply(control));
        LabelOverrideProperty.Changed.AddClassHandler<Control>((control, _) => Reapply(control));

        CommandIdProperty.Changed.AddClassHandler<Control>((control, args) =>
        {
            Apply(control, args.NewValue as string);
        });

        ShowToolTipProperty.Changed.AddClassHandler<Control>((control, _) =>
        {
            var commandId = GetCommandId(control);
            if (string.IsNullOrWhiteSpace(commandId))
                return;

            ApplyMetadata(control, PdfCommandRegistry.Get(commandId));
        });
    }

    public static void SetCommandId(AvaloniaObject element, string? value) =>
        element.SetValue(CommandIdProperty, value);

    public static string? GetCommandId(AvaloniaObject element) =>
        element.GetValue(CommandIdProperty);

    public static void SetIsSelected(AvaloniaObject element, bool value) =>
        element.SetValue(IsSelectedProperty, value);

    public static bool GetIsSelected(AvaloniaObject element) =>
        element.GetValue(IsSelectedProperty);

    public static void SetLabelOverride(AvaloniaObject element, string? value) =>
        element.SetValue(LabelOverrideProperty, value);

    public static string? GetLabelOverride(AvaloniaObject element) =>
        element.GetValue(LabelOverrideProperty);

    private static void Reapply(Control control)
    {
        var commandId = GetCommandId(control);
        if (!string.IsNullOrWhiteSpace(commandId))
            ApplyMetadata(control, PdfCommandRegistry.Get(commandId));
    }

    public static void SetKeepToolTip(AvaloniaObject element, bool value) =>
        element.SetValue(KeepToolTipProperty, value);

    public static bool GetKeepToolTip(AvaloniaObject element) =>
        element.GetValue(KeepToolTipProperty);

    public static void SetShowToolTip(AvaloniaObject element, bool value) =>
        element.SetValue(ShowToolTipProperty, value);

    public static bool GetShowToolTip(AvaloniaObject element) =>
        element.GetValue(ShowToolTipProperty);

    private static void Apply(Control control, string? commandId)
    {
        if (string.IsNullOrWhiteSpace(commandId))
            return;

        var metadata = PdfCommandRegistry.Get(commandId);
        ApplyMetadata(control, metadata);
        control.AttachedToVisualTree += (_, _) =>
            Dispatcher.UIThread.Post(() => ApplyMetadata(control, metadata), DispatcherPriority.Loaded);
        Dispatcher.UIThread.Post(() => ApplyMetadata(control, metadata), DispatcherPriority.Loaded);

        control.GetObservable(InputElement.IsEnabledProperty)
            .Subscribe(_ =>
            {
                UpdateItemStatus(control, metadata);
                UpdateToolTip(control, metadata);
            });
    }

    private static void ApplyMetadata(Control control, PdfCommandMetadata metadata)
    {
        AutomationProperties.SetName(control, GetLabel(control, metadata));
        AutomationProperties.SetHelpText(control, BuildHelpText(metadata));
        UpdateItemStatus(control, metadata);

        // #2403: a menu item that names its command but no gesture shows the
        // platform's chord (⌘1 on macOS, Ctrl+2 elsewhere), not a hard-coded Ctrl one.
        if (control is MenuItem { InputGesture: null } item)
            item.InputGesture = Services.Input.CommandShortcutPolicy.GetGesture(metadata, OperatingSystem.IsMacOS());

        // #2459: a disabled command's tooltip is where the user learns why it is disabled.
        ToolTip.SetShowOnDisabled(control, true);
        UpdateToolTip(control, metadata);
    }

    private static void UpdateToolTip(Control control, PdfCommandMetadata metadata)
    {
        if (GetKeepToolTip(control))
            return;

        ToolTip.SetTip(control, GetShowToolTip(control)
            ? BuildTooltip(metadata, GetLabel(control, metadata), control.IsEnabled)
            : null);
    }

    private static string GetLabel(Control control, PdfCommandMetadata metadata) =>
        GetLabelOverride(control) is { Length: > 0 } labelOverride ? labelOverride : metadata.Label;

    private static string BuildHelpText(PdfCommandMetadata metadata)
    {
        var helpText = metadata.Description;
        var shortcut = Services.Input.CommandShortcutPolicy.GetDisplayText(metadata, OperatingSystem.IsMacOS());
        if (!string.IsNullOrWhiteSpace(shortcut))
            helpText += " " + UiText.Format(Strings.Shortcut, shortcut);
        if (metadata.IsSecuritySensitive)
            helpText += " " + Strings.SecuritySensitiveCommandVerifyTheResult;
        return helpText;
    }

    private static string BuildTooltip(PdfCommandMetadata metadata, string label, bool isEnabled)
    {
        var tooltip = Services.Input.CommandShortcutPolicy.GetDisplayText(metadata, OperatingSystem.IsMacOS()) is not { Length: > 0 } shortcut
            ? label
            : $"{label} ({shortcut})";
        return !isEnabled && metadata.HasSpecificDisabledReason
            ? $"{tooltip}\n{metadata.DisabledReason}"
            : tooltip;
    }

    private static void UpdateItemStatus(Control control, PdfCommandMetadata metadata)
    {
        AutomationProperties.SetItemStatus(control, !control.IsEnabled
            ? UiText.Format(Strings.Unavailable, metadata.DisabledReason)
            : GetIsSelected(control) ? SelectedItemStatus : Strings.Available);
    }
}
