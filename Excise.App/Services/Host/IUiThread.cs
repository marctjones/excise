using System;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Threading;

namespace Excise.App.Services.Host;

/// <summary>
/// The UI thread, as view-models reach it (#2150): they marshal results back from background
/// work through this instead of naming Avalonia's dispatcher. Each member is the one
/// <see cref="Dispatcher"/> call it replaces, priority included.
/// </summary>
internal interface IUiThread
{
    /// <summary><c>Dispatcher.UIThread.Post(action)</c>.</summary>
    void Post(Action action);

    /// <summary><c>Dispatcher.UIThread.Post(action, DispatcherPriority.Background)</c>.</summary>
    void PostBackground(Action action);

    /// <summary><c>Dispatcher.UIThread.InvokeAsync(action)</c>.</summary>
    Task InvokeAsync(Action action);

    /// <summary><c>Dispatcher.UIThread.InvokeAsync(callback)</c>.</summary>
    Task InvokeAsync(Func<Task> callback);

    /// <summary>
    /// <c>Dispatcher.UIThread.InvokeAsync(action, DispatcherPriority.Background, cancellationToken)</c>.
    /// </summary>
    Task InvokeBackgroundAsync(Action action, CancellationToken cancellationToken);
}

/// <summary>The production <see cref="IUiThread"/>: Avalonia's UI-thread dispatcher.</summary>
internal sealed class AvaloniaUiThread : IUiThread
{
    /// <summary>The one instance; the dispatcher it wraps is process-wide.</summary>
    internal static readonly AvaloniaUiThread Instance = new();

    private AvaloniaUiThread()
    {
    }

    /// <inheritdoc />
    public void Post(Action action) => Dispatcher.UIThread.Post(action);

    /// <inheritdoc />
    public void PostBackground(Action action) => Dispatcher.UIThread.Post(action, DispatcherPriority.Background);

    /// <inheritdoc />
    public Task InvokeAsync(Action action) => Dispatcher.UIThread.InvokeAsync(action).GetTask();

    /// <inheritdoc />
    public Task InvokeAsync(Func<Task> callback) => Dispatcher.UIThread.InvokeAsync(callback);

    /// <inheritdoc />
    public Task InvokeBackgroundAsync(Action action, CancellationToken cancellationToken) =>
        Dispatcher.UIThread.InvokeAsync(action, DispatcherPriority.Background, cancellationToken).GetTask();
}
