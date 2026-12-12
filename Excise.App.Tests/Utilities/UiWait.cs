using System;
using System.Diagnostics;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Threading;

namespace Excise.App.Tests.Utilities;

/// <summary>
/// Waits for a condition instead of sleeping a fixed time (#2152). A fixed
/// <c>Task.Delay</c> is too long on an idle machine and too short on a busy one;
/// polling the condition is both faster and steadier.
/// </summary>
/// <remarks>
/// <see cref="UntilAsync"/> returns whether the condition became true and never
/// throws on timeout. The test then makes the assertion it always made, so a
/// failure keeps its own message and a timeout is a plain false, not a second
/// kind of failure to read.
/// </remarks>
internal static class UiWait
{
    private static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(10);

    /// <summary>
    /// Polls <paramref name="condition"/> every few milliseconds, pumping
    /// layout and the dispatcher between checks when a <paramref name="window"/>
    /// is given. Returns true as soon as it holds, false on timeout.
    /// </summary>
    internal static async Task<bool> UntilAsync(
        Func<bool> condition, Window? window = null, TimeSpan? timeout = null)
    {
        var clock = Stopwatch.StartNew();
        var limit = timeout ?? DefaultTimeout;
        while (true)
        {
            if (window != null)
            {
                window.UpdateLayout();
                Dispatcher.UIThread.RunJobs();
            }

            if (condition())
                return true;
            if (clock.Elapsed > limit)
                return false;
            await Task.Delay(10);
        }
    }

    /// <summary>
    /// Waits for a shown window to be loaded and laid out, which is what the
    /// "show it, then sleep 200 ms" idiom was standing in for.
    /// </summary>
    internal static Task<bool> WindowReadyAsync(Window window, TimeSpan? timeout = null) =>
        UntilAsync(() => window.IsLoaded && window.Bounds.Width > 0 && window.Bounds.Height > 0, window, timeout);
}
