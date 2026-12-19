using System;
using System.ComponentModel;
using Excise.App.Services;
using ReactiveUI;

namespace Excise.App.ViewModels;

/// <summary>
/// #1989: the status bar's two editing-state indicators. What the user sees must match
/// what is in memory and on disk, and above all a user must never believe a document is
/// redacted while its redactions are only marked, or applied but not saved.
/// </summary>
/// <remarks>
/// <para>The indicators are separate from <see cref="StatusBarText"/> on purpose: that
/// line gives way to a hovered link or note and hides while an operation runs, and the
/// redaction state must do neither.</para>
/// <para>The redaction count is read from <see cref="RedactionWorkflow"/>, the list the
/// Apply step works from, not from the <see cref="DocumentStateManager"/> counter, which
/// some paths (a plain save) used to reset while the marks stayed pending.</para>
/// </remarks>
internal partial class MainWindowViewModel
{
    private SavedOutputRecord? _lastOutput;
    private string? _saveFailure;
    private string? _saveFailureDetails;

    /// <summary>The file the last save or redaction wrote, while it is the open document.</summary>
    internal SavedOutputRecord? LastOutput => _lastOutput;

    public RedactionIndicatorState RedactionIndicator => EditingStateText.RedactionState(
        RedactionWorkflow.PendingCount, FileState.AppliedRedactionsCount, _lastOutput);

    public string RedactionIndicatorText => EditingStateText.RedactionText(
        RedactionIndicator, RedactionWorkflow.PendingCount, FileState.AppliedRedactionsCount, _lastOutput);

    public bool IsRedactionIndicatorVisible => IsDocumentLoaded && RedactionIndicator != RedactionIndicatorState.None;

    /// <summary>Marked or applied-not-saved: the redaction is not in any file yet (dashed outline glyph).</summary>
    public bool IsRedactionNotYetInFile => RedactionIndicator is RedactionIndicatorState.Marked or RedactionIndicatorState.AppliedNotSaved;

    /// <summary>The redacted copy is on disk (solid glyph, like an applied box).</summary>
    public bool IsRedactionInFile => RedactionIndicator == RedactionIndicatorState.RedactedCopySaved;

    /// <summary>Marks are pending: the status bar offers Apply Redactions next to the indicator.</summary>
    public bool CanApplyMarkedRedactions => RedactionIndicator == RedactionIndicatorState.Marked;

    public ChangesIndicatorState ChangesIndicator => EditingStateText.ChangesState(
        FileState.UnsavedEditCount, _saveFailure, _lastOutput);

    public string ChangesIndicatorText => EditingStateText.ChangesText(
        ChangesIndicator, FileState.UnsavedEditCount, _saveFailure, _lastOutput);

    public bool IsChangesIndicatorVisible => IsDocumentLoaded && ChangesIndicator != ChangesIndicatorState.None;

    public bool IsChangesUnsaved => ChangesIndicator == ChangesIndicatorState.Unsaved;

    public bool IsChangesSavedCopy => ChangesIndicator == ChangesIndicatorState.SavedCopy;

    public bool IsSaveFailed => ChangesIndicator == ChangesIndicatorState.SaveFailed;

    /// <summary>The failed save's exception, behind the indicator's Details button.</summary>
    public string SaveFailureDetails => _saveFailureDetails ?? string.Empty;

    /// <summary>Record the file a save or a redaction just wrote (after any reload, which resets state).</summary>
    private void RecordSavedOutput(string outputPath, string sourcePath, bool isRedactedCopy)
    {
        _lastOutput = new SavedOutputRecord(outputPath, sourcePath, isRedactedCopy);
        _saveFailure = null;
        _saveFailureDetails = null;
        RaiseEditingState();
    }

    /// <summary>A save succeeded: any earlier failure no longer describes the document.</summary>
    private void ClearSaveFailure()
    {
        if (_saveFailure == null)
            return;
        _saveFailure = null;
        _saveFailureDetails = null;
        RaiseEditingState();
    }

    /// <summary>
    /// A save failed. The edits stay in memory and stay counted; the indicator says why
    /// in plain words and what to do, with the exception behind Details.
    /// </summary>
    private void RecordSaveFailure(string targetPath, Exception exception)
    {
        _saveFailure = SaveFailureReason.Describe(targetPath, exception);
        _saveFailureDetails = SaveFailureReason.Details(exception);
        RaiseEditingState();
        _toastService.ShowError(_saveFailure, _saveFailureDetails);
    }

    /// <summary>A different document is open: its output and failure are not this one's.</summary>
    private void ResetEditingStateForNewDocument()
    {
        _lastOutput = null;
        _saveFailure = null;
        _saveFailureDetails = null;
        RaiseEditingState();
    }

    /// <summary>
    /// After <see cref="DocumentStateManager.MarkSaved"/>: a plain save or Save As writes
    /// the document as it is, so marked areas were NOT removed and are still pending.
    /// Without this the counter read zero, the title lost its edited mark and closing
    /// did not ask, while the marks were still waiting to be applied.
    /// </summary>
    private void MarkFileSavedKeepingMarks()
    {
        FileState.MarkSaved();
        FileState.PendingRedactionsCount = RedactionWorkflow.PendingCount;
        if (RedactionWorkflow.PendingCount > 0)
        {
            var count = RedactionWorkflow.PendingCount;
            _toastService.ShowWarning(
                $"{count} {(count == 1 ? "area is" : "areas are")} still marked for redaction and {(count == 1 ? "was" : "were")} NOT removed from the saved file",
                "Choose Apply Redactions to write a redacted copy.");
        }
    }

    private void RaiseEditingState()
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

    /// <summary>
    /// Every dirty-state change raises <see cref="SaveButtonText"/> or
    /// <see cref="StatusBarText"/> (the same hook the window title uses), and the mark
    /// list raises its own count; the indicators follow both.
    /// </summary>
    private void RaiseEditingStateWithDocumentState(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is null
            or nameof(SaveButtonText)
            or nameof(StatusBarText)
            or nameof(IsDocumentLoaded))
        {
            RaiseEditingState();
        }
    }

    private void OnRedactionWorkflowCountChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is not (nameof(RedactionWorkflowManager.PendingCount) or nameof(RedactionWorkflowManager.AppliedCount)))
            return;

        // One count for the marks: the list Apply works from. A mark added or removed by
        // any path (the pending list's own Remove, a test, the scripting API) moves the
        // dirty counter, the title and the close guard with it.
        if (FileState.PendingRedactionsCount != RedactionWorkflow.PendingCount)
        {
            FileState.PendingRedactionsCount = RedactionWorkflow.PendingCount;
            this.RaisePropertyChanged(nameof(SaveButtonText));
        }
        RaiseEditingState();
    }
}
