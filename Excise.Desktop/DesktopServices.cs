using System;
using Excise.App.Services.Assistant;
using Excise.App.Services.Printing;
using Excise.App.Workspace;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Excise.App;

/// <summary>
/// The parts of Windows, macOS and Linux that Excise uses for printing, for showing a file in its
/// folder and for the assistant. They are here so that the Android program does not contain them (#2678).
/// </summary>
internal static class DesktopServices
{
    /// <summary>Added after the app's own services: the last registration wins.</summary>
    internal static void Add(IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddSingleton(provider => CreatePrinter(provider.GetRequiredService<ILoggerFactory>()));
        services.AddSingleton<IFileManager>(provider =>
            new DesktopFileManager(provider.GetRequiredService<ILogger<DesktopFileManager>>()));
        services.AddSingleton(_ => CreateSecretStore());
        services.AddSingleton<ILanguageModels>(provider => new LanguageModels(provider.GetRequiredService<ISecretStore>()));
    }

    /// <summary>Nothing is opened until the key is asked for.</summary>
    internal static ISecretStore CreateSecretStore() =>
        OperatingSystem.IsMacOS() ? new MacKeychain()
        : OperatingSystem.IsWindows() ? new WindowsCredentials()
        : OperatingSystem.IsLinux() ? new LinuxSecretService()
        : new SessionSecretStore();

    internal static IDocumentPrinter CreatePrinter(ILoggerFactory loggerFactory)
    {
        ArgumentNullException.ThrowIfNull(loggerFactory);

        // Inline OperatingSystem checks, so the platform analyzer (CA1416)
        // can see the Windows-only factory is reached only on Windows.
        // Nothing from System.Drawing.Common is touched on any other OS.
        if (OperatingSystem.IsMacOS())
            return new MacPdfKitDocumentPrinter(loggerFactory.CreateLogger<MacPdfKitDocumentPrinter>());
        if (OperatingSystem.IsWindows())
            return WindowsDocumentPrinter.CreateNative(loggerFactory.CreateLogger<WindowsDocumentPrinter>());
        if (OperatingSystem.IsLinux())
            return LinuxDocumentPrinter.CreateNative(loggerFactory.CreateLogger<LinuxDocumentPrinter>());
        return new UnsupportedDocumentPrinter();
    }
}
