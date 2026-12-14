using Excise.Avalonia.Controls;
using Microsoft.Extensions.Logging;
using Excise.Core.Document;
using Excise.Core.Primitives;
using Excise.App.Services;
using ReactiveUI;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Excise.Core.Security;

namespace Excise.App.ViewModels;

internal partial class MainWindowViewModel : IAnnotationHost
{
    internal const string DefaultStickyNoteText = StickyNoteActions.DefaultStickyNoteText;

    /// <summary>
    /// Default post-it card size in PDF points (#1794) — a real note-sized
    /// card, not the old ~17pt icon (<see cref="PdfAnnotation.TextIconSize"/>,
    /// still used only as the fallback for a genuinely degenerate/undersized
    /// /Rect — see <c>SkiaRenderer.RenderDefaultAppearance</c>).
    /// </summary>
    internal const double DefaultStickyNoteWidth = 200.0;
    internal const double DefaultStickyNoteHeight = 150.0;

    /// <inheritdoc cref="StickyNoteActions.DefaultStickyNoteCardWidth"/>
    internal const double DefaultStickyNoteCardWidth = StickyNoteActions.DefaultStickyNoteCardWidth;
    internal const double DefaultStickyNoteCardHeight = StickyNoteActions.DefaultStickyNoteCardHeight;

    public event EventHandler? AnnotationsChanged;

    // ── Annotation tools: AnnotationToolModes (#2150). These members forward to it under their
    //    original names, so XAML bindings, the macOS menu and tests are unchanged. ─────────────

    /// <summary>The armed annotation tools and the toolbar row and palette that offer them.</summary>
    internal AnnotationToolModes AnnotationTools { get; }

    /// <inheritdoc cref="AnnotationToolModes.IsStickyNoteToolActive"/>
    public bool IsStickyNoteToolActive
    {
        get => AnnotationTools.IsStickyNoteToolActive;
        set => AnnotationTools.IsStickyNoteToolActive = value;
    }

    /// <inheritdoc cref="AnnotationToolModes.IsPathAnnotationMode"/>
    public bool IsPathAnnotationMode
    {
        get => AnnotationTools.IsPathAnnotationMode;
        set => AnnotationTools.IsPathAnnotationMode = value;
    }

    /// <inheritdoc cref="AnnotationToolModes.PathAnnotationKind"/>
    public PathAnnotationKind PathAnnotationKind
    {
        get => AnnotationTools.PathAnnotationKind;
        set => AnnotationTools.PathAnnotationKind = value;
    }

    /// <inheritdoc cref="AnnotationToolModes.PathCaptureKind"/>
    public PathCaptureKind PathCaptureKind => AnnotationTools.PathCaptureKind;

    private void TogglePathMode(PathAnnotationKind kind) => AnnotationTools.TogglePathMode(kind);

    /// <inheritdoc cref="AnnotationToolModes.IsShapeAnnotationMode"/>
    public bool IsShapeAnnotationMode
    {
        get => AnnotationTools.IsShapeAnnotationMode;
        set => AnnotationTools.IsShapeAnnotationMode = value;
    }

    /// <inheritdoc cref="AnnotationToolModes.ShapeAnnotationKind"/>
    public ShapeAnnotationKind ShapeAnnotationKind
    {
        get => AnnotationTools.ShapeAnnotationKind;
        set => AnnotationTools.ShapeAnnotationKind = value;
    }

    /// <inheritdoc cref="AnnotationToolModes.StagedStampName"/>
    public string? StagedStampName => AnnotationTools.StagedStampName;

    private void ToggleShapeMode(ShapeAnnotationKind kind, string? stampName = null) =>
        AnnotationTools.ToggleShapeMode(kind, stampName);

    /// <inheritdoc cref="AnnotationToolModes.IsMarkupAnnotationMode"/>
    public bool IsMarkupAnnotationMode
    {
        get => AnnotationTools.IsMarkupAnnotationMode;
        set => AnnotationTools.IsMarkupAnnotationMode = value;
    }

    /// <inheritdoc cref="AnnotationToolModes.MarkupAnnotationKind"/>
    public MarkupAnnotationKind MarkupAnnotationKind
    {
        get => AnnotationTools.MarkupAnnotationKind;
        set => AnnotationTools.MarkupAnnotationKind = value;
    }

    private void ToggleMarkupMode(MarkupAnnotationKind kind) => AnnotationTools.ToggleMarkupMode(kind);

    /// <inheritdoc cref="AnnotationToolModes.IsAnnotationToolbarVisible"/>
    public bool IsAnnotationToolbarVisible
    {
        get => AnnotationTools.IsAnnotationToolbarVisible;
        set => AnnotationTools.IsAnnotationToolbarVisible = value;
    }

    /// <inheritdoc cref="AnnotationToolModes.ToggleAnnotationToolbar"/>
    public void ToggleAnnotationToolbar() => AnnotationTools.ToggleAnnotationToolbar();

    /// <inheritdoc cref="AnnotationToolModes.ApplyAnnotationToolbarPreference"/>
    internal void ApplyAnnotationToolbarPreference(bool visible) =>
        AnnotationTools.ApplyAnnotationToolbarPreference(visible);

    /// <inheritdoc cref="AnnotationToolModes.IsAnnotationPaletteVisible"/>
    public bool IsAnnotationPaletteVisible
    {
        get => AnnotationTools.IsAnnotationPaletteVisible;
        set => AnnotationTools.IsAnnotationPaletteVisible = value;
    }

    /// <inheritdoc cref="AnnotationToolModes.ToggleAnnotationPalette"/>
    public void ToggleAnnotationPalette() => AnnotationTools.ToggleAnnotationPalette();

    /// <inheritdoc cref="AnnotationToolModes.ApplyAnnotationPalettePreference"/>
    internal void ApplyAnnotationPalettePreference(bool visible) =>
        AnnotationTools.ApplyAnnotationPalettePreference(visible);

    /// <summary>Re-raises the annotation tools' property changes under the same names.</summary>
    private void OnAnnotationToolsPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
        => this.RaisePropertyChanged(e.PropertyName);

    public async Task AddHighlightAnnotationFromSelectionAsync()
    {
        if (!_documentService.IsDocumentLoaded)
            return;

        // #642: /P bit 6 gates adding/modifying annotations.
        if (!EnsureDocumentPermission(DocumentAction.Annotate, "Adding a highlight annotation"))
        {
            return;
        }

        // #1623: this message IS reachable, despite the command being
        // IsEnabled-bound to HasTextSelection. That property asks only for a
        // sized selection area and non-empty text; TryGetContentRect asks for
        // more — a loaded document and a page number still within its page
        // count. Remove pages while a selection is held and the command is
        // enabled while the guard fires. Keep the message.
        if (!TryGetCurrentTextSelectionContentRect(out var pageNumber, out var contentRect))
        {
            await _dialogService.ShowMessageAsync(
                "Add Highlight",
                "Select text before adding a highlight.");
            return;
        }

        var contents = string.IsNullOrWhiteSpace(SelectedText)
            ? "Highlight"
            : SelectedText.Trim();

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
        if (!EnsureDocumentPermission(DocumentAction.Annotate, $"Adding a {kind} annotation"))
        {
            return;
        }

        if (!TryGetCurrentTextSelectionContentRect(out var pageNumber, out var contentRect))
        {
            await _dialogService.ShowMessageAsync(
                $"Add {kind}",
                $"Select text before adding a {kind.ToLowerInvariant()}.");
            return;
        }

        var contents = string.IsNullOrWhiteSpace(SelectedText) ? kind : SelectedText.Trim();

        await CommitRectAnnotationAsync(
            new AnnotationRectRequest(
                annotationKind, pageNumber, contentRect, contents,
                LineRects: CurrentTextSelectionLineRectsFor()),
            kind.ToLowerInvariant());
    }

    /// <summary>
    /// The per-line rectangles of the current text selection (#2009), or null when the selection
    /// is one line or the viewer gave none: the single rectangle then stands for it. Setting
    /// <see cref="CurrentTextSelectionPageArea"/> drops the lines, so they are never paired with
    /// another selection's area.
    /// </summary>
    private IReadOnlyList<PdfRectangle>? CurrentTextSelectionLineRectsFor()
        => CurrentTextSelectionLineRectangles.Count >= 2 ? CurrentTextSelectionLineRectangles : null;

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
        if (!EnsureDocumentPermission(DocumentAction.Annotate, $"Adding a {kind} annotation"))
        {
            return;
        }

        if (!TryGetCurrentShapeContentRect(out var pageNumber, out var contentRect))
        {
            await _dialogService.ShowMessageAsync(
                $"Add {kind}",
                $"Drag a box on the page before adding a {kind.ToLowerInvariant()}.");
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

    /// <summary>
    /// FreeText from the drag rectangle plus a text prompt (#934 row A).
    ///
    /// The cheapest of the remaining subtypes: the rect gesture already exists
    /// (Square/Circle use it), <c>AddFreeText</c> already exists on the workflow
    /// service, and the prompt pattern is the one AddStickyNoteAnnotationAsync
    /// already uses. Unlike a sticky note — which is an ICON at a point and
    /// falls back to a default rect — a FreeText box IS the dragged region, so
    /// it requires the drag rather than defaulting.
    /// </summary>
    public async Task AddFreeTextAnnotationFromDragAsync(string? contentsOverride = null)
    {
        if (!_documentService.IsDocumentLoaded)
            return;

        // #642: /P bit 6 gates adding or modifying annotations.
        if (!EnsureDocumentPermission(DocumentAction.Annotate, "Adding a free-text annotation"))
        {
            return;
        }

        if (!TryGetCurrentShapeContentRect(out var pageNumber, out var contentRect))
        {
            await _dialogService.ShowMessageAsync(
                "Add Text Box",
                "Drag a box on the page before adding a text box.");
            return;
        }

        var contents = contentsOverride
            ?? await _dialogService.PromptTextAsync("Add Text Box", "Enter text:", string.Empty);

        // A FreeText box with no text is not a useful annotation, and an empty
        // string is how a cancelled prompt arrives.
        if (string.IsNullOrWhiteSpace(contents))
            return;

        var text = contents.Trim();
        await CommitRectAnnotationAsync(
            new AnnotationRectRequest(
                AnnotationRectKind.FreeText,
                pageNumber,
                contentRect,
                text),
            "text box");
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
        if (!EnsureDocumentPermission(DocumentAction.Annotate, "Adding a stamp annotation"))
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(stampName))
            return;

        if (!TryGetCurrentShapeContentRect(out var pageNumber, out var contentRect))
        {
            await _dialogService.ShowMessageAsync(
                "Add Stamp",
                "Drag a box on the page before adding a stamp.");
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
        IReadOnlyList<IReadOnlyList<(double X, double Y)>> strokes, int pageNumber)
    {
        if (!_documentService.IsDocumentLoaded || strokes == null || strokes.Count == 0)
            return;

        // #642: /P bit 6 gates adding or modifying annotations.
        if (!EnsureDocumentPermission(DocumentAction.Annotate, "Adding an ink annotation"))
        {
            return;
        }

        var kind = PathAnnotationKind;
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
            RecordAnnotationAdd(
                result.HistoryDescription,
                result.Request.PageNumber,
                result.Annotation!,
                () => _annotationWorkflow.ReplayPath(result.Request));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error adding {Kind} annotation", kind);
            _toastService.ShowError($"Failed to add {kind.ToString().ToLowerInvariant()}", ex.Message);
        }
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

    internal void SetImageStampPathProviderForTests(Func<Task<string?>>? provider)
        => _imageStampPathProviderForTests = provider;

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
        if (!EnsureDocumentPermission(DocumentAction.Annotate, "Adding an image stamp"))
        {
            return;
        }

        if (!TryGetCurrentShapeContentRect(out var pageNumber, out var contentRect))
        {
            await _dialogService.ShowMessageAsync(
                "Add Image Stamp",
                "Drag a box on the page before adding an image stamp.");
            return;
        }

        var path = imagePathOverride ?? await ResolveImageStampPathAsync();
        if (string.IsNullOrWhiteSpace(path))
            return;                                  // cancelled picker

        try
        {
            if (!ImageStampDecoder.TryDecode(path!, out var image))
            {
                await _dialogService.ShowMessageAsync(
                    "Add Image Stamp",
                    $"Could not read an image from '{System.IO.Path.GetFileName(path)}'. " +
                    "Supported formats are the ones the viewer can decode (PNG, JPEG, and similar).");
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
            RecordAnnotationAdd("Add image stamp", pageNumber, annotation,
                () => _annotationWorkflow.AddImageStamp(pageNumber, placed, rgb, w, h, alphaPixels: alpha));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error adding image stamp annotation");
            _toastService.ShowError("Failed to add image stamp", ex.Message);
        }
    }

    private async Task<string?> ResolveImageStampPathAsync()
    {
        if (_imageStampPathProviderForTests != null)
            return await _imageStampPathProviderForTests();

        var files = await _filePicker.OpenFilesAsync(new global::Excise.App.Services.Host.OpenFilesRequest
        {
            Title = "Choose a stamp image",
            AllowMultiple = false,
            Filters = new[] { global::Excise.App.Services.Host.FilePickerFilters.Images },
        });

        return files.Count == 0 ? null : files[0];
    }

    public async Task AddStickyNoteAnnotationAsync(string? contentsOverride = null)
    {
        if (!_documentService.IsDocumentLoaded)
            return;

        // #642: /P bit 6 gates adding/modifying annotations.
        if (!EnsureDocumentPermission(DocumentAction.Annotate, "Adding a sticky note"))
        {
            return;
        }

        var contents = contentsOverride;
        if (contents == null)
        {
            var defaultText = string.IsNullOrWhiteSpace(SelectedText)
                ? DefaultStickyNoteText
                : SelectedText.Trim();

            contents = await _dialogService.PromptTextAsync(
                "Add Sticky Note",
                "Enter note text:",
                defaultText);
        }

        if (string.IsNullOrWhiteSpace(contents))
            return;

        try
        {
            var pageNumber = CurrentPageIndex + 1;
            var contentRect = TryGetCurrentTextSelectionContentRect(out var selectionPageNumber, out var selectionRect)
                ? selectionRect
                : GetDefaultStickyNoteRect(pageNumber);

            if (selectionPageNumber > 0)
                pageNumber = selectionPageNumber;

            var trimmedContents = contents.Trim();
            var notePageNumber = pageNumber;
            var noteRect = contentRect;
            await CommitRectAnnotationAsync(
                new AnnotationRectRequest(
                    AnnotationRectKind.TextNote,
                    notePageNumber,
                    noteRect,
                    trimmedContents),
                "sticky note");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error adding sticky-note annotation");
            _toastService.ShowError("Failed to add sticky note", ex.Message);
        }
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
    /// read <see cref="CurrentRedactionPageArea"/> — the SAME rect the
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
    /// mode. Dispatches to whichever Add*FromDrag method <see cref="ShapeAnnotationKind"/>
    /// currently selects; that method's own guard dialog ("Drag a box...")
    /// cannot fire here since the rect this call stages is, by construction,
    /// always present.
    /// </summary>
    public async Task OnShapeAnnotationRectDrawnAsync(PdfRectangle rect, int pageNumber)
    {
        if (!_documentService.IsDocumentLoaded)
            return;

        _currentShapeAnnotationArea = (pageNumber, rect);
        try
        {
            switch (ShapeAnnotationKind)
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
                    if (!string.IsNullOrWhiteSpace(StagedStampName))
                        await AddStampAnnotationFromDragAsync(StagedStampName!);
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
    /// <see cref="ShapeAnnotationKind"/> currently selects, so a test that
    /// wants to call a specific Add*Command directly still can. Takes a
    /// viewer-DIPs <see cref="PdfPageRect"/> (the shape a real drag gesture
    /// naturally produces) rather than an already-converted PdfRectangle, so
    /// a test fixture reads like "the user dragged this region."
    /// </summary>
    internal void StageShapeAnnotationRectForTests(PdfPageRect viewerArea)
    {
        if (TryGetContentRect(viewerArea, out var pageNumber, out var contentRect))
            _currentShapeAnnotationArea = (pageNumber, contentRect);
    }

    private bool TryGetCurrentTextSelectionContentRect(out int pageNumber, out PdfRectangle contentRect)
        => TryGetContentRect(CurrentTextSelectionPageArea, out pageNumber, out contentRect);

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
            RecordAnnotationAdd(
                result.HistoryDescription,
                result.Request.PageNumber,
                result.Annotation,
                () => _annotationWorkflow.ReplayRect(result.Request));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error adding {Kind} annotation", request.Kind);
            _toastService.ShowError($"Failed to add {failureDescription}", ex.Message);
        }
    }

    private Task MarkAnnotationChangedAsync(string toastMessage)
    {
        MarkAnnotationEdited();
        _toastService.ShowSuccess(toastMessage);
        return Task.CompletedTask;
    }

    /// <summary>
    /// One more annotation edit: count it, tell the Save button and status bar, raise
    /// <see cref="AnnotationsChanged"/> and redraw the viewer.
    /// </summary>
    /// <remarks>
    /// #1794: unlike the old ~17pt icon (whose look never depended on
    /// /Contents or /Rect), the post-it card renders the note's text and
    /// is sized/positioned FROM /Rect — so a sticky-note text edit or a move
    /// changes what's on screen, and needs the same re-render request a
    /// freshly-placed note sends.
    /// </remarks>
    private void MarkAnnotationEdited()
    {
        FileState.AnnotationEditsCount++;
        this.RaisePropertyChanged(nameof(SaveButtonText));
        this.RaisePropertyChanged(nameof(StatusBarText));
        AnnotationsChanged?.Invoke(this, EventArgs.Empty);
        RequestViewerRenderRefresh();
    }

    private void ClearCurrentTextSelection()
    {
        CurrentTextSelectionPageArea = null;
        SelectedText = string.Empty;
    }

    // ── Sticky notes edited in place: StickyNoteActions (#2150). These members forward to it
    //    under their original names, so XAML bindings and tests are unchanged. ──────────────

    /// <summary>Click-to-place, click-to-reopen, the open card, moving it, and their undo.</summary>
    internal StickyNoteActions StickyNotes { get; }

    /// <inheritdoc cref="StickyNoteActions.StickyNotePopup"/>
    public StickyNotePopupViewModel? StickyNotePopup => StickyNotes.StickyNotePopup;

    /// <inheritdoc cref="StickyNoteActions.PlaceStickyNoteAsync"/>
    public Task PlaceStickyNoteAsync(int pageNumber, double pdfX, double pdfY) =>
        StickyNotes.PlaceStickyNoteAsync(pageNumber, pdfX, pdfY);

    /// <inheritdoc cref="StickyNoteActions.ReopenStickyNote"/>
    public void ReopenStickyNote(int pageNumber, PdfRectangle rect) => StickyNotes.ReopenStickyNote(pageNumber, rect);

    /// <inheritdoc cref="StickyNoteActions.MoveStickyNoteAsync"/>
    public Task MoveStickyNoteAsync(int pageNumber, PdfRectangle iconRect, PdfRectangle newPopupRect) =>
        StickyNotes.MoveStickyNoteAsync(pageNumber, iconRect, newPopupRect);

    /// <inheritdoc cref="StickyNoteActions.CommitOpenStickyNotePopup"/>
    public void CommitOpenStickyNotePopup() => StickyNotes.CommitOpenStickyNotePopup();

    /// <inheritdoc cref="StickyNoteActions.FlushOpenStickyNotePopupBeforeSave"/>
    internal bool FlushOpenStickyNotePopupBeforeSave() => StickyNotes.FlushOpenStickyNotePopupBeforeSave();

    /// <summary>Re-raises the sticky notes' property changes under the same names.</summary>
    private void OnStickyNotesPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
        => this.RaisePropertyChanged(e.PropertyName);

    bool IAnnotationHost.EnsureDocumentPermission(DocumentAction action, string actionDescription) =>
        EnsureDocumentPermission(action, actionDescription);

    void IAnnotationHost.MarkAnnotationEdited() => MarkAnnotationEdited();

    void IAnnotationHost.RecordAnnotationAdd(string description, int pageNumber, PdfAnnotation added, Func<PdfAnnotation> reAdd) =>
        RecordAnnotationAdd(description, pageNumber, added, reAdd);

    void IAnnotationHost.AdjustAnnotationBookkeeping(int delta) => AdjustAnnotationBookkeeping(delta);

    Task IAnnotationHost.RefreshAfterDocumentMutationAsync() => RefreshAfterDocumentMutationAsync();

    void IAnnotationHost.DisarmStickyNoteTool() => IsStickyNoteToolActive = false;

    /// <summary>
    /// Called by MainWindow's OnTextSelected, right after it updates
    /// SelectedText/CurrentTextSelectionPageArea from a finished selection —
    /// dispatches to whichever Add*FromSelection method
    /// <see cref="MarkupAnnotationKind"/> currently selects, if the mode is
    /// armed and the selection is non-empty. Mode stays armed afterward
    /// (matches ToggleShapeMode/TogglePathMode: mark several in a row
    /// without re-arming).
    /// </summary>
    public async Task HandleTextSelectionFinishedForMarkupAsync()
    {
        if (!AnnotationTools.IsMarkupAnnotationMode || string.IsNullOrEmpty(SelectedText))
            return;

        switch (AnnotationTools.MarkupAnnotationKind)
        {
            case MarkupAnnotationKind.Highlight:
                await AddHighlightAnnotationFromSelectionAsync();
                break;
            case MarkupAnnotationKind.Underline:
                await AddUnderlineAnnotationFromSelectionAsync();
                break;
            case MarkupAnnotationKind.StrikeOut:
                await AddStrikeOutAnnotationFromSelectionAsync();
                break;
            case MarkupAnnotationKind.Squiggly:
                await AddSquigglyAnnotationFromSelectionAsync();
                break;
        }
    }


    /// <summary>
    /// Right-click ▸ Redact on a text selection (#1659): the selection's page area becomes
    /// a pending redaction through the same path a drawn rectangle takes, so the engine, the
    /// pending list and the apply-all step are shared, not forked. The mark remembers it is a
    /// selection, so Apply also removes the decorations sized to the selected run (#1905).
    /// </summary>
    private Task RedactSelectionAsync()
    {
        if (HasTextSelection && CurrentTextSelectionPageArea is { } area)
            MarkRedactionPageArea(area, fromTextSelection: true);
        return Task.CompletedTask;
    }
    // ── Right-click on an annotation (#1815) ────────────────────────────────

    /// <summary>Reopen the right-clicked sticky note's card for editing.</summary>
    private void EditContextStickyNote()
    {
        var note = ContextMenuAnnotation;
        var page = ContextMenuPageNumber;
        if (note?.Subtype != PdfAnnotationSubtype.Text || page < 1)
            return;

        ReopenStickyNote(page, note.Rect);
    }

    private Task DeleteContextAnnotationAsync()
    {
        var annotation = ContextMenuAnnotation;
        var page = ContextMenuPageNumber;
        return annotation == null || page < 1 ? Task.CompletedTask : DeleteAnnotationAsync(page, annotation);
    }

    /// <summary>
    /// Delete an annotation, and its linked popup, from a page. Undoable: the page's whole /Annots
    /// array is snapshotted first, so undo restores the exact order (z-order) and the note-to-popup
    /// link; the removed objects stay in the store (RemoveAnnotation only detaches them), so putting the
    /// references back brings the annotation back verbatim.
    /// </summary>
    public async Task DeleteAnnotationAsync(int pageNumber, PdfAnnotation annotation)
    {
        var document = _documentService.GetCurrentDocument();
        if (document == null || pageNumber < 1 || pageNumber > document.PageCount)
            return;

        // #642: /P bit 6 gates adding/modifying annotations; deleting one modifies them.
        if (!EnsureDocumentPermission(DocumentAction.Annotate, "Deleting an annotation"))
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

            if (!document.RemoveAnnotation(pageNumber, annotation))
                return;

            AdjustAnnotationBookkeeping(+1);
            _history.Push("Delete annotation",
                () => RestorePageAnnotationsAsync(snapshot, dirtyDelta: -1),
                () => RemoveAnnotationByDictionaryAsync(pageNumber, dictionary));
            await RefreshAfterDocumentMutationAsync();
            RefreshRedactAnnotationCount();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error deleting annotation");
            _toastService.ShowError("Failed to delete annotation", ex.Message);
        }
    }

    /// <summary>Undo of a delete: put the page's /Annots, and a widget's place in the field tree, back exactly as they were.</summary>
    private async Task RestorePageAnnotationsAsync(PageAnnotationsSnapshot snapshot, int dirtyDelta)
    {
        snapshot.Restore(_documentService.GetCurrentDocument());

        AdjustAnnotationBookkeeping(dirtyDelta);
        await RefreshAfterDocumentMutationAsync();
    }

    /// <summary>Redo of a delete: find the annotation again by its dictionary and remove it.</summary>
    private async Task RemoveAnnotationByDictionaryAsync(int pageNumber, PdfDictionary dictionary)
    {
        var document = _documentService.GetCurrentDocument();
        var annotation = document?.GetPage(pageNumber).GetAnnotations()
            .FirstOrDefault(a => ReferenceEquals(a.RawDictionary, dictionary));
        if (document != null && annotation != null)
            document.RemoveAnnotation(pageNumber, annotation);

        AdjustAnnotationBookkeeping(+1);
        await RefreshAfterDocumentMutationAsync();
    }
}
