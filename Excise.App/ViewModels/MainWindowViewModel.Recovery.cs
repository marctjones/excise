using Excise.App.Services;
using Excise.App.Services.Recovery;
using Excise.Core.Document;
using Microsoft.Extensions.Logging;
using ReactiveUI;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Reactive;
using System.Threading.Tasks;

namespace Excise.App.ViewModels;

/// <summary>
/// Unsaved work after a crash (#2664): what of the open document goes into its recovery copy, putting it
/// back, and the "Unsaved work" list and notice. Writing and deleting the copy is <see cref="DocumentRecovery"/>.
/// </summary>
internal partial class MainWindowViewModel : IRecoverySource
{
    // Null for a view model made without them (tests): nothing is kept then.
    private readonly UnsavedWorkList? _unsavedWork;
    private (string Password, RecoveryKey Key)? _recoveryKey;
    private bool _keepUnsavedWork = true;
    private string? _putBackCopy;
    private bool _isUnsavedWorkNoticeClosed;

    /// <summary>The copy of this window's document.</summary>
    internal DocumentRecovery? Recovery { get; private set; }

    /// <summary>
    /// Reads the text typed in form fields and not stored yet, without storing it. Set by the window,
    /// whose viewer owns the inputs.
    /// </summary>
    internal Func<IReadOnlyList<(PdfField Field, string Text)>>? ReadUncommittedFormFieldText { get; set; }

    /// <summary>Preferences ▸ Keep unsaved work. Turning it off deletes every copy at once.</summary>
    internal bool KeepUnsavedWork
    {
        get => _keepUnsavedWork;
        set
        {
            if (_keepUnsavedWork == value)
                return;
            _keepUnsavedWork = value;
            if (Recovery != null)
                Recovery.IsEnabled = value;
            if (!value)
                _unsavedWork?.DeleteAll();
            this.RaisePropertyChanged();
        }
    }

    /// <summary>What the start screen lists under "Unsaved work".</summary>
    public ObservableCollection<UnsavedWorkItem> UnsavedWork => _unsavedWork?.Items ?? [];

    public bool HasUnsavedWorkToRecover => _unsavedWork is { Items.Count: > 0 };

    public ReactiveCommand<UnsavedWorkItem, Unit> RecoverUnsavedWorkCommand { get; private set; } = null!;
    public ReactiveCommand<UnsavedWorkItem, Unit> DeleteUnsavedWorkCommand { get; private set; } = null!;

    /// <summary>
    /// The notice over an open document. With no document the start screen has the list. Its close button
    /// writes false back, and it then stays closed.
    /// </summary>
    public bool IsUnsavedWorkNoticeOpen
    {
        get => HasUnsavedWorkToRecover && !_isUnsavedWorkNoticeClosed && !string.IsNullOrEmpty(_currentFilePath);
        set
        {
            if (value)
                return;
            _isUnsavedWorkNoticeClosed = true;
            this.RaisePropertyChanged();
        }
    }

    public string UnsavedWorkNoticeMessage => _unsavedWork?.Items is not { Count: > 0 } items ? string.Empty
        : items.Count > 1 ? $"Excise kept unsaved work on {items.Count} documents."
        : items[0].CanRecover ? $"Excise kept unsaved work on “{items[0].Name}”."
        : $"Excise kept unsaved work on “{items[0].Name}”. {items[0].Problem}";

    /// <summary>With one document the notice puts it back; otherwise it opens the list.</summary>
    public string UnsavedWorkNoticeAction => OnlyRecoverableWork != null ? "Recover" : "Show";

    private UnsavedWorkItem? OnlyRecoverableWork =>
        _unsavedWork?.Items is { Count: 1 } items && items[0].CanRecover ? items[0] : null;

    private void InitializeRecovery()
    {
        RecoverUnsavedWorkCommand = ReactiveCommand.CreateFromTask<UnsavedWorkItem>(RecoverAsync);
        DeleteUnsavedWorkCommand = ReactiveCommand.CreateFromTask<UnsavedWorkItem>(DeleteUnsavedWorkAsync);
        if (_unsavedWork == null)
            return;

        var recovery = Recovery = new DocumentRecovery(_unsavedWork.Store, this, _logger);
        Lifecycle.Closing += (_, _) => recovery.Discard();
        FileState.PropertyChanged += (_, _) => recovery.Changed();
        // The same number of edits can be other edits: an undo and a new one, a text box typed in, a mark moved.
        _history.Changed += (_, _) => recovery.Changed();
        RedactionWorkflow.PropertyChanged += (_, _) => recovery.Changed();
        StickyNotes.PropertyChanged += (_, _) => recovery.Changed();
        Annotations.PropertyChanged += (_, _) => recovery.Changed();
        _unsavedWork.Items.CollectionChanged += OnUnsavedWorkChanged;
        PropertyChanged += RaiseUnsavedWorkNoticeWithDocument;
    }

    private void ReleaseRecovery()
    {
        Recovery?.Dispose();
        if (_unsavedWork != null)
            _unsavedWork.Items.CollectionChanged -= OnUnsavedWorkChanged;
    }

    private void OnUnsavedWorkChanged(object? sender, EventArgs e)
    {
        this.RaisePropertyChanged(nameof(HasUnsavedWorkToRecover));
        RaiseUnsavedWorkNotice();
    }

    private void RaiseUnsavedWorkNoticeWithDocument(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(DocumentName) or nameof(IsDocumentLoaded) && HasUnsavedWorkToRecover)
            RaiseUnsavedWorkNotice();
    }

    private void RaiseUnsavedWorkNotice()
    {
        this.RaisePropertyChanged(nameof(UnsavedWorkNoticeMessage));
        this.RaisePropertyChanged(nameof(UnsavedWorkNoticeAction));
        this.RaisePropertyChanged(nameof(IsUnsavedWorkNoticeOpen));
    }

    /// <summary>Look for work left behind. The window calls it once it is drawn.</summary>
    internal void FindUnsavedWork() => _ = _unsavedWork?.ReadOnceAsync();

    /// <summary>Something was typed in this window, perhaps on the page, or an open note was resized.</summary>
    internal void NoteTyping() => Recovery?.NoteEdit();

    // ── What goes into the copy ──────────────────────────────────────────────

    bool IRecoverySource.HasUnsavedWork =>
        HasUnsavedDocumentChanges
        || (_documentService.IsDocumentLoaded
            && (Annotations.FreeTextEditor is { } editor && !string.IsNullOrWhiteSpace(editor.Text)
                || StickyNotes.UnwrittenNote() != null
                || ReadUncommittedFormFieldText?.Invoke() is { Count: > 0 }));

    RecoverySnapshot? IRecoverySource.TakeSnapshot()
    {
        if (_isApplyingRedactions || !IsDocumentLoaded || _documentService.GetCurrentDocument() is not { } document)
            return null;

        var file = document.SourceFileState;
        var header = new RecoveryHeader
        {
            Path = Path.GetFullPath(DocumentPath),
            Length = file?.Length ?? 0,
            LastWriteTimeUtc = file?.LastWriteTimeUtc ?? default,
            KeptAtUtc = DateTime.UtcNow,
        };
        var isInTheFile = file != null && _documentService.ReadsCurrentFile && !PrivateTempFile.Owns(_currentFilePath);
        return new RecoverySnapshot(
            header, CaptureRecoveryState(), DocumentChanges.Capture(document), isInTheFile ? null : document, RecoveryKeyForDocument());
    }

    private RecoveryKey? RecoveryKeyForDocument()
    {
        if (!_documentService.IsEncrypted || _documentService.CurrentUserPassword is not { Length: > 0 } password)
            return null;
        // Kept for the document's life: making a key takes a moment.
        if (_recoveryKey?.Password != password)
            _recoveryKey = (password, new RecoveryKey(password));
        return _recoveryKey.Value.Key;
    }

    private RecoveryState CaptureRecoveryState() => new()
    {
        Edits = FileState.EditCounts,
        MayReplaceOriginal = FileState.MayReplaceOriginal,
        PageIndex = CurrentPageIndex,
        TextBoxes = Typewriter.TypewriterTextOperations.Select(RecoveredTextBox.From).ToList(),
        // Only undo could bring a removed page back, and it does not survive.
        Marks = RedactionWorkflow.PendingRedactions.Where(m => !m.IsOnRemovedPage).Select(RecoveredMark.From).ToList(),
        Note = StickyNotes.UnwrittenNote() is { } note
            ? new RecoveredNote(note.PageNumber, RecoveredBox.From(note.Rect), RecoveredBox.From(note.DisplayRect), note.Text, note.IsNew, note.IsResized, note.IsReadOnly)
            : null,
        FreeText = Annotations.FreeTextEditor is { } editor && !string.IsNullOrWhiteSpace(editor.Text)
            ? new RecoveredFreeText(editor.PageNumber, RecoveredBox.From(editor.Rect), editor.Text)
            : null,
        FieldTexts = ReadUncommittedFormFieldText?.Invoke()
            .Select(t => new RecoveredFieldText(t.Field.FullName, t.Field.RawDictionary.ObjectNumber, t.Text)).ToList() ?? [],
    };

    // ── Putting it back ──────────────────────────────────────────────────────

    private Task RecoverAsync(UnsavedWorkItem item) =>
        SessionHost is { } host ? host.RecoverAsync(item.Work) : RecoverHereAsync(item.Work);

    /// <summary>The notice's button.</summary>
    internal async Task ActOnUnsavedWorkNoticeAsync()
    {
        if (OnlyRecoverableWork is { } only)
        {
            await RecoverAsync(only);
            return;
        }
        IsUnsavedWorkNoticeOpen = false;
        SessionHost?.ShowStartScreen();
    }

    /// <summary>Open the document in this window with the work put back, marked unsaved.</summary>
    internal async Task RecoverHereAsync(UnsavedWork work)
    {
        if (_unsavedWork is not { } list)
            return;
        if (_documentService.IsDocumentLoaded && !await ConfirmDiscardUnsavedChangesAsync("open the recovered document"))
            return;

        var problem = await Task.Run(work.Problem);
        var claimed = problem == null ? list.Store.Claim(work) : null;
        if (claimed == null)
        {
            await list.ReadAsync(); // the list says why, or no longer has it
            await ShowErrorDialogAsync("Cannot Recover Unsaved Work",
                $"The unsaved work on “{work.Name}” can't be put back. {problem ?? "It is no longer there."}");
            return;
        }

        list.Remove(work);
        var isRecovered = false;
        try
        {
            if (await ReadRecoveredWorkAsync(claimed, work) is not { } recovered)
                return; // cancelled at the password prompt
            await LoadDocumentAsync(recovered.PathToOpen, recovered);
            isRecovered = _putBackCopy == claimed;
        }
#pragma warning disable CA1031 // UI boundary: the failure is logged and shown to the user; nothing above catches it (#2385)
        catch (Exception ex)
        {
            _logger.LogError(ex, "Could not recover unsaved work");
            await ShowErrorDialogAsync("Cannot Recover Unsaved Work",
                $"The unsaved work on “{work.Name}” can't be put back. {(ex is InvalidDataException ? ex.Message : "The copy can't be read.")}");
        }
#pragma warning restore CA1031
        finally
        {
            if (!isRecovered)
            {
                list.Store.Release(claimed, work);
                await list.ReadAsync();
            }
        }
    }

    private async Task<RecoveredWork?> ReadRecoveredWorkAsync(string copyPath, UnsavedWork work)
    {
        string? password = null;
        var prompt = $"Enter the password of “{work.Name}” to recover the unsaved work.";
        while (true)
        {
            if (work.Header.IsEncrypted)
            {
                password = await _dialogService.PromptPasswordAsync("Password Required", prompt);
                if (password == null)
                    return null;
            }
            try
            {
                return await Task.Run(() =>
                {
                    using var stream = File.OpenRead(copyPath);
                    return RecoveryFile.Read(stream, password) with { CopyPath = copyPath };
                });
            }
            catch (RecoveryPasswordException) when (work.Header.IsEncrypted)
            {
                prompt = "That password is incorrect. Try again.";
            }
        }
    }

    /// <summary>The document is open with its changed objects; put back everything around them.</summary>
    private async Task RestoreUnsavedWorkAsync(RecoveredWork work)
    {
        var state = work.State;
        FileState.EditCounts = state.Edits;
        if (!FileState.IsTemporaryCopy)
            FileState.MayReplaceOriginal = state.MayReplaceOriginal;
        try
        {
            Typewriter.RestoreTextBoxes(state.TextBoxes.Select(b => b.ToOperation()));
            RedactionWorkflow.Restore(state.Marks.Where(m => m.PageNumber <= TotalPages).Select(m => m.ToMark()));
            foreach (var typed in state.FieldTexts)
            {
                if (FormFields.FillWithTypedText(typed.FieldName, typed.ObjectNumber, typed.Text) is { } reason)
                    _toastService.ShowWarning($"“{typed.Text}” was being typed in “{typed.FieldName}” and is not in it", reason);
            }

            var page = (state.FreeText?.PageNumber ?? state.Note?.PageNumber) - 1 ?? state.PageIndex;
            await GoToPageAsync(Math.Clamp(page, 0, Math.Max(0, TotalPages - 1)));
            if (state.FreeText is { } text)
                Annotations.OpenFreeTextEditor(text.PageNumber, text.Rect.ToRectangle(), text.Text);
            if (state.Note is { } note)
                StickyNotes.RestoreUnwrittenNote(
                    note.PageNumber, note.Rect.ToRectangle(), note.Card.ToRectangle(), note.Text, note.IsNew, note.IsResized, note.IsReadOnly);
            Recovery?.Adopt(work.CopyPath);
            _putBackCopy = work.CopyPath;
        }
        catch (Exception ex) when (Excise.Core.ExceptionPolicy.IsRecoverable(ex))
        {
            // The copy is not adopted, so it is offered again and nothing in it is lost.
            _logger.LogError(ex, "Part of the unsaved work could not be put back");
            _toastService.ShowError("Part of the unsaved work could not be put back", ex.Message);
        }

        this.RaisePropertyChanged(nameof(SaveButtonText));
        this.RaisePropertyChanged(nameof(StatusBarText));
        RefreshCurrentPageBindings();
        _toastService.ShowInfo($"Unsaved work on “{Path.GetFileName(work.Header.Path)}” is back. Save the document to keep it.");
    }

    private async Task DeleteUnsavedWorkAsync(UnsavedWorkItem item)
    {
        if (_unsavedWork is not { } list
            || !await _dialogService.ShowConfirmAsync("Delete Unsaved Work",
                $"Delete the unsaved work on “{item.Name}”? This can't be undone. The file itself is not touched."))
            return;
        if (!list.Delete(item.Work))
            _toastService.ShowError("The unsaved work could not be deleted", "The copy may be in use. Try again.");
    }
}
