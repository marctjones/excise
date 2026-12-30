using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Reactive;
using Excise.Avalonia.Controls;
using ReactiveUI;
using Excise.App.Services;
using Excise.Authoring.Editing;
using Excise.Core.Document;
using Excise.Fonts;
using Excise.Objects.Encryption;
using Excise.Objects.Primitives;
using Microsoft.Extensions.Logging;

namespace Excise.App.ViewModels;

/// <summary>
/// Type-over text: the pending text boxes, adding, editing, moving and deleting them as undoable
/// edits, the unencodable-character warning, discarding them, finding the next page that has
/// one, and drawing them into the pages on save. Split out of <c>MainWindowViewModel</c> (#2381).
/// The window keeps the typewriter tool itself and forwards these members under the same names,
/// so XAML bindings and tests are unchanged. It reaches the window only through
/// <see cref="ITypewriterHost"/>; the style inspector is <see cref="TypewriterStyleInspector"/>.
/// </summary>
internal sealed class TypewriterActions : ViewModelBase, Services.ISaveParticipant
{
    private readonly ILogger _logger;
    private readonly ToastService _toastService;
    private readonly EditHistoryService _history;
    private readonly DocumentStateManager _fileState;
    private readonly TypewriterStyleInspector _style;
    private readonly ITypewriterHost _host;

    public TypewriterActions(
        ILogger logger,
        ToastService toastService,
        EditHistoryService history,
        DocumentStateManager fileState,
        TypewriterStyleInspector style,
        ITypewriterHost host,
        DocumentLifecycle? lifecycle = null)
    {
        _logger = logger;
        _toastService = toastService;
        _history = history;
        _fileState = fileState;
        _style = style;
        _host = host;
        if (lifecycle != null)
            lifecycle.Closing += (_, _) =>
            {
                // Not a change to the document: Find must not search the one that is going, or coming.
                DropBoxes();
                CountBoxes();
            };

        TextCreatedCommand = ViewerEventCommand.Create<TypewriterTextCreatedEventArgs>(
            e => OnTypewriterTextCreated(e.Rect, e.PageNumber));
        TextEditedCommand = ViewerEventCommand.Create<TypewriterTextEditedEventArgs>(
            e => OnTypewriterTextEdited(e.OperationId, e.Text, e.PageNumber));
        TextBoundsChangedCommand = ViewerEventCommand.Create<TypewriterTextBoundsChangedEventArgs>(
            e => OnTypewriterTextBoundsChanged(e.OperationId, e.Rect, e.PageNumber));
        TextDeletedCommand = ViewerEventCommand.Create<TypewriterTextDeletedEventArgs>(
            e => OnTypewriterTextDeleted(e.OperationId));
        DiscardPendingTypewriterEditsCommand = ReactiveCommand.Create(DiscardPendingTypewriterEdits);
        GoToNextPendingTypewriterEditCommand = ReactiveCommand.Create(GoToNextPendingTypewriterEdit);
    }

    public ReactiveCommand<Unit, Unit> DiscardPendingTypewriterEditsCommand { get; }

    public ReactiveCommand<Unit, Unit> GoToNextPendingTypewriterEditCommand { get; }

    // The viewer's typewriter events, bound in MainWindow.axaml (#2431).
    public ReactiveCommand<TypewriterTextCreatedEventArgs, Unit> TextCreatedCommand { get; }
    public ReactiveCommand<TypewriterTextEditedEventArgs, Unit> TextEditedCommand { get; }
    public ReactiveCommand<TypewriterTextBoundsChangedEventArgs, Unit> TextBoundsChangedCommand { get; }
    public ReactiveCommand<TypewriterTextDeletedEventArgs, Unit> TextDeletedCommand { get; }

    public ObservableCollection<PdfTypewriterTextOperation> TypewriterTextOperations { get; } = new();

    public void OnTypewriterTextCreated(PdfRectangle rect, int pageNumber)
    {
        if (!_host.HasViewerDocument)
            return;
        if (_host.RejectEditWhileApplyingRedactions())
            return;

        // Defence in depth for callers that bypass the mode toggle (#642).
        if (!_host.EnsureDocumentPermission(DocumentAction.ModifyContents, Strings.AddingTextTypewriter))
        {
            return;
        }

        // #781: seed the box with the current inspector style so "set the
        // style, then draw" carries the chosen look onto the new box, and make
        // the fresh box the inspector's active target.
        var created = PdfTypewriterTextOperation.Create(
            pageNumber,
            rect,
            string.Empty,
            _style.BuildInspectorStyle());

        RecordTypewriterEdit(Strings.AddTextBox, () =>
        {
            TypewriterTextOperations.Add(created);
            RefreshTypewriterEditState();
        });
        _style.SetActiveTypewriterOperation(created.Id);
        _logger.LogInformation("Added typewriter text box on page {Page}", pageNumber);
    }

    public void OnTypewriterTextEdited(Guid operationId, string text, int pageNumber)
    {
        var operationIndex = IndexOfTypewriterOperation(operationId);
        // #1979: restoring a box queues TextChanged after history replay ends.
        // Rehydrating unchanged text is not an edit and must not erase Redo.
        if (operationIndex < 0 || TypewriterTextOperations[operationIndex].Text == text)
            return;

        RecordTypewriterEdit(Strings.EditText, () =>
        {
            var index = IndexOfTypewriterOperation(operationId);
            if (index < 0)
                return;
            TypewriterTextOperations[index] = TypewriterTextOperations[index].WithText(text);
            RefreshTypewriterEditState();
        });
        _style.SetActiveTypewriterOperation(operationId); // #781: typing targets the inspector
        WarnIfTypewriterTextUnencodable(operationId);
        _logger.LogDebug("Edited typewriter text on page {Page}", pageNumber);
    }

    // Boxes already warned about, so one box gets one warning per stretch of
    // unencodable text rather than one per keystroke.
    private readonly HashSet<Guid> _typewriterUnencodableWarned = new();

    /// <summary>
    /// #1671: typewriter text is written with a base-14 font, and a character
    /// outside its encoding is refused at save/print time. Say so when it is
    /// typed, while the user can still fix it, instead of at save.
    /// </summary>
    private void WarnIfTypewriterTextUnencodable(Guid operationId)
    {
        var index = IndexOfTypewriterOperation(operationId);
        if (index < 0)
            return;

        var operation = TypewriterTextOperations[index];
        var font = operation.Style.CreateFont();
        var listed = font.DescribeUnencodable(operation.Text);
        if (listed == null)
        {
            _typewriterUnencodableWarned.Remove(operationId);
            return;
        }

        if (!_typewriterUnencodableWarned.Add(operationId))
            return;

        _toastService.ShowWarning(
            Strings.ThisTextCannotBeSavedAs,
            UiText.Format(Strings.TheFontHasNoCharacterFor, font.BaseFont, listed));
    }

    public void OnTypewriterTextBoundsChanged(Guid operationId, PdfRectangle rect, int pageNumber)
    {
        if (IndexOfTypewriterOperation(operationId) < 0)
            return;

        RecordTypewriterEdit(Strings.MoveTextBox, () =>
        {
            var index = IndexOfTypewriterOperation(operationId);
            if (index < 0)
                return;
            TypewriterTextOperations[index] = TypewriterTextOperations[index].WithPageAndBounds(pageNumber, rect);
            RefreshTypewriterEditState();
        });
        _style.SetActiveTypewriterOperation(operationId); // #781: moving targets the inspector
        _logger.LogDebug("Moved/resized typewriter text on page {Page}", pageNumber);
    }

    public void OnTypewriterTextDeleted(Guid operationId)
    {
        if (IndexOfTypewriterOperation(operationId) < 0)
            return;

        RecordTypewriterEdit(Strings.DeleteTextBox, () =>
        {
            var index = IndexOfTypewriterOperation(operationId);
            if (index < 0)
                return;
            TypewriterTextOperations.RemoveAt(index);
            RefreshTypewriterEditState();
        });
        if (_style.ActiveTypewriterOperationId == operationId)
            _style.ClearActiveTypewriterOperation(); // #781: don't point the inspector at a dead box
        _logger.LogInformation("Deleted pending typewriter text");
    }

    /// <summary>
    /// Run a mutation of the pending type-over collection and record a snapshot
    /// memento (#782). The ops are immutable records, so a shallow before/after
    /// copy of the collection is a complete, exact reversal. Undo/redo restore
    /// the collection directly — never through the OnTypewriter* handlers — so
    /// replay cannot re-enter the history.
    /// </summary>
    internal void RecordTypewriterEdit(string description, Action mutate)
    {
        var before = TypewriterTextOperations.ToList();
        mutate();
        var after = TypewriterTextOperations.ToList();
        _history.Push(
            description,
            () => RestoreTypewriterOperations(before),
            () => RestoreTypewriterOperations(after));
    }

    private void RestoreTypewriterOperations(List<PdfTypewriterTextOperation> snapshot)
    {
        TypewriterTextOperations.Clear();
        foreach (var operation in snapshot)
            TypewriterTextOperations.Add(operation);
        RefreshTypewriterEditState();
    }

    internal int IndexOfTypewriterOperation(Guid operationId)
    {
        for (var i = 0; i < TypewriterTextOperations.Count; i++)
        {
            if (TypewriterTextOperations[i].Id == operationId)
                return i;
        }

        return -1;
    }

    /// <summary>The boxes that hold text, which the next save draws into the pages.</summary>
    internal List<PdfTypewriterTextOperation> UnsavedText() =>
        TypewriterTextOperations.Where(operation => operation.IsPending && operation.HasText).ToList();

    internal bool ApplyPendingTypewriterText(PdfDocument document)
    {
        var pending = UnsavedText();
        if (pending.Count == 0)
            return false;

        PdfTypewriterTextApplier.Apply(document, pending);
        _logger.LogInformation("Flattened {Count} typewriter text edit(s)", pending.Count);
        return true;
    }

    /// <summary>
    /// A save drew the pending typewriter text into the pages and then failed to write
    /// (#1989). The text is now part of the in-memory pages, so keeping the overlays would
    /// draw it a second time on the next save. The overlays go, the edits stay counted as
    /// unsaved, and the undo history goes with the overlays it would restore.
    /// </summary>
    /// <returns>True: the caller re-renders the pages so the drawn text shows.</returns>
    internal bool KeepFlattenedTypewriterAfterFailedSave()
    {
        _fileState.FlattenedTypewriterEditsCount += _fileState.TypewriterEditsCount;
        ClearPendingTypewriterText();
        _history.Clear();
        _logger.LogWarning("Save failed after typewriter text was drawn into the pages; kept it there, unsaved");
        return true;
    }

    private bool _flattenedForSave;
    private TypedTextBeforeSave? _beforeSave;

    /// <summary>A save draws the pending typed text into the pages (#2381).</summary>
    bool Services.ISaveParticipant.PrepareForSave(PdfDocument document)
    {
        _beforeSave = null;
        var before = new TypedTextBeforeSave(document, TypewriterTextOperations);
        _flattenedForSave = ApplyPendingTypewriterText(document);
        _beforeSave = before;
        return _flattenedForSave;
    }

    /// <summary>The typed text is in the file: the overlays go.</summary>
    void Services.ISaveParticipant.SaveCommitted()
    {
        if (_flattenedForSave)
            ClearPendingTypewriterText();
        _flattenedForSave = false;
    }

    bool Services.ISaveParticipant.SaveFailed()
    {
        var flattened = _flattenedForSave;
        _flattenedForSave = false;
        _beforeSave = null;
        return flattened && KeepFlattenedTypewriterAfterFailedSave();
    }

    /// <summary>Put back the text boxes of a recovered document (#2664).</summary>
    internal void RestoreTextBoxes(IEnumerable<PdfTypewriterTextOperation> boxes) =>
        RestoreTypewriterOperations(boxes.ToList());

    /// <summary>The text boxes as they were before the save that just succeeded (#2617).</summary>
    internal TypedTextBeforeSave? TakeTextBeforeSave()
    {
        var before = _beforeSave;
        _beforeSave = null;
        return before;
    }

    /// <summary>Undo or redo past a save (#2617): swap the text boxes with the ones held for its other side.</summary>
    internal void ExchangeTextBoxes(TypedTextBeforeSave held)
    {
        var current = TypewriterTextOperations.ToList();
        RestoreTypewriterOperations(held.Boxes);
        held.Boxes = current;
        _style.ClearActiveTypewriterOperation();
    }

    internal void ClearPendingTypewriterText()
    {
        DropBoxes();
        RefreshTypewriterEditState();
    }

    private void DropBoxes()
    {
        if (TypewriterTextOperations.Count > 0)
            TypewriterTextOperations.Clear();
        _typewriterUnencodableWarned.Clear();
        _style.ClearActiveTypewriterOperation(); // #781
    }

    /// <summary>
    /// True while any type-over edit is pending (with text). Drives the
    /// discard / next-edit affordances so a user can never lose track of
    /// edits that would otherwise flatten silently on the next save (#780).
    /// </summary>
    public bool HasPendingTypewriterEdits => _fileState.TypewriterEditsCount > 0;

    /// <summary>
    /// The ONLY non-saving way to clear pending type-over edits (#780).
    /// Exiting typewriter mode deliberately does NOT discard — that was the
    /// surprising silent-loss path — so this explicit, user-invoked command
    /// is the sanctioned "I changed my mind" exit.
    /// </summary>
    public void DiscardPendingTypewriterEdits()
    {
        if (TypewriterTextOperations.Count == 0)
            return;

        var discarded = TypewriterTextOperations.Count;
        // #1813: discarding unsaved edits is itself undoable, through the same snapshot memento the
        // other typewriter edits use, so a mis-click on the discard command cannot lose the work.
        RecordTypewriterEdit(Strings.DiscardTypeOverEdits, ClearPendingTypewriterText);
        _logger.LogInformation("Discarded {Count} pending typewriter edit(s)", discarded);
    }

    /// <summary>
    /// Navigate to the next page that carries a pending type-over edit (#780).
    /// Off-page pending edits are otherwise invisible — the layer only renders
    /// ops on the current page — yet they still flatten on save. This lets a
    /// user reach every one before committing. Cyclic, starting after the
    /// current page.
    /// </summary>
    public void GoToNextPendingTypewriterEdit()
    {
        var pages = TypewriterTextOperations
            .Where(o => o.IsPending && o.HasText)
            .Select(o => o.PageNumber)
            .Distinct()
            .OrderBy(p => p)
            .ToList();
        if (pages.Count == 0)
            return;

        var current = _host.CurrentPage; // 1-based
        var next = pages.FirstOrDefault(p => p > current);
        if (next == 0)
            next = pages[0]; // wrap around

        _host.CurrentPageIndex = Math.Clamp(next - 1, 0, Math.Max(0, _host.TotalPages - 1));
    }

    internal void RefreshTypewriterEditState()
    {
        CountBoxes();
        _host.OnTypedTextChanged();
    }

    private void CountBoxes()
    {
        _fileState.TypewriterEditsCount = TypewriterTextOperations.Count(o => o.IsPending && o.HasText);
        _host.OnTypewriterEditStateChanged();
        this.RaisePropertyChanged(nameof(HasPendingTypewriterEdits));
    }
}

/// <summary>
/// What a save's drawing of typed text changes (#2617): the text boxes, and the content of the pages
/// they are drawn on. Undo past the save needs both as they were.
/// </summary>
internal sealed class TypedTextBeforeSave
{
    private readonly List<(int PageNumber, byte[] Content)> _pages;

    public TypedTextBeforeSave(PdfDocument document, IEnumerable<PdfTypewriterTextOperation> boxes)
    {
        Boxes = boxes.ToList();
        _pages = Boxes
            .Where(box => box.IsPending && box.HasText && box.PageNumber >= 1 && box.PageNumber <= document.PageCount)
            .Select(box => box.PageNumber)
            .Distinct()
            .Select(number => (number, document.GetPage(number).GetContentStreamBytes()))
            .ToList();
    }

    public List<PdfTypewriterTextOperation> Boxes { get; set; }

    /// <summary>Take the drawn text out of <paramref name="document"/>, the instance the save wrote.</summary>
    public void RestorePages(PdfDocument document)
    {
        foreach (var (number, content) in _pages)
            document.GetPage(number).SetContentStreamBytes(content);
    }
}
