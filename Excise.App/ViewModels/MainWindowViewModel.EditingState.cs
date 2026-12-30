using System;
using System.ComponentModel;
using Excise.App.Services;
using ReactiveUI;

namespace Excise.App.ViewModels;

/// <summary>
/// #1989: the status bar's editing-state indicators live in <see cref="EditingStateIndicators"/>
/// (#2381), which the views bind to directly; the window decides when the counts it reads have moved.
/// </summary>
internal partial class MainWindowViewModel
{
    /// <summary>The indicators and the last-output / save-failure record they read.</summary>
    public EditingStateIndicators EditingState { get; private set; }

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
            EditingState.Raise();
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
        EditingState.Raise();
    }
}
