using System;
using System.Collections.Generic;
using System.Linq;
using Excise.Core.Document;
using Excise.Objects.Primitives;
using Excise.Redaction.Matching;
using Excise.Redaction;

namespace Excise.App.Models;

/// <summary>
/// Represents a redaction area that has been marked but not yet applied.
/// Part of mark-then-apply workflow.
/// </summary>
internal class PendingRedaction
{
    /// <summary>
    /// Unique identifier for this pending redaction
    /// </summary>
    public Guid Id { get; set; } = Guid.NewGuid();

    /// <summary>
    /// Page number (1-based) where redaction will be applied
    /// </summary>
    public int PageNumber { get; set; }

    /// <summary>
    /// Page-scoped area to redact. GUI-created redactions are usually
    /// <see cref="PdfCoordinateSpace.ViewerDips"/>; services convert this
    /// through <see cref="PdfCoordinateMapper"/> before mutating the PDF.
    /// </summary>
    public PdfPageRect PageArea { get; set; } =
        PdfPageRect.FromContentPoints(1, new PdfRectangle(0, 0, 0, 0));

    /// <summary>
    /// The page node this mark was drawn on. <see cref="PageNumber"/> is only where that page
    /// sits NOW: delete, move or insert pages (or undo one) and the number changes while the
    /// page, and the text on it, does not. Null for a mark made with no document to anchor to.
    /// </summary>
    public PdfDictionary? PageIdentity { get; set; }

    /// <summary>
    /// True when the page this mark was drawn on is no longer in the document (it was deleted;
    /// undo brings it, and the mark, back). Such a mark redacts nothing.
    /// </summary>
    public bool IsOnRemovedPage { get; set; }

    /// <summary>
    /// True when the mark was made from a text selection (right-click Redact, #1659), not a
    /// dragged rectangle. Its area is then a run of words, and Apply also removes the underline,
    /// box, strike-through or highlight sized to that run (#1905); a dragged area is not a word.
    /// </summary>
    public bool FromTextSelection { get; set; }

    /// <summary>
    /// The search match this mark stands for (#2568), or null for an area. Such a mark is applied by its
    /// term, not by its rectangle, so <see cref="PageArea"/> is only where it is drawn.
    /// </summary>
    public SearchMark? Match { get; set; }

    /// <summary>What the page shows as marked: one box per line of a match, or the area.</summary>
    public IEnumerable<PdfPageRect> DrawnAreas => Match is { } match
        ? match.Boxes.Select(box => PdfPageRect.FromContentPoints(PageNumber, box))
        : [PageArea];

    /// <summary>
    /// Preview of text that will be removed (for user review)
    /// </summary>
    public string PreviewText { get; set; } = string.Empty;

    /// <summary>
    /// When this redaction was marked
    /// </summary>
    public DateTime MarkedTime { get; set; } = DateTime.Now;

    /// <summary>
    /// User-friendly display text
    /// </summary>
    public string DisplayText =>
        $"{PageText}: {(string.IsNullOrWhiteSpace(PreviewText) ? Strings.Area : PreviewText)}";

    /// <summary>The words around a search match.</summary>
    public string ContextText => Match?.Context ?? PreviewText;

    public string PageText => IsOnRemovedPage ? Strings.RemovedPage : UiText.Format(Strings.Page2, PageNumber);
}

/// <summary>Which match a mark stands for.</summary>
/// <param name="Term">The searched text and its rules.</param>
/// <param name="Boxes">One box per line, in the page's content points, which turning the page does not change.</param>
/// <param name="Place">Page text, a form field or a comment.</param>
/// <param name="Context">The words around it.</param>
internal sealed record SearchMark(
    SearchTerm Term, IReadOnlyList<PdfRectangle> Boxes, TextMatchPlace Place, string Context)
{
    private const double SameBoxTolerance = 0.5;

    /// <summary>Whether a match with these boxes, on the same page, is this one.</summary>
    public bool IsSameAs(IReadOnlyList<PdfRectangle> boxes, TextMatchPlace place) =>
        place == Place && boxes.Count > 0 && Boxes.Count > 0
        && Math.Abs(boxes[0].Left - Boxes[0].Left) <= SameBoxTolerance
        && Math.Abs(boxes[0].Bottom - Boxes[0].Bottom) <= SameBoxTolerance
        && Math.Abs(boxes[0].Right - Boxes[0].Right) <= SameBoxTolerance;
}
