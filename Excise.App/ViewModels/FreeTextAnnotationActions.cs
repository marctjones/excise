using Microsoft.Extensions.Logging;
using Excise.App.Services;
using Excise.Core.Document;
using Excise.Core.Encryption;
using Excise.Core.Primitives;
using ReactiveUI;


namespace Excise.App.ViewModels;

/// <summary>
/// Text boxes typed on the page (#2455), including the open editor, click-to-place of already
/// typed text, and writing the open box before a save.
/// </summary>
internal sealed class FreeTextAnnotationActions : ViewModelBase
{
    private readonly AnnotationCommandSupport _support;
    private readonly ShapeAnnotationActions _shapes;

    public FreeTextAnnotationActions(AnnotationCommandSupport support, ShapeAnnotationActions shapes)
    {
        _support = support;
        _shapes = shapes;
    }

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
        if (!_support.Documents.IsDocumentLoaded)
            return;

        // #642: /P bit 6 gates adding or modifying annotations.
        if (!_support.Host.EnsureDocumentPermission(DocumentAction.Annotate, "Adding a free-text annotation"))
        {
            return;
        }

        if (!_shapes.TryGetCurrentShapeContentRect(out var pageNumber, out var contentRect))
        {
            _support.Toasts.ShowInfo("Drag a box on the page before adding a text box.");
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

        await _support.CommitRectAnnotationAsync(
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
            (page, rect) => _ = _support.CommitRectAnnotationAsync(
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
            var result = _support.Workflow.AddRect(new AnnotationRectRequest(
                AnnotationRectKind.FreeText, editor.PageNumber, FitFreeTextRect(editor.Rect, editor.Text.Trim()),
                editor.Text.Trim(), FontSize: DefaultFreeTextFontSize));
            _support.Host.MarkAnnotationEdited();
            _support.Host.RecordAnnotationAdd(
                result.HistoryDescription,
                result.Request.PageNumber,
                result.Annotation,
                () => _support.Workflow.ReplayRect(result.Request));
            return true;
        }
        catch (Exception ex) when (Excise.Core.ExceptionPolicy.IsRecoverable(ex))
        {
            _support.Logger.LogError(ex, "Error writing the open text box before save");
            return false;
        }
    }
}
