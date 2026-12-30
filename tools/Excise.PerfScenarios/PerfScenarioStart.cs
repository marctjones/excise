using System;
using Avalonia.Threading;
using Excise.App;
using Microsoft.Extensions.Logging;
using Excise.App.Services;

namespace Excise.PerfScenarios;

/// <summary>
/// Hooks the performance scenarios and the visual trace into a starting app. Excise.Desktop calls it only
/// when it is built with <c>-p:PerfScenarios=true</c>; the app that ships doesn't contain this project (#2877).
/// </summary>
internal static class PerfScenarioStart
{
    /// <summary>Long enough for the first window to be laid out and drawn.</summary>
    private static readonly TimeSpan StartDelay = TimeSpan.FromMilliseconds(1200);

    internal static void Hook(StartedApp app)
    {
        ArgumentNullException.ThrowIfNull(app);

        // #846/#695: changes a page of the document named on the command line in the real app, where the
        // compositor drives the redraw, and records how the page moves meanwhile.
        if (VisualTraceRunner.IsRequested)
        {
            app.Logger.LogInformation("Visual trace requested; running after document load");
            RunAfterStartup(app, () => _ = VisualTraceRunner.RunAsync(app.Desktop.MainWindow!, app.ViewModel));
        }

        // #1497: independent of the documents on the command line. A scenario opens, closes and replaces
        // its own, and the calibration baseline is a launch with no document at all.
        if (PerfScenarioOptions.IsRequested)
        {
            app.Logger.LogInformation("Performance scenario requested; running after startup");
            // The runner drives a trim in process instead of asking a human for `sudo memory_pressure`,
            // so it needs the first window's live coordinator.
            var cacheTrim = app.WindowMemory.CacheTrimOf(app.MainWindow);
            var (_, trimPolicy) = app.MainWindow.CacheTrimTarget();
            RunAfterStartup(app, () => _ = PerfScenarioHost.RunAsync(
                app.Desktop.MainWindow!, app.ViewModel, cacheTrim, trimPolicy, app.Logger, app.Workspace,
                app.WindowMemory.CacheTrimOf));
        }
    }

    private static void RunAfterStartup(StartedApp app, Action run) =>
        app.Desktop.Startup += (_, _) => DispatcherTimer.RunOnce(run, StartDelay, DispatcherPriority.Background);
}
