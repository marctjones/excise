using Excise.App.Services;
using Excise.App.Services.Host;
using Excise.Core.Document;
using Excise.Core.Encryption;
using Excise.Core.Primitives;
using Microsoft.Extensions.Logging;
using ReactiveUI;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reactive;
using System.Threading.Tasks;

namespace Excise.App.ViewModels;

/// <summary>What <see cref="SignatureActions"/> needs from the window beyond <see cref="IAnnotationHost"/>.</summary>
internal interface ISignatureHost
{
    /// <summary>Open the click-to-place frame, on the page shown unless one is named.</summary>
    Task BeginPlacementAsync(PlacementRequest request, int? pageNumber = null);

    /// <summary>Draw the pages again; nothing was edited.</summary>
    void RedrawPages();

    /// <summary>Whether the open document has form fields.</summary>
    bool HasFormFields { get; }

    /// <summary>The form fields on a 1-based page.</summary>
    Func<int, IReadOnlyList<PdfField>> FormFieldsForPage { get; }

    /// <summary>The annotation that was right-clicked, or null.</summary>
    PdfAnnotation? ContextMenuAnnotation { get; }

    /// <summary>The 1-based page of the right-clicked annotation, or 0.</summary>
    int ContextMenuPageNumber { get; }
}

/// <summary>
/// Pictures of a signature (#2368, #2587): place the usual one or make one first, the list of saved
/// ones, and moving one that is on a page. Certificate signatures are
/// <see cref="CertificateSigningActions"/>'s.
/// </summary>
internal sealed class SignatureActions
{
    // The size a signature has the first time, in points: about 5 by 1.5 cm at most.
    private const double FirstWidth = 150;
    private const double FirstHeight = 45;
    private const double FirstInitialsWidth = 60;

    private readonly ILogger _logger;
    private readonly PdfDocumentService _documentService;
    private readonly SignatureStore _store;
    private readonly IFilePicker _filePicker;
    private readonly IDialogPresenter _dialogs;
    private readonly ToastService _toastService;
    private readonly EditHistoryService _history;
    private readonly IAnnotationHost _host;
    private readonly ISignatureHost _window;

    public SignatureActions(
        ILogger logger, PdfDocumentService documentService, SignatureStore store, IFilePicker filePicker,
        IDialogPresenter dialogs, ToastService toastService, EditHistoryService history,
        IAnnotationHost host, ISignatureHost window)
    {
        _logger = logger;
        _documentService = documentService;
        _store = store;
        _filePicker = filePicker;
        _dialogs = dialogs;
        _toastService = toastService;
        _history = history;
        _host = host;
        _window = window;
        PlaceSignatureCommand = ReactiveCommand.CreateFromTask(() => PlaceAsync(initials: false));
        PlaceInitialsCommand = ReactiveCommand.CreateFromTask(() => PlaceAsync(initials: true));
        ManageSignaturesCommand = ReactiveCommand.CreateFromTask(ManageAsync);
        MoveContextSignatureCommand = ReactiveCommand.CreateFromTask(() =>
            ContextMenuAnnotationIsSignature && _window.ContextMenuPageNumber >= 1
                ? MoveOrResizeAsync(_window.ContextMenuPageNumber, _window.ContextMenuAnnotation!)
                : Task.CompletedTask);
    }

    /// <summary>Annotate ▸ Place My Signature.</summary>
    public ReactiveCommand<Unit, Unit> PlaceSignatureCommand { get; }

    /// <summary>Annotate ▸ Place My Initials.</summary>
    public ReactiveCommand<Unit, Unit> PlaceInitialsCommand { get; }

    /// <summary>Annotate ▸ Signatures…</summary>
    public ReactiveCommand<Unit, Unit> ManageSignaturesCommand { get; }

    /// <summary>Right-click ▸ Move or Resize, on a placed signature.</summary>
    public ReactiveCommand<Unit, Unit> MoveContextSignatureCommand { get; }

    /// <summary>Whether the right-clicked annotation is a signature picture.</summary>
    public bool ContextMenuAnnotationIsSignature =>
        _window.ContextMenuAnnotation is { } annotation && PdfSignaturePictures.IsSignaturePicture(annotation);

    /// <summary>The unsigned signature field at a point of a page, or null.</summary>
    internal PdfField? UnsignedSignatureFieldAt(int pageNumber, double pdfX, double pdfY) =>
        _window.HasFormFields
            ? _window.FormFieldsForPage(pageNumber).FirstOrDefault(f =>
                f.FieldType == PdfFieldType.Signature
                && !f.RawDictionary.ContainsKey("V")
                && f.Rect?.Normalize() is { } r
                && pdfX >= r.Left && pdfX <= r.Right && pdfY >= r.Bottom && pdfY <= r.Top)
            : null;

    /// <summary>Put the usual signature picture in a form's signature box. The field stays unsigned.</summary>
    internal Task PlaceSignatureInFieldAsync(int pageNumber, PdfField field) =>
        field.Rect is { } box ? PlaceAsync(initials: false, (pageNumber, box)) : Task.CompletedTask;

    /// <summary>Annotate ▸ Place My Signature, Place My Initials: the usual one, or a new one when none is saved.</summary>
    /// <param name="box">A form's signature box to fit it to, as a 1-based page and rectangle.</param>
    public async Task PlaceAsync(bool initials, (int PageNumber, PdfRectangle Rect)? box = null)
    {
        if (!CanPlace())
            return;
        if (_store.Usual(initials) is { } usual && _store.LoadPicture(usual.Id) is { } picture)
            await BeginAsync(picture, usual, initials, box);
        else
            await MakeAndPlaceAsync(initials, box);
    }

    /// <summary>The signature or initials that <see cref="PlaceAsync"/> places, to look at. Null when none is saved.</summary>
    public global::Avalonia.Media.IImage? UsualPicture(bool initials) =>
        _store.Usual(initials) is { } usual && _store.LoadPicture(usual.Id) is { } picture ? SignaturePictures.ToPreview(picture) : null;

    /// <summary>Annotate ▸ Signatures…: the list, and what was chosen in it.</summary>
    public async Task ManageAsync()
    {
        while (true)
        {
            var list = new SignaturesDialogViewModel(_store, _documentService.IsDocumentLoaded);
            await _dialogs.ShowDialogAsync(list);

            if (list.ToPlace is { } id)
            {
                if (CanPlace() && _store.List().FirstOrDefault(s => s.Id == id) is { } stored)
                {
                    if (_store.LoadPicture(id) is { } picture)
                        await BeginAsync(picture, stored, stored.IsInitials, box: null);
                    else
                        _toastService.ShowError("This signature can't be read", "Delete it in Annotate > Signatures and add it again.");
                }
                return;
            }
            if (list.ToAdd is not { } initials)
                return;

            var made = new NewSignatureDialogViewModel(_filePicker, initials, placing: false);
            await _dialogs.ShowDialogAsync(made);
            if (made.Result is { } result)
                Save(result, made);
        }
    }

    /// <summary>
    /// A picture of a signature dropped on a page (#2462): its paper is made clear and the frame
    /// opens where it was dropped. It is not kept for next time.
    /// </summary>
    public Task PlaceFileAsync(string path, Func<double, double, (int PageNumber, PdfRectangle Rect)> placeAt)
    {
        if (!CanPlace())
            return Task.CompletedTask;
        if (SignaturePictures.FromFile(path, removePaper: true) is not { } picture)
        {
            _toastService.ShowError("The signature could not be placed", "There is no picture Excise can read in this file.");
            return Task.CompletedTask;
        }
        var (width, height) = FirstSize(picture, stored: null, initials: false);
        var at = placeAt(width, height);
        return _window.BeginPlacementAsync(
            new PlacementRequest("signature", SignaturePictures.ToPreview(picture), width, height,
                (page, rect) => Add(picture, "Signature", page, rect))
            {
                IsSignature = true,
                StartAt = at,
            },
            at.PageNumber);
    }

    /// <summary>A new signature picture for a certificate signature (#2557). Null when cancelled.</summary>
    public async Task<DecodedStampImage?> MakePictureAsync()
    {
        var made = new NewSignatureDialogViewModel(_filePicker, initials: false, placing: true);
        await _dialogs.ShowDialogAsync(made);
        if (made.Result is { } picture && made.KeepsForNextTime)
            Save(picture, made);
        return made.Result;
    }

    private bool CanPlace() =>
        _documentService.IsDocumentLoaded && _host.EnsureDocumentPermission(DocumentAction.Annotate, "Placing a signature");

    private async Task MakeAndPlaceAsync(bool initials, (int, PdfRectangle)? box)
    {
        var made = new NewSignatureDialogViewModel(_filePicker, initials, placing: true);
        await _dialogs.ShowDialogAsync(made);
        if (made.Result is not { } picture)
            return;
        await BeginAsync(picture, made.KeepsForNextTime ? Save(picture, made) : null, initials, box);
    }

    private StoredSignature? Save(DecodedStampImage picture, NewSignatureDialogViewModel made)
    {
        var stored = _store.Add(picture, made.SuggestedName, made.IsInitials);
        if (stored == null)
            _toastService.ShowError("The signature could not be saved", "It can still be placed now, but Excise will not have it next time.");
        return stored;
    }

    private Task BeginAsync(DecodedStampImage picture, StoredSignature? stored, bool initials, (int PageNumber, PdfRectangle Rect)? box)
    {
        var name = initials ? "initials" : "signature";
        var (width, height) = FirstSize(picture, stored, initials);
        return _window.BeginPlacementAsync(
            new PlacementRequest(name, SignaturePictures.ToPreview(picture), width, height,
                (page, rect) => Add(picture, initials ? "Initials" : "Signature", page, rect))
            {
                IsSignature = true,
                StartAt = box is { } b ? (b.PageNumber, FitBox(picture, b.PageNumber, b.Rect)) : null,
                // A form's box says nothing about the size wanted elsewhere.
                SizeUsed = stored == null || box != null ? null : (used, _) =>
                {
                    if (Math.Abs(used - stored.LastWidth) > 0.5)
                        _store.SetLastWidth(stored.Id, used);
                },
            },
            box?.PageNumber);
    }

    private static (double Width, double Height) FirstSize(DecodedStampImage picture, StoredSignature? stored, bool initials)
    {
        var aspect = (double)picture.Width / picture.Height;
        var width = stored is { LastWidth: > 0 }
            ? stored.LastWidth
            : Math.Min(initials ? FirstInitialsWidth : FirstWidth, FirstHeight * aspect);
        return (width, width / aspect);
    }

    /// <summary>The largest size of the picture's proportions inside a form's box, upright as the page is seen.</summary>
    private PdfRectangle FitBox(DecodedStampImage picture, int pageNumber, PdfRectangle box)
    {
        var sideways = _documentService.GetCurrentDocument()?.GetPage(pageNumber).Rotation is 90 or 270;
        return sideways
            ? ImageStampDecoder.FitInside(box, picture.Height, picture.Width)
            : ImageStampDecoder.FitInside(box, picture.Width, picture.Height);
    }

    private void Add(DecodedStampImage picture, string contents, int pageNumber, PdfRectangle rect)
    {
        PdfAnnotation AddTo() => _documentService.GetCurrentDocument()!.AddSignaturePicture(
            pageNumber, rect, picture.Rgb, picture.Width, picture.Height, picture.Alpha, contents);
        try
        {
            var annotation = AddTo();
            _host.MarkAnnotationEdited();
            _host.RecordAnnotationAdd($"Place {contents.ToLowerInvariant()}", pageNumber, annotation, AddTo);
        }
#pragma warning disable CA1031 // UI boundary: the failure is logged and shown to the user; nothing above catches it (#2385)
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error placing a signature picture");
            _toastService.ShowError($"The {contents.ToLowerInvariant()} could not be placed", ex.Message);
        }
#pragma warning restore CA1031
    }

    /// <summary>
    /// Right-click ▸ Move or Resize on a placed signature: the frame opens on it, and only its
    /// <c>/Rect</c> changes. The one on the page is hidden meanwhile, so it is not seen twice.
    /// </summary>
    public async Task MoveOrResizeAsync(int pageNumber, PdfAnnotation annotation)
    {
        if (_documentService.GetCurrentDocument() is not { } document || pageNumber < 1 || pageNumber > document.PageCount)
            return;
        if (annotation.IsLocked)
        {
            _toastService.ShowWarning("This annotation is locked", "Unlock it with Unlock Annotation in its right-click menu to move it.");
            return;
        }
        if (!_host.EnsureDocumentPermission(DocumentAction.Annotate, "Moving a signature"))
            return;

        var before = annotation.Rect.Normalize();
        var dictionary = annotation.RawDictionary;
        // Another program's form of the picture is left showing, and only the frame moves.
        var picture = PdfSignaturePictures.ReadPicture(document, annotation);
        var preview = picture == null
            ? null
            : SignaturePictures.ToPreview(SignaturePictures.Turn(
                new DecodedStampImage(picture.Rgb, picture.Alpha, picture.Width, picture.Height),
                document.GetPage(pageNumber).Rotation - picture.UprightAt));

        PdfObject? flags = null;
        void ShowAgain()
        {
            if (flags == null)
                dictionary.Remove("F");
            else
                dictionary["F"] = flags;
            _window.RedrawPages();
        }

        var request = new PlacementRequest("signature", preview, before.Width, before.Height, (page, rect) =>
        {
            ShowAgain();
            Move(document, page, annotation, before, rect);
        })
        {
            StartAt = (pageNumber, before),
            StaysOnPage = true,
            IsSignature = true,
            Cancelled = ShowAgain,
        };
        await _window.BeginPlacementAsync(request, pageNumber);
        // Read now: opening this frame may have closed one that had hidden the same picture.
        flags = dictionary.GetOptional("F");
        if (preview != null)
        {
            dictionary.SetInt("F", dictionary.GetInt("F", 0) | (int)PdfAnnotationFlags.Hidden);
            _window.RedrawPages();
        }
    }

    private void Move(PdfDocument document, int pageNumber, PdfAnnotation annotation, PdfRectangle before, PdfRectangle after)
    {
        // Finished without a change: the frame's own arithmetic differs only in the last digits.
        if (Math.Abs(before.Left - after.Left) < 0.01 && Math.Abs(before.Bottom - after.Bottom) < 0.01
            && Math.Abs(before.Right - after.Right) < 0.01 && Math.Abs(before.Top - after.Top) < 0.01)
            return;

        // A save can replace the document's objects, so a reference held from now would go stale.
        var locator = PdfAnnotationLocator.For(document, pageNumber, annotation);
        PdfSignaturePictures.MoveTo(annotation, after);
        _host.MarkAnnotationEdited();
        _history.Push("Move signature",
            () => MoveAgainAsync(locator, before, dirtyDelta: -1),
            () => MoveAgainAsync(locator, after, dirtyDelta: +1));
    }

    private async Task MoveAgainAsync(PdfAnnotationLocator locator, PdfRectangle rect, int dirtyDelta)
    {
        if (_documentService.GetCurrentDocument() is not { } document || locator.Find(document) is not { } target)
            throw new InvalidOperationException("The signature is no longer in the document.");
        PdfSignaturePictures.MoveTo(target, rect);
        _host.AdjustAnnotationBookkeeping(dirtyDelta);
        await _host.RefreshAfterDocumentMutationAsync();
    }
}
