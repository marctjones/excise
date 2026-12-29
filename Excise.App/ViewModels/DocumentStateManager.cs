using System;
using System.IO;
using System.Threading.Tasks;
using Excise.App.Services.Recovery;
using ReactiveUI;

namespace Excise.App.ViewModels;

/// <summary>
/// Manages document file state and path tracking.
/// Determines if file is original, redacted version, or modified copy.
/// </summary>
internal class DocumentStateManager : ReactiveObject
{
    private string _currentFilePath = string.Empty;
    private string _originalFilePath = string.Empty;
    private int _pendingRedactionsCount;
    private int _removedPagesCount;
    private int _pageEditsCount;
    private int _formFieldEditsCount;
    private int _typewriterEditsCount;
    private int _annotationEditsCount;
    private int _appliedRedactionsCount;
    private int _flattenedTypewriterEditsCount;
    private int _undoneSavedEditsCount;
    private int _undoneSavedAnswersCount;
    private bool _isNotWrittenBack;

    public DocumentStateManager() => PropertyChanged += (_, _) => Revision++;

    /// <summary>
    /// Moves on every change to this state, so an answer about unsaved changes can be tied to the
    /// changes it was given for. The counters alone cannot: an undo and a new edit leave them equal.
    /// </summary>
    internal int Revision { get; private set; }

    /// <summary>
    /// Path to the currently open file
    /// </summary>
    public string CurrentFilePath
    {
        get => _currentFilePath;
        private set => this.RaiseAndSetIfChanged(ref _currentFilePath, value);
    }

    /// <summary>
    /// Path to the original file that was first opened
    /// </summary>
    public string OriginalFilePath
    {
        get => _originalFilePath;
        private set => this.RaiseAndSetIfChanged(ref _originalFilePath, value);
    }

    /// <summary>
    /// Number of pending (not yet applied) redactions
    /// </summary>
    public int PendingRedactionsCount
    {
        get => _pendingRedactionsCount;
        set => this.RaiseAndSetIfChanged(ref _pendingRedactionsCount, value);
    }

    /// <summary>
    /// Number of removed pages (not yet saved)
    /// </summary>
    public int RemovedPagesCount
    {
        get => _removedPagesCount;
        set => this.RaiseAndSetIfChanged(ref _removedPagesCount, value);
    }

    /// <summary>
    /// Number of non-removal page organization edits not yet saved.
    /// </summary>
    public int PageEditsCount
    {
        get => _pageEditsCount;
        set => this.RaiseAndSetIfChanged(ref _pageEditsCount, value);
    }

    /// <summary>
    /// Number of AcroForm field edits not yet saved.
    /// </summary>
    public int FormFieldEditsCount
    {
        get => _formFieldEditsCount;
        set => this.RaiseAndSetIfChanged(ref _formFieldEditsCount, value);
    }

    /// <summary>
    /// Number of flat typewriter text edits not yet saved.
    /// </summary>
    public int TypewriterEditsCount
    {
        get => _typewriterEditsCount;
        set => this.RaiseAndSetIfChanged(ref _typewriterEditsCount, value);
    }

    /// <summary>
    /// Number of sticky-note/highlight annotation edits not yet saved.
    /// </summary>
    public int AnnotationEditsCount
    {
        get => _annotationEditsCount;
        set => this.RaiseAndSetIfChanged(ref _annotationEditsCount, value);
    }

    /// <summary>
    /// Number of redactions moved from pending to applied without a save in
    /// between (#1501 item 2). The GUI's own apply-redactions flow writes the
    /// redacted copy to disk in the same step it applies, so it never leaves
    /// this above zero; the scripting harness's <c>ApplyRedactionsCommand</c>
    /// applies to the in-memory document only, so this is what keeps
    /// <see cref="HasUnsavedChanges"/> true until <c>SaveDocumentCommand</c>
    /// runs.
    /// </summary>
    public int AppliedRedactionsCount
    {
        get => _appliedRedactionsCount;
        set => this.RaiseAndSetIfChanged(ref _appliedRedactionsCount, value);
    }

    /// <summary>
    /// Typewriter edits already drawn into the in-memory pages by a save that then
    /// failed to write (#1989). They are no longer pending overlays, so the next save
    /// must not draw them again, but they are still not on disk.
    /// </summary>
    public int FlattenedTypewriterEditsCount
    {
        get => _flattenedTypewriterEditsCount;
        set => this.RaiseAndSetIfChanged(ref _flattenedTypewriterEditsCount, value);
    }

    /// <summary>
    /// Edits that are in the file and were undone since (#2617), other than form answers. The
    /// document differs from the file by them, so they are unsaved changes.
    /// </summary>
    public int UndoneSavedEditsCount
    {
        get => _undoneSavedEditsCount;
        private set => this.RaiseAndSetIfChanged(ref _undoneSavedEditsCount, value);
    }

    /// <summary>Form answers that are in the file and were undone since (#2617).</summary>
    public int UndoneSavedAnswersCount
    {
        get => _undoneSavedAnswersCount;
        private set => this.RaiseAndSetIfChanged(ref _undoneSavedAnswersCount, value);
    }

    /// <summary>
    /// The open file is the app's copy of a document kept elsewhere, and it is saved but not yet
    /// written there (#2679).
    /// </summary>
    public bool IsNotWrittenBack
    {
        get => _isNotWrittenBack;
        set => this.RaiseAndSetIfChanged(ref _isNotWrittenBack, value);
    }

    /// <summary>
    /// Undo (<paramref name="step"/> +1) or redo (-1) an edit that is in the file (#2617). It counts
    /// here only: <paramref name="replay"/> also moves the counter of its own kind, as it does for an
    /// unsaved edit, so those are put back.
    /// </summary>
    internal async Task ReplaySavedEditAsync(Func<Task> replay, int step, bool isFormAnswer)
    {
        var (removed, pages, fields, annotations) =
            (RemovedPagesCount, PageEditsCount, FormFieldEditsCount, AnnotationEditsCount);
        // Before the replay, which asks whether page changes are unsaved.
        CountUndone(step, isFormAnswer);
        try
        {
            await replay();
        }
        catch
        {
            CountUndone(-step, isFormAnswer);
            throw;
        }
        finally
        {
            (RemovedPagesCount, PageEditsCount, FormFieldEditsCount, AnnotationEditsCount) =
                (removed, pages, fields, annotations);
        }
    }

    private void CountUndone(int step, bool isFormAnswer)
    {
        if (isFormAnswer)
            UndoneSavedAnswersCount = Math.Max(0, UndoneSavedAnswersCount + step);
        else
            UndoneSavedEditsCount = Math.Max(0, UndoneSavedEditsCount + step);
    }

    /// <summary>The counts a recovery copy keeps (#2664). Marks and text boxes are counted from themselves.</summary>
    internal UnsavedEditCounts EditCounts
    {
        get => new()
        {
            RemovedPages = RemovedPagesCount,
            PageEdits = PageEditsCount,
            FormFieldEdits = FormFieldEditsCount,
            AnnotationEdits = AnnotationEditsCount,
            AppliedRedactions = AppliedRedactionsCount,
            FlattenedTypewriterEdits = FlattenedTypewriterEditsCount,
            UndoneSavedEdits = UndoneSavedEditsCount,
            UndoneSavedAnswers = UndoneSavedAnswersCount,
        };
        set
        {
            RemovedPagesCount = value.RemovedPages;
            PageEditsCount = value.PageEdits;
            FormFieldEditsCount = value.FormFieldEdits;
            AnnotationEditsCount = value.AnnotationEdits;
            AppliedRedactionsCount = value.AppliedRedactions;
            FlattenedTypewriterEditsCount = value.FlattenedTypewriterEdits;
            UndoneSavedEditsCount = value.UndoneSavedEdits;
            UndoneSavedAnswersCount = value.UndoneSavedAnswers;
        }
    }

    /// <summary>
    /// Unsaved edits other than redactions (#1989): the "N unsaved changes" count.
    /// Redactions have their own indicator, so they are not counted here.
    /// </summary>
    public int UnsavedEditCount =>
        RemovedPagesCount
        + PageEditsCount
        + FormFieldEditsCount
        + TypewriterEditsCount
        + AnnotationEditsCount
        + FlattenedTypewriterEditsCount
        + UndoneSavedEditsCount
        + UndoneSavedAnswersCount;

    /// <summary>
    /// The open file is the app's own temporary copy, until it is saved: an image shown as a PDF
    /// (#2380), or the version of a file that was signed (#2558). Save always asks for a file, edited
    /// or not, because a PDF must never be written over the image and the copy goes when the app does.
    /// </summary>
    internal bool IsTemporaryCopy { get; set; }

    /// <summary>
    /// The user agreed that Save may write over the open file (#2599): they answered the first
    /// save's question, or chose this file in Save As. Kept until another document is opened.
    /// </summary>
    internal bool MayReplaceOriginal { get; set; }

    /// <summary>
    /// Where Save writes the open document: over the open file, asking first when it is an
    /// original not yet saved over (#2599). Redactions never go over an original: pending ones
    /// take the redacted-copy workflow, applied ones Save As. For an original with nothing
    /// unsaved, Save writes nothing.
    /// </summary>
    internal SaveRoute SaveRoute =>
        IsTemporaryCopy && PendingRedactionsCount == 0 ? SaveRoute.SaveAsCopy
        : !(IsOriginalFile && HasUnsavedChanges) ? SaveRoute.InPlace
        : PendingRedactionsCount > 0 ? SaveRoute.RedactedCopy
        : AppliedRedactionsCount > 0 ? SaveRoute.SaveAsCopy
        : MayReplaceOriginal ? SaveRoute.InPlace
        : SaveRoute.AskToReplaceOriginal;

    /// <summary>
    /// True if current file is the same as original (not saved as different file)
    /// </summary>
    public bool IsOriginalFile
    {
        get
        {
            if (string.IsNullOrEmpty(CurrentFilePath) || string.IsNullOrEmpty(OriginalFilePath))
                return false;

            // Normalize paths for comparison
            var currentPath = Path.GetFullPath(CurrentFilePath);
            var originalPath = Path.GetFullPath(OriginalFilePath);

            return string.Equals(currentPath, originalPath, StringComparison.OrdinalIgnoreCase);
        }
    }

    /// <summary>
    /// True if current file appears to be a redacted version (contains _REDACTED in name)
    /// </summary>
    public bool IsRedactedVersion
    {
        get
        {
            if (string.IsNullOrEmpty(CurrentFilePath))
                return false;

            var filename = Path.GetFileName(CurrentFilePath);
            return filename.Contains("_REDACTED", StringComparison.OrdinalIgnoreCase) ||
                   filename.Contains("_redacted", StringComparison.OrdinalIgnoreCase);
        }
    }

    /// <summary>
    /// True if there are any unsaved changes (redactions or page modifications)
    /// </summary>
    public bool HasUnsavedChanges => IsNotWrittenBack || DiffersFromFile;

    /// <summary>The document has edits that the open file does not.</summary>
    internal bool DiffersFromFile =>
        PendingRedactionsCount > 0
        || RemovedPagesCount > 0
        || PageEditsCount > 0
        || FormFieldEditsCount > 0
        || TypewriterEditsCount > 0
        || AnnotationEditsCount > 0
        || AppliedRedactionsCount > 0
        || FlattenedTypewriterEditsCount > 0
        || UndoneSavedEditsCount > 0
        || UndoneSavedAnswersCount > 0;

    /// <summary>
    /// User-friendly description of file type
    /// </summary>
    public string FileType
    {
        get
        {
            if (string.IsNullOrEmpty(CurrentFilePath))
                return Strings.NoDocument;

            if (IsOriginalFile && !HasUnsavedChanges)
                return Strings.Original;

            if (IsOriginalFile && HasUnsavedChanges)
                return Strings.OriginalUnsavedChanges;

            if (IsRedactedVersion)
                return Strings.RedactedVersion;

            return Strings.ModifiedVersion;
        }
    }

    /// <summary>
    /// Initialize state when loading a new document
    /// </summary>
    public void SetDocument(string filePath)
    {
        if (string.IsNullOrEmpty(filePath))
            throw new ArgumentException("File path cannot be empty", nameof(filePath));

        CurrentFilePath = filePath;
        OriginalFilePath = filePath;
        IsTemporaryCopy = false;
        MayReplaceOriginal = false;
        PendingRedactionsCount = 0;
        RemovedPagesCount = 0;
        PageEditsCount = 0;
        FormFieldEditsCount = 0;
        TypewriterEditsCount = 0;
        AnnotationEditsCount = 0;
        AppliedRedactionsCount = 0;
        FlattenedTypewriterEditsCount = 0;
        UndoneSavedEditsCount = 0;
        UndoneSavedAnswersCount = 0;
        IsNotWrittenBack = false;
    }

    /// <summary>
    /// Update current file path (e.g., after Save As)
    /// Preserves original file path
    /// </summary>
    public void UpdateCurrentPath(string newPath)
    {
        if (string.IsNullOrEmpty(newPath))
            throw new ArgumentException("File path cannot be empty", nameof(newPath));

        CurrentFilePath = newPath;
        IsTemporaryCopy = false;
        MayReplaceOriginal = true;
    }

    /// <summary>
    /// Reset all state (e.g., when closing document)
    /// </summary>
    public void Reset()
    {
        CurrentFilePath = string.Empty;
        OriginalFilePath = string.Empty;
        IsTemporaryCopy = false;
        MayReplaceOriginal = false;
        MarkSaved();
    }

    /// <summary>
    /// Clear dirty counters after the current document state has been
    /// persisted.
    /// </summary>
    public void MarkSaved()
    {
        PendingRedactionsCount = 0;
        RemovedPagesCount = 0;
        PageEditsCount = 0;
        FormFieldEditsCount = 0;
        TypewriterEditsCount = 0;
        AnnotationEditsCount = 0;
        AppliedRedactionsCount = 0;
        FlattenedTypewriterEditsCount = 0;
        UndoneSavedEditsCount = 0;
        UndoneSavedAnswersCount = 0;
        IsNotWrittenBack = false;
    }

    /// <summary>
    /// Get suggested save button text based on current state
    /// </summary>
    public string GetSaveButtonText()
    {
        if (IsTemporaryCopy && PendingRedactionsCount == 0)
            return Strings.SaveAsPDF;

        if (!HasUnsavedChanges)
            return Strings.Save; // Will be disabled

        if (IsOriginalFile && PendingRedactionsCount > 0)
            return Strings.SaveRedactedVersion;

        if (IsOriginalFile && AppliedRedactionsCount > 0)
            return Strings.SaveACopy2;

        return Strings.Save;
    }
}

/// <summary>Where Save writes the open document; see <see cref="DocumentStateManager.SaveRoute"/>.</summary>
internal enum SaveRoute
{
    /// <summary>Write over the open file: a copy, an original the user agreed to replace, or nothing is unsaved.</summary>
    InPlace,

    /// <summary>An original with edits, not yet saved over: ask whether to replace it (#2599).</summary>
    AskToReplaceOriginal,

    /// <summary>An original with pending redactions: the redacted-copy workflow.</summary>
    RedactedCopy,

    /// <summary>A picture shown as a PDF, or an original with applied redactions: Save As, to a new file.</summary>
    SaveAsCopy,
}
