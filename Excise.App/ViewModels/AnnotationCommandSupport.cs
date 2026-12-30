using Microsoft.Extensions.Logging;
using Excise.App.Services;
using Excise.App.Services.Host;
using Excise.Avalonia.Controls;
using Excise.Core.Document;
using Excise.Objects.Primitives;

namespace Excise.App.ViewModels;

/// <summary>
/// What every annotation command family shares: the loaded document, the /P gate's host,
/// converting a viewer rectangle to content points, writing a rectangle annotation, and
/// telling the window the document changed.
/// </summary>
internal sealed class AnnotationCommandSupport
{
    public AnnotationCommandSupport(
        ILogger logger,
        PdfDocumentService documentService,
        AnnotationWorkflowService annotationWorkflow,
        IFilePicker filePicker,
        IUserDialogService dialogService,
        ToastService toastService,
        EditHistoryService history,
        IAnnotationHost host)
    {
        Logger = logger;
        Documents = documentService;
        Workflow = annotationWorkflow;
        FilePicker = filePicker;
        Dialogs = dialogService;
        Toasts = toastService;
        History = history;
        Host = host;
    }

    public ILogger Logger { get; }
    public PdfDocumentService Documents { get; }
    public AnnotationWorkflowService Workflow { get; }
    public IFilePicker FilePicker { get; }
    public IUserDialogService Dialogs { get; }
    public ToastService Toasts { get; }
    public EditHistoryService History { get; }
    public IAnnotationHost Host { get; }

    /// <summary>
    /// The per-line rectangles of the current text selection (#2009), or null when the selection
    /// is one line or the viewer gave none: the single rectangle then stands for it. Setting
    /// <c>CurrentTextSelectionPageArea</c> drops the lines, so they are never paired with
    /// another selection's area.
    /// </summary>
    public IReadOnlyList<PdfRectangle>? CurrentTextSelectionLineRectsFor()
        => Host.CurrentTextSelectionLineRectangles.Count >= 2 ? Host.CurrentTextSelectionLineRectangles : null;

    public bool TryGetCurrentTextSelectionContentRect(out int pageNumber, out PdfRectangle contentRect)
        => TryGetContentRect(Host.CurrentTextSelectionPageArea, out pageNumber, out contentRect);

    public bool TryGetContentRect(PdfPageRect? source, out int pageNumber, out PdfRectangle contentRect)
    {
        pageNumber = 0;
        contentRect = default;

        if (source is not { Width: > 0, Height: > 0 } selectionArea)
            return false;

        var document = Documents.GetCurrentDocument();
        if (document == null ||
            selectionArea.PageNumber < 1 ||
            selectionArea.PageNumber > document.PageCount)
        {
            return false;
        }

        var page = document.GetPage(selectionArea.PageNumber);
        var normalized = PdfCoordinateMapper
            .ToContentPoints(page, selectionArea)
            .ToPdfRectangle()
            .Normalize();

        if (normalized.Width <= 0 || normalized.Height <= 0)
            return false;

        pageNumber = selectionArea.PageNumber;
        contentRect = normalized;
        return true;
    }

    public async Task CommitRectAnnotationAsync(
        AnnotationRectRequest request,
        string failureDescription)
    {
        try
        {
            var result = Workflow.AddRect(request);
            await MarkAnnotationChangedAsync(result.Request.PageNumber, result.SuccessMessage);
            Host.RecordAnnotationAdd(
                result.HistoryDescription,
                result.Request.PageNumber,
                result.Annotation,
                () => Workflow.ReplayRect(result.Request));
        }
#pragma warning disable CA1031 // UI boundary: the failure is logged and shown to the user; nothing above catches it (#2385)
        catch (Exception ex)
        {
            Logger.LogError(ex, "Error adding {Kind} annotation", request.Kind);
            Toasts.ShowError(UiText.Format(Strings.FailedToAdd, failureDescription), ex.Message);
        }
#pragma warning restore CA1031
    }

    public Task MarkAnnotationChangedAsync(int pageNumber, string toastMessage)
    {
        Host.MarkAnnotationEdited(pageNumber);
        Toasts.ShowSuccess(toastMessage);
        return Task.CompletedTask;
    }
}
