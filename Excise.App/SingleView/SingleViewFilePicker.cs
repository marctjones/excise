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
/// The file picker where files may have no path (#2678). The path it returns is then that of a copy
/// in <see cref="OpenedCopies"/>. Only Save As writes such a copy back to where it belongs (#2679), and a
/// caller that delivers its file (#2933), so any other save says it is not available, rather than seem to work.
/// </summary>
internal sealed class SingleViewFilePicker(
    IWindowHost host, OpenedCopies copies, ToastService toasts, ILogger<SingleViewFilePicker> logger) : IFilePicker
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
            return [files[0].TryGetLocalPath() ?? await copies.CopyInAsync(files[0].Path.OriginalString)];
        }
        catch (Exception ex) when (Excise.Core.ExceptionPolicy.IsRecoverable(ex))
        {
            logger.LogError(ex, "Could not read the chosen file");
            toasts.ShowError("The file could not be read");
            return [];
        }
    }

    /// <inheritdoc />
    public async Task<string?> SaveFileAsync(SaveFileRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!request.IsSaveAs && !request.IsDelivered)
            return await NotAvailable();
        if (host.StorageProvider is not { } storage)
            return null;

        var file = await storage.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = request.Title,
            SuggestedFileName = request.SuggestedFileName, // with its extension: Android would add another
            FileTypeChoices = request.Filters
                .Select(f => new FilePickerFileType(f.Name) { Patterns = f.Patterns, MimeTypes = f.MimeTypes })
                .ToList(),
        });
        if (file == null)
            return null;

        try
        {
            if (file.TryGetLocalPath() is { } path)
                return path;
            var address = file.Path.OriginalString;
            if (request.IsDelivered && copies.IsInUse(address))
            {
                toasts.ShowError("That is a document you have open", "Choose another name or folder.");
                return null;
            }
            return await copies.NewForAsync(address);
        }
        catch (Exception ex) when (Excise.Core.ExceptionPolicy.IsRecoverable(ex))
        {
            logger.LogError(ex, "Could not use the chosen place");
            toasts.ShowError("The document could not be saved there");
            return null;
        }
    }

    /// <inheritdoc />
    public Task<string?> PickFolderAsync(string title) => NotAvailable();

    /// <inheritdoc />
    public Task DeliverAsync(string path) => OpenedCopies.Owns(path) ? copies.DeliverAsync(path) : Task.CompletedTask;

    /// <inheritdoc />
    public Task AbandonAsync(string path) => OpenedCopies.Owns(path) ? copies.AbandonAsync(path) : Task.CompletedTask;

    private Task<string?> NotAvailable()
    {
        toasts.ShowInfo("This is not available on this device yet");
        return Task.FromResult<string?>(null);
    }
}
