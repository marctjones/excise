using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Excise.Core.Document;
using Excise.Core.Signatures;
using Microsoft.Extensions.Logging;

namespace Excise.App.Services;

/// <summary>
/// A feature that holds edits outside the document until a save (#2381): typewriter text,
/// an open sticky-note card. It registers with <see cref="DocumentSaver"/>, which calls it
/// around every write, so Save does not need to know what the feature keeps.
/// </summary>
internal interface ISaveParticipant
{
    /// <summary>
    /// Fold this feature's pending edits into <paramref name="document"/>, which is about to be
    /// written. Throwing stops the save before anything is written.
    /// </summary>
    /// <returns>True when the document no longer matches the pages drawn on screen (#1876).</returns>
    bool PrepareForSave(PdfDocument document);

    /// <summary>The write succeeded: the edits folded in are in the file now.</summary>
    void SaveCommitted();

    /// <summary>
    /// The write failed after <see cref="PrepareForSave"/> ran. Put this feature's state right
    /// for a document that may already hold the folded-in edits (#1989).
    /// </summary>
    /// <returns>True when the pages must be re-rendered to show what the document now holds.</returns>
    bool SaveFailed();
}

/// <summary>What one save did; see <see cref="DocumentSaver.SaveAsync"/>.</summary>
/// <param name="Failure">Why the save failed; null when it succeeded.</param>
/// <param name="ChangedBeforeWrite">A participant changed the document, so the saved pages differ from the ones drawn.</param>
/// <param name="NeedsRerender">After a failure: the in-memory pages changed and must be drawn again.</param>
internal sealed record SaveOutcome(Exception? Failure, bool ChangedBeforeWrite, bool NeedsRerender)
{
    public bool Succeeded => Failure is null;

    /// <summary>
    /// After a success: the instance that was written, still open so that Undo can go back to it
    /// (#2617). The caller keeps it or disposes it.
    /// </summary>
    public HeldDocument? Previous { get; init; }
}

/// <summary>An edit came in while the file was written, so the file may not have it.</summary>
internal sealed class DocumentChangedDuringSaveException()
    : InvalidOperationException("The document changed while it was being saved.");

/// <summary>
/// The write transaction behind Save and Save As (#2381). Every registered
/// <see cref="ISaveParticipant"/> folds its pending edits into the document, the document is
/// written and reopened through <see cref="PdfDocumentService.PlanWrite"/>, and then either
/// every participant commits or every participant that prepared is told the write failed.
/// </summary>
/// <remarks>
/// Window decisions stay with the caller: whether an original may be overwritten
/// (<c>DocumentStateManager.SaveRoute</c>), the signed-document warning, the file picker, and
/// what the window shows afterwards. The redacted copy is a different transaction with its own
/// safety report (<c>RedactionWorkflowService.CreateRedactedCopy</c>) and does not come here.
/// </remarks>
internal sealed class DocumentSaver
{
    private readonly PdfDocumentService _documentService;
    private readonly ILogger _logger;
    private readonly List<ISaveParticipant> _participants = [];

    public DocumentSaver(PdfDocumentService documentService, ILogger logger)
    {
        _documentService = documentService ?? throw new ArgumentNullException(nameof(documentService));
        _logger = logger;
    }

    /// <summary>Participants prepare in registration order.</summary>
    public void Register(ISaveParticipant participant) =>
        _participants.Add(participant ?? throw new ArgumentNullException(nameof(participant)));

    /// <summary>
    /// Write the open document to <paramref name="filePath"/>, or over its own file when null.
    /// A recoverable failure comes back in the outcome; the edits stay pending and counted.
    /// </summary>
    /// <remarks>
    /// Only the write leaves the caller's thread (#2890). The caller keeps the user from changing the document
    /// meanwhile. A change that happens all the same is never lost: the save then counts as failed.
    /// </remarks>
    /// <param name="answers">See <see cref="PdfDocumentService.SaveDocument"/>.</param>
    /// <param name="revision">Moves with every edit; null where nothing can edit meanwhile.</param>
    public async Task<SaveOutcome> SaveAsync(
        string? filePath, FormAnswers? answers = null, Func<(int, int)>? revision = null)
    {
        var document = _documentService.GetCurrentDocument()
            ?? throw new InvalidOperationException("No document loaded");

        var prepared = new List<ISaveParticipant>(_participants.Count);
        var changed = false;
        SaveOutcome saved;
        try
        {
            foreach (var participant in _participants)
            {
                changed |= participant.PrepareForSave(document);
                prepared.Add(participant);
            }
            var before = revision?.Invoke();
            var written = await Task.Run(_documentService.PlanWrite(filePath, answers));
            if (revision?.Invoke() != before)
            {
                _documentService.KeepInsteadOf(written);
                throw new DocumentChangedDuringSaveException();
            }
            saved = new SaveOutcome(null, changed, NeedsRerender: false)
            {
                Previous = _documentService.ShowWritten(written),
            };
        }
        catch (Exception ex) when (Excise.Core.ExceptionPolicy.IsRecoverable(ex))
        {
            _logger.LogError(ex, "Save failed");
            var rerender = false;
            foreach (var participant in prepared)
                rerender |= participant.SaveFailed();
            return new SaveOutcome(ex, changed, rerender);
        }

        foreach (var participant in _participants)
            participant.SaveCommitted();
        return saved;
    }
}
