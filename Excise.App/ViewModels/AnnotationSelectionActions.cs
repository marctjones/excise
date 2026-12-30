using System;
using System.Collections.Generic;
using System.Linq;
using System.Reactive;
using System.Threading.Tasks;
using Excise.Annotations;
using Excise.App.Services;
using Excise.App.Services.Host;
using Excise.Avalonia.Controls;
using Excise.Core.Document;
using Excise.Objects.Encryption;
using Excise.Objects.Primitives;
using Excise.Rendering;
using Microsoft.Extensions.Logging;
using ReactiveUI;
using SkiaSharp;

namespace Excise.App.ViewModels;

/// <summary>What <see cref="AnnotationSelectionActions"/> needs from the window's view-model.</summary>
internal interface IAnnotationSelectionHost
{
    /// <summary>The 0-based page a command acts on: the one right-clicked, else the one in view.</summary>
    int CommandTargetPageIndex { get; }

    /// <summary>Where on that page the right-click was, in PDF points; null when the command came from elsewhere.</summary>
    global::Avalonia.Point? ContextMenuPagePoint { get; }

    /// <summary>Whether the document lets its content be copied, asked without telling the user.</summary>
    bool CanCopyContent { get; }

    /// <summary>Put what is being typed on the page into the document.</summary>
    Task CommitOpenOnPageEditorsAsync();

    /// <summary>Scroll the page so this shows.</summary>
    void RevealOnPage(PdfPageRect area);
}

/// <summary>
/// The annotation selected on the page and what can be done with it: move it (#2752), cut, copy and paste
/// it (#2643), delete it. Each change is one step of undo.
/// </summary>
internal sealed class AnnotationSelectionActions : ViewModelBase
{
    private readonly ILogger _logger;
    private readonly PdfDocumentService _documentService;
    private readonly AnnotationActions _annotations;
    private readonly IAnnotationClipboard _clipboard;
    private readonly ToastService _toastService;
    private readonly EditHistoryService _history;
    private readonly IAnnotationHost _host;
    private readonly IAnnotationSelectionHost _window;

    public AnnotationSelectionActions(
        ILogger logger,
        PdfDocumentService documentService,
        AnnotationActions annotations,
        IAnnotationClipboard clipboard,
        ToastService toastService,
        EditHistoryService history,
        IAnnotationHost host,
        IAnnotationSelectionHost window)
    {
        _logger = logger;
        _documentService = documentService;
        _annotations = annotations;
        _clipboard = clipboard;
        _toastService = toastService;
        _history = history;
        _host = host;
        _window = window;
        MovedCommand = ViewerEventCommand.CreateFromTask<AnnotationMovedEventArgs>(
            toastService, Strings.MovingTheAnnotation, e => MoveAsync(e.PageNumber, e.Annotation, e.Dx, e.Dy));
    }

    /// <summary>The viewer's drag of an annotation, bound in MainWindow.axaml.</summary>
    public ReactiveCommand<AnnotationMovedEventArgs, Unit> MovedCommand { get; }

    private PageAnnotation? _selected;

    /// <summary>The annotation outlined on its page, or null. Bound both ways to the viewer, which picks it.</summary>
    public PageAnnotation? Selected
    {
        get => _selected;
        set => this.RaiseAndSetIfChanged(ref _selected, value);
    }

    // ── moving ──────────────────────────────────────────────────────────────

    internal async Task MoveAsync(int pageNumber, PdfAnnotation annotation, double dx, double dy)
    {
        if (_documentService.GetCurrentDocument() is not { } document || pageNumber < 1 || pageNumber > document.PageCount)
            return;
        if (annotation.IsLocked)
        {
            _toastService.ShowWarning(Strings.ThisAnnotationIsLocked, Strings.ItsAuthorLockedItSoIt);
            return;
        }
        var name = NameOf(annotation);
        if (!_host.EnsureDocumentPermission(DocumentAction.Annotate, UiText.Format(Strings.MovingA, name)))
            return;

        var before = AnnotationGeometry.Read(document, annotation);
        var after = before.MovedBy(dx, dy);
        // A save can replace the document's objects, so a reference held from now would go stale.
        var locator = PdfAnnotationLocator.For(document, pageNumber, annotation);
        after.MoveTo(annotation);
        _host.MarkAnnotationEdited(pageNumber);
        _history.Push(UiText.Format(Strings.Move2, name),
            () => MoveAgainAsync(locator, before, dirtyDelta: -1),
            () => MoveAgainAsync(locator, after, dirtyDelta: +1));
        await _host.RefreshViewerAsync();
    }

    private async Task MoveAgainAsync(PdfAnnotationLocator locator, AnnotationGeometry place, int dirtyDelta)
    {
        if (_documentService.GetCurrentDocument() is not { } document || locator.Find(document) is not { } target)
            throw new InvalidOperationException(Strings.TheAnnotationIsNoLongerIn);
        place.MoveTo(target);
        _host.AdjustAnnotationBookkeeping(dirtyDelta, locator.PageNumber);
        await _host.RefreshViewerAsync();
    }

    // ── cut, copy, paste, delete ────────────────────────────────────────────

    internal async Task CopyAsync()
    {
        if (Selected is { } selected
            && _host.EnsureDocumentPermission(DocumentAction.Extract, UiText.Format(Strings.CopyingA, NameOf(selected.Annotation))))
            await PutOnClipboardAsync(selected, cut: false);
    }

    internal async Task CutAsync()
    {
        if (Selected is not { } selected)
            return;
        var name = NameOf(selected.Annotation);
        if (selected.Annotation.IsLocked)
        {
            _toastService.ShowWarning(Strings.ThisAnnotationIsLocked, Strings.UnlockItWithUnlockAnnotationIn);
            return;
        }
        if (_host.EnsureDocumentPermission(DocumentAction.Annotate, UiText.Format(Strings.CuttingA, name))
            && await PutOnClipboardAsync(selected, cut: true))
            await _annotations.DeleteAnnotationAsync(selected.PageNumber, selected.Annotation, UiText.Format(Strings.Cut, name));
    }

    internal Task DeleteAsync() =>
        Selected is { } selected
            ? _annotations.DeleteAnnotationAsync(selected.PageNumber, selected.Annotation)
            : Task.CompletedTask;

    /// <returns>Whether it is there: what could not be put on the clipboard must not be cut.</returns>
    private async Task<bool> PutOnClipboardAsync(PageAnnotation selected, bool cut)
    {
        try
        {
            await _window.CommitOpenOnPageEditorsAsync(); // the note's text as typed
            if (_documentService.GetCurrentDocument() is not { } document || !PdfAnnotationTransfer.CanCopy(selected.Annotation))
                return false;

            var copy = PdfAnnotationTransfer.Copy(document, selected.PageNumber, selected.Annotation, withReplies: cut);
            // Cut needs only the right to change comments, so without the right to copy nothing goes to other apps.
            var forOthers = _window.CanCopyContent;
            var isText = selected.Annotation.Subtype is PdfAnnotationSubtype.Text or PdfAnnotationSubtype.FreeText;
            using var picture = forOthers && !isText ? await Task.Run(() => Draw(copy)) : null;
            var text = forOthers && isText ? selected.Annotation.RawDictionary.ResolveString(document, "Contents") : null;
            if (await _clipboard.SetAsync(copy, picture, text))
                return true;
            _logger.LogWarning("OS clipboard unavailable; the annotation was not copied");
            _toastService.ShowError(Strings.NothingWasCopied, Strings.TheClipboardIsNotAvailable);
        }
#pragma warning disable CA1031 // UI boundary: the failure is logged and shown to the user; nothing above catches it (#2385)
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error copying an annotation");
            _toastService.ShowError(Strings.NothingWasCopied, ex.Message);
        }
#pragma warning restore CA1031
        return false;
    }

    /// <summary>The annotation alone, on nothing, sharp enough to print.</summary>
    private static SKBitmap Draw(byte[] copy)
    {
        const double maxSidePixels = 4000;
        using var document = PdfDocument.Open(copy);
        var page = document.GetPage(1);
        var dpi = (int)Math.Clamp(maxSidePixels * 72 / Math.Max(page.VisualWidth, page.VisualHeight), 36, 300);
        return new SkiaRenderer().RenderPage(page, new RenderOptions { BackgroundColor = SKColors.Transparent, Dpi = dpi });
    }

    /// <summary>Put the clipboard's annotation where the right-click was, or on the page in view.</summary>
    internal async Task PasteAsync()
    {
        // Read now: the menu that asked for this forgets them when it closes.
        var pageNumber = _window.CommandTargetPageIndex + 1;
        (double, double)? at = _window.ContextMenuPagePoint is { } point ? (point.X, point.Y) : null;
        if (!_documentService.IsDocumentLoaded || !_host.EnsureDocumentPermission(DocumentAction.Annotate, Strings.Pasting))
            return;

        try
        {
            var copied = await _clipboard.GetAsync();
            await _window.CommitOpenOnPageEditorsAsync();
            if (_documentService.GetCurrentDocument() is not { } document || pageNumber > document.PageCount)
                return;
            if (copied == null || PdfAnnotationTransfer.Paste(document, pageNumber, copied, at) is not { } added)
            {
                _toastService.ShowInfo(Strings.NothingToPasteOnThePage,
                    Strings.CopyANoteStampSignatureOr);
                return;
            }

            var locator = PdfAnnotationLocator.For(document, pageNumber, added);
            _host.MarkAnnotationEdited(pageNumber);
            _history.Push(UiText.Format(Strings.Paste, NameOf(added)),
                undo: async () =>
                {
                    if (_documentService.GetCurrentDocument() is not { } now || locator.Find(now) is not { } pasted)
                        throw new InvalidOperationException(Strings.TheAnnotationIsNoLongerIn);
                    now.RemoveAnnotationThread(pageNumber, pasted);
                    await RefreshAsync(-1, pageNumber);
                },
                redo: async () =>
                {
                    var now = _documentService.GetCurrentDocument() ?? throw new InvalidOperationException(Strings.NoDocumentIsOpen);
                    locator = PdfAnnotationLocator.For(now, pageNumber, PdfAnnotationTransfer.Paste(now, pageNumber, copied, at)!);
                    await RefreshAsync(+1, pageNumber);
                });
            await _host.RefreshViewerAsync();
            Selected = new PageAnnotation(pageNumber, added);
            _window.RevealOnPage(PdfPageRect.FromContentPoints(pageNumber, added.Rect.Normalize()));
        }
#pragma warning disable CA1031 // UI boundary: the failure is logged and shown to the user; nothing above catches it (#2385)
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error pasting an annotation");
            _toastService.ShowError(Strings.CouldNotPaste, ex.Message);
        }
#pragma warning restore CA1031
    }

    private async Task RefreshAsync(int dirtyDelta, int pageNumber)
    {
        _host.AdjustAnnotationBookkeeping(dirtyDelta, pageNumber);
        await _host.RefreshViewerAsync();
    }

    /// <summary>What the Annotate menu calls it.</summary>
    private static string NameOf(PdfAnnotation annotation) => annotation.Subtype switch
    {
        PdfAnnotationSubtype.Text => Strings.Note2,
        PdfAnnotationSubtype.Stamp => PdfSignaturePictures.IsSignaturePicture(annotation) ? Strings.Signature3 : Strings.Stamp,
        PdfAnnotationSubtype.FreeText => Strings.TextBox2,
        PdfAnnotationSubtype.Line => annotation.LineEndings is { } ends && (ends.Start, ends.End) != ("None", "None") ? Strings.Arrow2 : Strings.Line2,
        PdfAnnotationSubtype.Square => Strings.Square,
        PdfAnnotationSubtype.Circle => Strings.Circle,
        PdfAnnotationSubtype.Polygon => Strings.Polygon,
        PdfAnnotationSubtype.PolyLine => Strings.Polyline2,
        _ => Strings.Drawing2,
    };
}
