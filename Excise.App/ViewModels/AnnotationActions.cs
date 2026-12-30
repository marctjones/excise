using System;
using System.Reactive;
using Microsoft.Extensions.Logging;
using Excise.App.Services;
using Excise.App.Services.Host;
using Excise.Avalonia.Controls;
using Excise.Core.Document;
using Excise.Objects.Primitives;
using ReactiveUI;

namespace Excise.App.ViewModels;

/// <summary>
/// The annotation commands that add or delete an annotation: markup from a text selection,
/// shapes, text boxes (typed on the page, #2455) and stamps from a dragged rectangle, paths from
/// a drawn stroke, a note on the text selection, and deleting an annotation, each undoable.
/// </summary>
/// <remarks>
/// Split out of <c>MainWindowViewModel</c> (#2150): the window's view-model keeps forwarding
/// members with the same names, so XAML bindings, the macOS menu and tests are unchanged. This
/// class reaches the rest of the app only through <see cref="IAnnotationHost"/>. Which kind a gesture
/// becomes is the armed tool's (<see cref="AnnotationToolModes"/>); the window passes it in.
/// Each command family has its own owner; this type keeps the names the window already binds.
/// </remarks>
internal sealed class AnnotationActions : ViewModelBase, Services.ISaveParticipant
{
    private readonly PdfDocumentService _documentService;
    private readonly TextMarkupAnnotationActions _markup;
    private readonly ShapeAnnotationActions _shapes;
    private readonly FreeTextAnnotationActions _freeText;
    private readonly StampAnnotationActions _stamps;
    private readonly PathAnnotationActions _paths;
    private readonly NoteAnnotationActions _notes;
    private readonly AnnotationLifetimeActions _lifetime;

    public AnnotationActions(
        ILogger logger,
        PdfDocumentService documentService,
        AnnotationWorkflowService annotationWorkflow,
        IFilePicker filePicker,
        IUserDialogService dialogService,
        ToastService toastService,
        EditHistoryService history,
        IAnnotationHost host)
    {
        _documentService = documentService;
        var support = new AnnotationCommandSupport(
            logger, documentService, annotationWorkflow, filePicker, dialogService, toastService, history, host);
        _markup = new TextMarkupAnnotationActions(support);
        _shapes = new ShapeAnnotationActions(support);
        _freeText = new FreeTextAnnotationActions(support, _shapes);
        _stamps = new StampAnnotationActions(support, _shapes);
        _paths = new PathAnnotationActions(support);
        _notes = new NoteAnnotationActions(support);
        _lifetime = new AnnotationLifetimeActions(support);
        _freeText.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(FreeTextAnnotationActions.FreeTextEditor))
                this.RaisePropertyChanged(nameof(FreeTextEditor));
        };
        AddHighlightAnnotationFromSelectionCommand = ReactiveCommand.CreateFromTask(AddHighlightAnnotationFromSelectionAsync);
        AddUnderlineAnnotationFromSelectionCommand = ReactiveCommand.CreateFromTask(AddUnderlineAnnotationFromSelectionAsync);
        AddStrikeOutAnnotationFromSelectionCommand = ReactiveCommand.CreateFromTask(AddStrikeOutAnnotationFromSelectionAsync);
        AddSquigglyAnnotationFromSelectionCommand = ReactiveCommand.CreateFromTask(AddSquigglyAnnotationFromSelectionAsync);
        AddSquareAnnotationFromDragCommand = ReactiveCommand.CreateFromTask(AddSquareAnnotationFromDragAsync);
        AddCircleAnnotationFromDragCommand = ReactiveCommand.CreateFromTask(AddCircleAnnotationFromDragAsync);
        AddFreeTextAnnotationFromDragCommand = ReactiveCommand.CreateFromTask(AddFreeTextAnnotationFromDragAsync);
        AddStampAnnotationFromDragCommand = ReactiveCommand.CreateFromTask<string>(AddStampAnnotationFromDragAsync);
        AddImageStampAnnotationFromDragCommand = ReactiveCommand.CreateFromTask(() => AddImageStampAnnotationFromDragAsync(null));
        AnnotationLockToggleRequestedCommand = ReactiveCommand.CreateFromTask<AnnotationLockToggleRequestedEventArgs>(
            e => ToggleAnnotationLockAsync(e.PageNumber, e.Annotation));
    }

    public ReactiveCommand<Unit, Unit> AddHighlightAnnotationFromSelectionCommand { get; }

    public ReactiveCommand<Unit, Unit> AddUnderlineAnnotationFromSelectionCommand { get; }

    public ReactiveCommand<Unit, Unit> AddStrikeOutAnnotationFromSelectionCommand { get; }

    public ReactiveCommand<Unit, Unit> AddSquigglyAnnotationFromSelectionCommand { get; }

    public ReactiveCommand<Unit, Unit> AddSquareAnnotationFromDragCommand { get; }

    public ReactiveCommand<Unit, Unit> AddCircleAnnotationFromDragCommand { get; }

    public ReactiveCommand<Unit, Unit> AddFreeTextAnnotationFromDragCommand { get; }

    public ReactiveCommand<string, Unit> AddStampAnnotationFromDragCommand { get; }

    public ReactiveCommand<Unit, Unit> AddImageStampAnnotationFromDragCommand { get; }

    /// <summary>Lock or unlock an annotation from its lock badge on the page (#2508).</summary>
    public ReactiveCommand<AnnotationLockToggleRequestedEventArgs, Unit> AnnotationLockToggleRequestedCommand { get; }

    internal const double DefaultStickyNoteWidth = NoteAnnotationActions.DefaultStickyNoteWidth;
    internal const double DefaultStickyNoteHeight = NoteAnnotationActions.DefaultStickyNoteHeight;

    public Task AddHighlightAnnotationFromSelectionAsync() => _markup.AddHighlightAnnotationFromSelectionAsync();

    public Task AddUnderlineAnnotationFromSelectionAsync() => _markup.AddUnderlineAnnotationFromSelectionAsync();

    public Task AddStrikeOutAnnotationFromSelectionAsync() => _markup.AddStrikeOutAnnotationFromSelectionAsync();

    public Task AddSquigglyAnnotationFromSelectionAsync() => _markup.AddSquigglyAnnotationFromSelectionAsync();

    public Task AddSquareAnnotationFromDragAsync() => _shapes.AddSquareAnnotationFromDragAsync();

    public Task AddCircleAnnotationFromDragAsync() => _shapes.AddCircleAnnotationFromDragAsync();

    internal const double DefaultFreeTextFontSize = FreeTextAnnotationActions.DefaultFreeTextFontSize;

    /// <inheritdoc cref="FreeTextAnnotationActions.FreeTextEditor"/>
    public FreeTextEditorViewModel? FreeTextEditor => _freeText.FreeTextEditor;

    public Task AddFreeTextAnnotationFromDragAsync() => _freeText.AddFreeTextAnnotationFromDragAsync();

    internal void OpenFreeTextEditor(int pageNumber, PdfRectangle rect, string typed)
        => _freeText.OpenFreeTextEditor(pageNumber, rect, typed);

    public Task CommitOpenFreeTextEditorAsync() => _freeText.CommitOpenFreeTextEditorAsync();

    internal PlacementRequest PlacementForText(string text) => _freeText.PlacementForText(text);

    internal static PdfRectangle FitFreeTextRect(PdfRectangle rect, string text)
        => FreeTextAnnotationActions.FitFreeTextRect(rect, text);

    /// <summary>
    /// A save writes the text box being typed (#2455), so pressing Save without clicking away
    /// keeps the text. The editor closes: the box is now an ordinary annotation.
    /// </summary>
    bool Services.ISaveParticipant.PrepareForSave(PdfDocument document) => FlushOpenFreeTextEditor();

    void Services.ISaveParticipant.SaveCommitted() { }

    /// <summary>The written box is an ordinary annotation edit: it stays in the document, unsaved.</summary>
    bool Services.ISaveParticipant.SaveFailed() => false;

    public bool FlushOpenFreeTextEditor() => _freeText.FlushOpenFreeTextEditor();

    public Task AddStampAnnotationFromDragAsync(string stampName) => _stamps.AddStampAnnotationFromDragAsync(stampName);

    public Task OnAnnotationPathDrawnAsync(
        IReadOnlyList<IReadOnlyList<(double X, double Y)>> strokes, int pageNumber, PathAnnotationKind kind)
        => _paths.OnAnnotationPathDrawnAsync(strokes, pageNumber, kind);

    public static IReadOnlyList<string> StandardStampNames => StampAnnotationActions.StandardStampNames;

    public void SetImageStampPathProviderForTests(Func<Task<string?>>? provider)
        => _stamps.SetImageStampPathProviderForTests(provider);

    public string? StagedImageStampName => _stamps.StagedImageStampName;

    public Task<bool> StageImageStampAsync() => _stamps.StageImageStampAsync();

    public Task AddImageStampAnnotationFromDragAsync(string? imagePathOverride = null)
        => _stamps.AddImageStampAnnotationFromDragAsync(imagePathOverride);

    public Task AddStickyNoteAnnotationAsync(string contents) => _notes.AddStickyNoteAnnotationAsync(contents);

    public bool TryGetNewStickyNoteAnchor(out int pageNumber, out double pdfX, out double pdfY)
        => _notes.TryGetNewStickyNoteAnchor(out pageNumber, out pdfX, out pdfY);

    /// <summary>
    /// Called by MainWindow when the viewer raises ShapeAnnotationRectDrawn —
    /// the user finished dragging a rect in <see cref="InteractionMode.ShapeAnnotation"/>
    /// mode. Dispatches to whichever Add*FromDrag method <paramref name="kind"/>
    /// selects; that method's own guard dialog ("Drag a box...")
    /// cannot fire here since the rect this call stages is, by construction,
    /// always present.
    /// </summary>
    public async Task OnShapeAnnotationRectDrawnAsync(
        PdfRectangle rect, int pageNumber, ShapeAnnotationKind kind, string? stagedStampName)
    {
        if (!_documentService.IsDocumentLoaded)
            return;

        _shapes.StageShapeAnnotationArea(pageNumber, rect);
        try
        {
            switch (kind)
            {
                case ShapeAnnotationKind.Square:
                    await AddSquareAnnotationFromDragAsync();
                    break;
                case ShapeAnnotationKind.Circle:
                    await AddCircleAnnotationFromDragAsync();
                    break;
                case ShapeAnnotationKind.FreeText:
                    await AddFreeTextAnnotationFromDragAsync();
                    break;
                case ShapeAnnotationKind.Stamp:
                    if (!string.IsNullOrWhiteSpace(stagedStampName))
                        await AddStampAnnotationFromDragAsync(stagedStampName!);
                    break;
                case ShapeAnnotationKind.ImageStamp:
                    await AddImageStampAnnotationFromDragAsync();
                    break;
            }
        }
        finally
        {
            _shapes.ClearShapeAnnotationArea();
        }
    }

    public void StageShapeAnnotationRectForTests(PdfPageRect viewerArea)
        => _shapes.StageShapeAnnotationRectForTests(viewerArea);

    public Task ToggleAnnotationLockAsync(int pageNumber, PdfAnnotation annotation)
        => _lifetime.ToggleAnnotationLockAsync(pageNumber, annotation);

    public Task DeleteAnnotationAsync(int pageNumber, PdfAnnotation annotation, string? undoName = null)
        => _lifetime.DeleteAnnotationAsync(pageNumber, annotation, undoName);
}
