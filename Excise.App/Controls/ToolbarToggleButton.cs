using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.LogicalTree;

namespace Excise.App.Controls;

/// <summary>
/// A toolbar button for an on/off state the view model owns: a sidebar, a mode, an
/// armed tool (#2454). Being a <see cref="ToggleButton"/> gives it the automation
/// Toggle pattern, so a screen reader announces "toggle button, on/off" (UI
/// Automation on Windows, the macOS accessibility value, the ATK pressed state on
/// Linux) instead of a plain "button".
///
/// <para>The state is never the button's own. <see cref="ToggleButton.IsChecked"/> is
/// bound one way to the view model, and a click only runs the command; the button
/// does not flip itself first, so a command that refuses (no document, a modal
/// prompt cancelled) cannot leave it showing a state the document is not in.</para>
///
/// <para>It is styled as a <see cref="Button"/>, and mirrors <c>IsChecked</c> into the
/// <c>active</c> class, so the toolbar's existing <c>Button.modern-button.toggle.active</c>
/// look and the overflow menu's check marks need no second set of styles.</para>
/// </summary>
internal sealed class ToolbarToggleButton : ToggleButton
{
    internal const string ActiveClass = "active";

    protected override Type StyleKeyOverride => typeof(Button);

    /// <summary>The view model decides the state; see the class remarks.</summary>
    protected override void Toggle()
    {
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == IsCheckedProperty)
            SyncActiveClass();
    }

    // XAML's Classes="…" replaces the collection, which would drop a class set before it.
    protected override void OnAttachedToLogicalTree(LogicalTreeAttachmentEventArgs e)
    {
        base.OnAttachedToLogicalTree(e);
        SyncActiveClass();
    }

    private void SyncActiveClass() => Classes.Set(ActiveClass, IsChecked == true);
}
