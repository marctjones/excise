using System;
using System.ComponentModel;
using Excise.App.Services;
using ReactiveUI;

namespace Excise.App.ViewModels;

/// <summary>
/// #1989: the status bar's editing-state indicators live in <see cref="EditingStateIndicators"/>
/// (#2381). These members forward to it under their original names, so bindings and tests are
/// unchanged; the window decides when the counts it reads have moved.
/// </summary>
internal partial class MainWindowViewModel
{
    /// <summary>The indicators and the last-output / save-failure record they read.</summary>
    internal EditingStateIndicators EditingState { get; private set; }

    /// <inheritdoc cref="EditingStateIndicators.LastOutput"/>
    internal SavedOutputRecord? LastOutput => EditingState.LastOutput;

    public RedactionIndicatorState RedactionIndicator => EditingState.RedactionIndicator;
    public string RedactionIndicatorText => EditingState.RedactionIndicatorText;
    public bool IsRedactionIndicatorVisible => EditingState.IsRedactionIndicatorVisible;
    public bool IsRedactionNotYetInFile => EditingState.IsRedactionNotYetInFile;
    public bool IsRedactionInFile => EditingState.IsRedactionInFile;
    public bool CanApplyMarkedRedactions => EditingState.CanApplyMarkedRedactions;
    public ChangesIndicatorState ChangesIndicator => EditingState.ChangesIndicator;
    public string ChangesIndicatorText => EditingState.ChangesIndicatorText;
    public bool IsChangesIndicatorVisible => EditingState.IsChangesIndicatorVisible;
    public bool IsChangesUnsaved => EditingState.IsChangesUnsaved;
    public bool IsChangesSavedCopy => EditingState.IsChangesSavedCopy;
    public bool IsSaveFailed => EditingState.IsSaveFailed;
    public string SaveFailureDetails => EditingState.SaveFailureDetails;

    internal void RecordSavedOutput(string outputPath, string sourcePath, bool isRedactedCopy) =>
        EditingState.RecordSavedOutput(outputPath, sourcePath, isRedactedCopy);

    internal void ClearSaveFailure() => EditingState.ClearSaveFailure();

    /// <inheritdoc cref="EditingStateIndicators.RecordSaveFailure"/>
    internal void RecordSaveFailure(string targetPath, Exception exception)
    {
        EditingState.RecordSaveFailure(targetPath, exception);
        _toastService.ShowError(EditingState.SaveFailure!, EditingState.SaveFailureDetails);
    }

    internal void ResetEditingStateForNewDocument() => EditingState.Reset();

    /// <summary>
    /// After <see cref="DocumentStateManager.MarkSaved"/>: a plain save or Save As writes
    /// the document as it is, so marked areas were NOT removed and are still pending.
    /// Without this the counter read zero, the title lost its edited mark and closing
    /// did not ask, while the marks were still waiting to be applied.
    /// </summary>
    internal void MarkFileSavedKeepingMarks()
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

    private void RaiseEditingState() => EditingState.Raise();

    /// <summary>Re-raises the indicators' property changes under the same names.</summary>
    private void OnEditingStatePropertyChanged(object? sender, PropertyChangedEventArgs e)
        => this.RaisePropertyChanged(e.PropertyName);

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
