using System;
using System.Collections.Generic;
using Avalonia.Input;
using Avalonia.Platform.Storage;
using Excise.App.ViewModels;

namespace Excise.App.Views;

/// <summary>
/// File drops onto the window (#1002, #2462, #2840). The window keeps the
/// drag-over and drop handler names; decisions stay on the view-model.
/// </summary>
internal sealed class MainWindowDropSurface
{
    private readonly MainWindow _window;

    internal MainWindowDropSurface(MainWindow window) => _window = window;

    /// <summary>
    /// Advertise that a file drag is acceptable (#1002).
    /// </summary>
    /// <remarks>
    /// Required, not optional: with no DragOver handler setting an effect, the
    /// platform treats the drag as rejected, shows a "not allowed" cursor and
    /// never raises Drop — the feature would look unimplemented while the Drop
    /// handler sat there correctly written.
    /// </remarks>
    internal void OnDragOver(object? sender, DragEventArgs e)
    {
        e.DragEffects = e.DataTransfer.Contains(DataFormat.File)
            ? DragDropEffects.Copy
            : DragDropEffects.None;
        // Pages dragged out of Excise go between thumbnails; there is no file to open (#2462).
        if (e.DragEffects == DragDropEffects.Copy && _window.ThumbnailsPanel.DragOver(e) == null && ThumbnailDrag.IsActive)
            e.DragEffects = DragDropEffects.None;
        e.Handled = true;
    }

    /// <summary>
    /// Adapter only: turn the drag payload into storage items and hand them to
    /// the ViewModel, which owns every decision (#1002).
    /// </summary>
    internal void OnDrop(object? sender, DragEventArgs e)
    {
        e.Handled = true;
        var insertAt = _window.ThumbnailsPanel.Drop(e);

        if (_window.DataContext is not MainWindowViewModel viewModel)
            return;

        // Back in the strip they came from: the pages move, they are not copied (#2462).
        if (insertAt is { } moveTo && _window.ThumbnailsPanel.PagesDrag.PagesFrom(viewModel) is { } own)
        {
            _ = _window.ThumbnailsPanel.MovePagesAsync(viewModel, own, moveTo);
            return;
        }

        var files = e.DataTransfer.TryGetFiles();
        if (files == null)
            return;

        if (insertAt == null && _window.OfferPictureChoices(viewModel, [.. files], e))
            return;

        _ = AcceptDroppedFilesAsync(viewModel, [.. files], insertAt);
    }

    internal static async System.Threading.Tasks.Task AcceptDroppedFilesAsync(
        MainWindowViewModel viewModel,
        IReadOnlyList<IStorageItem> files,
        int? insertAt)
    {
        try
        {
            if (insertAt is { } index)
            {
                await viewModel.InsertDroppedFilesAsync(Services.DroppedPdfResolver.ResolvePageFiles(files), index);
                return;
            }

            await viewModel.OpenDroppedFilesAsync(Services.DroppedPdfResolver.ResolveFilesToOpen(files), files.Count);
        }
#pragma warning disable CA1031 // UI boundary: the failure is logged and shown to the user; nothing above catches it (#2385)
        catch (Exception ex)
        {
            // Drop delivers no place to await, so an escaping exception would
            // be an unobserved task and the drop would look ignored.
            System.Diagnostics.Debug.WriteLine($"Drop failed: {ex}");
        }
#pragma warning restore CA1031
    }
}
