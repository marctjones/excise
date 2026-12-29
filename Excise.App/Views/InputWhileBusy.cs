using System;
using Avalonia.Input;
using Avalonia.Interactivity;
using Excise.App.ViewModels;

namespace Excise.App.Views;

/// <summary>
/// While a save or an import works on the document (#2890), presses, keys and drops do nothing in the window that shows it, menus
/// and flyouts included, because they could change it. The wheel still scrolls.
/// </summary>
internal static class InputWhileBusy
{
    internal static void Refuse(Interactive window, Func<MainWindowViewModel?> shown)
    {
        void Handle(object? sender, RoutedEventArgs e)
        {
            if (shown()?.Document.IsBusy == true)
                e.Handled = true;
        }

        window.AddHandler(InputElement.PointerPressedEvent, Handle, RoutingStrategies.Tunnel);
        window.AddHandler(InputElement.KeyDownEvent, Handle, RoutingStrategies.Tunnel);
        window.AddHandler(InputElement.TextInputEvent, Handle, RoutingStrategies.Tunnel);
        window.AddHandler(DragDrop.DropEvent, Handle, RoutingStrategies.Tunnel);
    }
}
