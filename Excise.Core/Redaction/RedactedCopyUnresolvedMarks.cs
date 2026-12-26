using Excise.Core.Document;

namespace Excise.Core.Redaction;

/// <summary>
/// Incoming <c>/Redact</c> annotations. Counted before any mutation so a
/// refusal leaves the document unchanged (#1430).
/// </summary>
internal static class RedactedCopyUnresolvedMarks
{
    internal static void RefuseIfPresent(RedactedCopySafetyWork work)
    {
        work.UnresolvedRedactMarks = Count(work);
        if (work.Options.RefuseOnUnresolvedRedactAnnotations && work.UnresolvedRedactMarks > 0)
            throw new UnresolvedRedactAnnotationsException(work.UnresolvedRedactMarks);
    }

    /// <summary>
    /// Count incoming <c>/Redact</c> annotations (§12.5.6.23) — reviewer marks
    /// proposing removal, whose content is still entirely present until
    /// applied (#1430).
    /// </summary>
    /// <remarks>
    /// An inspection failure is REPORTED, not treated as zero and not treated
    /// as a refusal. Returning 0 would silently claim the document is clean on
    /// exactly the malformed files where that is least knowable; refusing on
    /// any unreadable annotation would block ordinary saves of documents that
    /// have no marks at all. Surfacing it is the project's "surface, don't
    /// guess" carrier policy, and it reaches the user because a failed stage
    /// sets <see cref="RedactedCopySafetyReport.HasWarnings"/>.
    /// </remarks>
    private static int Count(RedactedCopySafetyWork work)
    {
        try
        {
            var count = 0;
            var document = work.Document;
            for (var page = 1; page <= document.PageCount; page++)
                foreach (var annotation in document.GetPage(page).GetAnnotations())
                    if (annotation.Subtype == PdfAnnotationSubtype.Redact)
                        count++;
            return count;
        }
        catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex))
        {
            work.AddFailure(
                RedactedCopySafetyFailureStage.UnresolvedRedactAnnotationInspection,
                "Incoming /Redact annotations could not be inspected, so whether this " +
                "document carries unresolved redaction marks is unknown.");
            return 0;
        }
    }
}
