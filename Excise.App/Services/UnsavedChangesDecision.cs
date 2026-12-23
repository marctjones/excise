namespace Excise.App.Services;

/// <summary>
/// The user's answer to "you have unsaved changes" (#1233).
/// </summary>
/// <remarks>
/// <para>
/// Deliberately three-valued rather than a <c>bool</c>. The two-valued
/// <see cref="IUserDialogService.ShowConfirmAsync"/> cannot express this
/// question: "don't save" and "don't close" are both a <c>false</c>, and
/// collapsing them either discards work the user wanted kept or refuses a
/// close the user asked for.
/// </para>
/// <para>
/// <see cref="Cancel"/> is the fail-closed value — see
/// <see cref="IUserDialogService.ShowUnsavedChangesAsync"/>. A context that
/// cannot ask (headless, no main window) must keep the document open and
/// dirty, never silently discard.
/// </para>
/// </remarks>
internal enum UnsavedChangesDecision
{
    /// <summary>
    /// Keep the document open with its edits intact. The close/quit/open that
    /// prompted the question must be abandoned.
    /// </summary>
    Cancel = 0,

    /// <summary>
    /// Persist the edits before proceeding. The routing in
    /// <c>MainWindowViewModel.SaveFileAsync</c> is reused verbatim, so an
    /// original is not replaced without asking.
    /// </summary>
    Save = 1,

    /// <summary>
    /// Proceed and throw the edits away. Only ever reached by an explicit
    /// user choice.
    /// </summary>
    Discard = 2,

    /// <summary>Save over the file the user opened. The button says so, so nothing asks again (#2614).</summary>
    ReplaceOriginal = 3,

    /// <summary>Save to a new file the user picks, and leave the opened one as it was (#2614).</summary>
    SaveCopy = 4,

    /// <summary>Remove the areas marked for redaction, in a new file, before proceeding (#2617).</summary>
    ApplyRedactions = 5,

    /// <summary>Save the file with the marked content still in it, and give the marks up (#2617).</summary>
    SaveWithMarks = 6,
}
