using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Excise.Core.Encryption;
using ReactiveUI;

namespace Excise.App.ViewModels;

/// <summary>
/// Page organization lives in <see cref="PageOrganizationViewModel"/> (#2381). The window keeps
/// the public methods tests, drag-and-drop and scripts call, forwarding to it, and supplies what
/// it needs through <see cref="IPageOrganizationHost"/>.
/// </summary>
internal partial class MainWindowViewModel : IPageOrganizationHost
{
    internal PageOrganizationViewModel PageOrganization { get; }

    public Task AddPagesFromFileAsync(string sourcePdfPath) =>
        PageOrganization.AddPagesFromFileAsync(sourcePdfPath);

    public Task InsertPagesFromFileAsync(string sourcePdfPath, int insertAtIndex) =>
        PageOrganization.InsertPagesFromFileAsync(sourcePdfPath, insertAtIndex);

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

    Task IPageOrganizationHost.RefreshAfterDocumentMutationAsync() => RefreshAfterDocumentMutationAsync();

    void IPageOrganizationHost.MarkPageOrganizationChanged(bool removedPage, int removedPageCount, int direction) =>
        MarkPageOrganizationChanged(removedPage, removedPageCount, direction);

    void IPageOrganizationHost.FreezePendingMarksBeforeRotation(int pageIndex) =>
        FreezePendingMarksBeforeRotation(pageIndex);

    void IPageOrganizationHost.RefreshRedactAnnotationCount() => RefreshRedactAnnotationCount();

    void IPageOrganizationHost.RaiseTotalPagesChanged() => this.RaisePropertyChanged(nameof(TotalPages));

    Task<IReadOnlyList<string>> IPageOrganizationHost.PickPdfFilesAsync(string title, bool allowMultiple) =>
        PickPdfFilesAsync(title, allowMultiple);

    Task<string?> IPageOrganizationHost.PickSavePdfPathAsync(string title, string suggestedName) =>
        PickSavePdfPathAsync(title, suggestedName);

    Task<string?> IPageOrganizationHost.PickFolderAsync(string title) => PickFolderAsync(title);

    /// <summary>Test seam for Insert Pages' position choice (#2410), like <see cref="PickPdfFilesOverride"/>.</summary>
    internal Func<IReadOnlyList<string>, Task<int?>>? ChooseInsertPositionOverride { get; set; }

    Task<int?> IPageOrganizationHost.ChooseInsertPositionAsync(string message, IReadOnlyList<string> options, int defaultIndex) =>
        ChooseInsertPositionOverride != null
            ? ChooseInsertPositionOverride(options)
            : _dialogService.ChooseAsync("Insert Pages", message, options, defaultIndex, "Insert");

    IReadOnlyList<int> IPageOrganizationHost.GetSelectedPageIndices() => GetSelectedPageIndices();

    void IPageOrganizationHost.RestoreSelectedPages(IEnumerable<int> pageIndices) => RestoreSelectedPages(pageIndices);
}
