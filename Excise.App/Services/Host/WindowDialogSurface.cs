using System;
using System.Threading.Tasks;
using Avalonia.Controls;

namespace Excise.App.Services.Host;

/// <summary>Dialogs as windows of their own, over <paramref name="owner"/>.</summary>
internal sealed class WindowDialogSurface(Window owner) : IDialogSurface
{
    /// <summary>
    /// The tallest a message dialog may grow before its text starts scrolling
    /// instead. Well under any modern display, and the message is scrollable
    /// past it, so this cannot hide content.
    /// </summary>
    private const double MaxDialogHeight = 640;

    public IShownDialog CreateDialog(string title, Control content) => new WindowDialog(owner, new Window
    {
        Title = title,
        Width = 440,
        SizeToContent = SizeToContent.Height,
        MaxHeight = MaxDialogHeight,
        WindowStartupLocation = WindowStartupLocation.CenterOwner,
        // #2482: an alert, not a document window: no resize, minimise or
        // zoom, centred on its owner, sized to its content.
        CanResize = false,
        CanMinimize = false,
        CanMaximize = false,
        ShowInTaskbar = false,
        Content = content,
    });

    private sealed class WindowDialog(Window owner, Window window) : IShownDialog
    {
        public double Width
        {
            get => window.Width;
            set => window.Width = value;
        }

        public event EventHandler? Opened
        {
            add => window.Opened += value;
            remove => window.Opened -= value;
        }

        public void Close(object? result = null) => window.Close(result);

        public Task<T> ShowAsync<T>() => window.ShowOwnedDialog<T>(owner);
    }
}
