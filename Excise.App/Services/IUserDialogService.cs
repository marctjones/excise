using System.Threading.Tasks;

namespace Excise.App.Services;

internal interface IUserDialogService
{
    Task ShowMessageAsync(string title, string message);

    Task<string?> PromptTextAsync(string title, string message, string? defaultValue = null) =>
        Task.FromResult<string?>(defaultValue);

    Task<string?> PromptPasswordAsync(string title, string message) =>
        PromptTextAsync(title, message);

    /// <summary>
    /// Ask the user to confirm a consequential action. Fail-closed: the
    /// default implementation returns <c>false</c> (do not proceed), so a
    /// caller that forgets to check for a main window, or a headless
    /// context with no UI, never silently treats "couldn't ask" as "yes."
    /// </summary>
    Task<bool> ShowConfirmAsync(string title, string message) =>
        Task.FromResult(false);

    /// <summary>
    /// <see cref="ShowConfirmAsync(string, string)"/> for something the user just asked for and that destroys
    /// nothing: the button says what it does, and Enter presses it.
    /// </summary>
    Task<bool> ShowConfirmAsync(string title, string message, string actionText) =>
        ShowConfirmAsync(title, message);

    /// <summary>
    /// Ask the user to pick one of <paramref name="options"/> (#2410: where Insert Pages puts
    /// the pages). Returns the chosen index, or null when the user cancels. The default
    /// implementation cancels, so a context that cannot ask changes nothing.
    /// </summary>
    Task<int?> ChooseAsync(
        string title, string message, System.Collections.Generic.IReadOnlyList<string> options,
        int defaultIndex, string actionText) =>
        Task.FromResult<int?>(null);

    /// <summary>
    /// Show a question a script of the form asks (#2878), and answer as the script expects it. The default agrees
    /// to nothing.
    /// </summary>
    Task<int> AskForFormAsync(string title, string message, Excise.Core.Xfa.XfaQuestionButtons buttons) =>
        Task.FromResult(new Excise.Core.Xfa.XfaQuestion(message, buttons).Refusal);

    /// <summary>
    /// Ask what to do about unsaved document changes before a close, quit, or
    /// document replacement (#1233).
    /// </summary>
    /// <param name="title">Dialog title.</param>
    /// <param name="message">What is about to be lost.</param>
    /// <param name="saveActionText">
    /// Label for the affirmative button. The caller passes
    /// <c>DocumentStateManager.GetSaveButtonText()</c>, so an original with
    /// marked redactions reads "Save Redacted Version" rather than "Save".
    /// </param>
    /// <remarks>
    /// Fail-closed like <see cref="ShowConfirmAsync"/>, but the safe answer is
    /// the opposite one: the default returns
    /// <see cref="UnsavedChangesDecision.Cancel"/>, so a context that cannot
    /// ask abandons the CLOSE and keeps the edits, rather than proceeding and
    /// discarding them. "Couldn't ask" must never destroy work.
    /// </remarks>
    Task<UnsavedChangesDecision> ShowUnsavedChangesAsync(
        string title, string message, string saveActionText) =>
        Task.FromResult(UnsavedChangesDecision.Cancel);

    /// <summary>
    /// <see cref="ShowUnsavedChangesAsync"/> for an original that saving would replace: one question
    /// that also offers a copy, instead of a second one after Save (#2614). The default asks the
    /// ordinary question, whose Save still leads to <see cref="AskToReplaceOriginalAsync"/>, so a
    /// context without this prompt never replaces an original unasked.
    /// </summary>
    Task<UnsavedChangesDecision> AskToSaveOriginalAsync(string title, string message) =>
        ShowUnsavedChangesAsync(title, message, Strings.Save);

    /// <summary>
    /// Ask before the first Save writes over the file the user opened (#2599). The default
    /// cancels, so a context that cannot ask never replaces an original.
    /// </summary>
    Task<SaveOverOriginalDecision> AskToReplaceOriginalAsync(string title, string message) =>
        Task.FromResult(SaveOverOriginalDecision.Cancel);

    /// <summary>
    /// Ask what a new file does with areas marked for redaction but not removed (#2561). The
    /// default cancels, so a context that cannot ask writes no file.
    /// </summary>
    Task<MarkedAreasDecision> AskAboutMarkedAreasAsync(string title, string message) =>
        Task.FromResult(MarkedAreasDecision.Cancel);

    /// <summary>
    /// <see cref="AskAboutMarkedAreasAsync"/> for Save and Save As (#2617): apply the redactions, save
    /// with the marked content, or cancel. The default cancels, so nothing is saved unasked.
    /// </summary>
    Task<MarkedAreasDecision> AskToSaveMarkedAreasAsync(string title, string message) =>
        Task.FromResult(MarkedAreasDecision.Cancel);

    /// <summary>
    /// <see cref="ShowUnsavedChangesAsync"/> for a document whose Save would leave marked content in the
    /// file: one question with <see cref="AskToSaveMarkedAreasAsync"/>'s choices (#2617). The default
    /// asks the ordinary question, whose Save still leads to that one.
    /// </summary>
    Task<UnsavedChangesDecision> AskToSaveMarkedOnCloseAsync(string title, string message) =>
        ShowUnsavedChangesAsync(title, message, Strings.Save);
}
