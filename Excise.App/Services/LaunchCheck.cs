using System;
using System.Globalization;
using System.IO;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Threading;
using Excise.App.ViewModels;
using Microsoft.Extensions.Logging;

namespace Excise.App.Services;

/// <summary>
/// Proves that an installed app starts: with <c>EXCISE_LAUNCH_CHECK</c> set to a file name, the app waits
/// until the PDF named on its command line shows, writes what it is to that file, and quits. The release
/// and platform workflows run it on the very files that ship. Without the variable it does nothing.
/// </summary>
internal static class LaunchCheck
{
    internal const string Variable = "EXCISE_LAUNCH_CHECK";

    private static readonly TimeSpan OpenTimeout = TimeSpan.FromSeconds(120);

    internal static void RunIfRequested(
        IClassicDesktopStyleApplicationLifetime desktop, MainWindowViewModel vm, ILogger logger)
    {
        var resultFile = Environment.GetEnvironmentVariable(Variable);
        if (string.IsNullOrWhiteSpace(resultFile))
            return;

        logger.LogInformation("Launch check requested; the app quits after it");
        desktop.Startup += (_, _) => Dispatcher.UIThread.Post(
            async () =>
            {
                var exitCode = await RunAsync(vm, resultFile, OpenTimeout, logger);
                desktop.Shutdown(exitCode);
            },
            DispatcherPriority.Background);
    }

    /// <summary>Returns the exit code: 0 when a document shows and the result is written.</summary>
    internal static async Task<int> RunAsync(
        MainWindowViewModel vm, string resultFile, TimeSpan openTimeout, ILogger logger)
    {
        var deadline = Environment.TickCount64 + (long)openTimeout.TotalMilliseconds;
        while (vm.LastDocumentOpenTiming == null && Environment.TickCount64 < deadline)
            await Task.Delay(100);

        var opened = vm.LastDocumentOpenTiming != null;
        try
        {
            await File.WriteAllTextAsync(resultFile, Describe(opened, vm.TotalPages));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.LogError(ex, "The launch check could not write {File}", resultFile);
            return 1;
        }

        return opened ? 0 : 1;
    }

    private static string Describe(bool opened, int pages) => string.Create(
        CultureInfo.InvariantCulture,
        $$"""
        {
          "runtimeMode": "{{(RuntimeFeature.IsDynamicCodeCompiled ? "jit" : "aot")}}",
          "documentOpened": {{(opened ? "true" : "false")}},
          "pages": {{pages}}
        }

        """);
}
