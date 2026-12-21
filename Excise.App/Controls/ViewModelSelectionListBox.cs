using System;
using Avalonia.Controls;
using Avalonia.Interactivity;

namespace Excise.App.Controls;

/// <summary>
/// A <see cref="ListBox"/> whose selection belongs to the view model (#2472). Each item binds
/// <c>ListBoxItem.IsSelected</c> one way, and a click, key or focus change never changes the
/// selection itself: the page thumbnails keep Preview's rules (#2411, #2443/#2444), which
/// <c>PageSelection</c> owns. The list still brings what a list gives: one Tab stop, arrow-key
/// focus movement, virtualization, and list and list-item automation peers that report
/// "selected" and the item's position.
/// </summary>
internal sealed class ViewModelSelectionListBox : ListBox
{
    protected override Type StyleKeyOverride => typeof(ListBox);

    /// <inheritdoc />
    public override bool UpdateSelectionFromEvent(Control container, RoutedEventArgs eventArgs) => false;
}
