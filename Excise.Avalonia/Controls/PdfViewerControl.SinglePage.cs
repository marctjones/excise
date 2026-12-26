using System.Threading.Tasks;
using global::Avalonia;
using global::Avalonia.Controls;
using global::Avalonia.Input;
using Excise.Core.Document;

namespace Excise.Avalonia.Controls;

/// <summary>
/// The viewer's side of the single-page view (#1842 step 7): the wiring, the
/// public overlay API it draws, and the render state the view publishes through
/// the viewer's own styled properties. Tests reach the view's parts and seams
/// through <c>SinglePagePart</c> itself (#1842 Phase B).
/// </summary>
public partial class PdfViewerControl
{
    /// <summary>
    /// Wire the single-page view to this viewer: it reads the viewer's state, takes its
    /// placeholder picture from the continuous view, and reports finished selections and
    /// typewriter edits back here. Called once, from <see cref="WireTemplateParts"/>.
    /// </summary>
    private void WireSinglePageView()
    {
        SinglePagePart.TextSelected += (_, e) => TextSelected?.Invoke(this, e);
        SinglePagePart.TypewriterTextCreated += (_, e) => TypewriterTextCreated?.Invoke(this, e);
        SinglePagePart.TypewriterTextEdited += (_, e) => TypewriterTextEdited?.Invoke(this, e);
        SinglePagePart.TypewriterTextBoundsChanged += (_, e) => TypewriterTextBoundsChanged?.Invoke(this, e);
        SinglePagePart.TypewriterTextDeleted += (_, e) => TypewriterTextDeleted?.Invoke(this, e);
        SinglePagePart.Attach(this, ContinuousPart);
    }

    // The single-page view is the only writer of the viewer's render state; the
    // properties stay the viewer's so hosts and bindings see no change.
    internal void SetIsLoadingFromSinglePageView(bool value) => IsLoading = value;
    internal void SetHasErrorFromSinglePageView(bool value) => HasError = value;
    internal void SetErrorMessageFromSinglePageView(string? value) => ErrorMessage = value;

    // ── public overlay API, drawn by the single-page view ─────────────────────

    /// <summary>
    /// Add a search highlight rectangle at the specified coordinates.
    /// </summary>
    public void AddSearchHighlight(PdfPageRect area, bool isCurrent = false) => SinglePagePart.AddSearchHighlight(area, isCurrent);

    /// <summary>
    /// The search highlights of the continuous view (#2523): <paramref name="pageHighlights"/>
    /// gives one page's match rectangles (1-based page number) and is asked only for the pages
    /// on screen; <paramref name="current"/> is drawn stronger. The single-page view draws the
    /// shown page's matches through <see cref="SetCurrentPageSearchHighlights"/>.
    /// </summary>
    public void SetSearchHighlights(
        System.Func<int, System.Collections.Generic.IReadOnlyList<PdfPageRect>>? pageHighlights, PdfPageRect? current) =>
        SetSearchHighlights(pageHighlights, current is { } area ? [area] : []);

    /// <summary>As above, for a current match with a rectangle on each line it runs over (#2612).</summary>
    public void SetSearchHighlights(
        System.Func<int, System.Collections.Generic.IReadOnlyList<PdfPageRect>>? pageHighlights,
        System.Collections.Generic.IReadOnlyList<PdfPageRect> current) =>
        ContinuousPart.SetSearchHighlights(pageHighlights, current);

    /// <summary>
    /// The single-page view's highlights: the shown page's matches, drawn in one pass (#2516);
    /// <paramref name="current"/> is drawn stronger.
    /// </summary>
    public void SetCurrentPageSearchHighlights(
        System.Collections.Generic.IReadOnlyList<PdfPageRect> areas, PdfPageRect? current) =>
        SetCurrentPageSearchHighlights(areas, current is { } area ? [area] : []);

    /// <summary>As above, for a current match with a rectangle on each line it runs over (#2612).</summary>
    public void SetCurrentPageSearchHighlights(
        System.Collections.Generic.IReadOnlyList<PdfPageRect> areas,
        System.Collections.Generic.IReadOnlyList<PdfPageRect> current) =>
        SinglePagePart.SetSearchHighlights(areas, current);

    /// <summary>Scroll <paramref name="area"/> into view in the view on screen (#2523).</summary>
    /// <param name="coveredTop">How much of the viewer's top, in DIPs, something else is drawn over (#2553).</param>
    public void RevealPageArea(PdfPageRect area, double coveredTop = 0)
    {
        if (ViewMode == PdfViewMode.Continuous)
            ContinuousPart.RevealAreaContinuous(area, coveredTop);
        else
            SinglePagePart.RevealArea(area, coveredTop);
    }

    /// <summary>
    /// Clear all search highlights.
    /// </summary>
    public void ClearSearchHighlights() => SinglePagePart.ClearSearchHighlights();

    /// <summary>
    /// The areas marked for redaction in the continuous view (#2568): <paramref name="pageMarks"/>
    /// gives one page's (1-based page number) and is asked only for the pages on screen; null for
    /// none. The single-page view draws the shown page's through <see cref="AddPendingRedaction"/>.
    /// </summary>
    public void SetRedactionMarks(
        System.Func<int, System.Collections.Generic.IReadOnlyList<PdfPageRect>>? pageMarks) =>
        ContinuousPart.SetRedactionMarks(pageMarks);

    /// <summary>
    /// Add a pending redaction overlay at the specified coordinates.
    /// </summary>
    public void AddPendingRedaction(PdfPageRect area) => SinglePagePart.AddPendingRedaction(area);

    /// <summary>
    /// Clear all pending redaction overlays.
    /// </summary>
    public void ClearPendingRedactions() => SinglePagePart.ClearPendingRedactions();

    /// <summary>
    /// Add an applied redaction overlay (black rectangle) at the specified coordinates.
    /// </summary>
    public void AddAppliedRedaction(PdfPageRect area) => SinglePagePart.AddAppliedRedaction(area);

    /// <summary>
    /// Clear all applied redaction overlays.
    /// </summary>
    public void ClearAppliedRedactions() => SinglePagePart.ClearAppliedRedactions();

    /// <summary>Clear any in-progress text selection (e.g. switching pages).</summary>
    public void ClearSelectionHighlight() => SinglePagePart.ClearSelectionHighlight();

    // ── the viewer's own calls into the single-page view, under the names its
    //    reactions and input handlers have always used ─────────────────────────
    internal Task RenderCurrentPageAsync() => SinglePagePart.RenderCurrentPageAsync();
    internal void ClearDisplay() => SinglePagePart.ClearDisplay();
    internal void RedrawTypewriterLayer() => SinglePagePart.RedrawTypewriterLayer();
    internal void RedrawHiddenTextOverlays() => SinglePagePart.RedrawHiddenTextOverlays();
    internal void DiscardEmptyPendingTypewriterText(System.Guid? except = null) =>
        SinglePagePart.DiscardEmptyPendingTypewriterText(except);
    internal Point GetPressPoint(PointerEventArgs e) => SinglePagePart.GetPressPoint(e);
    internal PdfPageRect ViewerDipsRect(Rect rect, int pageNumber) => SinglePagePart.ViewerDipsRect(rect, pageNumber);
}
