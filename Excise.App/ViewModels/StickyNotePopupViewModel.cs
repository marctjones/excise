using Excise.Core.Document;
using Excise.Core.Primitives;
using ReactiveUI;
using System;
using System.Reactive;
using System.Threading.Tasks;

namespace Excise.App.ViewModels;

/// <summary>
/// The interactive post-it card (#1788, reworked to a real post-it look by
/// #1794) — bound by <c>Views/StickyNotePopupView.axaml</c>. One instance
/// exists while a note is being typed (new, #2455) or edited in place; <see cref="MainWindowViewModel.StickyNotePopup"/>
/// is null the rest of the time and the view collapses to nothing.
///
/// <para>Deliberately holds no reference to <see cref="MainWindowViewModel"/>
/// or to <c>Excise.Core</c>'s document mutation surface — it only carries the
/// text being typed and where the note lives, and calls back into whatever
/// <see cref="MainWindowViewModel"/> supplied at construction. That keeps the
/// popup's own logic (a text box and a commit gesture) independent of how the
/// host chooses to persist it.</para>
/// </summary>
internal sealed class StickyNotePopupViewModel : ReactiveObject
{
    /// <summary>1-based page the note lives on.</summary>
    public int PageNumber { get; }

    /// <summary>The note's own /Rect — the identity <see cref="AnnotationWorkflowService"/>'s
    /// rect-match uses to find the corresponding annotation in the save document.
    /// Its true anchor location (#1797); never used for on-screen positioning —
    /// see <see cref="DisplayRect"/>.</summary>
    public PdfRectangle Rect { get; }

    /// <summary>
    /// Where/how big the card appears on screen (#1797) — the linked
    /// <c>/Popup</c>'s own <c>/Rect</c>, independent of <see cref="Rect"/>.
    /// MainWindow's code-behind reads this (not <see cref="Rect"/>) to
    /// position the editing overlay, so reopening a note the user dragged
    /// away from its anchor opens exactly where the card now sits.
    /// </summary>
    public PdfRectangle DisplayRect { get; private set; }

    /// <summary>
    /// Moves a new note's card by a distance in points (#2455), so one placed at the edge of
    /// the window opens fully in view; MainWindow measures the overflow. A note already in
    /// the document opens where its card is; it moves only by a drag (undoable).
    /// </summary>
    internal void MoveNewCardBy(double dxPoints, double dyPoints)
    {
        if (!IsNew)
            return;
        var r = DisplayRect;
        DisplayRect = new PdfRectangle(r.Left + dxPoints, r.Bottom + dyPoints, r.Right + dxPoints, r.Top + dyPoints);
    }

    /// <summary>
    /// The user dragged the card's corner (#1647): its new rectangle in content points. Written
    /// to the document with the text, when the card closes or the file is saved.
    /// </summary>
    internal void Resize(PdfRectangle rect)
    {
        DisplayRect = rect;
        IsResized = true;
    }

    /// <summary>Whether <see cref="DisplayRect"/> holds a size the document does not have yet (#1647).</summary>
    internal bool IsResized { get; set; }

    /// <summary>
    /// Where the user dragged the open card to, in the window (#1647), or null while it follows
    /// its place on the page. Never written to the document: the note and the place its card
    /// opens at stay where they are.
    /// </summary>
    internal (double X, double Y)? FloatingAt { get; set; }

    /// <summary>
    /// False for a note its author locked: §12.5.3 keeps a Locked annotation's size, so the card
    /// has no corner to drag (#1647). The open card can still be moved, which changes nothing in the file.
    /// </summary>
    public bool CanResize { get; init; } = true;

    /// <summary>
    /// True while the card was opened by resting the pointer on the note's icon (#2455, the
    /// Open notes on hover setting): it closes when the pointer leaves, and stays open once
    /// the user clicks into it.
    /// </summary>
    internal bool OpenedByHover { get; set; }

    /// <summary>Whether the pointer is over the card, as its view reports it (#2455).</summary>
    internal bool IsPointerOverCard { get; private set; }

    /// <summary>Called when the pointer leaves the card, for a card opened by hover (#2455).</summary>
    internal Action? PointerLeftCard { get; set; }

    /// <summary>The view's report of the pointer entering or leaving the card.</summary>
    internal void SetPointerOverCard(bool over)
    {
        IsPointerOverCard = over;
        if (!over)
            PointerLeftCard?.Invoke();
    }

    /// <summary>Set until a new card has been brought into view once; after that it follows the page as it scrolls.</summary>
    internal bool NeedsBringIntoView { get; set; }

    private double _cardWidthDips = 200;

    /// <summary>
    /// The card's on-screen size in DIPs (#1794) — set by MainWindow's
    /// code-behind from <c>PdfViewerControl.GetViewerPositionForPageRect</c>,
    /// the one coordinate-conversion boundary this feature crosses, so the
    /// card lands at the note's /Popup /Rect at the current zoom. Defaulted rather than nullable so
    /// the view has a sane size for the one frame before the host's first
    /// positioning pass runs.
    /// </summary>
    public double CardWidthDips
    {
        get => _cardWidthDips;
        set => this.RaiseAndSetIfChanged(ref _cardWidthDips, value);
    }

    private double _cardHeightDips = 150;

    /// <summary>See <see cref="CardWidthDips"/>.</summary>
    public double CardHeightDips
    {
        get => _cardHeightDips;
        set => this.RaiseAndSetIfChanged(ref _cardHeightDips, value);
    }

    private string _text;

    /// <summary>The text being typed, two-way bound to the card's TextBox.</summary>
    public string Text
    {
        get => _text;
        set
        {
            this.RaiseAndSetIfChanged(ref _text, value);
            UpdateTextDirection();
        }
    }

    private bool _isRightToLeft;

    /// <summary>
    /// Base paragraph direction for <see cref="Text"/>, bound to the card's
    /// edit-in-place TextBox's <c>FlowDirection</c> through
    /// <c>RightToLeftFlowDirectionConverter</c> (#2150: no Avalonia types here).
    /// Avalonia's TextBox defaults to LeftToRight
    /// regardless of content, so typing Arabic/Hebrew into a note showed and
    /// edited it in the wrong direction (#1916). Recomputed from <see
    /// cref="Text"/> by UAX #9's P2/P3 first-strong rule — see <see
    /// cref="UpdateTextDirection"/>. The TextBox's own <c>TextAlignment</c> is
    /// left at its default (<c>Start</c>), which already resolves to Left
    /// under LeftToRight and Right under RightToLeft — binding this alone
    /// covers alignment too, with no second property to keep in sync.
    /// </summary>
    public bool IsRightToLeft
    {
        get => _isRightToLeft;
        private set => this.RaiseAndSetIfChanged(ref _isRightToLeft, value);
    }

    /// <summary>
    /// UAX #9 P2/P3: the base direction is the first character that is
    /// unambiguously strong-RTL or strong-LTR, skipping neutrals (whitespace,
    /// digits, punctuation) — not "contains any RTL character", which would
    /// flip an otherwise-English note over one stray Hebrew word. Reuses
    /// <see cref="Excise.Core.Text.BidiReorderer.FirstStrongLetterIsRtl"/> (internal,
    /// reachable here via InternalsVisibleTo) rather than a second definition
    /// of which scripts are RTL.
    /// </summary>
    private void UpdateTextDirection()
    {
        IsRightToLeft = Excise.Core.Text.BidiReorderer.FirstStrongLetterIsRtl(_text);
    }

    /// <summary>
    /// Commits the text (create if new, update if editing an existing note)
    /// and collapses the card back to the note's icon (#2455). Click-away
    /// (<c>MainWindowViewModel.CommitOpenStickyNotePopup()</c>, called by
    /// MainWindow's light-dismiss handler for a press OUTSIDE this control's
    /// visual tree) and Escape (a KeyBinding in the view — #1794, replacing
    /// the old "Done" button as the keyboard-only out) both invoke this same
    /// command.
    /// </summary>
    public ReactiveCommand<Unit, Unit> CommitCommand { get; }

    /// <summary>
    /// True while the card is for a note not yet in the document (#2455): closing it with text
    /// creates the note, closing it empty leaves nothing behind. Cleared once the note exists.
    /// </summary>
    internal bool IsNew { get; set; }

    /// <summary>
    /// The note's author set LockedContents (§12.5.3, #2508): the card shows the text and
    /// cannot change it, and closing it writes nothing.
    /// </summary>
    public bool IsReadOnly { get; init; }

    public StickyNotePopupViewModel(
        int pageNumber, PdfRectangle rect, PdfRectangle displayRect, string initialText,
        Func<StickyNotePopupViewModel, Task> onCommit, bool isNew = false)
    {
        ArgumentNullException.ThrowIfNull(onCommit);
        PageNumber = pageNumber;
        Rect = rect;
        DisplayRect = displayRect;
        IsNew = isNew;
        NeedsBringIntoView = isNew;
        _text = initialText;
        UpdateTextDirection();
        CommitCommand = ReactiveCommand.CreateFromTask(() => onCommit(this));
    }
}
