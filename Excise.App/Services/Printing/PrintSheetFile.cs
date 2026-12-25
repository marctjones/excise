using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace Excise.App.Services.Printing;

/// <summary>
/// The laid-out sheets as a file beside the print copy, readable by this user only and deleted when
/// disposed. After a crash, <see cref="DocumentPrintWorkflowService"/> sweeps it up with the copy.
/// </summary>
internal sealed class PrintSheetFile : IDisposable
{
    private PrintSheetFile(string path) => Path = path;

    internal string Path { get; }

    /// <param name="copyPath">The print copy the sheets are made from.</param>
    /// <param name="drawnPages">Its bytes.</param>
    internal static async Task<PrintSheetFile> WriteAsync(
        string copyPath, byte[] drawnPages, IReadOnlyList<int> pages, PrintableArea paper, PrintScalingMode scaling,
        CancellationToken cancellationToken, double zoom = 1)
    {
        var file = new PrintSheetFile(System.IO.Path.ChangeExtension(copyPath, ".sheets.pdf"));
        try
        {
            await Task.Run(
                () =>
                {
                    var options = new FileStreamOptions { Mode = FileMode.Create, Access = FileAccess.Write, Share = FileShare.None };
                    if (!OperatingSystem.IsWindows())
                        options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
                    using var stream = new FileStream(file.Path, options);
                    PrintSheetPdf.Write(drawnPages, pages, paper, scaling, zoom, stream, cancellationToken);
                },
                cancellationToken);
            return file;
        }
        catch
        {
            file.Dispose();
            throw;
        }
    }

    public void Dispose()
    {
        try
        {
            File.Delete(Path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The next print sweeps it up.
        }
    }
}
