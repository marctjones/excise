using Excise.App.Services;
using Excise.Core.Document;
using ReactiveUI;
using System;

namespace Excise.App.ViewModels;

/// <summary>
/// The one click-to-place frame of a window (#2586): opens it, finishes it into the document, or
/// drops it. What is placed and how it is written belongs to the caller's <see cref="PlacementRequest"/>.
/// </summary>
internal sealed class PlacementActions : ViewModelBase, ISaveParticipant
{
    private readonly PdfDocumentService _documentService;

    public PlacementActions(PdfDocumentService documentService, DocumentLifecycle lifecycle)
    {
        ArgumentNullException.ThrowIfNull(lifecycle);
        _documentService = documentService;
        lifecycle.Closing += (_, _) => Cancel();
    }

    private PagePlacementViewModel? _placement;

    /// <summary>The open frame, or null.</summary>
    public PagePlacementViewModel? Placement
    {
        get => _placement;
        private set => this.RaiseAndSetIfChanged(ref _placement, value);
    }

    /// <summary>Open the frame on 1-based page <paramref name="pageNumber"/>, finishing one already open.</summary>
    public void Begin(PlacementRequest request, int pageNumber)
    {
        Finish();
        if (PageAt(pageNumber) == null)
            return;
        Placement = new PagePlacementViewModel(request, PageAt, pageNumber);
    }

    /// <summary>
    /// Write the item where the frame is and close the frame. An item still following the pointer
    /// was never put down, so it is dropped.
    /// </summary>
    /// <returns>Whether anything was written.</returns>
    public bool Finish()
    {
        if (Placement is not { } placement)
            return false;
        if (!placement.IsPlaced)
        {
            Cancel();
            return false;
        }

        Placement = null;
        return Write(placement);
    }

    /// <summary>Close the frame; nothing is written.</summary>
    public void Cancel()
    {
        if (Placement is not { } placement)
            return;
        Placement = null;
        placement.Request.Cancelled?.Invoke();
    }

    /// <summary>
    /// Escape: drops the item. Marks placed several at a time are kept when put down; Escape only
    /// stops the tool, so the last mark is not lost.
    /// </summary>
    public void Escape()
    {
        if (Placement is { IsPlaced: true, Request.Repeats: true })
            Finish();
        else
            Cancel();
    }

    /// <summary>Delete: drops the item; a tool that places several goes on with the next.</summary>
    public void Delete()
    {
        if (Placement is { IsPlaced: true, Request.Repeats: true } placement)
            placement.PickUp();
        else
            Cancel();
    }

    /// <summary>
    /// A click on the page away from the frame: puts the item down, or, when it is down already,
    /// finishes it (and puts the next one down, for a tool that places several).
    /// </summary>
    public void ClickPage(int pageNumber, double pdfX, double pdfY)
    {
        if (Placement is not { } placement)
            return;
        if (!placement.IsPlaced)
        {
            placement.PutDownAt(pageNumber, pdfX, pdfY);
        }
        else if (placement.Request.Repeats)
        {
            Write(placement);
            placement.PutDownAt(pageNumber, pdfX, pdfY);
        }
        else
        {
            Finish();
        }
    }

    private static bool Write(PagePlacementViewModel placement)
    {
        // The page can be deleted while the frame is open.
        if (placement.ContentRect is not { } rect)
        {
            placement.Request.Cancelled?.Invoke();
            return false;
        }
        placement.Request.SizeUsed?.Invoke(placement.Width, placement.Height);
        placement.Request.Commit(placement.PageNumber, rect);
        return true;
    }

    private PdfPage? PageAt(int pageNumber) =>
        _documentService.GetCurrentDocument() is { } document && pageNumber >= 1 && pageNumber <= document.PageCount
            ? document.GetPage(pageNumber)
            : null;

    /// <summary>A save writes an item that is down on the page, as it does a text box being typed.</summary>
    bool ISaveParticipant.PrepareForSave(PdfDocument document)
    {
        if (Placement is not { Request.IsDroppedBySaving: true })
            return Finish();
        Cancel();
        return false;
    }

    void ISaveParticipant.SaveCommitted() { }

    bool ISaveParticipant.SaveFailed() => false;
}
