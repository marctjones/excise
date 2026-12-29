using Microsoft.Extensions.Logging;
using Excise.App.Services;
using Excise.Core.Document;
using Excise.Core.Encryption;
using Excise.Core.Primitives;

namespace Excise.App.ViewModels;

/// <summary>
/// Adding a sticky note from the text selection or the automation path, and where a new note
/// is anchored. Editing the card itself is <see cref="StickyNoteActions"/>.
/// </summary>
internal sealed class NoteAnnotationActions
{
    private readonly AnnotationCommandSupport _support;

    public NoteAnnotationActions(AnnotationCommandSupport support) => _support = support;

    /// <summary>
    /// Default post-it card size in PDF points (#1794) — a real note-sized
    /// card, not the old ~17pt icon (<see cref="PdfAnnotation.TextIconSize"/>,
    /// still used only as the fallback for a genuinely degenerate/undersized
    /// /Rect — see <c>SkiaRenderer.RenderDefaultAppearance</c>).
    /// </summary>
    internal const double DefaultStickyNoteWidth = 200.0;
    internal const double DefaultStickyNoteHeight = 150.0;

    /// <summary>
    /// Adds a sticky note holding <paramref name="contents"/> at once: the automation path, and
    /// tests. The Add Note command opens an empty card instead (#2455), anchored by
    /// <see cref="TryGetNewStickyNoteAnchor"/>.
    /// </summary>
    public async Task AddStickyNoteAnnotationAsync(string contents)
    {
        if (!_support.Documents.IsDocumentLoaded)
            return;

        // #642: /P bit 6 gates adding/modifying annotations.
        if (!_support.Host.EnsureDocumentPermission(DocumentAction.Annotate, Strings.AddingAStickyNote))
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(contents))
            return;

        try
        {
            var pageNumber = _support.Host.CurrentPageIndex + 1;
            var contentRect = _support.TryGetCurrentTextSelectionContentRect(out var selectionPageNumber, out var selectionRect)
                ? selectionRect
                : GetDefaultStickyNoteRect(pageNumber);

            if (selectionPageNumber > 0)
                pageNumber = selectionPageNumber;

            await _support.CommitRectAnnotationAsync(
                new AnnotationRectRequest(
                    AnnotationRectKind.TextNote,
                    pageNumber,
                    contentRect,
                    contents.Trim()),
                Strings.StickyNote);
        }
#pragma warning disable CA1031 // UI boundary: the failure is logged and shown to the user; nothing above catches it (#2385)
        catch (Exception ex)
        {
            _support.Logger.LogError(ex, "Error adding sticky-note annotation");
            _support.Toasts.ShowError(Strings.FailedToAddStickyNote, ex.Message);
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
        if (!_support.Documents.IsDocumentLoaded)
            return false;

        if (_support.TryGetCurrentTextSelectionContentRect(out var selectionPageNumber, out var selectionRect))
        {
            pageNumber = selectionPageNumber;
            pdfX = selectionRect.Right;
            pdfY = selectionRect.Top;
            return true;
        }

        var document = _support.Documents.GetCurrentDocument();
        pageNumber = _support.Host.CurrentPageIndex + 1;
        if (document == null || pageNumber < 1 || pageNumber > document.PageCount)
            return false;

        var rect = GetDefaultStickyNoteRect(pageNumber);
        pdfX = rect.Left;
        pdfY = rect.Top;
        return true;
    }

    private PdfRectangle GetDefaultStickyNoteRect(int pageNumber)
    {
        var document = _support.Documents.GetCurrentDocument()
            ?? throw new InvalidOperationException(Strings.NoDocumentLoaded);

        if (pageNumber < 1 || pageNumber > document.PageCount)
            throw new ArgumentOutOfRangeException(nameof(pageNumber));

        var page = document.GetPage(pageNumber);
        var left = Math.Max(18, page.MediaBox.Normalize().Left + 48);
        var top = page.MediaBox.Normalize().Top - 48;
        var rect = new PdfRectangle(
            left, top - DefaultStickyNoteHeight, left + DefaultStickyNoteWidth, top).Normalize();
        return AnnotationGeometry.KeepOnPage(rect, page);
    }
}
