using System;
using System.IO;

namespace Excise.App.ViewModels;

/// <summary>What the redaction indicator in the status bar shows (#1989).</summary>
internal enum RedactionIndicatorState
{
    /// <summary>No mark, nothing applied: the indicator is hidden.</summary>
    None,

    /// <summary>Areas are marked; nothing has been removed from the document yet.</summary>
    Marked,

    /// <summary>Redactions were applied to the in-memory document but no file holds them yet.</summary>
    AppliedNotSaved,

    /// <summary>A redacted copy was written; the indicator names it and says what became of the original.</summary>
    RedactedCopySaved,
}

/// <summary>What the edits indicator in the status bar shows (#1989).</summary>
internal enum ChangesIndicatorState
{
    None,

    /// <summary>Edits other than redactions that are in memory only.</summary>
    Unsaved,

    /// <summary>The last save wrote a copy; the indicator names it and the original.</summary>
    SavedCopy,

    /// <summary>The last save failed; the edits are kept and the indicator says what to do.</summary>
    SaveFailed,
}

/// <summary>
/// The file the last save or redaction wrote, recorded when it was written (#1989), so
/// the status bar can say which file is the output and whether the original was left as
/// it was. Never inferred from a file name.
/// </summary>
internal sealed record SavedOutputRecord(string OutputPath, string SourcePath, bool IsRedactedCopy)
{
    /// <summary>True when the output went to a different file, so the source was not written.</summary>
    public bool SourcePreserved => !EditingStateText.SamePath(OutputPath, SourcePath);
}

/// <summary>
/// The words of the status bar's editing-state indicators (#1989), as pure functions so
/// every state is testable without a window. The approved visual language (#1989,
/// 2026-10-09): every state is told by its wording and its glyph as well as its colour.
/// </summary>
internal static class EditingStateText
{
    internal static RedactionIndicatorState RedactionState(int marked, int appliedNotSaved, SavedOutputRecord? lastOutput)
    {
        if (marked > 0)
            return RedactionIndicatorState.Marked;
        if (appliedNotSaved > 0)
            return RedactionIndicatorState.AppliedNotSaved;
        if (lastOutput is { IsRedactedCopy: true })
            return RedactionIndicatorState.RedactedCopySaved;
        return RedactionIndicatorState.None;
    }

    internal static string RedactionText(RedactionIndicatorState state, int marked, int appliedNotSaved, SavedOutputRecord? lastOutput) =>
        state switch
        {
            RedactionIndicatorState.Marked =>
                $"{Count(marked, "area", "areas")} marked for redaction, not yet removed",
            RedactionIndicatorState.AppliedNotSaved =>
                $"{Count(appliedNotSaved, "redaction", "redactions")} applied, not yet saved to a file",
            RedactionIndicatorState.RedactedCopySaved when lastOutput is not null =>
                lastOutput.SourcePreserved
                    ? $"Redacted copy: {Path.GetFileName(lastOutput.OutputPath)}; original {Path.GetFileName(lastOutput.SourcePath)} not changed"
                    : $"Redacted copy saved over the original: {Path.GetFileName(lastOutput.OutputPath)}",
            _ => string.Empty,
        };

    internal static ChangesIndicatorState ChangesState(int unsavedEdits, string? saveFailure, SavedOutputRecord? lastOutput)
    {
        if (!string.IsNullOrEmpty(saveFailure))
            return ChangesIndicatorState.SaveFailed;
        if (unsavedEdits > 0)
            return ChangesIndicatorState.Unsaved;
        if (lastOutput is { IsRedactedCopy: false, SourcePreserved: true })
            return ChangesIndicatorState.SavedCopy;
        return ChangesIndicatorState.None;
    }

    internal static string ChangesText(ChangesIndicatorState state, int unsavedEdits, string? saveFailure, SavedOutputRecord? lastOutput) =>
        state switch
        {
            ChangesIndicatorState.SaveFailed => saveFailure ?? string.Empty,
            ChangesIndicatorState.Unsaved => $"{Count(unsavedEdits, "unsaved change", "unsaved changes")}",
            ChangesIndicatorState.SavedCopy when lastOutput is not null =>
                $"Saved copy: {Path.GetFileName(lastOutput.OutputPath)}; original {Path.GetFileName(lastOutput.SourcePath)} not changed",
            _ => string.Empty,
        };

    /// <summary>The words a toolbar button or menu item shows for Undo/Redo: "Undo Add highlight".</summary>
    internal static string HistoryLabel(string verb, bool available, string? description) =>
        available && !string.IsNullOrEmpty(description) ? $"{verb} {description}" : verb;

    internal static bool SamePath(string a, string b)
    {
        if (string.IsNullOrEmpty(a) || string.IsNullOrEmpty(b))
            return false;
        var comparison = OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
        return string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), comparison);
    }

    private static string Count(int n, string singular, string plural) => $"{n} {(n == 1 ? singular : plural)}";
}
