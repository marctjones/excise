using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Excise.Core.Document;
using Excise.Core.Primitives;
using Excise.Core.Redaction.Recovery;

namespace Excise.App.Models;

/// <summary>
/// A row of the Redactions pane (#2962): a box or mark with what can still be read under it, or something found
/// under none. It copies what it shows, so the list does not hold the document that was checked in memory.
/// </summary>
internal sealed class RedactionAuditRow
{
    /// <summary>The heading above this row; null when the row above belongs to the same group.</summary>
    public string? GroupTitle { get; private init; }

    public bool HasGroupTitle => GroupTitle != null;

    /// <summary>What it is.</summary>
    public required string Title { get; init; }

    /// <summary>1-based; null when it has no place on a page.</summary>
    public int? PageNumber { get; init; }

    public string PageText => PageNumber is { } page ? RedactionAuditWords.Page(page) : string.Empty;

    /// <summary>The place to mark on the page.</summary>
    public PdfPageRect? Area { get; init; }

    /// <summary>The result for a box; null for a finding under none.</summary>
    public MarkRecoveryOutcome? Outcome { get; init; }

    public string? ResultText => Outcome is { } outcome ? RedactionAuditWords.Result(outcome) : null;

    public bool HasResult => Outcome != null;

    /// <summary>Text came back.</summary>
    public bool IsRecovered => Outcome is MarkRecoveryOutcome.Recovered or MarkRecoveryOutcome.PartiallyRecovered;

    /// <summary>Something is there that was not turned into text.</summary>
    public bool IsUnclear => Outcome is MarkRecoveryOutcome.CandidatesOnly or MarkRecoveryOutcome.ContentSurvives;

    public bool IsNothing => Outcome == MarkRecoveryOutcome.NotRecovered;

    /// <summary>What the file says, read and not guessed.</summary>
    public string? Text { get; init; }

    public bool HasText => Text != null;

    /// <summary>What is only a guess.</summary>
    public string? Guess { get; init; }

    public bool HasGuess => Guess != null;

    /// <summary>Where the file holds it, in the words of the <c>unredact</c> command.</summary>
    public string? Source { get; init; }

    public string ToolTipText => Join(Environment.NewLine, Title, ResultText, Text, Guess, Source);

    /// <summary>What a screen reader says for the row.</summary>
    public string AutomationName => Join(", ", GroupTitle, Title, PageText, ResultText, Text, Guess);

    private static string Join(string separator, params string?[] parts) =>
        string.Join(separator, parts.Where(p => !string.IsNullOrEmpty(p)));

    // ── From a report ─────────────────────────────────────────────────

    /// <summary>Findings of one kind that are listed one by one; the rest are counted. A form can hold hundreds.</summary>
    internal const int MostOfAKind = 20;

    /// <summary>The boxes in page order, then what lies under none of them.</summary>
    public static IReadOnlyList<RedactionAuditRow> From(RecoveryReport report) =>
        [.. Group(RedactionAuditWords.BoxesTitle, report.Marks.Select(Of)), .. Group(RedactionAuditWords.ElsewhereTitle, Elsewhere(report))];

    /// <summary>These rows with the group's heading on the first of them.</summary>
    internal static IEnumerable<RedactionAuditRow> Group(string? title, IEnumerable<RedactionAuditRow> rows) =>
        rows.Select((row, i) => i == 0 ? row.Under(title) : row);

    /// <summary>This row under another heading.</summary>
    internal RedactionAuditRow Under(string? title) => new()
    {
        GroupTitle = title, Title = Title, PageNumber = PageNumber, Area = Area, Outcome = Outcome,
        Text = Text, Guess = Guess, Source = Source,
    };

    private static RedactionAuditRow Of(MarkSummary summary)
    {
        var lines = summary.Findings
            .Select(f => f.Confidence switch
            {
                RecoveryConfidence.Certain when Clean(f.Text) is { } text => RedactionAuditWords.Found(text, RedactionAuditWords.Where(f)),
                RecoveryConfidence.PresentOnly => RedactionAuditWords.NotText(RedactionAuditWords.Where(f)),
                _ => null,
            })
            .OfType<string>().Distinct().ToList();
        var candidates = summary.Findings.SelectMany(f => f.Candidates)
            .Concat(summary.Fit?.Candidates.Select(c => c.Text) ?? []).Distinct().Take(5).ToList();
        return new RedactionAuditRow
        {
            Title = RedactionAuditWords.Kind(summary.Mark.Kind),
            PageNumber = summary.Mark.PageNumber,
            Area = PdfPageRect.FromContentPoints(summary.Mark.PageNumber, summary.Mark.Rect),
            Outcome = summary.Outcome,
            Text = lines.Count == 0 ? null : string.Join(Environment.NewLine, lines),
            Guess = candidates.Count > 0 ? RedactionAuditWords.GuessedWords(candidates.Select(c => Clean(c) ?? string.Empty))
                : summary.Fit is { MaxCharacters: > 0 } fit ? RedactionAuditWords.GuessedLength(fit.MinCharacters, fit.MaxCharacters)
                : null,
            Source = SourceOf(summary.Findings),
        };
    }

    private static IEnumerable<RedactionAuditRow> Elsewhere(RecoveryReport report)
    {
        var classes = report.Unlinked.Concat(report.DocumentLevel)
            .ToLookup(RecoveryFindingClassifier.Classify);

        var listed = classes[RecoveryFindingClass.RedactionResidue].Concat(classes[RecoveryFindingClass.ContentCarrier]);
        foreach (var kind in listed.GroupBy(RedactionAuditWords.Where))
        {
            // Two checks can find the same text in the same place.
            var found = kind.GroupBy(f => (f.Location?.PageNumber, Text: Clean(f.Text)))
                .OrderBy(f => f.Key.PageNumber ?? int.MaxValue).ToList();
            foreach (var same in found.Take(MostOfAKind))
            {
                var first = same.First();
                yield return new RedactionAuditRow
                {
                    Title = RedactionAuditWords.Sentence(kind.Key),
                    PageNumber = same.Key.PageNumber,
                    // What covers a whole page, such as its thumbnail, has no place on it.
                    Area = first.Location is { Provenance: not "whole page" } at
                        ? PdfPageRect.FromContentPoints(at.PageNumber, at.Rect) : null,
                    Text = same.Key.Text ?? RedactionAuditWords.NotAsText,
                    Source = SourceOf(same),
                };
            }
            if (found.Count > MostOfAKind)
                yield return new RedactionAuditRow
                {
                    Title = RedactionAuditWords.Sentence(kind.Key),
                    Text = RedactionAuditWords.More(found.Count - MostOfAKind),
                };
        }

        // Almost every scan and every file has these, so they are named and not listed.
        if (classes[RecoveryFindingClass.ScanText].Select(f => f.Location?.PageNumber).Distinct().Count() is > 0 and var pages)
            yield return new RedactionAuditRow { Title = RedactionAuditWords.ScanText, Text = RedactionAuditWords.ScanTextOn(pages) };
        if (classes[RecoveryFindingClass.DocumentFurniture].Any())
            yield return new RedactionAuditRow { Title = RedactionAuditWords.Details, Text = RedactionAuditWords.DetailsNote };
    }

    private static string? SourceOf(IEnumerable<RecoveredFinding> findings)
    {
        var carriers = findings.Select(f => Clean(f.Carrier)).OfType<string>().Distinct().Take(3).ToList();
        return carriers.Count == 0 ? null : string.Join(Environment.NewLine, carriers);
    }

    // The file chose these words, and this list is where someone looks for what it hides (#1205). Text set letter
    // below letter has a line break after each of them.
    private static string? Clean(string? text) => string.IsNullOrWhiteSpace(text)
        ? null
        : UnicodeTextSafety.EscapeForDisplay(string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)));
}

/// <summary>
/// Every text of the Redactions pane and its menu item, in one place for translation (#2946). The results have the
/// names that the <c>unredact</c> command gives them.
/// </summary>
internal static class RedactionAuditWords
{
    public const string MenuItem = "Review _Redactions";
    public const string MenuToolTip = "Go from box to box and see what can still be read.";
    public const string Title = "Redactions";

    public const string Checking = "Checking the redactions…";
    public const string Stop = "Stop";
    public const string Check = "Check";
    public const string CheckAgain = "Check Again";
    public const string OutOfDate = "Changed or saved since this check.";
    public const string NotChecked = "The document has not been checked.";
    public const string CheckFailed = "Could not check the redactions";
    public const string NoBoxes = "No dark box or redaction mark was found.";
    public const string Limit =
        "“Nothing recovered” does not prove that a redaction is safe. Pictures under a box, and text inside pictures, "
        + "are not checked. Dark boxes that only belong to the design are listed too.";
    public const string OnlyWithFindings = "Hide boxes with nothing recovered";
    public const string Previous = "Previous";
    public const string Next = "Next";
    public const string PreviousName = "Go to the previous one";
    public const string NextName = "Go to the next one";
    public const string HiddenContent = "Review Hidden Content";
    public const string HiddenContentToolTip = "List everything else that this document holds and does not show.";

    public const string BoxesTitle = "Boxes and marks";
    public const string ElsewhereTitle = "Not under a box";
    public const string NotAsText = "It could not be read as text.";
    public const string ScanText = "Searchable text of scans";
    public const string Details = "Document details and links";
    public const string DetailsNote = "Such as the title, the author and web addresses. Most files have some.";

    public static string Page(int page) => string.Create(CultureInfo.CurrentCulture, $"Page {page}");

    public static string Position(int index, int count) => string.Create(CultureInfo.CurrentCulture, $"{index} of {count}");

    public static string Found(string text, string where) => $"“{text}” ({where})";

    public static string NotText(string where) => $"{Sentence(where)}, not read as text";

    public static string More(int count) => count == 1 ? "1 more" : string.Create(CultureInfo.CurrentCulture, $"{count} more");

    public static string ScanTextOn(int pages) => (pages == 1 ? "On 1 page." : string.Create(CultureInfo.CurrentCulture, $"On {pages} pages."))
        + " Check that it does not hold words that are blacked out in the picture.";

    public static string GuessedLength(int fewest, int most) => fewest == most
        ? string.Create(CultureInfo.CurrentCulture, $"Guess from the width: {most} characters")
        : string.Create(CultureInfo.CurrentCulture, $"Guess from the width: {fewest} to {most} characters");

    public static string GuessedWords(IEnumerable<string> words) => $"Guess, these fit: {string.Join(", ", words)}";

    public static string Result(MarkRecoveryOutcome outcome) => outcome switch
    {
        MarkRecoveryOutcome.Recovered => "Recovered",
        MarkRecoveryOutcome.PartiallyRecovered => "Partially recovered",
        MarkRecoveryOutcome.CandidatesOnly => "Candidates only",
        MarkRecoveryOutcome.ContentSurvives => "Content survives undecoded",
        _ => "Nothing recovered",
    };

    public static string Kind(RedactionMarkKind kind) => kind switch
    {
        RedactionMarkKind.RedactAnnotation => "Redaction mark, not applied",
        RedactionMarkKind.ShapeAnnotation => "Dark shape added as a comment",
        RedactionMarkKind.EmptiedRegion => "Gap in the text",
        _ => "Dark box",
    };

    /// <summary>Where the file holds what was found, in the middle of a sentence.</summary>
    public static string Where(RecoveredFinding finding)
    {
        var carrier = finding.Carrier;
        return finding.Channel switch
        {
            RecoveryScanner.Channels.HiddenText when finding.MarkId != null => "covered text",
            RecoveryScanner.Channels.HiddenText when Has("invisible") => "invisible text",
            RecoveryScanner.Channels.HiddenText when Has("low-contrast") => "text in nearly the color behind it",
            RecoveryScanner.Channels.HiddenText when Has("symbol cmap") => "visible text that a search cannot find",
            RecoveryScanner.Channels.HiddenText => "covered text",
            RecoveryScanner.Channels.MarkRegion => "text in the marked area",
            RecoveryScanner.Channels.CoveredVector => "lines or shapes",
            RecoveryScanner.Channels.PriorRevision => "earlier version of the file",
            RecoveryScanner.Channels.Thumbnail => "small picture of the page",
            RecoveryScanner.Channels.Attachment => "attachment",
            RecoveryScanner.Channels.FormField => "form field",
            RecoveryScanner.Channels.Xfa => "form data",
            RecoveryScanner.Channels.Spacing when finding.Location != null => "widths of the removed pieces",
            RecoveryScanner.Channels.Spacing => "small shifts between letters",
            _ when Has("/ActualText") => "text for copying and screen readers",
            _ when Has("/Alt") => "description for screen readers",
            _ when Starts("annotation") => "comment",
            _ when Starts("action /URI") => "link",
            _ when Starts("attachment") => "attachment",
            _ when Starts("prior revision") => "earlier version of the file",
            _ when Starts("XFA") => "form data",
            _ when Starts("acroform") || Starts("widget") || Starts("form field") => "form field",
            _ when Has("JavaScript") => "script",
            _ when Starts("orphan") || Starts("content-stream string") => "leftover data",
            _ => "elsewhere in the file",
        };

        bool Has(string part) => carrier.Contains(part, StringComparison.Ordinal);
        bool Starts(string part) => carrier.StartsWith(part, StringComparison.Ordinal);
    }

    public static string Sentence(string words) =>
        words.Length == 0 ? words : char.ToUpper(words[0], CultureInfo.CurrentCulture) + words[1..];

    /// <summary>What the check could not read in full; null when it read all it looks at.</summary>
    public static string? Incomplete(IEnumerable<string> skippedChannels)
    {
        const string partial = " (partial)";
        var parts = skippedChannels
            .Where(c => c.EndsWith(partial, StringComparison.Ordinal) || c == RecoveryScanner.Channels.PriorRevision)
            .Select(c => c.Replace(partial, string.Empty, StringComparison.Ordinal) switch
            {
                RecoveryScanner.Channels.PriorRevision => "earlier versions of the file",
                RecoveryScanner.Channels.FormField => "form fields",
                RecoveryScanner.Channels.Xfa => "form data",
                RecoveryScanner.Channels.Thumbnail => "attachments and small pictures of pages",
                _ => "the content of some pages",
            })
            .Distinct().ToList();
        return parts.Count == 0 ? null : $"Not read in full: {string.Join(", ", parts)}. They may hold more.";
    }
}
