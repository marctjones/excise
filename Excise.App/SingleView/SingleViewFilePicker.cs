using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Platform.Storage;
using Excise.App.Services;
using Excise.App.Services.Host;
using Microsoft.Extensions.Logging;

namespace Excise.App.SingleView;

/// <summary>
/// The file picker where files may have no path (#2678). Opening copies the document in
/// (<see cref="OpenedCopies"/>). Saving says it is not available until #2679 can write a document
/// back to where it came from, rather than seem to save it.
/// </summary>
internal sealed class SingleViewFilePicker(
    IWindowHost host, ToastService toasts, ILogger<SingleViewFilePicker> logger) : IFilePicker
{
    /// <inheritdoc />
    public async Task<IReadOnlyList<string>> OpenFilesAsync(OpenFilesRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (host.StorageProvider is not { } storage)
            return [];

        var files = await storage.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = request.Title,
            FileTypeFilter = request.Filters
                .Select(f => new FilePickerFileType(f.Name) { Patterns = f.Patterns, MimeTypes = f.MimeTypes })
                .ToList(),
        });
        if (files.Count == 0)
            return [];

        try
        {
            return [files[0].TryGetLocalPath() ?? await OpenedCopies.CopyInAsync(files[0])];
        }
        catch (Exception ex) when (Excise.Core.ExceptionPolicy.IsRecoverable(ex))
        {
            logger.LogError(ex, "Could not read the chosen file");
            toasts.ShowError("The file could not be read");
            return [];
        }
    }

    /// <inheritdoc />
    public Task<string?> SaveFileAsync(SaveFileRequest request) => NotAvailable();

    /// <inheritdoc />
    public Task<string?> PickFolderAsync(string title) => NotAvailable();

    private Task<string?> NotAvailable()
    {
        toasts.ShowInfo("Saving is not available on this device yet");
        return Task.FromResult<string?>(null);
    }
}
