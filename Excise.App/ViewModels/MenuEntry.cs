using System.Windows.Input;

namespace Excise.App.ViewModels;

/// <summary>
/// One entry of a menu whose items a view-model builds (Recent Files, the Window menu, the tab
/// strip's list of tabs). A plain record, so view-models build no Avalonia controls (#2150); the
/// views template each entry into a <c>MenuItem</c> with <c>Views/MenuEntryStyles.axaml</c>.
/// </summary>
/// <param name="Header">The label. <c>"-"</c> draws a separator, as it does on a MenuItem.</param>
internal sealed record MenuEntry(string Header)
{
    /// <summary>A separator line.</summary>
    public static MenuEntry Separator { get; } = new("-");

    public ICommand? Command { get; init; }

    public object? CommandParameter { get; init; }

    public bool IsEnabled { get; init; } = true;

    /// <summary>Draw a radio mark, checked when <see cref="IsChecked"/>.</summary>
    public bool IsRadio { get; init; }

    public bool IsChecked { get; init; }

    public string? ToolTip { get; init; }

    /// <summary>What a screen reader says; null leaves the header as the name.</summary>
    public string? AccessibleName { get; init; }
}
