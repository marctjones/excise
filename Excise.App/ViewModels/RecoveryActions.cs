using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Reactive;
using System.Threading.Tasks;
using Excise.App.Services;
using Excise.App.Services.Recovery;
using Excise.App.Workspace;
using Excise.Core.Document;
using Microsoft.Extensions.Logging;
using ReactiveUI;

namespace Excise.App.ViewModels;

/// <summary>What <see cref="RecoveryActions"/> needs from the window beyond the recovery store.</summary>
internal interface IRecoveryHost : INotifyPropertyChanged
{
    PdfDocumentService DocumentService { get; }
    DocumentStateManager FileState { get; }
    DocumentLifecycle Lifecycle { get; }
    EditHistoryService History { get; }
    TypewriterActions Typewriter { get; }
    RedactionWorkflowManager RedactionWorkflow { get; }
    StickyNoteActions StickyNotes { get; }
    AnnotationActions Annotations { get; }
    FormFieldActions FormFields { get; }
    IDocumentSessionHost? SessionHost { get; }
    Func<IReadOnlyList<(PdfField Field, string Text)>>? ReadUncommittedFormFieldText { get; }

    bool HasUnsavedDocumentChanges { get; }
    bool IsApplyingRedactions { get; }
    bool IsBusy { get; }
    bool IsDocumentLoaded { get; }
    string DocumentPath { get; }
    string CurrentFilePath { get; }
    string DocumentName { get; }
    int CurrentPageIndex { get; }
    int TotalPages { get; }

    Task<bool> ConfirmDiscardUnsavedChangesAsync(string actionDescription);
    Task LoadRecoveredDocumentAsync(string filePath, RecoveredWork recovered);
    Task ShowErrorDialogAsync(string title, string message);
    Task GoToPageAsync(int pageIndex);
    void RefreshAfterRecovery();
}

/// <summary>
/// Unsaved work after a crash (#2664, #2814): what of the open document goes into its recovery
/// copy, putting it back, and the "Unsaved work" list and notice. Writing and deleting the copy
/// is <see cref="DocumentRecovery"/>. Moved out of the main view-model so recovery owns its state.
/// </summary>
internal sealed class RecoveryActions : ViewModelBase, IRecoverySource
{
    private readonly ILogger _logger;
    private readonly IUserDialogService _dialogService;
    private readonly ToastService _toastService;
    private readonly UnsavedWorkList? _unsavedWork;
    private readonly IRecoveryHost _host;
    private (string Password, RecoveryKey Key)? _recoveryKey;
    private bool _keepUnsavedWork = true;
    private string? _putBackCopy;
    private bool _isUnsavedWorkNoticeClosed;

    public RecoveryActions(
        ILogger logger,
        IUserDialogService dialogService,
        ToastService toastService,
        UnsavedWorkList? unsavedWork,
        IRecoveryHost host)
    {
        _logger = logger;
        _dialogService = dialogService;
        _toastService = toastService;
        _unsavedWork = unsavedWork;
        _host = host;
    }

    /// <summary>The copy of this window's document.</summary>
    internal DocumentRecovery? Recovery { get; private set; }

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
        get => HasUnsavedWorkToRecover && !_isUnsavedWorkNoticeClosed && !string.IsNullOrEmpty(_host.CurrentFilePath);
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

    internal void Initialize()
    {
        RecoverUnsavedWorkCommand = ReactiveCommand.CreateFromTask<UnsavedWorkItem>(RecoverAsync);
        DeleteUnsavedWorkCommand = ReactiveCommand.CreateFromTask<UnsavedWorkItem>(DeleteUnsavedWorkAsync);
        if (_unsavedWork == null)
            return;

        var recovery = Recovery = new DocumentRecovery(_unsavedWork.Store, this, _logger);
        _host.Lifecycle.Closing += (_, _) => recovery.Discard();
        _host.FileState.PropertyChanged += (_, _) => recovery.Changed();
        // The same number of edits can be other edits: an undo and a new one, a text box typed in, a mark moved.
        _host.History.Changed += (_, _) => recovery.Changed();
        _host.RedactionWorkflow.PropertyChanged += (_, _) => recovery.Changed();
        _host.StickyNotes.PropertyChanged += (_, _) => recovery.Changed();
        _host.Annotations.PropertyChanged += (_, _) => recovery.Changed();
        _unsavedWork.Items.CollectionChanged += OnUnsavedWorkChanged;
        _host.PropertyChanged += RaiseUnsavedWorkNoticeWithDocument;
    }

    internal void Release()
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

    private void RaiseUnsavedWorkNoticeWithDocument(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(IRecoveryHost.DocumentName) or nameof(IRecoveryHost.IsDocumentLoaded) && HasUnsavedWorkToRecover)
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

    bool IRecoverySource.HasUnsavedWork =>
        _host.HasUnsavedDocumentChanges
        || (_host.DocumentService.IsDocumentLoaded
            && (_host.Annotations.FreeTextEditor is { } editor && !string.IsNullOrWhiteSpace(editor.Text)
                || _host.StickyNotes.UnwrittenNote() != null
                || _host.ReadUncommittedFormFieldText?.Invoke() is { Count: > 0 }));

    RecoverySnapshot? IRecoverySource.TakeSnapshot()
    {
        if (_host.IsApplyingRedactions || _host.IsBusy || !_host.IsDocumentLoaded || _host.DocumentService.GetCurrentDocument() is not { } document)
            return null;

        var file = document.SourceFileState;
        var header = new RecoveryHeader
        {
            Path = Path.GetFullPath(_host.DocumentPath),
            Length = file?.Length ?? 0,
            LastWriteTimeUtc = file?.LastWriteTimeUtc ?? default,
            KeptAtUtc = DateTime.UtcNow,
        };
        var isInTheFile = file != null && _host.DocumentService.ReadsCurrentFile && !PrivateTempFile.Owns(_host.CurrentFilePath);
        return new RecoverySnapshot(
            header, CaptureRecoveryState(), DocumentChanges.Capture(document), isInTheFile ? null : document, RecoveryKeyForDocument());
    }

    private RecoveryKey? RecoveryKeyForDocument()
    {
        if (!_host.DocumentService.IsEncrypted || _host.DocumentService.CurrentUserPassword is not { Length: > 0 } password)
            return null;
        // Kept for the document's life: making a key takes a moment.
        if (_recoveryKey?.Password != password)
            _recoveryKey = (password, new RecoveryKey(password));
        return _recoveryKey.Value.Key;
    }

    private RecoveryState CaptureRecoveryState() => new()
    {
        Edits = _host.FileState.EditCounts,
        MayReplaceOriginal = _host.FileState.MayReplaceOriginal,
        PageIndex = _host.CurrentPageIndex,
        TextBoxes = _host.Typewriter.TypewriterTextOperations.Select(RecoveredTextBox.From).ToList(),
        // Only undo could bring a removed page back, and it does not survive.
        Marks = _host.RedactionWorkflow.PendingRedactions.Where(m => !m.IsOnRemovedPage).Select(RecoveredMark.From).ToList(),
        Note = _host.StickyNotes.UnwrittenNote() is { } note
            ? new RecoveredNote(note.PageNumber, RecoveredBox.From(note.Rect), RecoveredBox.From(note.DisplayRect), note.Text, note.IsNew, note.IsResized, note.IsReadOnly)
            : null,
        FreeText = _host.Annotations.FreeTextEditor is { } editor && !string.IsNullOrWhiteSpace(editor.Text)
            ? new RecoveredFreeText(editor.PageNumber, RecoveredBox.From(editor.Rect), editor.Text)
            : null,
        FieldTexts = _host.ReadUncommittedFormFieldText?.Invoke()
            .Select(t => new RecoveredFieldText(t.Field.FullName, t.Field.RawDictionary.ObjectNumber, t.Text)).ToList() ?? [],
    };

    private Task RecoverAsync(UnsavedWorkItem item) =>
        _host.SessionHost is { } host ? host.RecoverAsync(item.Work) : RecoverHereAsync(item.Work);

    /// <summary>The notice's button.</summary>
    internal async Task ActOnUnsavedWorkNoticeAsync()
    {
        if (OnlyRecoverableWork is { } only)
        {
            await RecoverAsync(only);
            return;
        }
        IsUnsavedWorkNoticeOpen = false;
        _host.SessionHost?.ShowStartScreen();
    }

    /// <summary>Open the document in this window with the work put back, marked unsaved.</summary>
    internal async Task RecoverHereAsync(UnsavedWork work)
    {
        if (_unsavedWork is not { } list)
            return;
        if (_host.DocumentService.IsDocumentLoaded && !await _host.ConfirmDiscardUnsavedChangesAsync("open the recovered document"))
            return;

        var problem = await Task.Run(work.Problem);
        var claimed = problem == null ? list.Store.Claim(work) : null;
        if (claimed == null)
        {
            await list.ReadAsync(); // the list says why, or no longer has it
            await _host.ShowErrorDialogAsync("Cannot Recover Unsaved Work",
                $"The unsaved work on “{work.Name}” can't be put back. {problem ?? "It is no longer there."}");
            return;
        }

        list.Remove(work);
        var isRecovered = false;
        try
        {
            if (await ReadRecoveredWorkAsync(claimed, work) is not { } recovered)
                return; // cancelled at the password prompt
            await _host.LoadRecoveredDocumentAsync(recovered.PathToOpen, recovered);
            isRecovered = _putBackCopy == claimed;
        }
#pragma warning disable CA1031 // UI boundary: the failure is logged and shown to the user; nothing above catches it (#2385)
        catch (Exception ex)
        {
            _logger.LogError(ex, "Could not recover unsaved work");
            await _host.ShowErrorDialogAsync("Cannot Recover Unsaved Work",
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
    internal async Task RestoreUnsavedWorkAsync(RecoveredWork work)
    {
        var state = work.State;
        _host.FileState.EditCounts = state.Edits;
        if (!_host.FileState.IsTemporaryCopy)
            _host.FileState.MayReplaceOriginal = state.MayReplaceOriginal;
        try
        {
            _host.Typewriter.RestoreTextBoxes(state.TextBoxes.Select(b => b.ToOperation()));
            _host.RedactionWorkflow.Restore(state.Marks.Where(m => m.PageNumber <= _host.TotalPages).Select(m => m.ToMark()));
            foreach (var typed in state.FieldTexts)
            {
                if (await _host.FormFields.FillWithTypedTextAsync(typed.FieldName, typed.ObjectNumber, typed.Text) is { } reason)
                    _toastService.ShowWarning($"“{typed.Text}” was being typed in “{typed.FieldName}” and is not in it", reason);
            }

            var page = (state.FreeText?.PageNumber ?? state.Note?.PageNumber) - 1 ?? state.PageIndex;
            await _host.GoToPageAsync(Math.Clamp(page, 0, Math.Max(0, _host.TotalPages - 1)));
            if (state.FreeText is { } text)
                _host.Annotations.OpenFreeTextEditor(text.PageNumber, text.Rect.ToRectangle(), text.Text);
            if (state.Note is { } note)
                _host.StickyNotes.RestoreUnwrittenNote(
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

        _host.RefreshAfterRecovery();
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
