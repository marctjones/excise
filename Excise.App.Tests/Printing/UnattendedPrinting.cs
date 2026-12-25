using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Excise.App.Services.Printing;

namespace Excise.App.Tests.Printing;

/// <summary>The ways Excise prints. Each hands its pages to the operating system differently.</summary>
public enum PrintRoute
{
    /// <summary>Linux, <c>lp</c>.</summary>
    Cups,

    /// <summary>macOS, the print operation behind the print sheet.</summary>
    Mac,

    /// <summary>Windows, the document behind the dialog with a preview.</summary>
    Windows,

    /// <summary>Windows, the pages behind the older dialog.</summary>
    WindowsGdi,
}

/// <summary>What a person would choose in the print dialog.</summary>
internal sealed record PrintChoice(PrintPaper Paper)
{
    internal PrintPageRange? Pages { get; init; }

    internal int Copies { get; init; } = 1;

    internal PrintScalingMode Scaling { get; init; } = PrintScalingMode.ActualSize;
}

/// <summary>A printer to test with, and Excise's own printing with the dialog already answered.</summary>
internal interface IUnattendedPrinting : IAsyncDisposable
{
    IDocumentPrinter Answering(PrintChoice choice);

    /// <summary>The edge of the paper this printer leaves blank, in inches.</summary>
    double Margin => PrintPaper.UsualMargin;

    /// <summary>
    /// The file of the last print as Excise handed it to the system, where the system rewrites it so that its text
    /// cannot be read any more. Null where the printer gets the file itself, or pictures.
    /// </summary>
    byte[]? HandedOver => null;

    /// <summary>What the printer got from the last print.</summary>
    Task<ReceivedJob> ReceiveAsync();
}

/// <summary>The printer of these tests, one for all of them.</summary>
public sealed class UnattendedPrinting : IAsyncLifetime
{
    /// <summary>
    /// Set to 1 to run the tests, which add a printer to this computer for as long as they take.
    /// </summary>
    internal const string Variable = "EXCISE_PRINT_TESTS";

    internal static readonly TimeSpan JobTimeout = TimeSpan.FromSeconds(60);

    private readonly Dictionary<PrintRoute, IUnattendedPrinting> _routes = [];
    private VirtualPrinter? _printer;

    internal static PrintRoute[] RoutesHere { get; } =
        OperatingSystem.IsWindows() ? [PrintRoute.Windows, PrintRoute.WindowsGdi]
        : OperatingSystem.IsMacOS() ? [PrintRoute.Mac]
        : [PrintRoute.Cups];

    public ValueTask InitializeAsync() => ValueTask.CompletedTask;

    internal async Task<IUnattendedPrinting> StartAsync(PrintRoute route)
    {
        Assert.SkipUnless(
            Environment.GetEnvironmentVariable(Variable) == "1",
            $"printing tests run only when asked for: scripts/run-print-tests.sh, or {Variable}=1");
        if (!_routes.TryGetValue(route, out var printing))
        {
            if (!OperatingSystem.IsWindows())
                _printer ??= await VirtualPrinter.StartAsync();
            _routes[route] = printing = route switch
            {
                PrintRoute.Cups => new CupsUnattendedPrinting(_printer!),
                PrintRoute.Mac => new MacUnattendedPrinting(_printer!),
                _ when OperatingSystem.IsWindows() => new WindowsUnattendedPrinting(route),
                _ => throw new PlatformNotSupportedException(),
            };
        }
        _printer?.Forget();
        return printing;
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var printing in _routes.Values)
            await printing.DisposeAsync();
        if (_printer != null)
            await _printer.DisposeAsync();
    }
}
