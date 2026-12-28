using System;
using Excise.App.Services;
using ReactiveUI;

namespace Excise.App.ViewModels;

/// <summary>
/// #1989: the status bar's two editing-state indicators, and the record they read: the file
/// the last save or redaction wrote, and why the last save failed. What the user sees must
/// match what is in memory and on disk, and above all a user must never believe a document
/// is redacted while its redactions are only marked, or applied but not saved. Moved out of
/// the main view-model (#2381).
/// </summary>
/// <remarks>
/// The redaction count is read from <see cref="RedactionWorkflowManager"/>, the list the
/// Apply step works from, not from the <see cref="DocumentStateManager"/> counter, which
/// some paths (a plain save) used to reset while the marks stayed pending.
/// </remarks>
internal sealed class EditingStateIndicators : ViewModelBase
{
    private readonly RedactionWorkflowManager _redactions;
    private readonly DocumentStateManager _fileState;
    private readonly Func<bool> _isDocumentLoaded;
    private readonly ToastService _toasts;
    private SavedOutputRecord? _lastOutput;
    private string? _saveFailure;
    private string? _saveFailureDetails;

    public EditingStateIndicators(
        RedactionWorkflowManager redactions, DocumentStateManager fileState, Func<bool> isDocumentLoaded,
        ToastService toasts)
    {
        _redactions = redactions;
        _fileState = fileState;
        _isDocumentLoaded = isDocumentLoaded;
        _toasts = toasts;
    }

    /// <summary>The file the last save or redaction wrote, while it is the open document.</summary>
    internal SavedOutputRecord? LastOutput => _lastOutput;

    /// <summary>Why the last save failed, in plain words; null after a success.</summary>
    internal string? SaveFailure => _saveFailure;

    public RedactionIndicatorState RedactionIndicator => EditingStateText.RedactionState(
        _redactions.PendingCount, _fileState.AppliedRedactionsCount, _lastOutput);

    public string RedactionIndicatorText => EditingStateText.RedactionText(
        RedactionIndicator, _redactions.PendingCount, _fileState.AppliedRedactionsCount, _lastOutput);

    public bool IsRedactionIndicatorVisible => _isDocumentLoaded() && RedactionIndicator != RedactionIndicatorState.None;

    /// <summary>Marked or applied-not-saved: the redaction is not in any file yet (dashed outline glyph).</summary>
    public bool IsRedactionNotYetInFile => RedactionIndicator is RedactionIndicatorState.Marked or RedactionIndicatorState.AppliedNotSaved;

    /// <summary>The redacted copy is on disk (solid glyph, like an applied box).</summary>
    public bool IsRedactionInFile => RedactionIndicator == RedactionIndicatorState.RedactedCopySaved;

    /// <summary>Marks are pending: the status bar offers Apply Redactions next to the indicator.</summary>
    public bool CanApplyMarkedRedactions => RedactionIndicator == RedactionIndicatorState.Marked;

    public ChangesIndicatorState ChangesIndicator => EditingStateText.ChangesState(
        _fileState.UnsavedEditCount, _saveFailure, _lastOutput);

    public string ChangesIndicatorText => EditingStateText.ChangesText(
        ChangesIndicator, _fileState.UnsavedEditCount, _saveFailure, _lastOutput);

    public bool IsChangesIndicatorVisible => _isDocumentLoaded() && ChangesIndicator != ChangesIndicatorState.None;

    public bool IsChangesUnsaved => ChangesIndicator == ChangesIndicatorState.Unsaved;

    public bool IsChangesSavedCopy => ChangesIndicator == ChangesIndicatorState.SavedCopy;

    public bool IsSaveFailed => ChangesIndicator == ChangesIndicatorState.SaveFailed;

    /// <summary>The failed save's exception, behind the indicator's Details button.</summary>
    public string SaveFailureDetails => _saveFailureDetails ?? string.Empty;

    /// <summary>Record the file a save or a redaction just wrote (after any reload, which resets state).</summary>
    public void RecordSavedOutput(string outputPath, string sourcePath, bool isRedactedCopy)
    {
        _lastOutput = new SavedOutputRecord(outputPath, sourcePath, isRedactedCopy);
        _saveFailure = null;
        _saveFailureDetails = null;
        Raise();
    }

    /// <summary>A save succeeded: any earlier failure no longer describes the document.</summary>
    public void ClearSaveFailure()
    {
        if (_saveFailure == null)
            return;
        _saveFailure = null;
        _saveFailureDetails = null;
        Raise();
    }

    /// <summary>
    /// A save failed. The edits stay in memory and stay counted; the indicator says why in
    /// plain words and what to do, with the exception behind Details.
    /// </summary>
    public void RecordSaveFailure(string targetPath, Exception exception)
    {
        _saveFailure = SaveFailureReason.Describe(targetPath, exception);
        _saveFailureDetails = SaveFailureReason.Details(exception);
        Raise();
        _toasts.ShowError(_saveFailure, SaveFailureDetails);
    }

    /// <summary>
    /// A plain save or Save As writes the document as it is, so marked areas were NOT removed
    /// and are still pending. Without this the counter read zero, the title lost its edited mark
    /// and closing did not ask, while the marks were still waiting to be applied.
    /// </summary>
    public void MarkSavedKeepingMarks()
    {
        _fileState.MarkSaved();
        var count = _redactions.PendingCount;
        _fileState.PendingRedactionsCount = count;
        if (count > 0)
        {
            _toasts.ShowWarning(
                $"{count} {(count == 1 ? "area is" : "areas are")} still marked for redaction and {(count == 1 ? "was" : "were")} NOT removed from the saved file",
                "Choose Apply Redactions to write a redacted copy.");
        }
    }

    /// <summary>A different document is open: its output and failure are not this one's.</summary>
    public void Reset()
    {
        _lastOutput = null;
        _saveFailure = null;
        _saveFailureDetails = null;
        Raise();
    }

    /// <summary>Tell bindings every indicator may have changed: the counts they read moved.</summary>
    public void Raise()
    {
        this.RaisePropertyChanged(nameof(RedactionIndicator));
        this.RaisePropertyChanged(nameof(RedactionIndicatorText));
        this.RaisePropertyChanged(nameof(IsRedactionIndicatorVisible));
        this.RaisePropertyChanged(nameof(IsRedactionNotYetInFile));
        this.RaisePropertyChanged(nameof(IsRedactionInFile));
        this.RaisePropertyChanged(nameof(CanApplyMarkedRedactions));
        this.RaisePropertyChanged(nameof(ChangesIndicator));
        this.RaisePropertyChanged(nameof(ChangesIndicatorText));
        this.RaisePropertyChanged(nameof(IsChangesIndicatorVisible));
        this.RaisePropertyChanged(nameof(IsChangesUnsaved));
        this.RaisePropertyChanged(nameof(IsChangesSavedCopy));
        this.RaisePropertyChanged(nameof(IsSaveFailed));
        this.RaisePropertyChanged(nameof(SaveFailureDetails));
    }
}
