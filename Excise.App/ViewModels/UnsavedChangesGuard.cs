using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Excise.App.Services;
using Microsoft.Extensions.Logging;

namespace Excise.App.ViewModels;

/// <summary>
/// #1233: the unsaved-changes guard. Asks before a transition that would lose work (closing a
/// window or a tab, quitting, opening another file), names what is at risk, and routes Save
/// through the window's ordinary save. Split out of <c>MainWindowViewModel</c> (#2381); it reaches
/// the window only through <see cref="IUnsavedChangesHost"/>.
/// </summary>
/// <remarks>
/// <para>
/// Before this existed, <c>MainWindow.Closing</c> persisted window geometry and
/// let the window go. Every pending redaction, page edit, form-field value,
/// typewriter box and annotation was discarded with no prompt, no toast and no
/// log line — the document was simply gone. <c>Ctrl+W</c>, quit, and opening a
/// second file had the same hole.
/// </para>
/// <para>
/// The decision lives here rather than in <c>MainWindow.axaml.cs</c> because it
/// is business logic (which edits count as dirty, how a save is routed so an
/// original is not replaced without asking, what happens when the save fails). The
/// code-behind keeps only the Avalonia-specific part it cannot delegate:
/// cancelling the synchronous <c>Closing</c> event and re-issuing the close.
/// </para>
/// </remarks>
internal sealed class UnsavedChangesGuard
{
    private readonly ILogger _logger;
    private readonly IUserDialogService _dialogService;
    private readonly DocumentStateManager _fileState;
    private readonly IUnsavedChangesHost _host;

    public UnsavedChangesGuard(
        ILogger logger,
        IUserDialogService dialogService,
        DocumentStateManager fileState,
        IUnsavedChangesHost host)
    {
        _logger = logger;
        _dialogService = dialogService;
        _fileState = fileState;
        _host = host;
    }

    /// <summary>
    /// An in-process answer to the unsaved-changes prompt, used instead of the
    /// dialog while it is set. The app never sets it: only tests and the
    /// performance scenarios (tools/Excise.PerfScenarios) do.
    /// </summary>
    public Func<UnsavedChangesDecision>? UnsavedChangesAnswer { get; set; }

    /// <summary>
    /// Gate a destructive transition (window close, application quit, document
    /// close, opening a different file) on the user's decision about unsaved
    /// changes.
    /// </summary>
    /// <param name="actionDescription">
    /// What the user asked for, in a form that completes the sentence
    /// "... before you &lt;actionDescription&gt;" — e.g. "close excise".
    /// </param>
    /// <returns>
    /// <c>true</c> when it is safe to proceed: there was nothing unsaved, the
    /// changes were saved successfully, or the user explicitly chose to discard
    /// them. <c>false</c> means ABANDON the transition and leave the document
    /// open and still dirty — the user cancelled, or the save did not happen.
    /// </returns>
    public async Task<bool> ConfirmDiscardUnsavedChangesAsync(string actionDescription)
    {
        var decision = await AskAsync(actionDescription);
        if (decision == UnsavedChangesDecision.Discard)
        {
            // Clear the dirty state, don't just report "go ahead".
            //
            // Quit is the case that proves this is required rather than
            // tidy: ExitAsync asks, the user picks Discard, TryShutdown
            // then closes the window -- and OnWindowClosing would find the
            // counters STILL non-zero and ask the identical question a
            // second time. Any other guard that runs after this one (a
            // second window, a queued file activation) would do the same.
            // Discard means the edits are gone, so the state must say so.
            _fileState.MarkSaved();
        }

        return decision != UnsavedChangesDecision.Cancel;
    }

    /// <summary>
    /// Ask, and save if that is the answer, but leave a discarded document dirty. A transition over
    /// several documents can still be cancelled at a later one, so
    /// <see cref="Workspace.UnsavedChangesReview"/> clears them only once all are answered.
    /// </summary>
    /// <returns>
    /// Save when nothing is left unsaved, Discard when the user gave the changes up (or saved and gave
    /// only redaction marks up), and Cancel when
    /// the transition must be abandoned: the user cancelled, or the save did not happen.
    /// </returns>
    internal async Task<UnsavedChangesDecision> AskAsync(string actionDescription)
    {
        if (!_host.IsDocumentLoaded || !_fileState.HasUnsavedChanges)
            return UnsavedChangesDecision.Save;

        UnsavedChangesDecision decision;
        if (UnsavedChangesAnswer is { } automatedAnswer)
        {
            decision = automatedAnswer();
            _logger.LogInformation(
                "Unsaved-changes prompt before {Action} answered in process ({Decision})",
                actionDescription, decision);
        }
        else
        {
            decision = _fileState.SaveRoute switch
            {
                SaveRoute.AskToReplaceOriginal =>
                    await _dialogService.AskToSaveOriginalAsync(Strings.UnsavedChanges, BuildUnsavedChangesMessage()),
                SaveRoute.InPlace when _host.CountMarkedAreas() > 0 => // #2617
                    await _dialogService.AskToSaveMarkedOnCloseAsync(Strings.UnsavedChanges, UiText.Format(Strings.SaveAnywayLeavesWhatIsUnder, BuildUnsavedChangesMessage())),
                _ => await _dialogService.ShowUnsavedChangesAsync(
                    Strings.UnsavedChanges, BuildUnsavedChangesMessage(), _fileState.GetSaveButtonText()),
            };
        }

        switch (decision)
        {
            case UnsavedChangesDecision.Discard:
                _logger.LogInformation(
                    "Unsaved changes discarded by explicit user choice before {Action}", actionDescription);
                return UnsavedChangesDecision.Discard;

            case UnsavedChangesDecision.Save:
            case UnsavedChangesDecision.ReplaceOriginal:
            case UnsavedChangesDecision.SaveCopy:
            case UnsavedChangesDecision.ApplyRedactions:
            case UnsavedChangesDecision.SaveWithMarks:
                // Reuse the ordinary Save routing verbatim, so its protection of
                // originals holds here without restating the rule: SaveFileAsync
                // sends an ORIGINAL with pending redactions through the
                // redacted-copy workflow, and asks before the first save that
                // would replace an original with any other edit (#2599),
                // unless this prompt's own button was the answer (#2614).
                var written = await _host.SaveFileAsync(
                    decision switch
                    {
                        UnsavedChangesDecision.ReplaceOriginal => SaveOverOriginalDecision.Replace,
                        UnsavedChangesDecision.SaveCopy => SaveOverOriginalDecision.SaveCopy,
                        _ => null,
                    },
                    decision switch
                    {
                        UnsavedChangesDecision.ApplyRedactions => MarkedAreasDecision.Redact,
                        UnsavedChangesDecision.SaveWithMarks => MarkedAreasDecision.Keep,
                        _ => null,
                    });

                // #2617: the file is written, and all that still counts as unsaved is the marks the user
                // chose not to apply. They go with the document, so the transition must not stop on them.
                if (written && _fileState.HasUnsavedChanges)
                {
                    _logger.LogInformation("Saved before {Action} without applying the marked areas", actionDescription);
                    return UnsavedChangesDecision.Discard;
                }

                // Do not trust the save to have happened. The picker can be
                // cancelled, the signed-document warning can be declined, and
                // SaveFileAsAsync swallows its own IO exceptions — in all three
                // the counters stay non-zero. Re-reading them is the only
                // honest completion signal available, and it fails toward
                // keeping the document open.
                if (_fileState.HasUnsavedChanges)
                {
                    _logger.LogInformation(
                        "Save did not complete (cancelled, declined or failed) - {Action} abandoned, document left open and dirty",
                        actionDescription);
                    return UnsavedChangesDecision.Cancel;
                }

                _logger.LogInformation("Unsaved changes saved before {Action}", actionDescription);
                return UnsavedChangesDecision.Save;

            case UnsavedChangesDecision.Cancel:
            default:
                _logger.LogInformation("{Action} cancelled by the user at the unsaved-changes prompt", actionDescription);
                return UnsavedChangesDecision.Cancel;
        }
    }

    /// <summary>
    /// Enumerate what is actually at risk, so the prompt names the work rather
    /// than saying "you have unsaved changes" and leaving the user to guess
    /// whether it is worth keeping.
    /// </summary>
    internal string BuildUnsavedChangesMessage()
    {
        var parts = new List<string>();
        void Add(int count, string text)
        {
            if (count > 0)
                parts.Add(text);
        }

        Add(_fileState.PendingRedactionsCount, UiText.Plural(nameof(Strings.PendingRedactions2_Other), _fileState.PendingRedactionsCount));
        Add(_fileState.RemovedPagesCount, UiText.Plural(nameof(Strings.RemovedPages_Other), _fileState.RemovedPagesCount));
        Add(_fileState.PageEditsCount, UiText.Plural(nameof(Strings.PageEdits_Other), _fileState.PageEditsCount));
        Add(_fileState.FormFieldEditsCount, UiText.Plural(nameof(Strings.FormFieldEdits_Other), _fileState.FormFieldEditsCount));
        // #1989: after a failed save, typed text is counted as drawn into the pages. It is still not in the file.
        var typed = _fileState.TypewriterEditsCount + _fileState.FlattenedTypewriterEditsCount;
        Add(typed, UiText.Plural(nameof(Strings.TypewriterEdits_Other), typed));
        Add(_fileState.AnnotationEditsCount, UiText.Plural(nameof(Strings.AnnotationEdits_Other), _fileState.AnnotationEditsCount));
        var undone = _fileState.UndoneSavedEditsCount + _fileState.UndoneSavedAnswersCount;
        Add(undone, UiText.Plural(nameof(Strings.UndoneChanges_Other), undone));

        // AppliedRedactionsCount (#1501 item 2) can make _fileState.HasUnsavedChanges
        // true with every counter above still at zero, so this fallback is
        // reachable, not just defensive.
        var summary = parts.Count == 0
            ? Strings.Changes
            : string.Join(", ", parts);

        var name = string.IsNullOrWhiteSpace(_host.DocumentName) ? Strings.ThisDocument : _host.DocumentName;

        // "that have/has not been saved" needs subject-verb agreement with
        // {summary}, which can be one count, several counts, or the
        // zero-count fallback — sidestep it instead of computing a verb.
        var message = UiText.Format(Strings.HasNotYetSaved, name, summary);

        // Say what Save does to the original. A user who believes it silently
        // replaces their only copy will pick Don't Save to protect it, and lose the work.
        var outcome = _fileState.SaveRoute switch
        {
            SaveRoute.AskToReplaceOriginal => Strings.ReplaceOriginalSavesIntoThisFile,
            SaveRoute.RedactedCopy or SaveRoute.SaveAsCopy => Strings.SavingWritesANewFileThe,
            _ => "",
        };

        // #2486: no closing question; the buttons already say the choices.
        return outcome.Length > 0 ? $"{message} {outcome}" : message;
    }
}
