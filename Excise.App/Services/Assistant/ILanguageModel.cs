using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace Excise.App.Services.Assistant;

/// <summary>
/// Makes the language model the user chose. The program that starts the app supplies it, so a system
/// without one carries no network code.
/// </summary>
internal interface ILanguageModels
{
    bool IsSupported { get; }

    /// <summary>Contacts nothing. Throws <see cref="LanguageModelException"/> when the settings are incomplete.</summary>
    Task<ILanguageModel> CreateAsync(AssistantSettings settings, CancellationToken cancellationToken);
}

/// <summary>For a system that supplies none.</summary>
internal sealed class NoLanguageModels : ILanguageModels
{
    public bool IsSupported => false;

    public Task<ILanguageModel> CreateAsync(AssistantSettings settings, CancellationToken cancellationToken) =>
        throw new LanguageModelException(LanguageModelProblem.NotSetUp, "This version of Excise has no assistant.");
}

/// <summary>
/// A model that answers in text. It has no tools: whatever a document tells it to do, it can only write.
/// Nothing is sent until one of these is called. Failures are <see cref="LanguageModelException"/>.
/// </summary>
internal interface ILanguageModel : IDisposable
{
    /// <summary>True when the document does not leave this computer.</summary>
    bool IsOnThisComputer { get; }

    Task<IReadOnlyList<LanguageModelInfo>> ListModelsAsync(CancellationToken cancellationToken);

    /// <summary>The reply as it is written: text, then one <see cref="ReplyEnd"/>.</summary>
    IAsyncEnumerable<ReplyPart> AskAsync(ModelQuestion question, CancellationToken cancellationToken);
}

/// <param name="Id">What <see cref="AssistantSettings"/> stores.</param>
internal sealed record LanguageModelInfo(string Id, string Name);

/// <param name="Instructions">What the model is for, from Excise.</param>
/// <param name="Document">The document's text, or null. Sent the same way each time, so a further question costs less.</param>
/// <param name="Turns">The conversation, from the user's first message to the one to answer.</param>
internal sealed record ModelQuestion(string Instructions, string? Document, IReadOnlyList<ModelTurn> Turns);

internal sealed record ModelTurn(bool FromUser, string Text);

internal abstract record ReplyPart;

internal sealed record ReplyText(string Text) : ReplyPart;

/// <param name="InputTokens">Everything read, the document included. One far too small for the document means a local server cut it short.</param>
internal sealed record ReplyEnd(ReplyEnding Ending, long InputTokens, long OutputTokens) : ReplyPart;

internal enum ReplyEnding
{
    Finished,

    /// <summary>It ran out of room, so the text stops early.</summary>
    CutShort,

    /// <summary>The model declined. Text that came before is not an answer.</summary>
    Declined,
}

internal enum LanguageModelProblem
{
    NotSetUp,
    KeyRefused,
    NoCredit,
    ModelNotFound,
    TooLong,
    Busy,
    Unreachable,
    Other,
}

/// <summary>A failure in words for the user. It never holds the key or the document.</summary>
internal sealed class LanguageModelException(LanguageModelProblem problem, string message, Exception? inner = null)
    : Exception(message, inner)
{
    public LanguageModelProblem Problem { get; } = problem;
}
