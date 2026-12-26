using System;
using Avalonia.Threading;

namespace Excise.App.Views;

/// <summary>
/// Document ▸ Attachments (#1563, #2840): the pane is already shown; move keyboard
/// focus into it once layout has made it visible.
/// </summary>
internal sealed class MainWindowAttachmentsFocus
{
    private readonly MainWindow _window;

    internal MainWindowAttachmentsFocus(MainWindow window) => _window = window;

    internal void OnAttachmentsPaneFocusRequested(object? sender, EventArgs e) =>
        Dispatcher.UIThread.Post(_window.FocusAttachmentsList, DispatcherPriority.Background);
}
