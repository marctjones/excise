using Excise.App.Services;
using Excise.Core.Document;
using Excise.Core.Encryption;

namespace Excise.App.ViewModels;

/// <summary>
/// Markup from a text selection: highlight, underline, strike-out and squiggly.
/// </summary>
internal sealed class TextMarkupAnnotationActions
{
    private readonly AnnotationCommandSupport _support;

    public TextMarkupAnnotationActions(AnnotationCommandSupport support) => _support = support;

    public async Task AddHighlightAnnotationFromSelectionAsync()
    {
        if (!_support.Documents.IsDocumentLoaded)
            return;

        // #642: /P bit 6 gates adding/modifying annotations.
        if (!_support.Host.EnsureDocumentPermission(DocumentAction.Annotate, Strings.AddingAHighlightAnnotation))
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
        if (!_support.TryGetCurrentTextSelectionContentRect(out var pageNumber, out var contentRect))
        {
            _support.Toasts.ShowInfo(Strings.SelectTextBeforeAddingAHighlight);
            return;
        }

        var contents = string.IsNullOrWhiteSpace(_support.Host.SelectedText)
            ? "Highlight"
            : _support.Host.SelectedText.Trim();

        await _support.CommitRectAnnotationAsync(
            new AnnotationRectRequest(
                AnnotationRectKind.Highlight,
                pageNumber,
                contentRect,
                contents,
                LineRects: _support.CurrentTextSelectionLineRectsFor()),
            Strings.Highlight2);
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
        string name,
        AnnotationRectKind annotationKind)
    {
        if (!_support.Documents.IsDocumentLoaded)
            return;

        // #642: /P bit 6 gates adding/modifying annotations — same gate as
        // Highlight, and it must not be skipped just because this path is new.
        if (!_support.Host.EnsureDocumentPermission(DocumentAction.Annotate, UiText.Format(Strings.AddingAAnnotation, name)))
        {
            return;
        }

        if (!_support.TryGetCurrentTextSelectionContentRect(out var pageNumber, out var contentRect))
        {
            _support.Toasts.ShowInfo(UiText.Format(Strings.SelectTextBeforeAddingA, name));
            return;
        }

        var contents = string.IsNullOrWhiteSpace(_support.Host.SelectedText) ? kind : _support.Host.SelectedText.Trim();

        await _support.CommitRectAnnotationAsync(
            new AnnotationRectRequest(
                annotationKind, pageNumber, contentRect, contents,
                LineRects: _support.CurrentTextSelectionLineRectsFor()),
            name);
    }

    public Task AddUnderlineAnnotationFromSelectionAsync() =>
        AddTextMarkupFromSelectionAsync("Underline", Strings.Underline, AnnotationRectKind.Underline);

    public Task AddStrikeOutAnnotationFromSelectionAsync() =>
        AddTextMarkupFromSelectionAsync("StrikeOut", Strings.Strikethrough2, AnnotationRectKind.StrikeOut);

    public Task AddSquigglyAnnotationFromSelectionAsync() =>
        AddTextMarkupFromSelectionAsync("Squiggly", Strings.Squiggly, AnnotationRectKind.Squiggly);
}
