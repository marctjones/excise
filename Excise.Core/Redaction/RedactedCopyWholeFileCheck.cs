using System.Linq;
using Excise.Core.Document;

namespace Excise.Core.Redaction;

/// <summary>
/// Runs <see cref="WholeFileCheck"/> for a redacted copy and words what it finds. It only reports, and never repeats
/// the redacted text.
/// </summary>
internal static class RedactedCopyWholeFileCheck
{
    /// <summary>More places than this are counted, not named.</summary>
    private const int MostNamed = 8;

    /// <summary>
    /// The check of the document in memory, for a copy that is printed or that other files are made from. A caller
    /// that writes the file itself asks for <see cref="OfSavedFile"/> instead.
    /// </summary>
    internal static void Run(RedactedCopySafetyWork work)
    {
        if (!work.Options.RunCarrierAudit || work.Request.SavedFileIsChecked) return;
        try
        {
            work.Warnings.AddRange(Describe(WholeFileCheck.Find(
                work.Document, Queries(work.Request), work.Request.Reviewed?.AllKept(), isSavedFile: false)));
        }
        catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex))
        {
            work.AddFailure(RedactedCopySafetyFailureStage.ContentVerification, Messages.WholeFileCheckFailed);
        }
    }

    /// <summary>
    /// The warnings about the file at <paramref name="path"/>, read again from the disk, so that what the save wrote
    /// is checked and not what the program holds in memory.
    /// </summary>
    internal static IReadOnlyList<string> OfSavedFile(string path, string? password, RedactedCopySafetyRequest request)
    {
        var queries = Queries(request);
        try
        {
            using var saved = PdfDocument.Open(path, new PdfOpenOptions { UserPassword = password });
            return Describe(WholeFileCheck.Find(saved, queries, request.Reviewed?.AllKept(), isSavedFile: true));
        }
        catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex))
        {
            return [Messages.WholeFileCheckFailed];
        }
    }

    /// <summary>What was redacted, each under the rules every scrub and check of the copy uses for it.</summary>
    private static List<TermQuery> Queries(RedactedCopySafetyRequest request)
    {
        var rules = request.Redaction.Rules.InAnyCase();
        // The text an area captured has the spaces of the selection, so a spaced word is looked for without them.
        return RedactedCopyTermSetup.CleanTerms(request.RedactionAreas.Select(area => area.CapturedText))
                .Select(term => new TermQuery(term, rules.IgnoringSeparators()))
            .Concat(RedactedCopyTermSetup.CleanTerms(request.RequestedTerms).Select(term => new TermQuery(term, rules)))
            .Concat((request.Reviewed?.Terms ?? []).Select(t => new TermQuery(t.Term.Trim(), t.Options.Rules.InAnyCase())))
            .Where(query => query.Text.Length >= RedactionCarrierAudit.ScrubFloor)
            .Distinct().ToList();
    }

    internal static IReadOnlyList<string> Describe(WholeFileResult result) =>
        [.. Describe(nameof(Messages.WholeFileStillHolds_Other), result.Found),
            .. Describe(nameof(Messages.WholeFileCouldNotCheck_Other), result.Unread)];

    private static IReadOnlyList<string> Describe(string message, IReadOnlyList<WholeFileFinding> findings)
    {
        if (findings.Count == 0) return [];
        var named = findings.Take(MostNamed).Select(Describe).ToList();
        if (findings.Count > MostNamed) named.Add(MessageText.Format(Messages.WholeFileMore, findings.Count - MostNamed));
        return [MessageText.Plural(message, findings.Count, string.Join("; ", named))];
    }

    /// <summary>One row for each place of <paramref name="document"/> that may hold text and can't be read.</summary>
    internal static IEnumerable<CarrierResult> UnreadRows(PdfDocument document) =>
        WholeFileCheck.Find(document, [], document.RedactionLedger.Kept, isSavedFile: false).Unread
            .Select(place => new CarrierResult(Describe(place), false, Messages.WholeFilePlaceUnread));

    private static string Describe(WholeFileFinding finding)
    {
        var place = finding.Place switch
        {
            WholeFilePlace.Comment => Messages.WholeFilePlaceComment,
            WholeFilePlace.FormField => Messages.WholeFilePlaceFormField,
            WholeFilePlace.Bookmark => Messages.WholeFilePlaceBookmark,
            WholeFilePlace.DocumentProperties => Messages.WholeFilePlaceDocumentProperties,
            WholeFilePlace.Metadata => Messages.WholeFilePlaceMetadata,
            WholeFilePlace.Tag => Messages.WholeFilePlaceTag,
            WholeFilePlace.Layer => Messages.WholeFilePlaceLayer,
            WholeFilePlace.Destination => Messages.WholeFilePlaceDestination,
            WholeFilePlace.PageLabel => Messages.WholeFilePlacePageLabel,
            WholeFilePlace.Attachment => Messages.WholeFilePlaceAttachment,
            WholeFilePlace.XfaForm => Messages.WholeFilePlaceXfaForm,
            WholeFilePlace.Signature => Messages.WholeFilePlaceSignature,
            WholeFilePlace.ProgramData => Messages.WholeFilePlaceProgramData,
            WholeFilePlace.Font => Messages.WholeFilePlaceFont,
            WholeFilePlace.Color => Messages.WholeFilePlaceColor,
            WholeFilePlace.Picture => Messages.WholeFilePlacePicture,
            WholeFilePlace.PageContent => Messages.WholeFilePlacePageContent,
            WholeFilePlace.Script => Messages.WholeFilePlaceScript,
            _ => Messages.WholeFilePlaceOther,
        };
        if (finding.Page is { } page) place = MessageText.Format(Messages.WholeFileOnPage, place, page);
        if (finding.ObjectNumber == 0) return place;
        // A key can itself hold the redacted text, so only PDF's own are named.
        return finding.Entry is { } entry && PdfKeywords.Contains(entry)
            ? MessageText.Format(Messages.WholeFileObjectEntry, place, finding.ObjectNumber, entry)
            : MessageText.Format(Messages.WholeFileObject, place, finding.ObjectNumber);
    }
}
