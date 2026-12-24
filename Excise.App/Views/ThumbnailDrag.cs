using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Excise.App.ViewModels;

namespace Excise.App.Views;

/// <summary>
/// Pages dragged out of a window's thumbnails (#2462): a system drag that carries them as one PDF
/// file, for a folder, another app or another Excise window. The view model writes the file; this
/// runs the drag.
/// </summary>
internal sealed class ThumbnailDrag(Visual thumbnails)
{
    // One drag at a time: there is one pointer, and the system carries it.
    private static ThumbnailDrag? s_active;

    private MainWindowViewModel? _source;
    private IReadOnlyList<int> _pages = [];

    /// <summary>Runs the system drag; a test replaces it, because a headless window has none.</summary>
    internal Func<PointerPressedEventArgs, IDataTransfer, DragDropEffects, Task<DragDropEffects>> RunAsync { get; set; }
        = DragDrop.DoDragDropAsync;

    /// <summary>True while pages are dragged from any window of this app.</summary>
    internal static bool IsActive => s_active != null;

    /// <summary>The pages being dragged when they come from this document, else null.</summary>
    internal IReadOnlyList<int>? PagesFrom(MainWindowViewModel document) =>
        s_active == this && ReferenceEquals(_source, document) ? _pages : null;

    internal async Task StartAsync(MainWindowViewModel source, PointerPressedEventArgs press, IReadOnlyList<int> pages)
    {
        if (IsActive)
            return;
#pragma warning disable CA2000 // kept until the app exits when something took it (DraggedPages), disposed below otherwise
        if (source.PageOrganization.CreateDraggedPages(pages) is not { } dragged)
            return;
#pragma warning restore CA2000

        s_active = this;
        _source = source;
        _pages = pages;
        var effect = DragDropEffects.None;
        try
        {
            if (TopLevel.GetTopLevel(thumbnails) is not { } window
                || await window.StorageProvider.TryGetFileFromPathAsync(new Uri(dragged.Path)) is not { } file)
                return;
#pragma warning disable CA2000 // the platform disposes it when the drag ends, and the caller must not
            var transfer = new DataTransfer();
#pragma warning restore CA2000
            transfer.Add(DataTransferItem.CreateFile(file));
            // Copy only: a folder or the Trash must not seem to take the pages out of the document.
            effect = await RunAsync(press, transfer, DragDropEffects.Copy);
        }
#pragma warning disable CA1031 // UI boundary: nothing awaits a drag; the platform's failure is shown to the user (#2385)
        catch (Exception ex)
        {
            source.PageOrganization.ReportDragFailed(ex);
        }
#pragma warning restore CA1031
        finally
        {
            s_active = null;
            _source = null;
            if (effect == DragDropEffects.None)
                dragged.Dispose();
        }
    }
}
