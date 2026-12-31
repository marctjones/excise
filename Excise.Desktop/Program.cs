using Avalonia;
using Excise.App.Workspace;
using ReactiveUI;

namespace Excise.App;

class Program
{
    [STAThread]
    public static void Main(string[] args)
    {
        // #1553: on Windows and Linux, "Open With" on a running excise hands
        // the documents to that process (new windows there) instead of
        // starting a second one. macOS routes documents through Launch
        // Services activation instead.
        if (Excise.App.Workspace.SingleInstanceChannel.TryForwardStartupDocuments(args))
            return;

        Excise.Xfa.XfaForms.Enable();
        InterfaceLanguages.Start(Excise.App.Services.WindowSettingsFile.Load().Language);

        // #2522: list the installed fonts while Avalonia starts, ahead of the
        // first render that names a non-embedded font.
        Excise.Rendering.SkiaRenderer.WarmInstalledFontFamiliesInBackground();

        // #2520: parse the document named on the command line while Avalonia starts.
        if (StartupDocumentResolver.ResolveAll(args, null) is [var startupPdf, ..])
            Excise.App.Services.StartupDocumentPrefetch.Start(startupPdf);

        Excise.App.Services.MacFullScreenMenuItem.Suppress();
        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    public static AppBuilder BuildAvaloniaApp()
        => AppBuilder.Configure(() => new App
            {
                AddSystemServices = DesktopServices.Add,
#if PERF_SCENARIOS
                WhenStarted = Excise.PerfScenarios.PerfScenarioStart.Hook,
#endif
            })
            .UsePlatformDetect()
            // Vendored scheduler wiring (Threading/AvaloniaDispatcherScheduler)
            // replaces ReactiveUI.Avalonia's UseReactiveUI(b => b.WithAvalonia())
            // — the only piece of that package the app used (#593). Must run
            // in AfterSetup, before any ReactiveCommand is created.
            .AfterSetup(_ =>
                RxSchedulers.MainThreadScheduler = Excise.App.Threading.AvaloniaDispatcherScheduler.Instance)
            .LogToTrace();
}
