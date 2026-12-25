using Excise.Core.Primitives;
using Microsoft.Extensions.Logging;
using Excise.Core.Document;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Excise.App.Services;

internal sealed class AnnotationWorkflowService
{
    private readonly PdfDocumentService _documentService;
    private readonly ILogger<AnnotationWorkflowService> _logger;

    public AnnotationWorkflowService(
        PdfDocumentService documentService,
        ILogger<AnnotationWorkflowService> logger)
    {
        ArgumentNullException.ThrowIfNull(documentService);
        ArgumentNullException.ThrowIfNull(logger);

        _documentService = documentService;
        _logger = logger;
    }

    private string _authorName = string.Empty;

    /// <summary>
    /// The author written as <c>/T</c> into every annotation added (#2509). Empty, the default, writes
    /// none; it is never filled in from the operating system's user name.
    /// </summary>
    internal string AuthorName
    {
        get => _authorName;
        set => _authorName = value?.Trim() ?? string.Empty;
    }

    /// <summary>Add a reply to the comment at <paramref name="parent"/> (#2372).</summary>
    internal PdfAnnotation AddReply(PdfAnnotationLocator parent, string contents)
    {
        var document = GetLoadedDocument();
        return document.AddReply(parent.PageNumber, FindComment(document, parent), contents, AuthorName);
    }

    /// <summary>Set the review state of the comment at <paramref name="target"/> (#2372).</summary>
    internal PdfAnnotation SetReviewState(PdfAnnotationLocator target, PdfReviewState state)
    {
        var document = GetLoadedDocument();
        return document.SetReviewState(target.PageNumber, FindComment(document, target), state, AuthorName);
    }

    private static PdfAnnotation FindComment(PdfDocument document, PdfAnnotationLocator locator) =>
        locator.Find(document)
        ?? throw new InvalidOperationException($"The comment is no longer on page {locator.PageNumber}.");

    /// <summary>
    /// Image stamp (#934 row C) — a Stamp whose appearance is a picture, which
    /// is how a scanned signature or a letterhead gets onto a page. Core wants
    /// raw RGB; decoding is the caller's job.
    /// </summary>
    public PdfAnnotation AddImageStamp(
        int pageNumber, PdfRectangle rect, byte[] rgbPixels, int pixelWidth, int pixelHeight,
        string? contents = null,
        byte[]? alphaPixels = null)
    {
        var saveDocument = GetLoadedDocument();
        var annotation = saveDocument.AddImageStampAnnotation(
            pageNumber, rect, rgbPixels, pixelWidth, pixelHeight, contents, author: AuthorName, alphaPixels: alphaPixels);
        _logger.LogInformation(
            "Added {W}x{H} image stamp to page {PageNumber}", pixelWidth, pixelHeight, pageNumber);
        return annotation;
    }

    /// <summary>A picture dropped on a page (#2462), upright as the page is seen.</summary>
    internal PdfAnnotation AddPicture(int pageNumber, PdfRectangle rect, PdfPicture picture) =>
        GetLoadedDocument().AddPicture(pageNumber, rect, picture, AuthorName);

    /// <summary>
    /// Apply one rectangle-based annotation transaction to the authoritative
    /// save document. See #1286.
    /// </summary>
    internal AnnotationRectResult AddRect(AnnotationRectRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var saveDocument = GetLoadedDocument();
        var annotation = AddRectToDocument(saveDocument, request);

        var (successMessage, historyDescription) = RectMessages(request);
        _logger.LogInformation(
            "Added {Kind} annotation to page {PageNumber}",
            request.Kind,
            request.PageNumber);
        return new AnnotationRectResult(
            request,
            annotation,
            successMessage,
            historyDescription);
    }

    internal PdfAnnotation ReplayRect(AnnotationRectRequest request) =>
        AddRect(request).Annotation;

    /// <summary>
    /// Update an already-placed sticky note's text and/or its popup's open
    /// state (#1788 — the click-to-place / click-to-reopen interactive
    /// popup). Unlike <see cref="AddRect"/>, there is no separate viewer
    /// mirror write here: the caller resyncs the viewer document from the
    /// save document afterward (<c>RefreshAfterDocumentMutationAsync</c>,
    /// the same path <c>Undo</c> already uses), which sidesteps needing a
    /// stable identity for the SAME annotation across two independently
    /// mutated <c>PdfDocument</c> instances.
    /// </summary>
    /// <param name="pageNumber">1-based page the note lives on.</param>
    /// <param name="rect">
    /// The note's own /Rect, exactly as read off the annotation the caller
    /// hit-tested (from the VIEWER document). Rect values are bit-identical
    /// between the save and viewer documents for any given note — either
    /// because both were parsed from the same file bytes, or because
    /// <see cref="AddRect"/> passed the SAME <see cref="PdfRectangle"/> to
    /// both when the note was created this session — so matching on it
    /// finds the corresponding annotation in the SAVE document without
    /// needing to thread an identifier through the dual-write.
    /// </param>
    /// <param name="contents">New /Contents, or null to leave the existing text unchanged.</param>
    /// <param name="open">New /Open for the note and its popup, or null to leave it unchanged.</param>
    internal PdfAnnotation UpdateTextNote(
        int pageNumber, PdfRectangle rect, string? contents, bool? open)
    {
        var saveDocument = GetLoadedDocument();
        var saveAnnotation = FindTextAnnotationAt(saveDocument, pageNumber, rect)
            ?? throw new InvalidOperationException(
                $"No sticky note found at the given rect on page {pageNumber}.");

        var effectiveContents = contents ?? saveAnnotation.Contents ?? string.Empty;
        var updated = saveDocument.UpdateTextAnnotation(pageNumber, saveAnnotation, effectiveContents, open);

        _logger.LogInformation("Updated sticky note on page {PageNumber}", pageNumber);
        return updated;
    }

    /// <summary>
    /// The text, open state and card rectangle of the sticky note at <paramref name="rect"/> as they
    /// are now, or null when there is none. Read BEFORE an edit or a move so it can be undone (#1810).
    /// </summary>
    internal (string Contents, bool Open, PdfRectangle? PopupRect)? GetTextNoteState(int pageNumber, PdfRectangle rect)
    {
        var annotation = FindTextAnnotationAt(GetLoadedDocument(), pageNumber, rect);
        return annotation == null ? null : (annotation.Contents ?? string.Empty, annotation.IsOpen, annotation.PopupRect);
    }

    /// <summary>
    /// Drag-to-move a note's CARD (#1797), not the note itself: repositions
    /// only the linked <c>/Popup</c>'s <c>/Rect</c>. <paramref name="iconRect"/>
    /// identifies the note by its own, never-moving <c>/Rect</c> — the same
    /// identity <see cref="UpdateTextNote"/> uses
    /// — so a drag can never accidentally match the wrong note just because
    /// its card happened to be dragged near another one's.
    /// </summary>
    /// <param name="pageNumber">1-based page the note lives on.</param>
    /// <param name="iconRect">The note's own /Rect — its identity, unaffected by this call.</param>
    /// <param name="newPopupRect">The card's new position/size.</param>
    internal PdfAnnotation MoveTextNotePopup(int pageNumber, PdfRectangle iconRect, PdfRectangle newPopupRect)
    {
        var saveDocument = GetLoadedDocument();
        var saveAnnotation = FindTextAnnotationAt(saveDocument, pageNumber, iconRect)
            ?? throw new InvalidOperationException(
                $"No sticky note found at the given rect on page {pageNumber}.");

        var moved = saveDocument.MoveTextAnnotationPopup(saveAnnotation, newPopupRect);

        _logger.LogInformation("Moved sticky note's card on page {PageNumber}", pageNumber);
        return moved;
    }

    /// <summary>
    /// Gives a note's card a new rectangle (#1647), with a <c>/Popup</c> to keep it in when the
    /// note has none. Null takes that <c>/Popup</c> away again, for undo.
    /// </summary>
    internal void SetTextNoteCard(int pageNumber, PdfRectangle iconRect, PdfRectangle? cardRect)
    {
        var saveDocument = GetLoadedDocument();
        var saveAnnotation = FindTextAnnotationAt(saveDocument, pageNumber, iconRect)
            ?? throw new InvalidOperationException(
                $"No sticky note found at the given rect on page {pageNumber}.");

        saveDocument.SetTextAnnotationPopupRect(pageNumber, saveAnnotation, cardRect);
        _logger.LogInformation("Resized sticky note's card on page {PageNumber}", pageNumber);
    }

    /// <summary>
    /// Drag-to-move a note by its icon (#2455): its own <c>/Rect</c> moves to
    /// <paramref name="newIconRect"/> and its linked <c>/Popup</c>, when it has one, to
    /// <paramref name="newPopupRect"/>, so the card still opens beside the icon.
    /// <paramref name="iconRect"/> finds the note; afterwards it is found at
    /// <paramref name="newIconRect"/>.
    /// </summary>
    internal PdfAnnotation MoveTextNote(int pageNumber, PdfRectangle iconRect, PdfRectangle newIconRect, PdfRectangle newPopupRect)
    {
        var saveDocument = GetLoadedDocument();
        var saveAnnotation = FindTextAnnotationAt(saveDocument, pageNumber, iconRect)
            ?? throw new InvalidOperationException(
                $"No sticky note found at the given rect on page {pageNumber}.");

        var moved = saveDocument.MoveTextAnnotation(pageNumber, saveAnnotation, newIconRect);
        if (moved.PopupRect != null)
            moved = saveDocument.MoveTextAnnotationPopup(moved, newPopupRect);

        _logger.LogInformation("Moved sticky note on page {PageNumber}", pageNumber);
        return moved;
    }

    /// <summary>
    /// Rect-match tolerance for <see cref="UpdateTextNote"/>. Values placed by
    /// this session are bit-identical, and values round-tripped through a
    /// save/reload are still exact doubles — a tiny epsilon only guards
    /// against a future producer emitting a rounded /Rect.
    /// </summary>
    private const double RectMatchTolerance = 0.01;

    private static PdfAnnotation? FindTextAnnotationAt(PdfDocument document, int pageNumber, PdfRectangle rect) =>
        document.GetPage(pageNumber).GetAnnotations().FirstOrDefault(a =>
            a.Subtype == PdfAnnotationSubtype.Text &&
            Math.Abs(a.Rect.Left - rect.Left) < RectMatchTolerance &&
            Math.Abs(a.Rect.Bottom - rect.Bottom) < RectMatchTolerance &&
            Math.Abs(a.Rect.Right - rect.Right) < RectMatchTolerance &&
            Math.Abs(a.Rect.Top - rect.Top) < RectMatchTolerance);

    /// <summary>As <see cref="PdfSignaturePictures.AddSignaturePicture"/> does for a picture.</summary>
    private PdfAnnotation AddUprightText(PdfDocument document, AnnotationRectRequest request)
    {
        var rotation = document.GetPage(request.PageNumber).Rotation;
        var box = request.Rect.Normalize();
        var sideways = rotation is 90 or 270;
        var annotation = document.AddFreeTextAnnotation(
            request.PageNumber,
            sideways ? new PdfRectangle(box.Left, box.Bottom, box.Left + box.Height, box.Bottom + box.Width) : box,
            request.Value ?? string.Empty,
            author: AuthorName,
            fontSize: request.FontSize);
        if (sideways)
            PdfSignaturePictures.MoveTo(annotation, box);
        PdfSignaturePictures.KeepUpright(document, annotation, rotation);
        return annotation;
    }

    private PdfAnnotation AddRectToDocument(
        PdfDocument document,
        AnnotationRectRequest request) => request.Kind switch
        {
            AnnotationRectKind.TextNote => document.AddTextAnnotation(
                request.PageNumber, request.Rect, request.Value ?? string.Empty,
                author: AuthorName, open: request.Open, withPopup: true, popupRect: request.PopupRect),
            AnnotationRectKind.Highlight => request.LineRects is { Count: > 0 } lines
                ? document.AddHighlightAnnotation(request.PageNumber, lines, request.Value ?? string.Empty, AuthorName)
                : document.AddHighlightAnnotation(request.PageNumber, request.Rect, request.Value ?? string.Empty, AuthorName),
            AnnotationRectKind.Underline => request.LineRects is { Count: > 0 } lines
                ? document.AddUnderlineAnnotation(request.PageNumber, lines, request.Value ?? string.Empty, AuthorName)
                : document.AddUnderlineAnnotation(request.PageNumber, request.Rect, request.Value ?? string.Empty, AuthorName),
            AnnotationRectKind.StrikeOut => request.LineRects is { Count: > 0 } lines
                ? document.AddStrikeOutAnnotation(request.PageNumber, lines, request.Value ?? string.Empty, AuthorName)
                : document.AddStrikeOutAnnotation(request.PageNumber, request.Rect, request.Value ?? string.Empty, AuthorName),
            AnnotationRectKind.Squiggly => request.LineRects is { Count: > 0 } lines
                ? document.AddSquigglyAnnotation(request.PageNumber, lines, request.Value ?? string.Empty, AuthorName)
                : document.AddSquigglyAnnotation(request.PageNumber, request.Rect, request.Value ?? string.Empty, AuthorName),
            AnnotationRectKind.Square => document.AddSquareAnnotation(
                request.PageNumber, request.Rect, request.Value, AuthorName),
            AnnotationRectKind.Circle => document.AddCircleAnnotation(
                request.PageNumber, request.Rect, request.Value, AuthorName),
            AnnotationRectKind.FreeText when request.KeepUpright => AddUprightText(document, request),
            AnnotationRectKind.FreeText => document.AddFreeTextAnnotation(
                request.PageNumber,
                request.Rect,
                request.Value ?? string.Empty,
                author: AuthorName,
                fontSize: request.FontSize),
            AnnotationRectKind.Stamp => document.AddStampAnnotation(
                request.PageNumber,
                request.Rect,
                request.Value ?? throw new ArgumentException("Stamp name is required.", nameof(request)),
                request.Contents,
                AuthorName),
            _ => throw new ArgumentOutOfRangeException(nameof(request))
        };

    private static (string SuccessMessage, string HistoryDescription) RectMessages(
        AnnotationRectRequest request) => request.Kind switch
        {
            AnnotationRectKind.TextNote => ("Sticky note added", "Add sticky note"),
            AnnotationRectKind.Highlight => ("Highlight added", "Add highlight"),
            AnnotationRectKind.Underline => ("Underline added", "Add underline"),
            AnnotationRectKind.StrikeOut => ("Strikethrough added", "Add strikethrough"),
            AnnotationRectKind.Squiggly => ("Squiggly added", "Add squiggly"),
            AnnotationRectKind.Square => ("Square added", "Add square"),
            AnnotationRectKind.Circle => ("Circle added", "Add circle"),
            AnnotationRectKind.FreeText => ("Text box added", "Add text box"),
            AnnotationRectKind.Stamp => ($"{request.Value} stamp added", $"Add {request.Value} stamp"),
            _ => throw new ArgumentOutOfRangeException(nameof(request))
        };

    /// <summary>
    /// Validate and apply one path-capture transaction to the authoritative
    /// save document. The viewer remains a PDF-agnostic capture surface; this
    /// workflow owns the one dispatch from gesture kind to PDF annotation
    /// type. See #1286.
    /// </summary>
    internal AnnotationPathResult AddPath(AnnotationPathRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        var usableStrokes = request.Strokes?
            .Where(stroke => stroke is { Count: >= 2 })
            .Select(stroke => (IReadOnlyList<(double X, double Y)>)stroke.ToArray())
            .ToArray()
            ?? [];
        if (usableStrokes.Length == 0)
            return AnnotationPathResult.Rejected(request, validationMessage: null);

        var normalizedRequest = request with { Strokes = usableStrokes };
        if (normalizedRequest.Kind == AnnotationPathKind.Polygon &&
            usableStrokes[0].Count < 3)
        {
            return AnnotationPathResult.Rejected(
                normalizedRequest,
                "A polygon needs at least three points.");
        }

        var saveDocument = GetLoadedDocument();
        var annotation = AddPathToDocument(saveDocument, normalizedRequest);

        var (successMessage, historyDescription) = PathMessages(normalizedRequest.Kind);
        _logger.LogInformation(
            "Added {Kind} annotation to page {PageNumber}",
            normalizedRequest.Kind,
            normalizedRequest.PageNumber);
        return AnnotationPathResult.Added(
            normalizedRequest,
            annotation,
            successMessage,
            historyDescription);
    }

    internal PdfAnnotation ReplayPath(AnnotationPathRequest request)
    {
        var result = AddPath(request);
        return result.Annotation ?? throw new InvalidOperationException(
            result.ValidationMessage ?? "The annotation path is no longer valid.");
    }

    private PdfAnnotation AddPathToDocument(
        PdfDocument document,
        AnnotationPathRequest request)
    {
        var firstStroke = request.Strokes[0];
        var start = firstStroke[0];
        var end = firstStroke[^1];
        return request.Kind switch
        {
            AnnotationPathKind.Line => document.AddLineAnnotation(
                request.PageNumber, start.X, start.Y, end.X, end.Y, request.Contents, AuthorName),
            AnnotationPathKind.Arrow => document.AddArrowAnnotation(
                request.PageNumber, start.X, start.Y, end.X, end.Y, request.Contents, AuthorName),
            AnnotationPathKind.Polygon => document.AddPolygonAnnotation(
                request.PageNumber, firstStroke, request.Contents, AuthorName),
            AnnotationPathKind.PolyLine => document.AddPolyLineAnnotation(
                request.PageNumber, firstStroke, request.Contents, AuthorName),
            _ => document.AddInkAnnotation(
                request.PageNumber, request.Strokes, request.Contents, AuthorName)
        };
    }

    private static (string SuccessMessage, string HistoryDescription) PathMessages(
        AnnotationPathKind kind) => kind switch
        {
            AnnotationPathKind.Line => ("Line added", "Add line"),
            AnnotationPathKind.Arrow => ("Arrow added", "Add arrow"),
            AnnotationPathKind.Polygon => ("Polygon added", "Add polygon"),
            AnnotationPathKind.PolyLine => ("Polyline added", "Add polyline"),
            _ => ("Ink annotation added", "Add ink")
        };

    private PdfDocument GetLoadedDocument() =>
        _documentService.GetCurrentDocument()
        ?? throw new InvalidOperationException("No document loaded");
}

internal enum AnnotationPathKind
{
    Ink,
    Line,
    Arrow,
    Polygon,
    PolyLine
}

internal enum AnnotationRectKind
{
    TextNote,
    Highlight,
    Underline,
    StrikeOut,
    Squiggly,
    Square,
    Circle,
    FreeText,
    Stamp
}

internal sealed record AnnotationRectRequest(
    AnnotationRectKind Kind,
    int PageNumber,
    PdfRectangle Rect,
    string? Value = null,
    string? Contents = null,
    double FontSize = 12,
    bool Open = false,
    // #1797: TextNote only — the linked /Popup's own /Rect (the draggable
    // CARD), independent of Rect (the note's true, never-moving anchor).
    // Null defaults to Rect itself: the popup starts where the note is placed.
    PdfRectangle? PopupRect = null,
    // #2009: Highlight / Underline / StrikeOut / Squiggly only — one rectangle per selected
    // line run, written as one quad per line. Null means Rect is the single run.
    IReadOnlyList<PdfRectangle>? LineRects = null,
    // #2693: FreeText only — on a page with /Rotate, turn the text so that it is upright as the page is seen.
    bool KeepUpright = false);

internal sealed record AnnotationRectResult(
    AnnotationRectRequest Request,
    PdfAnnotation Annotation,
    string SuccessMessage,
    string HistoryDescription);

internal sealed record AnnotationPathRequest(
    AnnotationPathKind Kind,
    int PageNumber,
    IReadOnlyList<IReadOnlyList<(double X, double Y)>> Strokes,
    string? Contents = null);

internal sealed record AnnotationPathResult(
    AnnotationPathRequest Request,
    PdfAnnotation? Annotation,
    string? ValidationMessage,
    string SuccessMessage,
    string HistoryDescription)
{
    public bool WasAdded => Annotation is not null;

    public static AnnotationPathResult Rejected(
        AnnotationPathRequest request,
        string? validationMessage) =>
        new(request, null, validationMessage, string.Empty, string.Empty);

    public static AnnotationPathResult Added(
        AnnotationPathRequest request,
        PdfAnnotation annotation,
        string successMessage,
        string historyDescription) =>
        new(request, annotation, null, successMessage, historyDescription);
}
