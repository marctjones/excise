using Microsoft.Extensions.Logging;

namespace Excise.App.ViewModels;

/// <summary>
/// Opens a file the system handed over: one named on the command line, or one double-clicked in the
/// file manager while the app runs (#979).
/// </summary>
internal static class ActivatedFile
{
    internal static async Task OpenAsync(MainWindowViewModel vm, string path, ILogger logger)
    {
        try
        {
            logger.LogInformation("Loading PDF from startup/open event: {Path}", path);

            // #1463: in a workspace the file may open elsewhere, an already
            // open file is brought forward, and the unsaved-changes question is
            // asked only when this session's document would be replaced.
            if (vm.Session.SessionHost is { } host)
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
            if (!await vm.ConfirmDiscardUnsavedChangesAsync(Strings.OpenADifferentDocument))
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
}
