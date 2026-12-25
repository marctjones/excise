using Microsoft.Extensions.Logging;
using Excise.App.Services;
using Excise.App.Services.Host;
using Excise.Avalonia.Controls;
using Excise.Core.Document;
using Excise.Core.Primitives;
using Excise.Core.Encryption;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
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
/// class reaches the window only through <see cref="IAnnotationHost"/>. Which kind a gesture
/// becomes is the armed tool's (<see cref="AnnotationToolModes"/>); the window passes it in.
/// </remarks>
internal sealed class AnnotationActions : ViewModelBase, Services.ISaveParticipant
{
    private readonly ILogger _logger;
    private readonly PdfDocumentService _documentService;
    private readonly AnnotationWorkflowService _annotationWorkflow;
    private readonly IFilePicker _filePicker;
    private readonly IUserDialogService _dialogService;
    private readonly ToastService _toastService;
    private readonly EditHistoryService _history;
    private readonly IAnnotationHost _host;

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
        _logger = logger;
        _documentService = documentService;
        _annotationWorkflow = annotationWorkflow;
        _filePicker = filePicker;
        _dialogService = dialogService;
        _toastService = toastService;
        _history = history;
        _host = host;
    }

    /// <summary>
    /// Default post-it card size in PDF points (#1794) — a real note-sized
    /// card, not the old ~17pt icon (<see cref="PdfAnnotation.TextIconSize"/>,
    /// still used only as the fallback for a genuinely degenerate/undersized
    /// /Rect — see <c>SkiaRenderer.RenderDefaultAppearance</c>).
    /// </summary>
    internal const double DefaultStickyNoteWidth = 200.0;
    internal const double DefaultStickyNoteHeight = 150.0;

    public async Task AddHighlightAnnotationFromSelectionAsync()
    {
        if (!_documentService.IsDocumentLoaded)
            return;

        // #642: /P bit 6 gates adding/modifying annotations.
        if (!_host.EnsureDocumentPermission(DocumentAction.Annotate, "Adding a highlight annotation"))
        {
            return;
        }

        // #1623: this message IS reachable, despite the command being
        // IsEnabled-bound to HasTextSelection. That property asks only for a
        // sized selection area and non-empty text; TryGetContentRect asks for
        // more — a loaded document and a page number still within its page
        // count. Remove pages while a selection is held and the command is
        // enabled while the guard fires. Keep the message; it is a toast,
        // since there is nothing to answer (#2459).
        if (!TryGetCurrentTextSelectionContentRect(out var pageNumber, out var contentRect))
        {
            _toastService.ShowInfo("Select text before adding a highlight.");
            return;
        }

        var contents = string.IsNullOrWhiteSpace(_host.SelectedText)
            ? "Highlight"
            : _host.SelectedText.Trim();

        await CommitRectAnnotationAsync(
            new AnnotationRectRequest(
                AnnotationRectKind.Highlight,
                pageNumber,
                contentRect,
                contents,
                LineRects: CurrentTextSelectionLineRectsFor()),
            "highlight");
    }

    /// <summary>
    /// Underline, StrikeOut and Squiggly from the current text selection (#912).
    ///
    /// Core has been able to author all three since the annotation-authoring
    /// work landed; nothing in the app could reach them, so 13 of 15 authorable
    /// subtypes were unreachable. These three are the cheap ones: they reuse the
    /// SAME gesture Highlight already uses — select text, invoke — so no new
    /// input handling is involved.
    ///
    /// THE VIEWER MIRROR IS NOT OPTIONAL. A document is open TWICE — the
    /// save document (<c>_documentService</c>) and the viewer document
    /// (<c>_pdfCoreDocument</c>), loaded as two separate PdfDocument instances
    /// by LoadDocumentInstancesAsync. Authoring onto the save document alone
    /// puts the annotation in the saved FILE while leaving the screen
    /// unchanged: the user clicks "Add Underline", sees nothing happen, and
    /// only finds the underline after saving and reopening. So each of these
    /// takes a second delegate that repeats the authoring on the viewer
    /// document, exactly as the Highlight path has always done.
    ///
    /// A file-only test cannot see that gap — both halves save identically.
    /// TextMarkupAnnotationCommandTests therefore asserts on
    /// <c>PdfCoreDocument</c> BEFORE saving.
    /// </summary>
    private async Task AddTextMarkupFromSelectionAsync(
        string kind,
        AnnotationRectKind annotationKind)
    {
        if (!_documentService.IsDocumentLoaded)
            return;

        // #642: /P bit 6 gates adding/modifying annotations — same gate as
        // Highlight, and it must not be skipped just because this path is new.
        if (!_host.EnsureDocumentPermission(DocumentAction.Annotate, $"Adding a {kind} annotation"))
        {
            return;
        }

        if (!TryGetCurrentTextSelectionContentRect(out var pageNumber, out var contentRect))
        {
            _toastService.ShowInfo($"Select text before adding a {kind.ToLowerInvariant()}.");
            return;
        }

        var contents = string.IsNullOrWhiteSpace(_host.SelectedText) ? kind : _host.SelectedText.Trim();

        await CommitRectAnnotationAsync(
            new AnnotationRectRequest(
                annotationKind, pageNumber, contentRect, contents,
                LineRects: CurrentTextSelectionLineRectsFor()),
            kind.ToLowerInvariant());
    }

    /// <summary>
    /// The per-line rectangles of the current text selection (#2009), or null when the selection
    /// is one line or the viewer gave none: the single rectangle then stands for it. Setting
    /// <c>CurrentTextSelectionPageArea</c> drops the lines, so they are never paired with
    /// another selection's area.
    /// </summary>
    private IReadOnlyList<PdfRectangle>? CurrentTextSelectionLineRectsFor()
        => _host.CurrentTextSelectionLineRectangles.Count >= 2 ? _host.CurrentTextSelectionLineRectangles : null;

    public Task AddUnderlineAnnotationFromSelectionAsync() =>
        AddTextMarkupFromSelectionAsync("Underline", AnnotationRectKind.Underline);

    public Task AddStrikeOutAnnotationFromSelectionAsync() =>
        AddTextMarkupFromSelectionAsync("StrikeOut", AnnotationRectKind.StrikeOut);

    public Task AddSquigglyAnnotationFromSelectionAsync() =>
        AddTextMarkupFromSelectionAsync("Squiggly", AnnotationRectKind.Squiggly);

    /// <summary>
    /// Square and Circle from the drag rectangle (#912's second row).
    ///
    /// Core has been able to author both since the annotation-authoring work
    /// landed, and `AnnotationWorkflowService` already exposed them — only the
    /// command wiring was missing, exactly as with the text-markup row.
    ///
    /// The gesture is the REDACTION BOX drag, reused. That is deliberate: it is
    /// the one rectangle gesture the app already implements, so no new input
    /// handling is involved. A user draws a box and chooses what it becomes.
    ///
    /// The viewer mirror is mandatory here for the same reason as the text
    /// markup — see AddTextMarkupFromSelectionAsync. Without it the shape lands
    /// in the saved file and never appears on screen.
    /// </summary>
    private async Task AddShapeFromDragAsync(
        string kind,
        AnnotationRectKind annotationKind)
    {
        if (!_documentService.IsDocumentLoaded)
            return;

        // #642: /P bit 6 gates adding or modifying annotations.
        if (!_host.EnsureDocumentPermission(DocumentAction.Annotate, $"Adding a {kind} annotation"))
        {
            return;
        }

        if (!TryGetCurrentShapeContentRect(out var pageNumber, out var contentRect))
        {
            _toastService.ShowInfo($"Drag a box on the page before adding a {kind.ToLowerInvariant()}.");
            return;
        }

        await CommitRectAnnotationAsync(
            new AnnotationRectRequest(annotationKind, pageNumber, contentRect, kind),
            kind.ToLowerInvariant());
    }

    public Task AddSquareAnnotationFromDragAsync() =>
        AddShapeFromDragAsync("Square", AnnotationRectKind.Square);

    public Task AddCircleAnnotationFromDragAsync() =>
        AddShapeFromDragAsync("Circle", AnnotationRectKind.Circle);

    /// <summary>The font size, in points, of a text box typed on the page.</summary>
    internal const double DefaultFreeTextFontSize = 12;

    private FreeTextEditorViewModel? _freeTextEditor;

    /// <summary>
    /// The text box being typed on the page, or null (#2455). Bound by MainWindow's
    /// <c>FreeTextEditorHost</c>, which collapses while this is null.
    /// </summary>
    public FreeTextEditorViewModel? FreeTextEditor
    {
        get => _freeTextEditor;
        private set => this.RaiseAndSetIfChanged(ref _freeTextEditor, value);
    }

    /// <summary>
    /// A FreeText annotation from the dragged rectangle (#934 row A), typed on the page (#2455).
    /// </summary>
    /// <remarks>
    /// The drag opens an editor over the box with a caret in it, the way Preview, Acrobat Reader
    /// and Okular do; the annotation is written when the user clicks away or presses Escape
    /// (<see cref="FreeTextEditorViewModel.CommitCommand"/>), and a box left empty is discarded.
    /// <paramref name="contentsOverride"/> writes the annotation at once: the automation path,
    /// which has no one to type.
    /// </remarks>
    public async Task AddFreeTextAnnotationFromDragAsync(string? contentsOverride = null)
    {
        if (!_documentService.IsDocumentLoaded)
            return;

        // #642: /P bit 6 gates adding or modifying annotations.
        if (!_host.EnsureDocumentPermission(DocumentAction.Annotate, "Adding a free-text annotation"))
        {
            return;
        }

        if (!TryGetCurrentShapeContentRect(out var pageNumber, out var contentRect))
        {
            _toastService.ShowInfo("Drag a box on the page before adding a text box.");
            return;
        }

        if (contentsOverride != null)
        {
            await CommitFreeTextAsync(pageNumber, contentRect, contentsOverride);
            return;
        }

        // One box is typed at a time: a box still open is finished first.
        await CommitOpenFreeTextEditorAsync();

        OpenFreeTextEditor(pageNumber, contentRect, string.Empty);
    }

    /// <summary>Open the editor over a box; a recovered document opens it with the text typed so far (#2664).</summary>
    internal void OpenFreeTextEditor(int pageNumber, PdfRectangle rect, string typed)
    {
        FreeTextEditorViewModel? editor = null;
        editor = new FreeTextEditorViewModel(
            pageNumber, rect, DefaultFreeTextFontSize,
            text => CommitFreeTextEditorAsync(editor!, text))
        {
            Text = typed,
        };
        FreeTextEditor = editor;
    }

    /// <summary>
    /// Ends editing of the open text box, if any: writes it, or discards it when empty.
    /// MainWindow's light-dismiss handler calls this for a press outside the editor.
    /// </summary>
    public Task CommitOpenFreeTextEditorAsync() =>
        FreeTextEditor is { } editor ? CommitFreeTextEditorAsync(editor, editor.Text) : Task.CompletedTask;

    private async Task CommitFreeTextEditorAsync(FreeTextEditorViewModel editor, string text)
    {
        // Escape and the click-away that follows it both arrive; only the first one writes.
        if (!ReferenceEquals(FreeTextEditor, editor))
            return;

        FreeTextEditor = null;
        await CommitFreeTextAsync(editor.PageNumber, editor.Rect, text);
    }

    private async Task CommitFreeTextAsync(int pageNumber, PdfRectangle rect, string contents)
    {
        // A FreeText box with no text is not a useful annotation: an empty box is one the user
        // backed out of.
        if (string.IsNullOrWhiteSpace(contents))
            return;

        await CommitRectAnnotationAsync(
            new AnnotationRectRequest(
                AnnotationRectKind.FreeText,
                pageNumber,
                FitFreeTextRect(rect, contents.Trim()),
                contents.Trim(),
                FontSize: DefaultFreeTextFontSize),
            "text box");
    }

    /// <summary>The size of the text placed last, in points, while Excise is open.</summary>
    private static double _placedTextSize = DefaultFreeTextFontSize;

    /// <summary>
    /// Text that has been typed already, to put down with the click-to-place frame (#2693): one line for each
    /// typed, wrapped when longer than <c>widest</c>. Making the frame larger makes the text larger.
    /// </summary>
    internal PlacementRequest PlacementForText(string text)
    {
        const double widest = 400, padding = 2; // the padding AddFreeTextAnnotation has
        text = text.Trim();
        var size = _placedTextSize;
        var font = Excise.Core.Graphics.PdfFont.Helvetica(size);
        var longest = text.ReplaceLineEndings("\n").Split('\n').Max(font.MeasureWidth);
        // A little to spare, or a rounding after resizing could wrap the longest line.
        var width = Math.Min(widest, (longest * 1.01) + (2 * padding) + 1);
        var height = Excise.Core.Document.PdfAnnotationAuthoring.FreeTextHeightToFit(text, width, size);

        using var sample = PdfDocument.CreateNew();
        sample.Pages.AddBlank(width, height);
        sample.AddFreeTextAnnotation(1, new PdfRectangle(0, 0, width, height), text, fontSize: size);
        var used = size;
        return new PlacementRequest("text", SignaturePictures.ToPreview(sample.GetPage(1)), width, height,
            (page, rect) => _ = CommitRectAnnotationAsync(
                new AnnotationRectRequest(
                    AnnotationRectKind.FreeText, page, rect, text, text, FontSize: used, KeepUpright: true),
                "text"))
        {
            SizeUsed = (placed, _) => _placedTextSize = used = size * placed / width,
        };
    }

    /// <summary>
    /// The dragged box, grown downward when the typed text needs more lines than it holds
    /// (#2455): the saved appearance clips at the box, and the editor grows the same way while
    /// typing. The top edge, where the text starts, stays where it was dragged.
    /// </summary>
    internal static PdfRectangle FitFreeTextRect(PdfRectangle rect, string text)
    {
        var box = rect.Normalize();
        var needed = Excise.Core.Document.PdfAnnotationAuthoring.FreeTextHeightToFit(
            text, box.Width, DefaultFreeTextFontSize);
        return needed <= box.Height ? box : box with { Bottom = box.Top - needed };
    }

    /// <summary>
    /// A save writes the text box being typed (#2455), so pressing Save without clicking away
    /// keeps the text. The editor closes: the box is now an ordinary annotation.
    /// </summary>
    bool Services.ISaveParticipant.PrepareForSave(PdfDocument document) => FlushOpenFreeTextEditor();

    void Services.ISaveParticipant.SaveCommitted() { }

    /// <summary>The written box is an ordinary annotation edit: it stays in the document, unsaved.</summary>
    bool Services.ISaveParticipant.SaveFailed() => false;

    /// <summary>Synchronous <see cref="CommitOpenFreeTextEditorAsync"/> for the save path.</summary>
    /// <returns>Whether a box was written, so the document differs from the pages drawn.</returns>
    public bool FlushOpenFreeTextEditor()
    {
        var editor = FreeTextEditor;
        if (editor == null)
            return false;

        FreeTextEditor = null;
        if (string.IsNullOrWhiteSpace(editor.Text))
            return false;

        try
        {
            var result = _annotationWorkflow.AddRect(new AnnotationRectRequest(
                AnnotationRectKind.FreeText, editor.PageNumber, FitFreeTextRect(editor.Rect, editor.Text.Trim()),
                editor.Text.Trim(), FontSize: DefaultFreeTextFontSize));
            _host.MarkAnnotationEdited();
            _host.RecordAnnotationAdd(
                result.HistoryDescription,
                result.Request.PageNumber,
                result.Annotation,
                () => _annotationWorkflow.ReplayRect(result.Request));
            return true;
        }
        catch (Exception ex) when (Excise.Core.ExceptionPolicy.IsRecoverable(ex))
        {
            _logger.LogError(ex, "Error writing the open text box before save");
            return false;
        }
    }

    /// <summary>
    /// Standard rubber stamp from the drag rectangle (#934 row B).
    ///
    /// Takes the stamp NAME as a parameter rather than having fifteen commands:
    /// the menu offers the fixed set, and one command id serves automation.
    /// Core validates the name against ISO 32000-1 Table 181 and throws on
    /// anything else, so an invalid name is reported rather than silently
    /// producing a nameless stamp.
    /// </summary>
    public async Task AddStampAnnotationFromDragAsync(string stampName)
    {
        if (!_documentService.IsDocumentLoaded)
            return;

        // #642: /P bit 6 gates adding or modifying annotations.
        if (!_host.EnsureDocumentPermission(DocumentAction.Annotate, "Adding a stamp annotation"))
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(stampName))
            return;

        if (!TryGetCurrentShapeContentRect(out var pageNumber, out var contentRect))
        {
            _toastService.ShowInfo("Drag a box on the page before adding a stamp.");
            return;
        }

        var name = stampName.Trim();
        await CommitRectAnnotationAsync(
            new AnnotationRectRequest(
                AnnotationRectKind.Stamp,
                pageNumber,
                contentRect,
                name),
            "stamp");
    }

    /// <summary>
    /// Called by MainWindow when the viewer raises AnnotationPathDrawn — the
    /// user has drawn a free-form stroke on the page (#934 D).
    ///
    /// The points arrive already in PDF content coordinates: the control
    /// converts them through the same mapper the redaction drag uses, so there
    /// is no second DIP→content transform here to drift out of step with it.
    /// </summary>
    public async Task OnAnnotationPathDrawnAsync(
        IReadOnlyList<IReadOnlyList<(double X, double Y)>> strokes, int pageNumber, PathAnnotationKind kind)
    {
        if (!_documentService.IsDocumentLoaded || strokes == null || strokes.Count == 0)
            return;

        // #642: /P bit 6 gates adding or modifying annotations.
        if (!_host.EnsureDocumentPermission(DocumentAction.Annotate, "Adding an ink annotation"))
        {
            return;
        }

        // A click on the first corner closes the shape; /Vertices does not repeat it.
        if (kind == PathAnnotationKind.Polygon && strokes[0] is { Count: > 3 } corners && corners[0] == corners[^1])
            strokes = [corners.Take(corners.Count - 1).ToList()];

        try
        {
            var request = new AnnotationPathRequest(
                ToWorkflowPathKind(kind),
                pageNumber,
                strokes);
            var result = _annotationWorkflow.AddPath(request);
            if (!result.WasAdded)
            {
                if (result.ValidationMessage is not null)
                {
                    await _dialogService.ShowMessageAsync(
                        "Add Polygon",
                        result.ValidationMessage);
                }
                return;
            }

            await MarkAnnotationChangedAsync(result.SuccessMessage);
            _host.RecordAnnotationAdd(
                result.HistoryDescription,
                result.Request.PageNumber,
                result.Annotation!,
                () => _annotationWorkflow.ReplayPath(result.Request));
        }
#pragma warning disable CA1031 // UI boundary: the failure is logged and shown to the user; nothing above catches it (#2385)
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error adding {Kind} annotation", kind);
            _toastService.ShowError($"Failed to add {kind.ToString().ToLowerInvariant()}", ex.Message);
        }
#pragma warning restore CA1031
    }

    private static AnnotationPathKind ToWorkflowPathKind(PathAnnotationKind kind) => kind switch
    {
        PathAnnotationKind.Line => AnnotationPathKind.Line,
        PathAnnotationKind.Arrow => AnnotationPathKind.Arrow,
        PathAnnotationKind.Polygon => AnnotationPathKind.Polygon,
        PathAnnotationKind.PolyLine => AnnotationPathKind.PolyLine,
        _ => AnnotationPathKind.Ink
    };

    /// <summary>The stamp names the menu offers — Core's standard set (#934).</summary>
    public static IReadOnlyList<string> StandardStampNames =>
        PdfAnnotationAuthoring.StandardStampNames;

    // Test seam mirroring SetRedactedSavePathProviderForTests: headless UI tests
    // have no desktop lifetime and no interactive picker, so the real command
    // would bail before the authoring path runs. Every step after path
    // resolution — decode, author, mirror, record — runs unchanged.
    private Func<Task<string?>>? _imageStampPathProviderForTests;

    public void SetImageStampPathProviderForTests(Func<Task<string?>>? provider)
        => _imageStampPathProviderForTests = provider;

    // #2494: the image chosen when the tool was armed. Every box dragged while it stays armed
    // places this image, so a signature can go on several pages without picking it again.
    private string? _stagedImageStampPath;

    /// <summary>The file name of the image the armed Image Stamp tool places, or null.</summary>
    public string? StagedImageStampName =>
        _stagedImageStampPath is null ? null : System.IO.Path.GetFileName(_stagedImageStampPath);

    /// <summary>
    /// #2494: Image Stamp asks for the image before the tool is armed, not after the first box.
    /// Returns false when the picker is cancelled or the file is not an image the viewer reads,
    /// and the tool then stays unarmed.
    /// </summary>
    public async Task<bool> StageImageStampAsync()
    {
        var path = await ResolveImageStampPathAsync();
        if (string.IsNullOrWhiteSpace(path))
            return false;
        if (!ImageStampDecoder.TryDecode(path!, out _))
        {
            await ShowUnreadableImageAsync(path!);
            return false;
        }
        _stagedImageStampPath = path;
        return true;
    }

    private Task ShowUnreadableImageAsync(string path) =>
        _dialogService.ShowMessageAsync(
            "Add Image Stamp",
            $"“{System.IO.Path.GetFileName(path)}” isn't an image Excise can read. " +
            "Choose a PNG, JPEG or similar picture.");

    /// <summary>
    /// Image stamp from the drag rectangle plus a file picker (#934 row C) —
    /// signature placement, in practice.
    ///
    /// Core takes raw RGB, so the image is decoded here rather than in the
    /// service: SkiaSharp already ships with the app for rendering, and keeping
    /// the decode at the UI boundary means Core never grows an image-format
    /// dependency for an annotation feature.
    ///
    /// One-shot picker by design. A persisted stamp library is the obvious next
    /// want for a signature placed repeatedly, and is deliberately not built
    /// here — it is storage surface, not wiring.
    /// </summary>
    public async Task AddImageStampAnnotationFromDragAsync(string? imagePathOverride = null)
    {
        if (!_documentService.IsDocumentLoaded)
            return;

        // #642: /P bit 6 gates adding or modifying annotations.
        if (!_host.EnsureDocumentPermission(DocumentAction.Annotate, "Adding an image stamp"))
        {
            return;
        }

        if (!TryGetCurrentShapeContentRect(out var pageNumber, out var contentRect))
        {
            _toastService.ShowInfo("Drag a box on the page before adding an image stamp.");
            return;
        }

        var path = imagePathOverride ?? _stagedImageStampPath ?? await ResolveImageStampPathAsync();
        if (string.IsNullOrWhiteSpace(path))
            return;                                  // cancelled picker

        try
        {
            if (!ImageStampDecoder.TryDecode(path!, out var image))
            {
                await ShowUnreadableImageAsync(path!);
                return;
            }

            // A scan or photo of a signature on white paper: offer to drop the paper, keeping the ink.
            if (ImageStampDecoder.LooksLikeInkOnWhite(image) &&
                await _dialogService.ShowConfirmAsync(
                    "Add Image Stamp",
                    "This image has a white background. Make the white transparent so only the ink shows on the page?"))
            {
                image = ImageStampDecoder.RemoveLightBackground(image);
            }

            // Keep the picture's proportions inside the dragged box instead of stretching it to fill it.
            var placed = ImageStampDecoder.FitInside(contentRect, image.Width, image.Height);
            var (rgb, alpha, w, h) = (image.Rgb, image.Alpha, image.Width, image.Height);

            var annotation = _annotationWorkflow.AddImageStamp(
                pageNumber,
                placed,
                rgb,
                w,
                h,
                alphaPixels: alpha);
            await MarkAnnotationChangedAsync("Image stamp added");
            _host.RecordAnnotationAdd("Add image stamp", pageNumber, annotation,
                () => _annotationWorkflow.AddImageStamp(pageNumber, placed, rgb, w, h, alphaPixels: alpha));
        }
#pragma warning disable CA1031 // UI boundary: the failure is logged and shown to the user; nothing above catches it (#2385)
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error adding image stamp annotation");
            _toastService.ShowError("Failed to add image stamp", ex.Message);
        }
#pragma warning restore CA1031
    }

    private async Task<string?> ResolveImageStampPathAsync()
    {
        if (_imageStampPathProviderForTests != null)
            return await _imageStampPathProviderForTests();

        var files = await _filePicker.OpenFilesAsync(new OpenFilesRequest
        {
            Title = "Choose a stamp image",
            AllowMultiple = false,
            Filters = new[] { FilePickerFilters.Images },
        });

        return files.Count == 0 ? null : files[0];
    }

    /// <summary>
    /// Adds a sticky note holding <paramref name="contents"/> at once: the automation path, and
    /// tests. The Add Note command opens an empty card instead (#2455), anchored by
    /// <see cref="TryGetNewStickyNoteAnchor"/>.
    /// </summary>
    public async Task AddStickyNoteAnnotationAsync(string contents)
    {
        if (!_documentService.IsDocumentLoaded)
            return;

        // #642: /P bit 6 gates adding/modifying annotations.
        if (!_host.EnsureDocumentPermission(DocumentAction.Annotate, "Adding a sticky note"))
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(contents))
            return;

        try
        {
            var pageNumber = _host.CurrentPageIndex + 1;
            var contentRect = TryGetCurrentTextSelectionContentRect(out var selectionPageNumber, out var selectionRect)
                ? selectionRect
                : GetDefaultStickyNoteRect(pageNumber);

            if (selectionPageNumber > 0)
                pageNumber = selectionPageNumber;

            await CommitRectAnnotationAsync(
                new AnnotationRectRequest(
                    AnnotationRectKind.TextNote,
                    pageNumber,
                    contentRect,
                    contents.Trim()),
                "sticky note");
        }
#pragma warning disable CA1031 // UI boundary: the failure is logged and shown to the user; nothing above catches it (#2385)
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error adding sticky-note annotation");
            _toastService.ShowError("Failed to add sticky note", ex.Message);
        }
#pragma warning restore CA1031
    }

    /// <summary>
    /// Where the Add Note command puts a new note (#2455): at the top-right corner of the text
    /// selection, so the card sits beside the words it is about, or near the top-left of the
    /// page shown when nothing is selected. In PDF content points.
    /// </summary>
    public bool TryGetNewStickyNoteAnchor(out int pageNumber, out double pdfX, out double pdfY)
    {
        pageNumber = 0;
        pdfX = 0;
        pdfY = 0;
        if (!_documentService.IsDocumentLoaded)
            return false;

        if (TryGetCurrentTextSelectionContentRect(out var selectionPageNumber, out var selectionRect))
        {
            pageNumber = selectionPageNumber;
            pdfX = selectionRect.Right;
            pdfY = selectionRect.Top;
            return true;
        }

        var document = _documentService.GetCurrentDocument();
        pageNumber = _host.CurrentPageIndex + 1;
        if (document == null || pageNumber < 1 || pageNumber > document.PageCount)
            return false;

        var rect = GetDefaultStickyNoteRect(pageNumber);
        pdfX = rect.Left;
        pdfY = rect.Top;
        return true;
    }

    /// <summary>
    /// The rect <see cref="OnShapeAnnotationRectDrawnAsync"/> just staged for
    /// whichever Add*FromDrag method it is about to call — set immediately
    /// before that call and cleared immediately after, so it is never stale
    /// state a later, unrelated call could accidentally pick up.
    /// </summary>
    private (int PageNumber, PdfRectangle Rect)? _currentShapeAnnotationArea;

    /// <summary>
    /// Shape annotations (#912) come from a DRAG. Until #1792's follow-up this
    /// read <c>CurrentRedactionPageArea</c> — the SAME rect the
    /// redaction tool's own drag gesture stages, reachable only via a
    /// genuinely-enabled Redaction Mode, which also marks that area as a
    /// pending redaction and clears the rect as a side effect. There was no
    /// gesture that left a shape annotation both reachable and safe.
    /// <see cref="InteractionMode.ShapeAnnotation"/> now gives these five
    /// types their own drag, already converted to PDF content coordinates by
    /// the viewer (mirroring FormFieldRectDrawn) — no second conversion here.
    /// </summary>
    private bool TryGetCurrentShapeContentRect(out int pageNumber, out PdfRectangle contentRect)
    {
        pageNumber = 0;
        contentRect = default;

        if (_currentShapeAnnotationArea is not { } area)
            return false;

        pageNumber = area.PageNumber;
        contentRect = area.Rect;
        return true;
    }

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

        _currentShapeAnnotationArea = (pageNumber, rect);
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
            _currentShapeAnnotationArea = null;
        }
    }

    /// <summary>
    /// Test seam: stages the rect an Add*FromDrag method consumes, the same
    /// conversion <see cref="OnShapeAnnotationRectDrawnAsync"/> gets from a
    /// real drag — without ALSO dispatching to whichever Add* command
    /// <see cref="ShapeAnnotationKind"/> the caller passes, so a test that
    /// wants to call a specific Add*Command directly still can. Takes a
    /// viewer-DIPs <see cref="PdfPageRect"/> (the shape a real drag gesture
    /// naturally produces) rather than an already-converted PdfRectangle, so
    /// a test fixture reads like "the user dragged this region."
    /// </summary>
    public void StageShapeAnnotationRectForTests(PdfPageRect viewerArea)
    {
        if (TryGetContentRect(viewerArea, out var pageNumber, out var contentRect))
            _currentShapeAnnotationArea = (pageNumber, contentRect);
    }

    private bool TryGetCurrentTextSelectionContentRect(out int pageNumber, out PdfRectangle contentRect)
        => TryGetContentRect(_host.CurrentTextSelectionPageArea, out pageNumber, out contentRect);

    private bool TryGetContentRect(PdfPageRect? source, out int pageNumber, out PdfRectangle contentRect)
    {
        pageNumber = 0;
        contentRect = default;

        if (source is not { Width: > 0, Height: > 0 } selectionArea)
            return false;

        var document = _documentService.GetCurrentDocument();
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

    private PdfRectangle GetDefaultStickyNoteRect(int pageNumber)
    {
        var document = _documentService.GetCurrentDocument()
            ?? throw new InvalidOperationException("No document loaded");

        if (pageNumber < 1 || pageNumber > document.PageCount)
            throw new ArgumentOutOfRangeException(nameof(pageNumber));

        var page = document.GetPage(pageNumber);
        var left = Math.Max(18, page.MediaBox.Normalize().Left + 48);
        var top = page.MediaBox.Normalize().Top - 48;
        var rect = new PdfRectangle(
            left, top - DefaultStickyNoteHeight, left + DefaultStickyNoteWidth, top).Normalize();
        return StickyNoteActions.ClampRectToPage(rect, page);
    }

    private async Task CommitRectAnnotationAsync(
        AnnotationRectRequest request,
        string failureDescription)
    {
        try
        {
            var result = _annotationWorkflow.AddRect(request);
            await MarkAnnotationChangedAsync(result.SuccessMessage);
            _host.RecordAnnotationAdd(
                result.HistoryDescription,
                result.Request.PageNumber,
                result.Annotation,
                () => _annotationWorkflow.ReplayRect(result.Request));
        }
#pragma warning disable CA1031 // UI boundary: the failure is logged and shown to the user; nothing above catches it (#2385)
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error adding {Kind} annotation", request.Kind);
            _toastService.ShowError($"Failed to add {failureDescription}", ex.Message);
        }
#pragma warning restore CA1031
    }

    private Task MarkAnnotationChangedAsync(string toastMessage)
    {
        _host.MarkAnnotationEdited();
        _toastService.ShowSuccess(toastMessage);
        return Task.CompletedTask;
    }

    /// <summary>
    /// Lock an unlocked annotation, or unlock a locked one (#2508): Locked and LockedContents
    /// (§12.5.3) are set or cleared together, one undo step, written by the next save. The flags
    /// are the author's request, not a security restriction, so unlocking needs no override.
    /// </summary>
    public async Task ToggleAnnotationLockAsync(int pageNumber, PdfAnnotation annotation)
    {
        var document = _documentService.GetCurrentDocument();
        if (document == null || pageNumber < 1 || pageNumber > document.PageCount)
            return;

        var locking = !(annotation.IsLocked || annotation.IsContentsLocked);
        if (!_host.EnsureDocumentPermission(DocumentAction.Annotate, locking ? "Locking an annotation" : "Unlocking an annotation"))
            return;

        // A save can replace the document's objects, so a reference held from now would go stale.
        var locator = PdfAnnotationLocator.For(document, pageNumber, annotation);
        var before = annotation.SetAnnotationLocked(locking);
        var after = annotation.RawDictionary.GetInt("F", 0);
        _host.AdjustAnnotationBookkeeping(+1);
        _history.Push(locking ? "Lock annotation" : "Unlock annotation",
            () => SetAnnotationFlagsAsync(locator, before, dirtyDelta: -1),
            () => SetAnnotationFlagsAsync(locator, after, dirtyDelta: +1));
        await _host.RefreshAfterDocumentMutationAsync();
    }

    private async Task SetAnnotationFlagsAsync(PdfAnnotationLocator locator, int flags, int dirtyDelta)
    {
        if (_documentService.GetCurrentDocument() is not { } document || locator.Find(document) is not { } target)
            throw new InvalidOperationException("The annotation is no longer in the document.");
        target.RawDictionary.SetInt("F", flags);
        _host.AdjustAnnotationBookkeeping(dirtyDelta);
        await _host.RefreshAfterDocumentMutationAsync();
    }

    /// <summary>
    /// Delete an annotation, its linked popup and the replies to it (#2372) from a page. Undoable: the page's whole /Annots
    /// array is snapshotted first, so undo restores the exact order (z-order) and the note-to-popup
    /// link; the removed objects stay in the store (RemoveAnnotation only detaches them), so putting the
    /// references back brings the annotation back verbatim.
    /// </summary>
    public async Task DeleteAnnotationAsync(int pageNumber, PdfAnnotation annotation, string undoName = "Delete annotation")
    {
        var document = _documentService.GetCurrentDocument();
        if (document == null || pageNumber < 1 || pageNumber > document.PageCount)
            return;

        // #2508: the author locked it (§12.5.3, Locked): say so instead of deleting it.
        if (annotation.IsLocked)
        {
            _toastService.ShowWarning("This annotation is locked", "Unlock it with its lock button, or Unlock Annotation in its right-click menu, to delete it.");
            return;
        }

        // #642: /P bit 6 gates adding/modifying annotations; deleting one modifies them.
        if (!_host.EnsureDocumentPermission(DocumentAction.Annotate, "Deleting an annotation"))
        {
            return;
        }

        try
        {
            // #2015: captured before the delete, so undo also re-links a widget into the field tree.
            var snapshot = PageAnnotationsSnapshot.Capture(document, pageNumber, annotation);
            if (snapshot == null)
                return;
            var dictionary = annotation.RawDictionary;

            if (!document.RemoveAnnotationThread(pageNumber, annotation))
                return;

            _host.AdjustAnnotationBookkeeping(+1);
            _history.Push(undoName,
                () => RestorePageAnnotationsAsync(snapshot, dirtyDelta: -1),
                () => RemoveAnnotationByDictionaryAsync(pageNumber, dictionary));
            await _host.RefreshAfterDocumentMutationAsync();
            _host.RefreshAnnotationInventory();
        }
#pragma warning disable CA1031 // UI boundary: the failure is logged and shown to the user; nothing above catches it (#2385)
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error deleting annotation");
            _toastService.ShowError("Failed to delete annotation", ex.Message);
        }
#pragma warning restore CA1031
    }

    /// <summary>Undo of a delete: put the page's /Annots, and a widget's place in the field tree, back exactly as they were.</summary>
    private async Task RestorePageAnnotationsAsync(PageAnnotationsSnapshot snapshot, int dirtyDelta)
    {
        snapshot.Restore(_documentService.GetCurrentDocument());

        _host.AdjustAnnotationBookkeeping(dirtyDelta);
        await _host.RefreshAfterDocumentMutationAsync();
    }

    /// <summary>Redo of a delete: find the annotation again by its dictionary and remove it.</summary>
    private async Task RemoveAnnotationByDictionaryAsync(int pageNumber, PdfDictionary dictionary)
    {
        var document = _documentService.GetCurrentDocument();
        var annotation = document?.GetPage(pageNumber).GetAnnotations()
            .FirstOrDefault(a => ReferenceEquals(a.RawDictionary, dictionary));
        if (annotation == null)
            throw new InvalidOperationException("The annotation is no longer in the document.");
        document!.RemoveAnnotationThread(pageNumber, annotation);

        _host.AdjustAnnotationBookkeeping(+1);
        await _host.RefreshAfterDocumentMutationAsync();
    }
}
