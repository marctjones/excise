using System;
using System.Threading.Tasks;
using Avalonia.Input;
using Excise.App.ViewModels;

namespace Excise.App.Views;

/// <summary>Selected text dragged to another app (#2462): a system drag that carries a copy of it.</summary>
internal sealed class TextDrag
{
    /// <summary>Runs the system drag; a test replaces it, because a headless window has none.</summary>
    internal Func<PointerPressedEventArgs, IDataTransfer, DragDropEffects, Task<DragDropEffects>> RunAsync { get; set; }
        = DragDrop.DoDragDropAsync;

    internal async Task StartAsync(MainWindowViewModel source, PointerPressedEventArgs press)
    {
        if (source.TextCopy.TextToDrag() is not { } text)
            return;
        try
        {
#pragma warning disable CA2000 // the platform disposes it when the drag ends, and the caller must not
            var transfer = new DataTransfer();
#pragma warning restore CA2000
            transfer.Add(DataTransferItem.CreateText(text));
            // Copy only: a word processor must not think it took the words out of the PDF.
            await RunAsync(press, transfer, DragDropEffects.Copy);
        }
#pragma warning disable CA1031 // UI boundary: nothing awaits a drag; the platform's failure is shown to the user (#2385)
        catch (Exception ex)
        {
            source.TextCopy.ReportDragFailed(ex);
        }
#pragma warning restore CA1031
    }
}
