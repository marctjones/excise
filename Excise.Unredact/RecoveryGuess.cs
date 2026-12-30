using System;
using System.Collections.Generic;
using System.Linq;

namespace Excise.Core.Redaction.Recovery;

/// <summary>What speaks for a guess.</summary>
internal enum GuessClueKind
{
    /// <summary>It is as wide as the gap.</summary>
    Width,

    /// <summary>A finding of another kind names it, such as a link that was cut in the middle.</summary>
    Finding,

    /// <summary>The file or list its word was taken from. That is why it was tested, and no evidence for it.</summary>
    FoundIn,
}

/// <param name="Detail">The finding's carrier, or the name of the file or list. Empty for the width.</param>
/// <param name="Finding">For <see cref="GuessClueKind.Finding"/>, the finding.</param>
/// <param name="Files">For <see cref="GuessClueKind.FoundIn"/>, how many files have the word.</param>
internal sealed record GuessClue(GuessClueKind Kind, string Detail = "", int Files = 0, RecoveredFinding? Finding = null);

/// <summary>A word that could have stood under a mark. It was not read from the file, however much speaks for it.</summary>
internal sealed record RecoveryGuess(string Word, IReadOnlyList<GuessClue> Clues)
{
    /// <summary>Of a finding with more words than this, some fit any gap by chance.</summary>
    private const int MostWordsOfAClue = 5;

    /// <summary>How sure the guess is: the number of clues that say something and don't depend on each other.</summary>
    public int Strength => Clues.Count(c =>
        c.Kind == GuessClueKind.Width || c is { Kind: GuessClueKind.Finding, Finding.Candidates.Count: <= MostWordsOfAClue });
}

/// <summary>The guesses for one mark.</summary>
/// <param name="Guesses">Those with the most clues first. The list can be shorter than <paramref name="Fitting"/>.</param>
/// <param name="Fitting">How many words fit.</param>
/// <param name="Tested">How many were tested against the gap; 0 when that isn't known.</param>
internal sealed record MarkGuesses(IReadOnlyList<RecoveryGuess> Guesses, int Fitting, int Tested)
{
    public static readonly MarkGuesses None = new([], 0, 0);

    /// <summary>The guesses for <paramref name="summary"/>; none where all of its text was read.</summary>
    public static MarkGuesses For(MarkSummary summary)
    {
        if (summary.Outcome == MarkRecoveryOutcome.Recovered)
            return None;

        var words = new Dictionary<string, List<GuessClue>>(StringComparer.Ordinal);
        var order = new List<string>();
        var fitting = 0;
        foreach (var finding in summary.Findings.Where(f => f.Confidence == RecoveryConfidence.Candidate))
        {
            var isWidth = finding.Channel == RecoveryScanner.Channels.Residue;
            // Such a finding carries only the first of its candidates; the bits say how many there were.
            if (isWidth && finding.Candidates.Count > 0)
                fitting = Math.Max(fitting, (int)Math.Round(Math.Pow(2, finding.ResidualBits)));
            foreach (var word in finding.Candidates)
            {
                // Such a finding is linked to a mark only by the words that are as wide as it.
                if (finding.Channel == RecoveryScanner.Channels.BrokenText)
                    Add(word, new GuessClue(GuessClueKind.Width));
                Add(word, isWidth ? new GuessClue(GuessClueKind.Width) : new GuessClue(GuessClueKind.Finding, finding.Carrier, Finding: finding));
            }
        }
        foreach (var candidate in summary.Fit?.Candidates ?? [])
        {
            Add(candidate.Text, new GuessClue(GuessClueKind.Width));
            if (candidate.Word is { Sources: [var source, ..] } word)
                Add(candidate.Text, new GuessClue(GuessClueKind.FoundIn, source, word.SourceCount));
        }

        var guesses = order.Select(word => new RecoveryGuess(word, words[word]))
            .OrderByDescending(guess => guess.Strength).ToList();
        return guesses.Count == 0
            ? None
            : new MarkGuesses(guesses, Math.Max(guesses.Count, Math.Max(fitting, summary.Fit?.CandidatesFit ?? 0)),
                summary.Fit?.CandidatesConsidered ?? 0);

        void Add(string word, GuessClue clue)
        {
            if (string.IsNullOrWhiteSpace(word))
                return;
            if (!words.TryGetValue(word, out var clues))
            {
                words[word] = clues = [];
                order.Add(word);
            }
            if (!clues.Contains(clue))
                clues.Add(clue);
        }
    }
}
