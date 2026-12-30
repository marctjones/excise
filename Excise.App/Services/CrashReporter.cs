using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Avalonia.Threading;
using Microsoft.Extensions.Logging;

namespace Excise.App.Services;

/// <summary>
/// The app's last line of defence (#2385): an exception nothing else caught is logged and
/// written to a crash report on disk, because a packaged app has no console and the log
/// would otherwise vanish with the process. Reports stay on this machine; excise never
/// sends anything over the network.
/// </summary>
/// <remarks>
/// A recoverable exception on the UI thread is marked handled and the user is told, so the
/// open documents can still be saved. Out-of-memory, a stack guard and the other
/// <see cref="Excise.Objects.ExceptionPolicy"/> non-recoverable exceptions still end the
/// process, after the report is written. ReactiveUI's default handler rethrows a command's
/// unobserved exception on the UI thread, so it arrives here too.
/// </remarks>
internal sealed class CrashReporter
{
    internal static string UiErrorTitle => Strings.SomethingWentWrong;
    private const int ReportsKept = 20;

    private readonly ILogger _logger;
    private readonly string _reportDirectory;
    private readonly Action<string, string>? _notifyUser;

    internal CrashReporter(ILogger logger, string reportDirectory, Action<string, string>? notifyUser)
    {
        _logger = logger;
        _reportDirectory = reportDirectory;
        _notifyUser = notifyUser;
    }

    internal static string DefaultReportDirectory => Path.Combine(AppPaths.DataDir, "crash-reports");

    /// <summary>Hook the process, task and UI-thread handlers. Call once, at startup.</summary>
    internal void Install()
    {
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            if (e.ExceptionObject is Exception ex)
                Report(ex, "process");
        };
        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            // Already harmless to the process; logged so a lost failure is not silent.
            _logger.LogError(e.Exception, "Unobserved task exception");
            e.SetObserved();
        };
        Dispatcher.UIThread.UnhandledException += (_, e) => e.Handled = HandleUiException(e.Exception);
    }

    /// <summary>
    /// Report <paramref name="ex"/> and say whether the UI may carry on: true for a
    /// recoverable exception, after telling the user where the report is.
    /// </summary>
    internal bool HandleUiException(Exception ex)
    {
        var report = Report(ex, "UI thread");
        if (!Excise.Objects.ExceptionPolicy.IsRecoverable(ex))
            return false;

        var where = report is null ? Strings.TheDetailsAreInTheLog : UiText.Format(Strings.AReportWasSavedTo, report);
        _notifyUser?.Invoke(UiErrorTitle,
            UiText.Format(Strings.SaveYourWorkAndRestartExcise, ex.Message, where));
        return true;
    }

    /// <summary>Log <paramref name="ex"/> and write a report file; returns its path, or null if it could not be written.</summary>
    internal string? Report(Exception ex, string source)
    {
        _logger.LogCritical(ex, "Unhandled exception on the {Source}", source);
        try
        {
            Directory.CreateDirectory(_reportDirectory);
            var path = Path.Combine(_reportDirectory, $"crash-{DateTime.UtcNow:yyyyMMdd-HHmmss-fff}-{Environment.ProcessId}-{Guid.NewGuid().ToString("N")[..6]}.txt");
            File.WriteAllText(path, Describe(ex, source));
            Prune();
            return path;
        }
#pragma warning disable CA1031 // Crash path: a report that cannot be written must not replace the exception being reported.
        catch (Exception writeFailure)
        {
            _logger.LogError(writeFailure, "Could not write the crash report");
            return null;
        }
#pragma warning restore CA1031
    }

    private static string Describe(Exception ex, string source)
    {
        var version = typeof(CrashReporter).Assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "unknown";
        return $"""
            excise {version}
            Time (UTC): {DateTime.UtcNow:O}
            OS: {RuntimeInformation.OSDescription} ({RuntimeInformation.OSArchitecture})
            Runtime: {RuntimeInformation.FrameworkDescription}
            Source: {source}

            {ex}
            """;
    }

    private void Prune()
    {
        foreach (var old in new DirectoryInfo(_reportDirectory).GetFiles("crash-*.txt")
                     .OrderByDescending(f => f.Name, StringComparer.Ordinal)
                     .Skip(ReportsKept))
        {
            old.Delete();
        }
    }
}
