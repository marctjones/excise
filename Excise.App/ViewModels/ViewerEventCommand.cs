using System;
using System.Reactive;
using System.Threading.Tasks;
using Excise.App.Services;
using Excise.Objects;
using ReactiveUI;

namespace Excise.App.ViewModels;

/// <summary>
/// Builds the commands that <c>PdfViewerControl</c> runs for its events, which
/// MainWindow binds in XAML instead of forwarding the events (#2431).
/// </summary>
internal static class ViewerEventCommand
{
    /// <summary>
    /// A command for an event handled at once. An exception reaches ReactiveUI's
    /// default handler and from there the window's unhandled-exception path,
    /// the same place an exception from the old event handler went.
    /// </summary>
    internal static ReactiveCommand<TArgs, Unit> Create<TArgs>(Action<TArgs> handler) =>
        ReactiveCommand.Create(handler);

    /// <summary>
    /// A command for an event whose work is asynchronous. It starts the work and
    /// returns, so an event that arrives while earlier work is still running is
    /// handled too, as it was when these were <c>async void</c> handlers; a
    /// ReactiveCommand built from a task would refuse it. A recoverable failure
    /// is shown as a toast naming <paramref name="what"/> (#2151).
    /// </summary>
    internal static ReactiveCommand<TArgs, Unit> CreateFromTask<TArgs>(
        ToastService toasts, string what, Func<TArgs, Task> handler) =>
        ReactiveCommand.Create<TArgs>(args => _ = RunAsync(toasts, what, handler, args));

    internal static async Task RunAsync<TArgs>(
        ToastService toasts, string what, Func<TArgs, Task> handler, TArgs args)
    {
        try
        {
            await handler(args);
        }
        catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex))
        {
            toasts.ShowError(UiText.Format(Strings.Failed2, what), ex.Message);
        }
    }
}
