using Excise.App.Services;

namespace Excise.App.ViewModels;

/// <summary>
/// Asks about several documents' unsaved changes before one transition loses them all: quitting, or
/// closing a window with several tabs.
/// </summary>
internal static class UnsavedChangesReview
{
    /// <summary>
    /// Ask about each dirty session in turn, calling <paramref name="show"/> first. False as soon as
    /// one is kept. Don't Save takes effect only when all are answered, so after a Cancel every
    /// document still counts as unsaved and is asked about next time. A document edited after its
    /// answer is asked about again.
    /// </summary>
    internal static async Task<bool> ConfirmDiscardAllAsync<TSession>(
        IEnumerable<TSession> sessions,
        Action<TSession> show,
        string actionDescription)
        where TSession : class, IDocumentSession
    {
        var reviewed = sessions.ToArray();
        var discardedAt = new Dictionary<TSession, int>();

        bool NeedsAnswer(TSession session) =>
            !session.IsDisposed
            && session.ViewModel.HasUnsavedDocumentChanges
            && !(discardedAt.TryGetValue(session, out var revision)
                 && revision == session.ViewModel.FileState.Revision);

        while (reviewed.FirstOrDefault(NeedsAnswer) is { } session)
        {
            show(session);
            switch (await session.ViewModel.AskAboutUnsavedChangesAsync(actionDescription))
            {
                case UnsavedChangesDecision.Cancel:
                    return false;
                case UnsavedChangesDecision.Discard:
                    discardedAt[session] = session.ViewModel.FileState.Revision;
                    break;
            }
        }

        foreach (var session in discardedAt.Keys.Where(s => !s.IsDisposed))
            session.ViewModel.FileState.MarkSaved();
        return true;
    }
}
