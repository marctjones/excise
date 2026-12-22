using System.Threading.Tasks;

namespace Excise.App.Services;

/// <summary>
/// Deterministic headless dialog behavior for tests that do not exercise
/// user interaction. This type deliberately lives outside the shipping app.
/// </summary>
internal sealed class NullUserDialogService : IUserDialogService
{
    public Task ShowMessageAsync(string title, string message) => Task.CompletedTask;

    public Task<string?> PromptTextAsync(string title, string message, string? defaultValue = null) =>
        Task.FromResult<string?>(defaultValue);

    public Task<string?> PromptPasswordAsync(string title, string message) =>
        Task.FromResult<string?>(null);

    /// <summary>Takes the default choice, as <see cref="PromptTextAsync"/> takes the default text.</summary>
    public Task<int?> ChooseAsync(
        string title, string message, System.Collections.Generic.IReadOnlyList<string> options,
        int defaultIndex, string actionText) =>
        Task.FromResult<int?>(defaultIndex);

    /// <summary>Goes on to the save picker, so no test replaces its source file without saying so.</summary>
    public Task<SaveOverOriginalDecision> AskToReplaceOriginalAsync(string title, string message) =>
        Task.FromResult(SaveOverOriginalDecision.SaveCopy);

    public Task<bool> ShowConfirmAsync(string title, string message) =>
        Task.FromResult(false);
}
