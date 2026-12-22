using System;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Controls.Metadata;
using Avalonia.Controls.Primitives;
using Avalonia.Data;
using Avalonia.Interactivity;
using Excise.App.Models;

namespace Excise.App.Controls;

/// <summary>
/// A notice inside a window: an icon for how serious it is, a title, a message and, unless
/// <see cref="IsClosable"/> is off, a close button. With an <see cref="ActionLabel"/> it also has a
/// button that does something about the notice (#2598). It takes no room while closed. Avalonia has no
/// control for this (#2392). The look is in <c>Styles/NoticeBar.axaml</c>.
/// </summary>
[TemplatePart(CloseButtonPart, typeof(Button))]
[TemplatePart(ActionButtonPart, typeof(Button))]
internal sealed class NoticeBar : TemplatedControl
{
    internal const string CloseButtonPart = "PART_CloseButton";
    internal const string ActionButtonPart = "PART_ActionButton";

    public static readonly StyledProperty<string?> TitleProperty =
        AvaloniaProperty.Register<NoticeBar, string?>(nameof(Title));

    public static readonly StyledProperty<string?> MessageProperty =
        AvaloniaProperty.Register<NoticeBar, string?>(nameof(Message));

    public static readonly StyledProperty<NoticeSeverity> SeverityProperty =
        AvaloniaProperty.Register<NoticeBar, NoticeSeverity>(nameof(Severity));

    public static readonly StyledProperty<bool> IsOpenProperty =
        AvaloniaProperty.Register<NoticeBar, bool>(nameof(IsOpen), defaultBindingMode: BindingMode.TwoWay);

    public static readonly StyledProperty<bool> IsClosableProperty =
        AvaloniaProperty.Register<NoticeBar, bool>(nameof(IsClosable), defaultValue: true);

    public static readonly StyledProperty<string?> ActionLabelProperty =
        AvaloniaProperty.Register<NoticeBar, string?>(nameof(ActionLabel));

    private Button? _closeButton;
    private Button? _actionButton;

    static NoticeBar()
    {
        // Set here and not in the theme: a closed notice must take no room even with no theme in reach.
        IsVisibleProperty.OverrideDefaultValue<NoticeBar>(false);
        AutomationProperties.LiveSettingProperty.OverrideDefaultValue<NoticeBar>(AutomationLiveSetting.Polite);
        IsOpenProperty.Changed.AddClassHandler<NoticeBar>((bar, _) => bar.SetCurrentValue(IsVisibleProperty, bar.IsOpen));
    }

    public string? Title
    {
        get => GetValue(TitleProperty);
        set => SetValue(TitleProperty, value);
    }

    public string? Message
    {
        get => GetValue(MessageProperty);
        set => SetValue(MessageProperty, value);
    }

    public NoticeSeverity Severity
    {
        get => GetValue(SeverityProperty);
        set => SetValue(SeverityProperty, value);
    }

    /// <summary>Whether the notice shows. The close button turns it off, and a two-way binding hears of it.</summary>
    public bool IsOpen
    {
        get => GetValue(IsOpenProperty);
        set => SetValue(IsOpenProperty, value);
    }

    public bool IsClosable
    {
        get => GetValue(IsClosableProperty);
        set => SetValue(IsClosableProperty, value);
    }

    /// <summary>The action button's text; without one there is no button.</summary>
    public string? ActionLabel
    {
        get => GetValue(ActionLabelProperty);
        set => SetValue(ActionLabelProperty, value);
    }

    /// <summary>The action button was pressed.</summary>
    public event EventHandler? ActionRequested;

    protected override void OnApplyTemplate(TemplateAppliedEventArgs e)
    {
        base.OnApplyTemplate(e);
        if (_closeButton != null)
            _closeButton.Click -= OnCloseClicked;
        _closeButton = e.NameScope.Find<Button>(CloseButtonPart);
        if (_closeButton != null)
            _closeButton.Click += OnCloseClicked;
        if (_actionButton != null)
            _actionButton.Click -= OnActionClicked;
        _actionButton = e.NameScope.Find<Button>(ActionButtonPart);
        if (_actionButton != null)
            _actionButton.Click += OnActionClicked;
    }

    protected override AutomationPeer OnCreateAutomationPeer() => new NoticeBarAutomationPeer(this);

    private void OnCloseClicked(object? sender, RoutedEventArgs e) => SetCurrentValue(IsOpenProperty, false);

    private void OnActionClicked(object? sender, RoutedEventArgs e) => ActionRequested?.Invoke(this, EventArgs.Empty);

    /// <summary>Text inside a template is not read on its own, so the notice's name is its title and message.</summary>
    private sealed class NoticeBarAutomationPeer(NoticeBar owner) : ControlAutomationPeer(owner)
    {
        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Group;

        protected override string? GetNameCore()
        {
            var name = base.GetNameCore();
            return string.IsNullOrEmpty(name)
                ? string.Join(". ", Array.FindAll([owner.Title, owner.Message], s => !string.IsNullOrEmpty(s)))
                : name;
        }
    }
}
