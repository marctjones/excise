using System;

namespace Excise.App.ViewModels;

/// <summary>
/// The open document's lifecycle as the window's features see it (#2381, design step 6). A
/// feature that keeps state about the open document subscribes to <see cref="Closing"/> and
/// clears that state itself, so the window does not need to know each feature's internals.
/// </summary>
internal sealed class DocumentLifecycle
{
    /// <summary>
    /// The open document is going away: raised before another file loads (whether that load
    /// then succeeds or fails), while the previous document is still the current one, and when
    /// the document is closed. Handlers run synchronously, in subscription order.
    /// </summary>
    public event EventHandler? Closing;

    /// <summary>
    /// A document was opened and is on screen: each feature looks at what it holds. Raised before the
    /// reader's place is restored. Handlers run synchronously, in subscription order.
    /// </summary>
    public event EventHandler? Opened;

    /// <summary>
    /// A file could not be opened, so no document is open. The features may already have looked at it,
    /// if it was only later that opening failed.
    /// </summary>
    public event EventHandler? OpenFailed;

    internal void RaiseClosing() => Closing?.Invoke(this, EventArgs.Empty);

    internal void RaiseOpened() => Opened?.Invoke(this, EventArgs.Empty);

    internal void RaiseOpenFailed() => OpenFailed?.Invoke(this, EventArgs.Empty);
}
