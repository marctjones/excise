using System.Linq;
using AwesomeAssertions;
using Excise.Core.Primitives;
using Excise.Core.Redaction.Recovery;
using Xunit;

namespace Excise.Core.Tests.Redaction.Recovery;

/// <summary>The guesses for one mark: which words, in which order, and what speaks for each.</summary>
public sealed class MarkGuessesTests
{
    private static MarkSummary Mark(MarkRecoveryOutcome outcome, params RecoveredFinding[] findings) => new(
        new RedactionMark("p1m1", 1, new PdfRectangle(0, 0, 50, 12), RedactionMarkKind.FilledBox, "box"), outcome, findings);

    private static RecoveredFinding Width(double bits, params string[] words) =>
        RecoveredFinding.Candidate(RecoveryScanner.Channels.Residue, "width residue", words, bits, null);

    private static RecoveredFinding Broken(params string[] words) =>
        RecoveredFinding.Candidate(RecoveryScanner.Channels.BrokenText, "link on page 1", words, 0, null);

    [Fact]
    public void AWordThatTwoCluesName_ComesFirst()
    {
        var guesses = MarkGuesses.For(Mark(MarkRecoveryOutcome.CandidatesOnly, Width(1, "Walker", "Miller"), Broken("Miller")));

        guesses.Guesses.Select(g => (g.Word, g.Strength)).Should().Equal(("Miller", 2), ("Walker", 1));
        guesses.Fitting.Should().Be(2);
    }

    [Fact]
    public void AClueWithManyWords_AddsNothing()
    {
        // Every name of a program library: some of them fit any gap.
        var many = Enumerable.Range(0, 40).Select(i => $"name{i}").Append("Miller").ToArray();

        MarkGuesses.For(Mark(MarkRecoveryOutcome.CandidatesOnly, Width(1, "Walker", "Miller"), Broken(many)))
            .Guesses.Should().OnlyContain(g => g.Strength == 1);
    }

    [Fact]
    public void TheCount_IsOfAllThatFit_NotOfThoseListed() =>
        MarkGuesses.For(Mark(MarkRecoveryOutcome.CandidatesOnly, Width(5, "Walker", "Miller"))).Fitting.Should().Be(32);

    [Fact]
    public void AMarkWhoseTextWasRead_HasNoGuesses() =>
        MarkGuesses.For(Mark(MarkRecoveryOutcome.Recovered,
            RecoveredFinding.Certain(RecoveryScanner.Channels.HiddenText, "box", "Jane Doe", null), Width(1, "Walker")))
            .Guesses.Should().BeEmpty();
}
