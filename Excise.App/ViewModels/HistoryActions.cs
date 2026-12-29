using Microsoft.Extensions.Logging;
using Excise.App.Services;
using ReactiveUI;
using System;
using System.Reactive;
using System.Threading.Tasks;

namespace Excise.App.ViewModels;

/// <summary>
/// App-wide, in-session undo/redo (#782, #2814). Collaborators still take
/// <see cref="Store"/>; the view-model keeps the undo labels.
/// </summary>
internal sealed class HistoryActions
{
    private readonly ILogger _logger;
    private readonly OpenDocument _document;
    private readonly ToastService _toastService;

    internal HistoryActions(ILogger logger, OpenDocument document, ToastService toastService)
    {
        _logger = logger;
        _document = document;
        _toastService = toastService;
        Store.ReplaySavedEdit = _document.FileState.ReplaySavedEditAsync;

        // Executability is surfaced to the UI through the CanUndo/CanRedo
        // bindings (menu IsEnabled); the commands themselves stay always-
        // invocable and no-op when the stack is empty. A WhenAnyValue gate is
        // deliberately avoided — it forces ReactiveUI's global initialization,
        // which the rest of the view-model (and the headless test host) does not rely
        // on, and an empty undo/redo is a harmless no-op regardless.
        UndoCommand = ReactiveCommand.CreateFromTask(() => ReplayAsync(Store.UndoAsync, isUndo: true, () => Store.UndoDescription));
        RedoCommand = ReactiveCommand.CreateFromTask(() => ReplayAsync(Store.RedoAsync, isUndo: false, () => Store.RedoDescription));
    }

    internal EditHistoryService Store { get; } = new();

    /// <summary>Awaited before a step: a change to an XFA form that is still being worked out is part of what Undo takes back (#2754).</summary>
    internal Func<Task>? BeforeReplay { get; set; }

    internal ReactiveCommand<Unit, Unit> UndoCommand { get; }
    internal ReactiveCommand<Unit, Unit> RedoCommand { get; }

    private async Task ReplayAsync(Func<Task> replay, bool isUndo, Func<string?> describe)
    {
        if (BeforeReplay != null)
            await BeforeReplay();
        var description = describe();
        try
        {
            await replay();
        }
#pragma warning disable CA1031 // UI boundary: the failure is logged and shown to the user; nothing above catches it (#2385)
        catch (Exception ex)
        {
            _logger.LogError(ex, "Could not {Verb} {Description}", isUndo ? "undo" : "redo", description);
            _toastService.ShowError(isUndo ? UiText.Format(Strings.CouldntUndo, description) : UiText.Format(Strings.CouldntRedo, description), ex.Message);
        }
#pragma warning restore CA1031
    }

    /// <summary>Moves with every edit, undo and redo, so that two equal ones mean the document is as it was.</summary>
    internal (int, int) EditRevision => (_document.FileState.Revision, Store.Revision);

    /// <summary>
    /// Drop all undo/redo history: redactions were applied, and what they removed must not come back.
    /// </summary>
    internal void ClearEditHistory() => Store.Clear();
}
