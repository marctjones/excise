using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Excise.App.Services;
using Excise.App.Composition;
using Excise.App.ViewModels;
using Excise.App.Views;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace Excise.App;

internal partial class App : Application
{

    /// <summary>Adds what the app needs from the system it runs on. Set by the program that starts it.</summary>
    internal Action<IServiceCollection>? AddSystemServices { get; init; }
    private MetricsJsonlSink? _metricsSink;

    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
        Controls.ToolTipDismissal.Install(); // #2555

        // #834: set the macOS application menu here, during Initialize — BEFORE
        // Avalonia constructs its MenuTarget.Application exporter, whose one-shot
        // DoLayoutReset installs the default "About Avalonia" if no app menu is
        // present yet and never re-reads. Setting it in OnFrameworkInitialization-
        // Completed (even before the first window) is already too late. The items
        // dispatch to the current main window's view-model at click time, so no
        // view-model is needed this early.
        if (OperatingSystem.IsMacOS())
            NativeMenu.SetMenu(this, Views.MacApplicationMenu.Build(() => CurrentMainViewModel));
    }

    private Workspace.DocumentWorkspace? _workspace;
    private SingleView.SingleViewSession? _singleView;

    /// <summary>The first document's view model. Null until there is somewhere to open a file.</summary>
    private MainWindowViewModel? _firstViewModel;
    private readonly List<string> _pendingActivationPaths = [];

    /// <summary>Set before the app starts, on a system whose documents have no paths (#2679).</summary>
    internal static SingleView.IContentDocuments? ContentDocuments { get; set; }

    /// <summary>Set before the app starts, on a system that prints in a way of its own (#2682).</summary>
    internal static Func<ILoggerFactory, Services.Printing.IDocumentPrinter>? CreatePrinter { get; set; }

    // #1551: the app menu acts on the document in the ACTIVE window, not on
    // whichever window the lifetime calls "main".
    private MainWindowViewModel? CurrentMainViewModel =>
        _workspace?.ActiveSession?.ViewModel
        ?? (ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.MainWindow?.DataContext
            as MainWindowViewModel;

    public override void OnFrameworkInitializationCompleted()
    {
        // ReactiveUI is wired into Avalonia's dispatcher in Program.cs via
        // AppBuilder.UseReactiveUI(b => b.WithAvalonia()) — that's the
        // RxUI-23 + ReactiveUI.Avalonia-12 replacement for the old
        // RxApp.MainThreadScheduler = AvaloniaScheduler.Instance assignment.

        var provider = BuildServiceProvider();
        var logger = provider.GetRequiredService<ILogger<App>>();
        logger.LogInformation("Dependency injection container configured and validated");
        logger.LogInformation("=================================================");
        logger.LogInformation("PDF Editor Application Starting");
        logger.LogInformation("=================================================");
        logger.LogInformation("Framework initialization completed");
        logger.LogInformation("ReactiveUI configured to use Avalonia scheduler");

        // #2385: an exception nothing caught is logged and written to a local crash report.
        new CrashReporter(logger, CrashReporter.DefaultReportDirectory, NotifyActiveWindow).Install();

        // #1491: EXCISE_TRACE_VIEWER=<path> writes live metrics as JSONL. Started
        // before the main window so the first document open is captured.
        _metricsSink = MetricsJsonlSink.TryStartFromEnvironment(logger);

        // Register this before building the main window. macOS Launch Services
        // may deliver document-open activation while the Avalonia lifetime is
        // still starting, and queueing here avoids dropping that early event.
        if (ResolveActivatableLifetime(this) is { } activatable)
            SubscribeFileActivation(activatable, paths => OpenOrQueueActivatedPaths(paths, logger));
        else if (OperatingSystem.IsMacOS())
            logger.LogWarning("No activatable lifetime: files opened from Finder will not reach excise");

        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
            StartWithWindows(desktop, provider, logger);
        else if (HasOneView)
            StartWithOneView(provider, logger);

        base.OnFrameworkInitializationCompleted();
    }

    private ServiceProvider BuildServiceProvider()
    {
        var services = new ServiceCollection();
        ConfigureServices(services);
        AddSystemServices?.Invoke(services);
        if (HasOneView)
            services.UseSingleView(ContentDocuments, CreatePrinter);
        return services.BuildServiceProvider(new ServiceProviderOptions
        {
            ValidateOnBuild = true,
            ValidateScopes = true,
        });
    }

    private void OpenOrQueueActivatedPaths(IReadOnlyList<string> paths, ILogger logger)
    {
        if (_firstViewModel != null)
        {
            // Where there is one screen, the first document may have been closed since (#2694).
            OpenPathsOnUiThread(_singleView?.ViewModel ?? _firstViewModel, paths, logger);
            return;
        }

        logger.LogInformation("Queued {Count} activated PDF(s) until the main window is ready", paths.Count);
        _pendingActivationPaths.AddRange(paths);
    }

    /// <summary>
    /// Start on Windows, Linux or macOS. The order matters: handlers of
    /// <c>Startup</c> and <c>Exit</c> run in the order they are added here.
    /// </summary>
    private void StartWithWindows(
        IClassicDesktopStyleApplicationLifetime desktop, ServiceProvider provider, ILogger logger)
    {
        logger.LogInformation("Creating main window");

        if (_metricsSink != null)
            desktop.Exit += (_, _) => _metricsSink.Dispose();

        // #1551: every document window, the first included, comes from the
        // workspace: one DI scope and one view model per document.
        var workspace = _workspace = provider.GetRequiredService<Workspace.DocumentWorkspace>();
        var windowMemory = new Workspace.WindowMemory(
            workspace, provider.GetRequiredService<ReleasedMemoryReclaimer>(), logger);
        desktop.Exit += (_, _) => windowMemory.StopTrimming();
        ReviewUnsavedDocumentsBeforeQuit(desktop, workspace);

        // #2517: macOS frames reach the screen one refresh sooner.
        Services.MacMetalPresent.Install();

        var session = workspace.CreateSession();
        var vm = _firstViewModel = session.ViewModel;
        var mainWindow = workspace.ShowInNewWindow(session);
        desktop.MainWindow = mainWindow;

        if (OperatingSystem.IsMacOS())
            SetDockMenu(vm, logger);
        ReceiveFilesFromSecondLaunch(desktop, vm, logger);
        logger.LogInformation("Main window created successfully");

        var processArgs = Environment.GetCommandLineArgs().Skip(1).ToArray();
        ConfigureResponsivenessReport(desktop.Args, processArgs, logger);
        OpenStartupDocuments(desktop, vm, processArgs, logger);
        RunRequestedPerfScenario(desktop, vm, mainWindow, workspace, windowMemory, logger);
        OpenQueuedActivations(desktop, vm, logger);
    }

    /// <summary>
    /// #1463: Cmd+Q and every other platform quit review ALL open documents
    /// first. An approved quit (File > Exit, or this handler's own retry)
    /// passes straight through.
    /// </summary>
    private static void ReviewUnsavedDocumentsBeforeQuit(
        IClassicDesktopStyleApplicationLifetime desktop, Workspace.DocumentWorkspace workspace) =>
        desktop.ShutdownRequested += (_, e) =>
        {
            if (workspace.QuitApproved)
                return;
            workspace.FinishTyping();
            if (!workspace.HasUnsavedChanges)
                return;
            e.Cancel = true;
            _ = workspace.RequestQuitAsync();
        };

    /// <summary>
    /// #2476: the Dock icon's menu lists the recent documents. Choosing one opens it as a
    /// Finder open does: routed by the open-mode preference, its window to the front.
    /// </summary>
    [System.Runtime.Versioning.SupportedOSPlatform("macos")]
    private void SetDockMenu(MainWindowViewModel vm, ILogger logger) =>
        NativeDock.SetMenu(this, Views.MacDockMenu.Create(vm.RecentFiles, path =>
        {
            if (CurrentMainViewModel is { } current)
                OpenForwardedPaths(current, [path], activationToken: null, logger);
        }));

    /// <summary>#1553: documents a second launch hands over (Windows, Linux).</summary>
    private void ReceiveFilesFromSecondLaunch(
        IClassicDesktopStyleApplicationLifetime desktop, MainWindowViewModel vm, ILogger logger)
    {
        if (!Workspace.SingleInstanceChannel.IsEnabled)
            return;

#pragma warning disable CA2000 // #2363: disposed on desktop.Exit below
        var channel = Workspace.SingleInstanceChannel.Server.TryStart(
#pragma warning restore CA2000
            Workspace.SingleInstanceChannel.DefaultPipeName(),
            (paths, activationToken) => Dispatcher.UIThread.Post(
                () => OpenForwardedPaths(vm, paths, activationToken, logger)),
            logger);
        if (channel != null)
            desktop.Exit += (_, _) => channel.Dispose();
    }

    private static void ConfigureResponsivenessReport(string[]? args, string[] processArgs, ILogger logger)
    {
        var reportPath = StartupDocumentResolver.ResolveResponsivenessReportPath(args, processArgs)
            ?? ResponsivenessReportWriter.ConsumeOneShotReportRequest(logger);
        if (string.IsNullOrWhiteSpace(reportPath))
            return;

        Environment.SetEnvironmentVariable(ResponsivenessReportWriter.ReportPathEnvironmentVariable, reportPath);
        logger.LogInformation("Configured responsiveness report from startup args: {Path}", reportPath);
    }

    /// <summary>
    /// Open the PDFs that were passed on the command line (Windows/Linux "Open
    /// With", `excise file.pdf`, demos). Avalonia's Window.Opened event is not a
    /// reliable handoff point for every backend, so the load is posted to the
    /// dispatcher after the VM/window exist. On macOS a double-clicked file does
    /// NOT arrive as a command-line arg — it comes through file activation.
    /// #1463: every PDF opens; the first in the initial window, the rest by the
    /// open-mode preference.
    /// </summary>
    private void OpenStartupDocuments(
        IClassicDesktopStyleApplicationLifetime desktop, MainWindowViewModel vm, string[] processArgs, ILogger logger)
    {
        var paths = StartupDocumentResolver.ResolveAll(desktop.Args, processArgs);
        if (paths.Count == 0)
            return;

        logger.LogInformation("Opening {Count} startup PDF(s), first: {Path}", paths.Count, paths[0]);
        desktop.Startup += (_, _) => PostStartupOpen(vm, paths, logger);

        // #846/#695: live visual-stability trace. Gated behind
        // EXCISE_VISUAL_TRACE_OUT — a no-op in normal use. Runs a
        // page-mutation in the REAL app (compositor drives the continuous
        // re-render the headless host cannot) and records the ink-centroid
        // trajectory so the shell harness can detect the post-mutation bounce.
        if (!Automation.VisualTraceRunner.IsRequested)
            return;
        logger.LogInformation("Visual trace requested; running after document load");
        desktop.Startup += (_, _) =>
        {
#pragma warning disable CA2025 // #2363: automation harness only; it runs for the app's lifetime
            DispatcherTimer.RunOnce(
                () => _ = Automation.VisualTraceRunner.RunAsync(desktop.MainWindow!, vm),
                TimeSpan.FromMilliseconds(1200),
                DispatcherPriority.Background);
#pragma warning restore CA2025
        };
    }

    /// <summary>
    /// #1497: the in-app performance-scenario runner. Deliberately independent of
    /// the startup documents, unlike VisualTraceRunner: a scenario opens (and
    /// closes, and replaces) its own documents, and the calibration baseline is a
    /// launch with NO document at all — so gating it on a startup argument would
    /// make the null scenario and every open-from-scratch measurement impossible.
    /// A no-op unless EXCISE_PERF_SCENARIO names a scenario file.
    /// </summary>
    private static void RunRequestedPerfScenario(
        IClassicDesktopStyleApplicationLifetime desktop,
        MainWindowViewModel vm,
        MainWindow mainWindow,
        Workspace.DocumentWorkspace workspace,
        Workspace.WindowMemory windowMemory,
        ILogger logger)
    {
        if (!Automation.PerfScenarioOptions.IsRequested)
            return;

        logger.LogInformation("Performance scenario requested; running after startup");
        // The runner drives a trim in process instead of asking a human for
        // `sudo memory_pressure`, so it needs the first window's live coordinator.
        var cacheTrim = windowMemory.CacheTrimOf(mainWindow);
        var (_, trimPolicy) = mainWindow.CacheTrimTarget();
        desktop.Startup += (_, _) =>
        {
#pragma warning disable CA2025 // #2363: automation harness only; it runs for the app's lifetime
            DispatcherTimer.RunOnce(
                () => _ = Automation.PerfScenarioHost.RunAsync(
                    desktop.MainWindow!, vm, cacheTrim, trimPolicy, logger, workspace, windowMemory.CacheTrimOf),
                TimeSpan.FromMilliseconds(1200),
                DispatcherPriority.Background);
#pragma warning restore CA2025
        };
    }

    /// <summary>Open the files the system handed over before the first window existed.</summary>
    private void OpenQueuedActivations(
        IClassicDesktopStyleApplicationLifetime desktop, MainWindowViewModel vm, ILogger logger)
    {
        if (_pendingActivationPaths.Count == 0)
            return;

        var paths = _pendingActivationPaths.ToArray();
        _pendingActivationPaths.Clear();
        logger.LogInformation("Opening {Count} queued activated PDF(s)", paths.Length);
        desktop.Startup += (_, _) => PostStartupOpen(vm, paths, logger);
    }

    /// <summary>Start where the system gives the app one screen to fill (Android).</summary>
    private void StartWithOneView(ServiceProvider provider, ILogger logger)
    {
        var session = _singleView = new SingleView.SingleViewSession(provider, logger);
        _firstViewModel = session.ViewModel;
        if (ResolveActivatableLifetime(this) is { } background)
        {
            background.Deactivated += (_, e) =>
            {
                if (e.Kind == ActivationKind.Background)
                    session.SavePlaces();
            };
            background.Activated += (_, e) =>
            {
                // Not Uri.ToString(), which undoes the escaping the address depends on.
                if (e is FileActivatedEventArgs { Files: [{ Path: { Scheme: "content" } address }, ..] })
                    session.Open(address.OriginalString);
            };
        }

        // Android makes a new activity, and asks for a new view, while the app keeps running.
        if (ApplicationLifetime is IActivityApplicationLifetime activities)
            activities.MainViewFactory = session.CreateView;
        else if (ApplicationLifetime is ISingleViewApplicationLifetime single)
            single.MainView = session.CreateView();
    }

    /// <summary>The system gives the app one screen to fill and no windows (#2678).</summary>
    private bool HasOneView => ApplicationLifetime is IActivityApplicationLifetime or ISingleViewApplicationLifetime;

    /// <summary>
    /// The session an OS-delivered open should start from: the active one, or
    /// <paramref name="fallback"/> before the workspace exists.
    /// </summary>
    private MainWindowViewModel ActiveViewModel(MainWindowViewModel fallback) =>
        _workspace?.ActiveSession?.ViewModel ?? fallback;

    /// <summary>
    /// Open the PDFs a launch was given once the first window has been laid out and
    /// drawn. Background priority runs after the dispatcher's layout and render work,
    /// so the window shows first and the open starts on the next idle turn. A fixed
    /// 250 ms timer used to sit here; it was a quarter of a second added to every
    /// launch-with-a-file before parsing began.
    /// </summary>
    private void PostStartupOpen(MainWindowViewModel vm, IReadOnlyList<string> paths, ILogger logger) =>
        Dispatcher.UIThread.Post(() => OpenPathsOnUiThread(vm, paths, logger), DispatcherPriority.Background);

    /// <summary>
    /// Open PDFs on the UI thread, logging (not throwing) on failure. Shared by
    /// the command-line and OS file-activation open paths. The list goes to the
    /// workspace as ONE request, so the files are routed in order rather than
    /// racing each other for the same empty window.
    /// </summary>
    private void OpenPathsOnUiThread(MainWindowViewModel fallback, IReadOnlyList<string> paths, ILogger logger)
    {
        if (paths.Count == 0)
            return;

        void Open() => _ = OpenPathsAsync(ActiveViewModel(fallback), paths, logger);

        if (Dispatcher.UIThread.CheckAccess())
        {
            Open();
            return;
        }

        Dispatcher.UIThread.Post(Open);
    }

    /// <summary>
    /// Open what a second launch handed over (#1553), then bring the window
    /// that shows it to the front (#2401). The workspace activates a window it
    /// creates or one that already shows the file, but not an empty window it
    /// loads into, so activate once more here; on X11 also pass the
    /// forwarder's startup ID, without which GNOME keeps the window behind.
    /// </summary>
    private void OpenForwardedPaths(
        MainWindowViewModel fallback, IReadOnlyList<string> paths, string? activationToken, ILogger logger) =>
        _ = OpenForwardedPathsAsync(ActiveViewModel(fallback), paths, activationToken, logger);

    private async Task OpenForwardedPathsAsync(
        MainWindowViewModel vm, IReadOnlyList<string> paths, string? activationToken, ILogger logger)
    {
        await OpenPathsAsync(vm, paths, logger);

        if (_workspace?.ActiveSession is not { Window: { } window } session)
            return;
        _workspace.Activate(session);
        if (activationToken != null && !Workspace.ForegroundHandoff.TryApplyStartupId(window, activationToken))
            logger.LogDebug("No X11 window to hand the startup ID to; activated without it");
    }

    private static async Task OpenPathsAsync(MainWindowViewModel vm, IReadOnlyList<string> paths, ILogger logger)
    {
        if (vm.SessionHost is not { } host)
        {
            await OpenPathAsync(vm, paths[0], logger);
            return;
        }

        try
        {
            logger.LogInformation("Opening {Count} PDF(s) from a startup/open event", paths.Count);
            await host.OpenDocumentsAsync(paths, replaceConfirmed: false);
        }
#pragma warning disable CA1031 // UI boundary: the failure is logged and shown to the user; nothing above catches it (#2385)
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to open {Count} PDF(s) from a startup/open event", paths.Count);
        }
#pragma warning restore CA1031
    }

    // internal (not private): #979 — this is the "resolved path actually gets
    // loaded" half of both the command-line/file-association launch path and
    // the macOS file-activation path. Exercised directly by
    // StartupActivationWorkflowTests so that half of "open via command-line
    // launch" has a real xunit method behind it rather than only a shell
    // script and a source-text doc-claim check.
    internal static async Task OpenPathAsync(MainWindowViewModel vm, string path, ILogger logger)
    {
        try
        {
            logger.LogInformation("Loading PDF from startup/open event: {Path}", path);

            // #1463: in a workspace the file may open elsewhere, an already
            // open file is brought forward, and the unsaved-changes question is
            // asked only when this session's document would be replaced.
            if (vm.SessionHost is { } host)
            {
                await host.OpenDocumentsAsync([path], replaceConfirmed: false);
                return;
            }

            // #1233: at STARTUP nothing is open and this is a no-op, but the
            // same method serves macOS Launch Services file activation, which
            // fires whenever the user double-clicks a PDF in Finder while
            // excise is already running with a dirty document. Without this
            // guard that is a silent-data-loss path -- and on macOS it is a
            // very ordinary way to open a file.
            if (!await vm.ConfirmDiscardUnsavedChangesAsync("open a different document"))
            {
                logger.LogInformation("Open of {Path} cancelled at the unsaved-changes prompt", path);
                return;
            }

            await vm.LoadDocumentAsync(path);
            logger.LogInformation("Loaded PDF from startup/open event: {Path}", path);
        }
#pragma warning disable CA1031 // UI boundary: the failure is logged and shown to the user; nothing above catches it (#2385)
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to open {Path}", path);
        }
#pragma warning restore CA1031
    }

    /// <summary>
    /// #1585: the platform lifetime that raises macOS open-documents events.
    /// Avalonia 12's desktop lifetime does not implement
    /// <see cref="IActivatableLifetime"/>; it is an application feature
    /// (Avalonia.Native raises <see cref="FileActivatedEventArgs"/> on it).
    /// Checking <c>ApplicationLifetime</c> alone found nothing, so every file
    /// Finder handed over was dropped without a trace.
    /// </summary>
    internal static IActivatableLifetime? ResolveActivatableLifetime(Application application) =>
        application.TryGetFeature(typeof(IActivatableLifetime)) as IActivatableLifetime
        ?? application.ApplicationLifetime as IActivatableLifetime;

    /// <summary>
    /// Route every PDF in a file activation to <paramref name="open"/>.
    /// #1463: every PDF Finder hands over, each in its own session.
    /// </summary>
    internal static void SubscribeFileActivation(
        IActivatableLifetime lifetime, Action<IReadOnlyList<string>> open)
    {
        lifetime.Activated += (_, e) =>
        {
            if (e is not FileActivatedEventArgs fileArgs)
                return;

            var paths = ResolveActivatedPdfPaths(fileArgs.Files);
            if (paths.Count > 0)
                open(paths);
        };
    }

    // internal (not private): see OpenPathAsync's note — this is the
    // file-selection half of the macOS file-association activation path
    // (IActivatableLifetime.Activated -> FileActivatedEventArgs.Files).
    internal static string? ResolveActivatedPdfPath(IReadOnlyList<IStorageItem> files)
    {
        // #1002: the rule now lives in DroppedPdfResolver so drag-and-drop and
        // file activation cannot drift apart. Behaviour is unchanged.
        return Excise.App.Services.DroppedPdfResolver.ResolveFirstPdf(files);
    }

    // #1463: every PDF in the activation, same per-item rule.
    internal static IReadOnlyList<string> ResolveActivatedPdfPaths(IReadOnlyList<IStorageItem> files) =>
        Excise.App.Services.DroppedPdfResolver.ResolveFilesToOpen(files);

    /// <summary>Show an error on the active document window, or the main one (#2385).</summary>
    private void NotifyActiveWindow(string title, string message)
    {
        if (ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime desktop)
        {
            _singleView?.ViewModel.ToastService.ShowError(title, message);
            return;
        }
        var window = desktop.Windows.FirstOrDefault(w => w.IsActive) ?? desktop.MainWindow;
        if (window?.DataContext is MainWindowViewModel vm)
            vm.ToastService.ShowError(title, message);
    }

    private static void ConfigureServices(IServiceCollection services)
    {
        // Configure logging
        services.AddLogging(builder =>
        {
            builder.AddConsole();
            builder.AddDebug();
            // EXCISE_LOG_LEVEL=Debug|Trace|Information… overrides the minimum
            // level — used for live execution-path tracing of GUI sessions.
            builder.SetMinimumLevel(
                Enum.TryParse<LogLevel>(
                    Environment.GetEnvironmentVariable("EXCISE_LOG_LEVEL"), true, out var lvl)
                    ? lvl : LogLevel.Information);

            // Configure console formatter for better readability
            builder.AddSimpleConsole(options =>
            {
                options.IncludeScopes = true;
                options.SingleLine = false;
                options.TimestampFormat = "HH:mm:ss.fff ";
            });
        });

        services.AddExciseApplicationServices();
    }
}

internal class BooleanToBrushConverter : global::Avalonia.Data.Converters.IValueConverter
{
    public object? Convert(object? value, Type targetType, object? parameter, System.Globalization.CultureInfo culture)
    {
        if (value is not bool boolValue)
            return Brushes.Transparent;

        var paramString = parameter?.ToString() ?? string.Empty;

        if (string.IsNullOrWhiteSpace(paramString))
            return boolValue ? Brushes.Green : Brushes.Transparent;

        var parts = paramString.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var trueBrush = parts.Length > 0 ? parts[0] : "Green";
        var falseBrush = parts.Length > 1 ? parts[1] : "Transparent";

        return boolValue ? Brush.Parse(trueBrush) : Brush.Parse(falseBrush);
    }

    public object? ConvertBack(object? value, Type targetType, object? parameter, System.Globalization.CultureInfo culture)
    {
        return AvaloniaProperty.UnsetValue;
    }
}
