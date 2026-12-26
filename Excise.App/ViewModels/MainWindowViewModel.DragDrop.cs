using System.Collections.Generic;
using System.Threading.Tasks;

namespace Excise.App.ViewModels;

/// <summary>
/// #1002 — drag-and-drop a PDF onto the window to open it. The job lives on <see cref="FileDropActions"/>.
/// </summary>
internal partial class MainWindowViewModel
{
    internal FileDropActions FileDrop { get; private set; } = null!;

    /// <inheritdoc cref="FileDropActions.OpenDroppedFilesAsync"/>
    public Task<bool> OpenDroppedFilesAsync(IReadOnlyList<string> pdfPaths, int droppedItemCount) =>
        FileDrop.OpenDroppedFilesAsync(pdfPaths, droppedItemCount);

    /// <inheritdoc cref="FileDropActions.InsertDroppedFilesAsync"/>
    public Task InsertDroppedFilesAsync(IReadOnlyList<string> paths, int insertAtIndex) =>
        FileDrop.InsertDroppedFilesAsync(paths, insertAtIndex);
}
