using Excise.Core.Document;
using PdfCoreDocument = Excise.Core.Document.PdfDocument;

namespace Excise.App.ViewModels;

/// <summary>What the features ask of the page viewer, which listens while it shows this document.</summary>
internal sealed class ViewerRequests
{
    /// <summary>
    /// Raised by a structural page mutation, BEFORE the document is reloaded, so
    /// the continuous view can snapshot the reader's position (page + intra-page
    /// fraction) and restore it after the rebuild rather than jumping to the top of
    /// the page (#846). Opening/closing a document does NOT raise it — those
    /// intentionally reset the reading position. Raised by rotate, remove, and
    /// move; page identity across remove/move is handled by anchoring to
    /// CurrentPage (which the VM already remaps for the reader's content).
    /// </summary>
    internal event EventHandler? PreserveReadingPositionRequested;

    /// <summary>
    /// Raised when the document's page structure changed but the document
    /// INSTANCE did not (#917). The viewer rebuilds its continuous layout from
    /// the Document property changing, and an Avalonia styled property does not
    /// raise that for an unchanged reference — so with one document this event
    /// is the only thing that tells it to re-lay-out.
    /// </summary>
    internal event EventHandler? DocumentStructureChanged;

    /// <summary>
    /// A save wrote the document on screen unchanged and reopened it: the viewer
    /// keeps its pages up until the reopened document renders them (#1876).
    /// </summary>
    internal event EventHandler<PdfCoreDocument>? KeepPagesOnScreenRequested;

    /// <summary>Scroll an area of a page into view.</summary>
    internal event EventHandler<PdfPageRect>? PageAreaRevealRequested;

    /// <summary>
    /// #1650: the page a "current page" COMMAND acts on — the page with the
    /// greatest visible area in the viewport, supplied by the viewer.
    /// </summary>
    /// <remarks>
    /// <para><see cref="PageNavigationViewModel.CurrentPageIndex"/> tracks the viewer's scroll anchor,
    /// which is the page owning the TOP EDGE of the viewport. That is right for
    /// anchoring and wrong for commands: two pixels of the previous page
    /// peeking in at the top made it "current" while the reader was looking at
    /// the next one, and Remove Current Page removed the page they were not
    /// looking at. Reported live.</para>
    /// <para>Null when no viewer is bound (headless view-model tests, a window
    /// mid-teardown), in which case <see cref="PageViewFeature.CommandTargetPageIndex"/> falls
    /// back to the anchor — the old behaviour, which is still the best answer
    /// available without a viewport.</para>
    /// </remarks>
    internal Func<int?>? MostVisiblePageProvider { get; set; }

    internal void PreserveReadingPosition() => PreserveReadingPositionRequested?.Invoke(this, EventArgs.Empty);

    internal void ShowNewStructure() => DocumentStructureChanged?.Invoke(this, EventArgs.Empty);

    internal void KeepPagesOnScreen(PdfCoreDocument saved) => KeepPagesOnScreenRequested?.Invoke(this, saved);

    internal void RevealArea(PdfPageRect area) => PageAreaRevealRequested?.Invoke(this, area);
}
