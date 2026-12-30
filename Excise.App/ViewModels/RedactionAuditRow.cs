using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Excise.App.Localization;
using Excise.Core.Document;
using Excise.Objects.Primitives;
using Excise.Unredact;

namespace Excise.App.ViewModels;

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

    /// <summary>The words that could have stood in the box; null when there are none.</summary>
    public RedactionGuessList? Guesses { get; private init; }

    /// <summary>What to show in the box on the page: the text that was read, without where it was found.</summary>
    public string? ReadText { get; private init; }

    /// <summary>The box has the color of the paper, so its edges are shown on the page (#3010).</summary>
    public bool IsWhiteBox { get; private init; }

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
        [.. Group(Strings.RedactionAudit_BoxesTitle, report.Marks.Select(Of)), .. Group(Strings.RedactionAudit_ElsewhereTitle, Elsewhere(report))];

    /// <summary>These rows with the group's heading on the first of them.</summary>
    internal static IEnumerable<RedactionAuditRow> Group(string? title, IEnumerable<RedactionAuditRow> rows) =>
        rows.Select((row, i) => i == 0 ? row.Under(title) : row);

    /// <summary>This row under another heading.</summary>
    internal RedactionAuditRow Under(string? title) => new()
    {
        GroupTitle = title, Title = Title, PageNumber = PageNumber, Area = Area, Outcome = Outcome,
        Text = Text, Guess = Guess, Source = Source, Guesses = Guesses, ReadText = ReadText, IsWhiteBox = IsWhiteBox,
    };

    private static RedactionAuditRow Of(MarkSummary summary)
    {
        var lines = summary.Findings
            .Select(f => f.Confidence switch
            {
                RecoveryConfidence.Certain when Clean(f.TextUnder(summary.Mark.Id)) is { } text => RedactionAuditWords.Found(text, RedactionAuditWords.Where(f)),
                RecoveryConfidence.PresentOnly => RedactionAuditWords.NotText(RedactionAuditWords.Where(f)),
                _ => null,
            })
            .OfType<string>().Distinct().ToList();
        var guesses = GuessesFor(summary);
        var kind = summary.Mark.IsWhite ? Strings.RedactionAudit_WhiteBox : RedactionAuditWords.Kind(summary.Mark.Kind);
        return new RedactionAuditRow
        {
            Title = summary.Label is { } label ? $"{kind} {Clean(label)}" : kind,
            IsWhiteBox = summary.Mark.IsWhite,
            PageNumber = summary.Mark.PageNumber,
            Area = PdfPageRect.FromContentPoints(summary.Mark.PageNumber, summary.Mark.Rect),
            Outcome = summary.Outcome,
            Text = lines.Count == 0 ? null : string.Join(Environment.NewLine, lines),
            ReadText = ReadUnder(summary),
            Guesses = guesses,
            Guess = guesses != null ? guesses.Preview
                : summary.Fit is { MaxCharacters: > 0 } fit ? RedactionAuditWords.GuessedLength(fit.MinCharacters, fit.MaxCharacters)
                : null,
            Source = SourceOf(summary.Findings),
        };
    }

    private static RedactionGuessList? GuessesFor(MarkSummary summary)
    {
        var found = MarkGuesses.For(summary);
        var guesses = found.Guesses.Where(g => Clean(g.Word) != null).Select(g => new RedactionGuess
        {
            Word = Clean(g.Word)!,
            Reasons = RedactionAuditWords.Reasons(g.Clues),
        }).ToList();
        return guesses.Count == 0 ? null : new RedactionGuessList(guesses, found.Fitting, found.Tested);
    }

    /// <summary>The text of one check only: a second one that reads the same place would say it twice.</summary>
    private static string? ReadUnder(MarkSummary summary)
    {
        var read = summary.Findings.Where(f => f.Confidence == RecoveryConfidence.Certain && Clean(f.Text) != null).ToList();
        return read.Count == 0
            ? null
            : string.Join(' ', read.Where(f => f.Channel == read[0].Channel).Select(f => Clean(f.TextUnder(summary.Mark.Id))).Distinct());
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
                    Text = same.Key.Text ?? Strings.RedactionAudit_NotAsText,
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
            yield return new RedactionAuditRow { Title = Strings.RedactionAudit_ScanText, Text = RedactionAuditWords.ScanTextOn(pages) };
        if (classes[RecoveryFindingClass.DocumentFurniture].Any())
            yield return new RedactionAuditRow { Title = Strings.RedactionAudit_Details, Text = Strings.RedactionAudit_DetailsNote };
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
/// The texts of the Redactions pane that depend on what was found. In English the results have the names that the
/// <c>unredact</c> command gives them.
/// </summary>
internal static class RedactionAuditWords
{
    public static string Page(int page) => UiText.Format(Strings.RedactionAudit_Page, page);

    public static string Position(int index, int count) => UiText.Format(Strings.RedactionAudit_Position, index, count);

    public static string Found(string text, string where) => UiText.Format(Strings.RedactionAudit_Found, text, where);

    public static string NotText(string where) => UiText.Format(Strings.RedactionAudit_NotText, Sentence(where));

    public static string More(int count) => UiText.Plural(nameof(Strings.RedactionAudit_More_Other), count);

    public static string ScanTextOn(int pages) => UiText.Plural(nameof(Strings.RedactionAudit_ScanTextOn_Other), pages);

    public static string GuessedLength(int fewest, int most) => fewest == most
        ? UiText.Plural(nameof(Strings.RedactionAudit_GuessedLength_Other), most)
        : UiText.Format(Strings.RedactionAudit_GuessedRange, fewest, most);

    public static string GuessedWords(IEnumerable<string> words) =>
        UiText.Format(Strings.RedactionAudit_GuessedWords, string.Join(Strings.List_Separator, words));

    public static string Guess(string word) => UiText.Format(Strings.RedactionAudit_Guess, word);

    public static string WordsFit(int count) => UiText.Plural(nameof(Strings.RedactionAudit_WordsFit_Other), count);

    public static string WordsFitOf(int count, int tested) =>
        UiText.Plural(nameof(Strings.RedactionAudit_WordsFitOf_Other), count, tested);

    /// <summary>What speaks for a guess. That its word is in this file is left out: the summary says so for all of them.</summary>
    public static string Reasons(IEnumerable<GuessClue> clues) => Sentence(string.Join(Strings.List_Separator, clues
        .Where(clue => clue is not { Kind: GuessClueKind.FoundIn, Detail: CandidateWords.ThisFile }).Select(clue => clue switch
    {
        { Kind: GuessClueKind.Width } => Strings.RedactionAudit_ClueWidth,
        { Kind: GuessClueKind.Finding, Finding: { } finding } => Where(finding),
        _ => UiText.Format(Strings.RedactionAudit_ClueFoundIn, clue.Detail),
    }).Distinct()));

    public static string Result(MarkRecoveryOutcome outcome) => outcome switch
    {
        MarkRecoveryOutcome.Recovered => Strings.RedactionAudit_Recovered,
        MarkRecoveryOutcome.PartiallyRecovered => Strings.RedactionAudit_PartiallyRecovered,
        MarkRecoveryOutcome.CandidatesOnly => Strings.RedactionAudit_CandidatesOnly,
        MarkRecoveryOutcome.ContentSurvives => Strings.RedactionAudit_ContentSurvivesUndecoded,
        _ => Strings.RedactionAudit_NothingRecovered,
    };

    public static string Kind(RedactionMarkKind kind) => kind switch
    {
        RedactionMarkKind.RedactAnnotation => Strings.RedactionAudit_RedactionMarkNotApplied,
        RedactionMarkKind.ShapeAnnotation => Strings.RedactionAudit_DarkShapeAddedAsAComment,
        RedactionMarkKind.PictureBox => Strings.RedactionAudit_DarkBoxInAScan,
        RedactionMarkKind.EmptiedRegion => Strings.RedactionAudit_GapInTheText,
        _ => Strings.RedactionAudit_DarkBox,
    };

    /// <summary>Where the file holds what was found, in the middle of a sentence.</summary>
    public static string Where(RecoveredFinding finding)
    {
        var carrier = finding.Carrier;
        return finding.Channel switch
        {
            RecoveryScanner.Channels.HiddenText when finding.MarkId != null => Strings.RedactionAudit_CoveredText,
            RecoveryScanner.Channels.HiddenText when Has("invisible") => Strings.RedactionAudit_InvisibleText,
            RecoveryScanner.Channels.HiddenText when Has("low-contrast") => Strings.RedactionAudit_TextInNearlyTheColorBehind,
            RecoveryScanner.Channels.HiddenText when Has("symbol cmap") => Strings.RedactionAudit_VisibleTextThatASearchCannot,
            RecoveryScanner.Channels.HiddenText => Strings.RedactionAudit_CoveredText,
            RecoveryScanner.Channels.MarkRegion => Strings.RedactionAudit_TextInTheMarkedArea,
            RecoveryScanner.Channels.CoveredVector => Strings.RedactionAudit_LinesOrShapes,
            RecoveryScanner.Channels.PriorRevision => Strings.RedactionAudit_EarlierVersionOfTheFile,
            RecoveryScanner.Channels.Thumbnail => Strings.RedactionAudit_SmallPictureOfThePage,
            RecoveryScanner.Channels.Attachment => Strings.RedactionAudit_Attachment,
            RecoveryScanner.Channels.FormField => Strings.RedactionAudit_FormField,
            RecoveryScanner.Channels.ScanBox => Strings.RedactionAudit_TextOfAScan,
            RecoveryScanner.Channels.BrokenText => Strings.RedactionAudit_BrokenText,
            RecoveryScanner.Channels.Bookmark when Starts("document title") => Strings.RedactionAudit_DocumentTitle,
            RecoveryScanner.Channels.Bookmark => Strings.RedactionAudit_Bookmark,
            RecoveryScanner.Channels.Xfa => Strings.RedactionAudit_FormData,
            RecoveryScanner.Channels.Spacing when finding.Location != null => Strings.RedactionAudit_WidthsOfTheRemovedPieces,
            RecoveryScanner.Channels.Spacing => Strings.RedactionAudit_SmallShiftsBetweenLetters,
            _ when Has("/ActualText") => Strings.RedactionAudit_TextForCopyingAndScreenReaders,
            _ when Has("/Alt") => Strings.RedactionAudit_DescriptionForScreenReaders,
            _ when Starts("annotation") => Strings.RedactionAudit_Comment,
            _ when Starts("action /URI") => Strings.RedactionAudit_Link,
            _ when Starts("attachment") => Strings.RedactionAudit_Attachment,
            _ when Starts("prior revision") => Strings.RedactionAudit_EarlierVersionOfTheFile,
            _ when Starts("XFA") => Strings.RedactionAudit_FormData,
            _ when Starts("acroform") || Starts("widget") || Starts("form field") => Strings.RedactionAudit_FormField,
            _ when Has("JavaScript") => Strings.RedactionAudit_Script,
            _ when Starts("orphan") || Starts("content-stream string") => Strings.RedactionAudit_LeftoverData,
            _ => Strings.RedactionAudit_ElsewhereInTheFile,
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
                RecoveryScanner.Channels.PriorRevision => Strings.RedactionAudit_EarlierVersionsOfTheFile,
                RecoveryScanner.Channels.FormField => Strings.RedactionAudit_FormFields,
                RecoveryScanner.Channels.Xfa => Strings.RedactionAudit_FormData,
                RecoveryScanner.Channels.Thumbnail => Strings.RedactionAudit_AttachmentsAndSmallPicturesOfPages,
                _ => Strings.RedactionAudit_TheContentOfSomePages,
            })
            .Distinct().ToList();
        return parts.Count == 0 ? null : UiText.Format(Strings.RedactionAudit_Incomplete, string.Join(Strings.List_Separator, parts));
    }
}
