using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Excise.Objects.Encryption;
using ReactiveUI;

namespace Excise.App.ViewModels;

/// <summary>
/// Page organization lives in <see cref="PageOrganizationViewModel"/> (#2381). The window keeps
/// the public methods tests, drag-and-drop and scripts call, forwarding to it, and supplies what
/// it needs through <see cref="IPageOrganizationHost"/>.
/// </summary>
internal partial class MainWindowViewModel : IPageOrganizationHost
{
    internal PageOrganizationViewModel PageOrganization { get; private set; }

    /// <summary>What the Crop tool's drag does (#2375).</summary>
    internal PageCropActions PageCrop { get; private set; }

    public Task AddPagesFromFileAsync(string sourcePdfPath) =>
        PageOrganization.AddPagesFromFileAsync(sourcePdfPath);

    public Task InsertPagesFromFileAsync(string sourcePdfPath, int insertAtIndex) =>
        PageOrganization.InsertPagesFromFilesAsync([sourcePdfPath], insertAtIndex);

    public Task ExtractPagesToFileAsync(string outputPath, IEnumerable<int> pageIndices) =>
        PageOrganization.ExtractPagesToFileAsync(outputPath, pageIndices);

    public Task MoveCurrentPageAsync(int toIndex) => PageOrganization.MoveCurrentPageAsync(toIndex);

    public Task MovePageAsync(int fromIndex, int toIndex) => PageOrganization.MovePageAsync(fromIndex, toIndex);

    public Task MoveSelectedPagesAsync(int delta) => PageOrganization.MoveSelectedPagesAsync(delta);

    int IPageOrganizationHost.CommandTargetPageIndex => CommandTargetPageIndex;

    bool IPageOrganizationHost.EnsureDocumentPermission(DocumentAction action, string actionDescription) =>
        EnsureDocumentPermission(action, actionDescription);

    void IPageOrganizationHost.RequestPreserveReadingPosition() => RequestPreserveReadingPosition();

    System.IDisposable IPageOrganizationHost.KeepNavigationHistory(System.Func<int, int> map) => KeepNavigationHistory(map);

    Task IPageOrganizationHost.RefreshAfterDocumentMutationAsync() =>
        DocumentReload.RefreshAfterDocumentMutationAsync(DocumentChangeKinds.Everything);

    void IPageOrganizationHost.MarkPageOrganizationChanged(bool removedPage, int removedPageCount, int direction) =>
        MarkPageOrganizationChanged(removedPage, removedPageCount, direction);

    void IPageOrganizationHost.FreezePendingMarksOnPage(int pageIndex) =>
        FreezePendingMarksOnPage(pageIndex);


    bool IPageOrganizationHost.HasOutline => Outline.HasNodes;

    void IPageOrganizationHost.RaiseTotalPagesChanged() => this.RaisePropertyChanged(nameof(TotalPages));

    Task<IReadOnlyList<string>> IPageOrganizationHost.PickPageFilesAsync(string title, bool allowMultiple) =>
        FilePicker.PickPageFilesAsync(title, allowMultiple);

    Task<string?> IPageOrganizationHost.PickSavePdfPathAsync(
        string title, string suggestedName, IReadOnlyList<string>? sources) =>
        OutgoingCopies.PickNewFileAsync(() => FilePicker.PickSavePdfPathAsync(title, suggestedName), sources);

    Task<string?> IPageOrganizationHost.PickFolderAsync(string title) => FilePicker.PickFolderAsync(title);

    /// <summary>
    /// Test seam for the app's own dialogs (Insert Pages, Combine Files, Document Properties),
    /// like <see cref="PickPdfFilesOverride"/>: it receives the dialog view-model, answers it by
    /// setting its fields and running its Confirm or Cancel command, and returns true.
    /// </summary>
    internal Func<object, Task<bool>>? ShowDialogOverride { get; set; }

    /// <summary>Show <paramref name="dialogViewModel"/>; false when there is no window to own it.</summary>
    internal async Task<bool> ShowAppDialogAsync(object dialogViewModel)
    {
        if (ShowDialogOverride != null)
            return await ShowDialogOverride(dialogViewModel);
        if (!_dialogs.HasOwner)
            return false;
        await _dialogs.ShowDialogAsync(dialogViewModel);
        return true;
    }

    Task<bool> IPageOrganizationHost.ShowDialogAsync(object dialogViewModel) => ShowAppDialogAsync(dialogViewModel);

    string IPageOrganizationHost.CurrentFilePath => Document.WorkingPath;

    bool IPageOrganizationHost.HasUnsavedChanges => FileState.HasUnsavedChanges;

    IReadOnlyList<int> IPageOrganizationHost.GetSelectedPageIndices() => GetSelectedPageIndices();

    void IPageOrganizationHost.RestoreSelectedPages(IEnumerable<int> pageIndices) => RestoreSelectedPages(pageIndices);
}
