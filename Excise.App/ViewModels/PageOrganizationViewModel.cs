using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reactive;
using System.Threading.Tasks;
using Excise.App.Services;
using Excise.Core.Document;
using Excise.Core.Encryption;
using Excise.Core.Operations;
using Microsoft.Extensions.Logging;
using ReactiveUI;

namespace Excise.App.ViewModels;

/// <summary>
/// Page organization: remove, add, insert, extract, combine, split, move and rotate pages, and
/// the undo and redo steps each of those records. Split out of <c>MainWindowViewModel</c>
/// (#2381). The main view-model forwards the commands and public methods under the same names,
/// so XAML bindings, the macOS menu and tests are unchanged. This class reaches the window only
/// through <see cref="IPageOrganizationHost"/>.
/// </summary>
internal sealed class PageOrganizationViewModel : ViewModelBase
{
    private readonly ILogger _logger;
    private readonly PdfDocumentService _documentService;
    private readonly PageOrganizationWorkflowService _pageOrganizationWorkflow;
    private readonly IUserDialogService _dialogService;
    private readonly ToastService _toastService;
    private readonly EditHistoryService _history;
    private readonly OutgoingCopyActions _outgoing;
    private readonly IPageOrganizationHost _host;

    public PageOrganizationViewModel(
        ILogger logger,
        PdfDocumentService documentService,
        PageOrganizationWorkflowService pageOrganizationWorkflow,
        IUserDialogService dialogService,
        ToastService toastService,
        EditHistoryService history,
        OutgoingCopyActions outgoing,
        IPageOrganizationHost host)
    {
        _logger = logger;
        _documentService = documentService;
        _pageOrganizationWorkflow = pageOrganizationWorkflow;
        _dialogService = dialogService;
        _toastService = toastService;
        _history = history;
        _outgoing = outgoing;
        _host = host;

        // #2411: one command per page operation, Preview style. Each acts on the pages selected
        // in the thumbnails, or on the current page when none are selected.
        RemovePagesCommand = ReactiveCommand.CreateFromTask(
            () => HasSelection ? RemoveSelectedPagesAsync() : RemoveCurrentPageAsync());
        InsertPagesCommand = ReactiveCommand.CreateFromTask(InsertPagesAsync);
        InsertBlankPageBeforeCommand = ReactiveCommand.CreateFromTask(() => InsertBlankPageAsync(before: true));
        InsertBlankPageAfterCommand = ReactiveCommand.CreateFromTask(() => InsertBlankPageAsync(before: false));
        ExtractPagesCommand = ReactiveCommand.CreateFromTask(
            () => HasSelection ? ExtractSelectedPagesAsync() : ExtractCurrentPageAsync());
        CombineDocumentsCommand = ReactiveCommand.CreateFromTask(CombineDocumentsAsync);
        SplitDocumentCommand = ReactiveCommand.CreateFromTask(SplitDocumentAsync);
        CombineDocumentsCommand.ThrownExceptions.Subscribe(ex =>
            _logger.LogError(ex, "CombineDocumentsCommand threw exception"));
        SplitDocumentCommand.ThrownExceptions.Subscribe(ex =>
            _logger.LogError(ex, "SplitDocumentCommand threw exception"));
        MovePagesEarlierCommand = ReactiveCommand.CreateFromTask(
            () => HasSelection ? MoveSelectedPagesAsync(-1) : MoveCurrentPageEarlierAsync());
        MovePagesLaterCommand = ReactiveCommand.CreateFromTask(
            () => HasSelection ? MoveSelectedPagesAsync(1) : MoveCurrentPageLaterAsync());
        MovePagesToCommand = ReactiveCommand.CreateFromTask(MovePagesToAsync);
        RotatePageLeftCommand = ReactiveCommand.CreateFromTask(() => RotateTargetPagesAsync(270, Strings.RotatePageLeft2, Strings.RotatePagesLeft));
        RotatePageRightCommand = ReactiveCommand.CreateFromTask(() => RotateTargetPagesAsync(90, Strings.RotatePageRight2, Strings.RotatePagesRight));
        RotatePage180Command = ReactiveCommand.CreateFromTask(() => RotateTargetPagesAsync(180, Strings.RotatePage180, Strings.RotatePages180));
    }

    public ReactiveCommand<Unit, Unit> RemovePagesCommand { get; }
    public ReactiveCommand<Unit, Unit> InsertPagesCommand { get; }
    public ReactiveCommand<Unit, Unit> InsertBlankPageBeforeCommand { get; }
    public ReactiveCommand<Unit, Unit> InsertBlankPageAfterCommand { get; }
    public ReactiveCommand<Unit, Unit> ExtractPagesCommand { get; }
    public ReactiveCommand<Unit, Unit> CombineDocumentsCommand { get; }
    public ReactiveCommand<Unit, Unit> SplitDocumentCommand { get; }
    public ReactiveCommand<Unit, Unit> MovePagesEarlierCommand { get; }
    public ReactiveCommand<Unit, Unit> MovePagesLaterCommand { get; }
    public ReactiveCommand<Unit, Unit> MovePagesToCommand { get; }
    public ReactiveCommand<Unit, Unit> RotatePageLeftCommand { get; }
    public ReactiveCommand<Unit, Unit> RotatePageRightCommand { get; }
    public ReactiveCommand<Unit, Unit> RotatePage180Command { get; }

    private bool HasSelection => _host.GetSelectedPageIndices().Count > 0;

    private async Task RemoveCurrentPageAsync()
    {
        _logger.LogInformation("Remove page command triggered. Current page: {PageIndex}", _host.CurrentPageIndex);

        if (!_documentService.IsDocumentLoaded || _host.TotalPages <= 1)
        {
            _logger.LogWarning("Cannot remove page: No document loaded or only one page remaining");
            return;
        }

        if (!_host.EnsureDocumentPermission(DocumentAction.AssembleDocument, Strings.RemovingPages2)) // #1946
            return;

        try
        {
            _host.RequestPreserveReadingPosition(); // #846: snapshot reading position before the page count/order changes
            var removedIndex = _host.CommandTargetPageIndex; // #1650: the page filling the viewport, not the sliver at its top edge
            var capturedPages = CapturePages(new[] { removedIndex });
            var result = await _pageOrganizationWorkflow.RemovePageAsync(removedIndex, _host.IgnoreDocumentPermissions);
            if (!result.DidChange)
                return;

            _host.MarkPageOrganizationChanged(removedPage: true);
            _history.Push(Strings.RemovePage,
                () => ReinsertPagesAsync(capturedPages, new PageChangeMark(RemovedPage: true, 1, Undo)),
                () => RemovePagesInternalAsync(new[] { removedIndex }, new PageChangeMark(RemovedPage: true, 1, Redo)));

            if (result.CurrentPageIndex.HasValue)
            {
                _host.CurrentPageIndex = result.CurrentPageIndex.Value;
                _logger.LogDebug("Adjusted current page index to {PageIndex}", _host.CurrentPageIndex);
            }

            _logger.LogDebug("Reloading bound document and thumbnails after page removal");
            await _host.RefreshAfterDocumentMutationAsync();

            _host.RaiseTotalPagesChanged();
            _host.RefreshAnnotationInventory();
            _logger.LogInformation("Page removed successfully. Remaining pages: {PageCount}", _host.TotalPages);
        }
#pragma warning disable CA1031 // UI boundary: the failure is logged and shown to the user; nothing above catches it (#2385)
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error removing page");
            _toastService.ShowError(Strings.FailedToRemovePage, ex.Message);
        }
#pragma warning restore CA1031
    }

    /// <summary>
    /// Insert Pages… (#2410, #2488): one command that picks PDFs or images, then asks where their
    /// pages go: before or after the current page, or at the end. For one file it also asks which pages.
    /// </summary>
    private async Task InsertPagesAsync()
    {
        if (!_documentService.IsDocumentLoaded)
            return;
        if (!_host.EnsureDocumentPermission(DocumentAction.AssembleDocument, Strings.InsertingPages2))
            return;

        var paths = await _host.PickPageFilesAsync(Strings.SelectFilesToInsert, allowMultiple: true);
        if (paths.Count == 0)
        {
            _logger.LogInformation("Insert pages dialog cancelled");
            return;
        }

        var sourcePageCount = 0;
        try
        {
            foreach (var path in paths)
                sourcePageCount += await _pageOrganizationWorkflow.CountPagesAsync(path);
        }
#pragma warning disable CA1031 // UI boundary: the failure is logged and shown to the user; nothing above catches it (#2385)
        catch (Exception ex)
        {
            _logger.LogError(ex, "Could not read the files for Insert Pages");
            _toastService.ShowError(Strings.FailedToInsertPages, ex.Message);
            return;
        }
#pragma warning restore CA1031

        var target = _host.CommandTargetPageIndex; // #1650
        var dialog = new InsertPagesDialogViewModel(
            paths.Select(p => Path.GetFileName(p)).ToArray(), sourcePageCount, target + 1);
        if (!await _host.ShowDialogAsync(dialog) || !dialog.Confirmed)
            return;

        await InsertPagesFromFilesAsync(paths, dialog.InsertIndex(target, _host.TotalPages), dialog.SelectedPageIndices);
    }

    /// <summary>
    /// Insert Blank Page (#2375): a page the size of the one beside it, before the first or after
    /// the last selected page, or beside the current page when none are selected. The new page is
    /// then the current one, ready to be typed on or signed.
    /// </summary>
    private async Task InsertBlankPageAsync(bool before)
    {
        if (!_documentService.IsDocumentLoaded)
            return;
        if (!_host.EnsureDocumentPermission(DocumentAction.AssembleDocument, Strings.InsertingAPage2))
            return;

        try
        {
            var selected = _host.GetSelectedPageIndices();
            var beside = selected.Count == 0 ? _host.CommandTargetPageIndex : before ? selected[0] : selected[^1];
            var index = before ? beside : beside + 1;
            _documentService.InsertBlankPage(index, beside, _host.IgnoreDocumentPermissions);

            var captured = CapturePages([index]);
            var entry = _history.Push(Strings.InsertBlankPage,
                () => RemovePagesInternalAsync([index], new PageChangeMark(RemovedPage: false, 1, Undo)),
                () => ReinsertPagesAsync(captured, new PageChangeMark(RemovedPage: false, 1, Redo)));

            _host.CurrentPageIndex = index;
            _host.MarkPageOrganizationChanged();
            await _host.RefreshAfterDocumentMutationAsync();
            ShowPagesAdded(1, index, _documentService.PageCount - 1, entry);
        }
#pragma warning disable CA1031 // UI boundary: the failure is logged and shown to the user; nothing above catches it (#2385)
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error inserting a blank page");
            _toastService.ShowError(Strings.FailedToInsertABlankPage, ex.Message);
        }
#pragma warning restore CA1031
    }

    public async Task AddPagesFromFileAsync(string sourcePdfPath)
        => await InsertPagesFromFilesAsync([sourcePdfPath], _host.TotalPages);

    /// <param name="sourcePaths">PDFs and images, inserted one after the other as one undo step.</param>
    public async Task InsertPagesFromFilesAsync(
        IReadOnlyList<string> sourcePaths, int insertAtIndex, IReadOnlyList<int>? sourcePageIndices = null)
    {
        if (!_documentService.IsDocumentLoaded)
            return;
        if (!_host.EnsureDocumentPermission(DocumentAction.AssembleDocument, Strings.InsertingPages2))
            return;

        try
        {
            var pagesBefore = _documentService.PageCount;
            var result = await _pageOrganizationWorkflow.InsertPagesFromFilesAsync(
                sourcePaths, insertAtIndex, _host.IgnoreDocumentPermissions, sourcePageIndices);
            if (!result.DidChange)
                return;

            _host.MarkPageOrganizationChanged();

            // #1809: Add/Insert Pages join the undo stack. The inserted pages are the run of
            // pages that now sits where the insert happened; undo removes exactly that run, and
            // redo puts the captured pages back (RemoveAt keeps their object graph, like Remove Page).
            var insertedCount = _documentService.PageCount - pagesBefore;
            var start = Math.Clamp(insertAtIndex, 0, pagesBefore);
            EditHistoryEntry? entry = null;
            if (insertedCount > 0)
            {
                var insertedIndices = Enumerable.Range(start, insertedCount).ToArray();
                var captured = CapturePages(insertedIndices);
                entry = _history.Push(start == pagesBefore ? Strings.AddPages : Strings.InsertPages2,
                    () => RemovePagesInternalAsync(insertedIndices, new PageChangeMark(RemovedPage: false, 1, Undo)),
                    () => ReinsertPagesAsync(captured, new PageChangeMark(RemovedPage: false, 1, Redo)));
            }

            await _host.RefreshAfterDocumentMutationAsync();
            ShowPagesAdded(insertedCount, start, pagesBefore, entry);
            if (LeftOut(result.AttachmentsLeftOut) is { } leftOut)
                _toastService.ShowInfo(leftOut, Strings.OnlyThePagesWereAdded);
        }
#pragma warning disable CA1031 // UI boundary: the failure is logged and shown to the user; nothing above catches it (#2385)
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error inserting pages");
            _toastService.ShowError(Strings.FailedToInsertPages, ex.Message);
        }
#pragma warning restore CA1031
    }

    /// <summary>Says which attached files are not in the result (#2755); null for none.</summary>
    internal static string? LeftOut(IReadOnlyList<string> names) => names.Count switch
    {
        0 => null,
        1 => UiText.Format(Strings.TheAttachedFileWasLeftOut, names[0]),
        <= 3 => UiText.Plural(nameof(Strings.AttachedFilesWereLeftOut_Other), names.Count, string.Join(", ", names)),
        _ => UiText.Plural(nameof(Strings.AttachedFilesWereLeftOutAnd_Other), names.Count, names[0], names[1], names.Count - 2),
    };

    private void ShowPagesAdded(int count, int start, int pagesBefore, EditHistoryEntry? entry)
    {
        if (entry != null)
            ShowUndoable(PlaceOf([], start, pagesBefore) switch
            {
                (Gap.Start, _) => UiText.Plural(nameof(Strings.PagesAddedAtTheStart_Other), count),
                (Gap.End, _) => UiText.Plural(nameof(Strings.PagesAddedAtTheEnd_Other), count),
                (_, var after) => UiText.Plural(nameof(Strings.PagesAddedAfterPage_Other), count, after),
            }, entry);
    }

    private async Task CombineDocumentsAsync()
    {
        _logger.LogInformation("Combine documents command triggered");

        IReadOnlyList<string> sourcePaths = await _host.PickPageFilesAsync(Strings.SelectFilesToCombine, allowMultiple: true);
        if (sourcePaths.Count == 0)
        {
            _logger.LogInformation("Combine Files dialog cancelled");
            return;
        }

        await _outgoing.FinishTyping(); // so text being typed counts as an unsaved change in the list
        // #2489: see and order the files, and add the open document, before choosing where to save.
        var review = new CombineDocumentsDialogViewModel(
            sourcePaths,
            () => _host.PickPageFilesAsync(Strings.AddFiles2, allowMultiple: true),
            _documentService.IsDocumentLoaded ? _host.CurrentFilePath : null,
            _host.HasUnsavedChanges,
            _outgoing.CountMarks());
        if (await _host.ShowDialogAsync(review))
        {
            if (!review.Confirmed)
            {
                _logger.LogInformation("Combine Files review cancelled");
                return;
            }
            sourcePaths = review.Paths;
        }

        var outputPath = await _host.PickSavePdfPathAsync(
            Strings.SaveCombinedPDF,
            // A lone picture, or other file that is not a PDF, gives its name to the PDF; a lone PDF would only suggest itself.
            sourcePaths is [var only] && PageFiles.Opens(only) ? Path.GetFileNameWithoutExtension(only) + ".pdf" : "combined.pdf",
            sourcePaths);
        if (string.IsNullOrWhiteSpace(outputPath))
            return;

        try
        {
            if (await _pageOrganizationWorkflow.MergeDocumentsAsync(sourcePaths, outputPath, _host.IgnoreDocumentPermissions)
                is not { } result)
            {
                _toastService.ShowInfo(Strings.CombineCancelled, Strings.NoCombinedPDFWasSaved);
                return;
            }
            _toastService.ShowSuccess(sourcePaths.Count == 1
                ? UiText.Format(Strings.Saved2, Path.GetFileName(outputPath))
                : UiText.Format(Strings.CombinedFilesInto, sourcePaths.Count, Path.GetFileName(outputPath)),
                LeftOut(result.AttachmentsLeftOut), ToastService.ToastAction.Open(outputPath, _host.OpenSavedFileAsync));
        }
#pragma warning disable CA1031 // UI boundary: the failure is logged and shown to the user; nothing above catches it (#2385)
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error combining documents");
            _toastService.ShowError(Strings.FailedToCombineFiles, ex.Message);
        }
#pragma warning restore CA1031
    }

    private async Task SplitDocumentAsync()
    {
        _logger.LogInformation("Split document command triggered");

        if (!_documentService.IsDocumentLoaded)
        {
            _logger.LogWarning("Cannot split: No document loaded");
            return;
        }

        // #2449, #2487: one sheet with every way to split, its number or pages beside it, and how
        // many files it makes.
        var dialog = new SplitDocumentDialogViewModel(
            _host.DocumentName, _host.TotalPages, _host.HasOutline);
        if (!await _host.ShowDialogAsync(dialog) || !dialog.Confirmed || dialog.Specification is not { } specification)
            return;

        var marked = await _outgoing.AskAsync();
        if (marked == MarkedAreasDecision.Cancel)
            return;

        var folderPath = await _host.PickFolderAsync(Strings.SelectFolderForSplitPDFs);
        if (string.IsNullOrWhiteSpace(folderPath))
        {
            _logger.LogInformation("Split Document dialog cancelled");
            return;
        }

        try
        {
            using var copy = await _outgoing.PrepareAsync(marked);
            if (copy == null || !await ConfirmReplacingAsync(folderPath, specification, copy))
                return;
            var result = await _pageOrganizationWorkflow.SplitDocumentAsync(
                folderPath, specification, _host.IgnoreDocumentPermissions, copy);
            _toastService.ShowSuccess(UiText.Format(Strings.SplitIntoFileS, result.WrittenPaths.Count), LeftOut(result.AttachmentsLeftOut));
            await _outgoing.ReportAsync(copy, folderPath);
        }
#pragma warning disable CA1031 // UI boundary: the failure is logged and shown to the user; nothing above catches it (#2385)
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error splitting document");
            _toastService.ShowError(Strings.FailedToSplitDocument, ex.Message);
        }
#pragma warning restore CA1031
    }

    /// <summary>The folder window cannot ask before files are replaced, so this does (#2617).</summary>
    private async Task<bool> ConfirmReplacingAsync(string folder, SplitDocumentSpecification specification, OutgoingCopy copy)
    {
        var existing = PdfDocumentService.SplitPaths(copy, folder, specification).Where(File.Exists).ToArray();
        if (existing.Length == 0)
            return true;

        var first = Path.GetFileName(existing[0]);
        return await _dialogService.ShowConfirmAsync(Strings.ReplaceFiles, existing.Length == 1
            ? UiText.Format(Strings.IsAlreadyInThisFolderSplitting, first)
            : UiText.Plural(nameof(Strings.AndMoreOfTheFilesTo_Other), existing.Length - 1, first));
    }

    private async Task ExtractCurrentPageAsync()
    {
        if (!_documentService.IsDocumentLoaded)
            return;

        // #1650, #2565: read once, so the page asked about is the page extracted.
        await PickAndExtractAsync(
            Strings.ExtractPage, SuggestExtractedName([_host.DisplayPageNumber - 1]), [_host.CommandTargetPageIndex]);
    }

    /// <summary>Ask about marked areas on the pages, then for a file, then extract.</summary>
    private async Task PickAndExtractAsync(string title, string suggestedName, IReadOnlyList<int> pageIndices)
    {
        var marked = await _outgoing.AskAsync(pageIndices);
        if (marked == MarkedAreasDecision.Cancel)
            return;

        var path = await _host.PickSavePdfPathAsync(title, suggestedName);
        if (!string.IsNullOrWhiteSpace(path))
            await ExtractPagesAsync(path, pageIndices, marked);
    }

    public async Task ExtractPagesToFileAsync(string outputPath, IEnumerable<int> pageIndices)
    {
        if (!_documentService.IsDocumentLoaded)
            return;

        var pages = pageIndices.ToArray();
        var marked = await _outgoing.AskAsync(pages);
        if (marked != MarkedAreasDecision.Cancel)
            await ExtractPagesAsync(outputPath, pages, marked);
    }

    private async Task ExtractPagesAsync(string outputPath, IReadOnlyList<int> pageIndices, MarkedAreasDecision marked)
    {
        try
        {
            using var copy = await _outgoing.PrepareAsync(marked, pageIndices);
            if (copy == null)
                return;
            var leftOut = await _pageOrganizationWorkflow.ExtractPagesToFileAsync(
                outputPath, pageIndices, _host.IgnoreDocumentPermissions, copy);
            // The report is a modal dialog; the message comes after it, so its button can be pressed.
            await _outgoing.ReportAsync(copy, outputPath);
            _toastService.ShowSuccess(
                pageIndices.Count == 1 ? Strings.PageExtracted : Strings.PagesExtracted,
                LeftOut(leftOut) is { } names
                    ? UiText.Format(Strings.SavedTo2, Path.GetFileName(outputPath), names)
                    : UiText.Format(Strings.SavedTo, Path.GetFileName(outputPath)),
                ToastService.ToastAction.Open(outputPath, _host.OpenSavedFileAsync));
        }
#pragma warning disable CA1031 // UI boundary: the failure is logged and shown to the user; nothing above catches it (#2385)
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error extracting pages");
            _toastService.ShowError(Strings.FailedToExtractPages, ex.Message);
        }
#pragma warning restore CA1031
    }

    private async Task ExtractSelectedPagesAsync()
    {
        var selected = _host.GetSelectedPageIndices();
        if (!_documentService.IsDocumentLoaded || selected.Count == 0)
            return;

        await PickAndExtractAsync(Strings.ExtractPages, SuggestExtractedName(selected, severalAlways: true), selected);
    }

    private string SuggestExtractedName(IReadOnlyList<int> pageIndices, bool severalAlways = false)
    {
        var document = Path.GetFileNameWithoutExtension(_host.DocumentName);
        var onePage = pageIndices.Count == 1 && !severalAlways;
        if (string.IsNullOrWhiteSpace(document))
            return onePage ? $"page-{pageIndices[0] + 1}.pdf" : "selected-pages.pdf";
        return onePage ? $"{document}_page{pageIndices[0] + 1}.pdf" : $"{document}_selected_pages.pdf";
    }

    /// <summary>
    /// The pages as a PDF to drag out of the window (#2462), as Extract Pages would save them; null,
    /// with the user told why, when they cannot be extracted.
    /// </summary>
    public DraggedPages? CreateDraggedPages(IReadOnlyList<int> pageIndices)
    {
        if (!_documentService.IsDocumentLoaded || pageIndices.Count == 0
            || !_host.EnsureDocumentPermission(DocumentAction.AssembleDocument, Strings.ExtractingPages2))
            return null;

        if (!CanLeaveInADrag(pageIndices))
            return null;

        DraggedPages? pages = null;
        try
        {
            pages = new DraggedPages(SuggestExtractedName(pageIndices));
            WriteDraggedPages(pages.Path, pageIndices);
            return pages;
        }
#pragma warning disable CA1031 // UI boundary: the failure is logged and shown to the user; nothing above catches it (#2385)
        catch (Exception ex)
        {
            pages?.Dispose();
            _logger.LogError(ex, "Error extracting pages to drag");
            _toastService.ShowError(Strings.FailedToExtractPages, ex.Message);
            return null;
        }
#pragma warning restore CA1031
    }

    /// <summary>
    /// False, with the user told why, when the pages have areas marked for redaction: a drag out of
    /// the window cannot stop to ask about them (#2561).
    /// </summary>
    public bool CanLeaveInADrag(IReadOnlyList<int> pageIndices)
    {
        if (!_outgoing.FinishTyping().IsCompleted)
        {
            _toastService.ShowInfo(Strings.TheFormIsStillBeingUpdated, Strings.DragThePagesAgainInA);
            return false;
        }
        if (_outgoing.CountMarks(pageIndices) == 0)
            return true;
        _toastService.ShowInfo(
            Strings.ThesePagesHaveAreasMarkedFor, Strings.ApplyTheRedactionsOrUseExtract);
        return false;
    }

    private void WriteDraggedPages(string path, IReadOnlyList<int> pageIndices)
    {
        using var copy = _outgoing.PrepareForDrag();
        _documentService.ExtractPagesToPdf(path, pageIndices, _host.IgnoreDocumentPermissions, copy);
    }

    /// <summary>The system could not carry the pages (#2462).</summary>
    public void ReportDragFailed(Exception ex)
    {
        _logger.LogError(ex, "Error dragging pages");
        _toastService.ShowError(Strings.FailedToDragThePages, ex.Message);
    }

    private async Task RemoveSelectedPagesAsync()
    {
        var selected = _host.GetSelectedPageIndices();
        if (!_documentService.IsDocumentLoaded || selected.Count == 0 || selected.Count >= _host.TotalPages)
            return;
        if (!_host.EnsureDocumentPermission(DocumentAction.AssembleDocument, Strings.RemovingPages2))
            return;

        try
        {
            _host.RequestPreserveReadingPosition(); // #846
            var removedIndices = selected.OrderBy(i => i).ToList();
            var capturedPages = CapturePages(removedIndices);
            var result = await _pageOrganizationWorkflow.RemovePagesAsync(
                selected, _host.CurrentPageIndex, _host.IgnoreDocumentPermissions);
            if (!result.DidChange)
                return;

            _host.MarkPageOrganizationChanged(removedPage: true, removedPageCount: selected.Count);

            if (result.CurrentPageIndex.HasValue)
                _host.CurrentPageIndex = result.CurrentPageIndex.Value;

            await _host.RefreshAfterDocumentMutationAsync();
            var removedCount = selected.Count;
            _history.Push(Strings.RemovePages,
                () => ReinsertPagesAsync(capturedPages, new PageChangeMark(RemovedPage: true, removedCount, Undo)),
                () => RemovePagesInternalAsync(removedIndices, new PageChangeMark(RemovedPage: true, removedCount, Redo)));
            _toastService.ShowSuccess(UiText.Format(Strings.PageSRemoved, selected.Count));
        }
#pragma warning disable CA1031 // UI boundary: the failure is logged and shown to the user; nothing above catches it (#2385)
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error removing selected pages");
            _toastService.ShowError(Strings.FailedToRemoveSelectedPages, ex.Message);
        }
#pragma warning restore CA1031
    }

    private async Task MoveCurrentPageEarlierAsync()
    {
        // #1650: the guard reads the target so it agrees with the move. The
        // second read inside MoveCurrentPageAsync is the same value — there is
        // no await between them, so the viewport cannot scroll in between —
        // and going through it keeps the one production path (the unwired-api
        // gate caught the bypass, #908).
        var from = _host.CommandTargetPageIndex;
        if (from <= 0)
            return;

        await MoveCurrentPageAsync(from - 1);
    }

    private async Task MoveCurrentPageLaterAsync()
    {
        var from = _host.CommandTargetPageIndex;
        if (from >= _host.TotalPages - 1)
            return;

        await MoveCurrentPageAsync(from + 1);
    }

    public async Task MoveCurrentPageAsync(int toIndex)
        => await MovePageAsync(_host.CommandTargetPageIndex, toIndex); // #1650

    public async Task MovePageAsync(int fromIndex, int toIndex)
    {
        if (fromIndex < 0 || fromIndex >= _host.TotalPages || toIndex < 0 || toIndex >= _host.TotalPages || fromIndex == toIndex)
            return;
        await MovePagesAsync([(fromIndex, toIndex)], Strings.ReorderPage);
    }

    /// <summary>Move Pages To… (#2597): ask where the selected pages, or the current page, go.</summary>
    private async Task MovePagesToAsync()
    {
        if (!_documentService.IsDocumentLoaded || !_host.EnsureDocumentPermission(DocumentAction.AssembleDocument, Strings.MovingPages2))
            return;

        IReadOnlyList<int> pages = HasSelection ? _host.GetSelectedPageIndices() : [_host.CommandTargetPageIndex];
        var dialog = new MovePagesDialogViewModel(pages, _host.TotalPages);
        if (await _host.ShowDialogAsync(dialog) && dialog is { Confirmed: true, InsertAt: { } gap })
            await MovePagesToAsync(pages, gap);
    }

    /// <summary>
    /// Move pages together, in document order, to the gap before page <paramref name="insertAt"/>
    /// (the page count means the end), as one undo step (#2462). Selected pages stay selected.
    /// </summary>
    public async Task MovePagesToAsync(IReadOnlyList<int> pageIndices, int insertAt)
    {
        var moves = MovesTo(pageIndices, insertAt, _host.TotalPages);
        if (moves.Count == 0)
            return;

        // The numbers are those before the move: the ones just seen, dropped on or typed.
        var only = pageIndices.Count == 1 ? pageIndices[0] + 1 : (int?)null;
        var message = PlaceOf(pageIndices, insertAt, _host.TotalPages) switch
        {
            (Gap.Start, _) => only is { } page ? UiText.Format(Strings.PageMovedToTheStart, page)
                : UiText.Plural(nameof(Strings.PagesMovedToTheStart_Other), pageIndices.Count),
            (Gap.End, _) => only is { } page ? UiText.Format(Strings.PageMovedToTheEnd, page)
                : UiText.Plural(nameof(Strings.PagesMovedToTheEnd_Other), pageIndices.Count),
            (_, var after) => only is { } page ? UiText.Format(Strings.PageMovedAfterPage, page, after)
                : UiText.Plural(nameof(Strings.PagesMovedAfterPage_Other), pageIndices.Count, after),
        };
        if (await MovePagesAsync(moves, pageIndices.Count == 1 ? Strings.ReorderPage : Strings.ReorderPages) is { } entry)
            ShowUndoable(message, entry);
    }

    /// <summary>
    /// Where the gap before page <paramref name="gap"/> is: the start, the end, or after a page (1-based),
    /// the nearest page before it that is not itself <paramref name="moving"/>.
    /// </summary>
    private static (Gap Gap, int AfterPage) PlaceOf(IReadOnlyList<int> moving, int gap, int totalPages)
    {
        var after = Enumerable.Range(0, gap).Except(moving).DefaultIfEmpty(-1).Max();
        if (after < 0)
            return (Gap.Start, 0);
        return (Enumerable.Range(gap, totalPages - gap).Except(moving).Any() ? Gap.AfterPage : Gap.End, after + 1);
    }

    private enum Gap { Start, AfterPage, End }

    /// <summary>
    /// Say what changed, with an Undo button (#2598). The message goes once Undo would take back
    /// something else.
    /// </summary>
    private void ShowUndoable(string message, EditHistoryEntry entry)
    {
        var toast = _toastService.ShowSuccess(message, action: new ToastService.ToastAction(Strings.Undo, () => UndoAsync(entry)));
        _history.Changed += OnHistoryChanged;

        void OnHistoryChanged(object? sender, EventArgs e)
        {
            _history.Changed -= OnHistoryChanged;
            _toastService.Dismiss(toast);
        }
    }

    private async Task UndoAsync(EditHistoryEntry entry)
    {
        try
        {
            await _history.UndoIfLatestAsync(entry);
        }
#pragma warning disable CA1031 // UI boundary: the failure is logged and shown to the user; nothing above catches it (#2385)
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error undoing from a message");
            _toastService.ShowError(Strings.FailedToUndo, ex.Message);
        }
#pragma warning restore CA1031
    }

    /// <summary>
    /// The single page moves that bring the pages together at the gap before page
    /// <paramref name="insertAt"/>; none when they are already there.
    /// </summary>
    internal static IReadOnlyList<(int From, int To)> MovesTo(IReadOnlyList<int> pageIndices, int insertAt, int totalPages)
    {
        var pages = pageIndices.Where(i => i >= 0 && i < totalPages).Distinct().Order().ToArray();
        insertAt = Math.Clamp(insertAt, 0, totalPages);

        // The pages before the gap go up to it from the nearest back, those after it down to it from
        // the nearest on, so no move shifts a page that still has to move.
        var before = pages.Where(i => i < insertAt).Reverse().Select((from, n) => (From: from, To: insertAt - 1 - n));
        var after = pages.Where(i => i >= insertAt).Select((from, n) => (From: from, To: insertAt + n));
        return before.Concat(after).Where(m => m.From != m.To).ToArray();
    }

    /// <summary>Single page moves, made one after the other as one undo step; null when they were not made.</summary>
    private async Task<EditHistoryEntry?> MovePagesAsync(IReadOnlyList<(int From, int To)> moves, string historyLabel)
    {
        if (!_documentService.IsDocumentLoaded)
            return null;
        if (!_host.EnsureDocumentPermission(DocumentAction.AssembleDocument, Strings.MovingPages2))
            return null;

        try
        {
            _host.RequestPreserveReadingPosition(); // #846
            await ApplyMovesAsync(moves, _host.IgnoreDocumentPermissions, direction: 1);
            var back = moves.Reverse().Select(m => (m.To, m.From)).ToArray();
            return _history.Push(historyLabel,
                () => ApplyMovesAsync(back, ignorePermissions: true, Undo),
                () => ApplyMovesAsync(moves, ignorePermissions: true, Redo));
        }
#pragma warning disable CA1031 // UI boundary: the failure is logged and shown to the user; nothing above catches it (#2385)
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error moving pages");
            _toastService.ShowError(moves.Count == 1 ? Strings.FailedToMovePage : Strings.FailedToMovePages, ex.Message);
            return null;
        }
#pragma warning restore CA1031
    }

    /// <summary>Where a page index lands after the page at <paramref name="fromIndex"/> moves to <paramref name="toIndex"/>.</summary>
    internal static int RemapCurrentPageAfterSingleMove(int currentPageIndex, int fromIndex, int toIndex)
    {
        if (currentPageIndex == fromIndex)
            return toIndex;
        if (fromIndex < toIndex && currentPageIndex > fromIndex && currentPageIndex <= toIndex)
            return currentPageIndex - 1;
        if (fromIndex > toIndex && currentPageIndex >= toIndex && currentPageIndex < fromIndex)
            return currentPageIndex + 1;
        return currentPageIndex;
    }

    public async Task MoveSelectedPagesAsync(int delta)
    {
        var selected = _host.GetSelectedPageIndices();
        if (!_documentService.IsDocumentLoaded || selected.Count == 0)
            return;
        if (!_host.EnsureDocumentPermission(DocumentAction.AssembleDocument, Strings.MovingPages2))
            return;

        try
        {
            _host.RequestPreserveReadingPosition(); // #846
            var result = await _pageOrganizationWorkflow.MovePagesAsync(
                selected, delta, _host.CurrentPageIndex, _host.IgnoreDocumentPermissions);
            if (!result.DidChange)
                return;

            if (result.CurrentPageIndex.HasValue)
                _host.CurrentPageIndex = result.CurrentPageIndex.Value;

            _host.MarkPageOrganizationChanged();
            await _host.RefreshAfterDocumentMutationAsync();
            _host.RestoreSelectedPages(result.SelectedPageIndices);

            var movedFrom = selected;
            var movedTo = result.SelectedPageIndices;
            _history.Push(Strings.ReorderPages,
                () => MoveSelectedPagesInternalAsync(movedTo, -delta, Undo),
                () => MoveSelectedPagesInternalAsync(movedFrom, delta, Redo));
        }
#pragma warning disable CA1031 // UI boundary: the failure is logged and shown to the user; nothing above catches it (#2385)
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error moving selected pages");
            _toastService.ShowError(Strings.FailedToMoveSelectedPages, ex.Message);
        }
#pragma warning restore CA1031
    }

    /// <summary>
    /// Rotate the selected pages, or the command-target page when none are selected (#2411),
    /// clockwise by <paramref name="degrees"/>, as one undo step.
    /// </summary>
    private async Task RotateTargetPagesAsync(int degrees, string labelForOne, string labelForSeveral)
    {
        if (!_documentService.IsDocumentLoaded)
        {
            _logger.LogWarning("Cannot rotate page: No document loaded");
            return;
        }

        if (!_host.EnsureDocumentPermission(DocumentAction.AssembleDocument, Strings.RotatingPages2))
            return;

        try
        {
            var selected = _host.GetSelectedPageIndices();
            IReadOnlyList<int> rotated = selected.Count > 0
                ? selected.ToArray()
                : [_host.CommandTargetPageIndex]; // #1650
            foreach (var pageIndex in rotated)
            {
                _host.FreezePendingMarksOnPage(pageIndex);
                _documentService.RotatePage(pageIndex, degrees, _host.IgnoreDocumentPermissions);
            }
            _host.MarkPageOrganizationChanged();
            _history.Push(rotated.Count == 1 ? labelForOne : labelForSeveral,
                () => ApplyPageRotationAsync(rotated, 360 - degrees, Undo),
                () => ApplyPageRotationAsync(rotated, degrees, Redo));
            _logger.LogInformation("{PageCount} page(s) rotated by {Degrees} degrees", rotated.Count, degrees);

            _host.RequestPreserveReadingPosition();
            await _host.RefreshAfterDocumentMutationAsync();
        }
#pragma warning disable CA1031 // UI boundary: the failure is logged and shown to the user; nothing above catches it (#2385)
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error rotating page");
            _toastService.ShowError(Strings.FailedToRotatePage, ex.Message);
        }
#pragma warning restore CA1031
    }


    // ── Page operations (#782) — undo/redo apply clean inverses through the ──
    // low-level document mutators directly, never the recording command paths,
    // so replay cannot re-enter the history or surface confirmation dialogs.
    // Replay passes ignorePermissions: the /P assemble gate already admitted
    // the recorded operation (#1850).

    // Undo takes its change back off the unsaved count; redo puts it back (#2437).
    private const int Undo = -1;
    private const int Redo = 1;

    /// <summary>Which edit counter a replayed page operation moves, by how much, and which way.</summary>
    private readonly record struct PageChangeMark(bool RemovedPage, int Count, int Direction);

    private void Mark(PageChangeMark mark) =>
        _host.MarkPageOrganizationChanged(mark.RemovedPage, mark.Count, mark.Direction);

    private async Task ApplyPageRotationAsync(IReadOnlyList<int> pageIndices, int degrees, int direction)
    {
        foreach (var pageIndex in pageIndices)
        {
            _host.FreezePendingMarksOnPage(pageIndex);
            _documentService.RotatePage(pageIndex, degrees, ignorePermissions: true);
        }
        _host.MarkPageOrganizationChanged(direction: direction);
        await _host.RefreshAfterDocumentMutationAsync();
    }

    private async Task ApplyMovesAsync(IReadOnlyList<(int From, int To)> moves, bool ignorePermissions, int direction)
    {
        int Remap(int page) => moves.Aggregate(page, (at, m) => RemapCurrentPageAfterSingleMove(at, m.From, m.To));

        var newCurrent = Remap(_host.CurrentPageIndex);
        var selected = _host.GetSelectedPageIndices();
        foreach (var (from, to) in moves)
            _documentService.MovePage(from, to, ignorePermissions);
        using (_host.KeepNavigationHistory(Remap))
        {
            _host.CurrentPageIndex = newCurrent;
            _host.MarkPageOrganizationChanged(direction: direction);
            await _host.RefreshAfterDocumentMutationAsync();
        }
        if (selected.Count > 0)
            _host.RestoreSelectedPages(selected.Select(Remap));
    }

    private async Task MoveSelectedPagesInternalAsync(IReadOnlyList<int> indices, int delta, int direction)
    {
        var newPositions = _documentService.MovePages(indices, delta, ignorePermissions: true);
        _host.CurrentPageIndex = Math.Clamp(_host.CurrentPageIndex, 0, Math.Max(0, _documentService.PageCount - 1));
        _host.MarkPageOrganizationChanged(direction: direction);
        await _host.RefreshAfterDocumentMutationAsync();
        _host.RestoreSelectedPages(newPositions);
    }

    private async Task ReinsertPagesAsync(IReadOnlyList<(int Index, PdfPage Page)> pages, PageChangeMark mark)
    {
        var document = _documentService.GetCurrentDocument();
        if (document == null)
            return;

        // Ascending order: each insert at its original index makes room for the next.
        foreach (var (index, page) in pages)
            document.Pages.Insert(Math.Clamp(index, 0, document.PageCount), page);

        _host.CurrentPageIndex = Math.Clamp(pages.Count > 0 ? pages[0].Index : _host.CurrentPageIndex,
            0, Math.Max(0, _documentService.PageCount - 1));
        Mark(mark);
        await _host.RefreshAfterDocumentMutationAsync();
    }

    private async Task RemovePagesInternalAsync(IReadOnlyList<int> indices, PageChangeMark mark)
    {
        _documentService.RemovePages(indices, ignorePermissions: true);
        _host.CurrentPageIndex = Math.Clamp(_host.CurrentPageIndex, 0, Math.Max(0, _documentService.PageCount - 1));
        Mark(mark);
        await _host.RefreshAfterDocumentMutationAsync();
    }

    /// <summary>
    /// Snapshot the pages at <paramref name="indices"/> (original order) so a
    /// deletion can be undone by re-inserting them. RemoveAt keeps the removed
    /// page's object graph in the store, and Insert puts that same page back
    /// (not a copy), so its bookmarks, links, tags and fields survive the save (#2058).
    /// </summary>
    private IReadOnlyList<(int Index, PdfPage Page)> CapturePages(IReadOnlyList<int> indices)
    {
        var document = _documentService.GetCurrentDocument();
        var captured = new List<(int, PdfPage)>();
        if (document == null)
            return captured;

        foreach (var index in indices)
        {
            if (index >= 0 && index < document.PageCount)
                captured.Add((index, document.GetPage(index + 1)));
        }
        return captured;
    }
}
