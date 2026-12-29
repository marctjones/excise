using System.Text.Json.Serialization;
using Excise.Core;
using Excise.Core.Document;
using Excise.Core.Redaction.Recovery;

namespace Excise.Cli.Commands;

/// <summary>
/// What <c>excise unredact --compare</c> found: text that one of two releases of a document hides and the other has.
/// What the checked file hides is in the recovery model too, under the channel "other-release".
/// </summary>
/// <param name="HiddenHere">Text the checked file hides.</param>
/// <param name="HiddenInOther">Text the other file hides.</param>
/// <param name="NotCompared">Pages of the checked file that were not compared.</param>
/// <param name="NotComparedInOther">Pages of the other file that were not compared.</param>
internal sealed record UnredactComparison(
    string OtherFile,
    int PagesCompared,
    IReadOnlyList<UnredactComparedText> HiddenHere,
    IReadOnlyList<UnredactComparedText> HiddenInOther,
    IReadOnlyList<UncomparedPage> NotCompared,
    IReadOnlyList<UncomparedPage> NotComparedInOther)
{
    /// <summary>Compares the files in both directions, and adds what the first one hides to the report.</summary>
    public static UnredactComparison Run(
        string file, string otherFile, RecoveryReportBuilder builder, CancellationToken cancellationToken)
    {
        using var document = PdfDocument.Open(file);
        using var other = OpenOther(otherFile);
        var here = ReleaseComparison.Compare(document, other, cancellationToken);
        var there = ReleaseComparison.Compare(other, document, cancellationToken);
        here.AddTo(builder);
        return new UnredactComparison(
            Path.GetFullPath(otherFile), here.PagesCompared,
            here.Findings.Select(UnredactComparedText.From).ToList(),
            there.Findings.Select(UnredactComparedText.From).ToList(),
            here.NotCompared, there.NotCompared);
    }

    private static PdfDocument OpenOther(string path)
    {
        try { return PdfDocument.Open(path); }
        catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex))
        {
            throw new IOException($"{Path.GetFileName(path)}, the file to compare with, could not be opened: {ex.Message}", ex);
        }
    }
}

/// <param name="Page">The page that hides the text.</param>
/// <param name="OtherPage">The page of the other file that has it.</param>
/// <param name="Certainty"><c>read</c>, or <c>guess</c> with its <paramref name="Doubts"/>.</param>
/// <param name="Place">What stands there instead: <c>mark</c>, <c>gap</c> or <c>blank</c>.</param>
internal sealed record UnredactComparedText(
    int Page, int OtherPage, string Text, string Certainty, string Place, IReadOnlyList<double> Rect, IReadOnlyList<string> Doubts)
{
    [JsonIgnore]
    public bool IsRead => Doubts.Count == 0;

    public static UnredactComparedText From(OtherReleaseText finding) => new(
        finding.PageNumber, finding.OtherPageNumber, finding.Text,
        finding.IsRead ? "read" : "guess",
        finding.Place switch { HiddenPlace.Mark => "mark", HiddenPlace.Gap => "gap", _ => "blank" },
        [
            Math.Round(finding.Rect.Left, 2), Math.Round(finding.Rect.Bottom, 2),
            Math.Round(finding.Rect.Right, 2), Math.Round(finding.Rect.Top, 2),
        ],
        finding.Doubts);
}
