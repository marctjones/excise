using System;
using System.IO;
using AwesomeAssertions;
using Excise.App.Services;
using Excise.App.ViewModels;
using Xunit;

namespace Excise.App.Tests.Unit;

/// <summary>#1989: the indicator wording, state by state, as approved on the issue.</summary>
public class EditingStateTextTests
{
    private static readonly string Dir = Path.GetTempPath();
    private static readonly SavedOutputRecord RedactedCopy =
        new(Path.Combine(Dir, "a_REDACTED.pdf"), Path.Combine(Dir, "a.pdf"), IsRedactedCopy: true);

    [Theory]
    [InlineData(1, 0, "1 area marked for redaction, not yet removed")]
    [InlineData(3, 0, "3 areas marked for redaction, not yet removed")]
    [InlineData(0, 1, "1 redaction applied, not yet saved to a file")]
    [InlineData(2, 5, "2 areas marked for redaction, not yet removed")]
    public void Redaction_PendingAndAppliedInMemory_SayTheyAreNotInAFile(int marked, int applied, string expected)
    {
        var state = EditingStateText.RedactionState(marked, applied, RedactedCopy);
        EditingStateText.RedactionText(state, marked, applied, RedactedCopy).Should().Be(expected,
            "an earlier redacted copy must never mask marks or applied-but-unsaved redactions");
    }

    [Fact]
    public void Redaction_SavedCopy_NamesOutputAndOriginal()
    {
        var state = EditingStateText.RedactionState(0, 0, RedactedCopy);
        state.Should().Be(RedactionIndicatorState.RedactedCopySaved);
        EditingStateText.RedactionText(state, 0, 0, RedactedCopy)
            .Should().Be("Redacted copy: a_REDACTED.pdf; original a.pdf not changed");
    }

    [Fact]
    public void Redaction_SavedOverTheOriginal_DoesNotClaimItWasPreserved()
    {
        var over = new SavedOutputRecord(Path.Combine(Dir, "a.pdf"), Path.Combine(Dir, "a.pdf"), IsRedactedCopy: true);
        EditingStateText.RedactionText(RedactionIndicatorState.RedactedCopySaved, 0, 0, over)
            .Should().Be("Redacted copy saved over the original: a.pdf");
    }

    [Fact]
    public void Redaction_NothingRecorded_IsHidden_AndAPlainCopyIsNeverARedaction()
    {
        EditingStateText.RedactionState(0, 0, null).Should().Be(RedactionIndicatorState.None);
        var plain = RedactedCopy with { IsRedactedCopy = false };
        EditingStateText.RedactionState(0, 0, plain).Should().Be(RedactionIndicatorState.None);
    }

    [Fact]
    public void Changes_FailureOutranksCounts_AndCountsOutrankTheSavedCopy()
    {
        var copy = RedactedCopy with { IsRedactedCopy = false };
        EditingStateText.ChangesState(2, "Could not save", copy).Should().Be(ChangesIndicatorState.SaveFailed);
        EditingStateText.ChangesState(2, null, copy).Should().Be(ChangesIndicatorState.Unsaved);
        EditingStateText.ChangesText(ChangesIndicatorState.Unsaved, 1, null, copy).Should().Be("1 unsaved change");
        EditingStateText.ChangesState(0, null, copy).Should().Be(ChangesIndicatorState.SavedCopy);
        EditingStateText.ChangesText(ChangesIndicatorState.SavedCopy, 0, null, copy)
            .Should().Be("Saved copy: a_REDACTED.pdf; original a.pdf not changed");
    }

    [Theory]
    [InlineData(false, "Add highlight", "Undo")]
    [InlineData(true, "", "Undo")]
    [InlineData(true, "Add highlight", "Undo Add highlight")]
    public void HistoryLabel_NamesTheOperationWhenThereIsOne(bool available, string description, string expected) =>
        EditingStateText.HistoryLabel("Undo", available, description).Should().Be(expected);

    [Fact]
    public void SaveFailure_InputOutputErrors_SayEditsAreKeptAndPointToSaveAs()
    {
        SaveFailureReason.Describe("/x/out.pdf", new UnauthorizedAccessException("denied"))
            .Should().Be("Could not save out.pdf: you do not have permission to write there. Edits are kept; choose Save As to pick another place.");
        SaveFailureReason.Describe("/x/out.pdf", new DirectoryNotFoundException())
            .Should().Contain("that folder no longer exists");
        SaveFailureReason.Describe("/x/out.pdf", new Excise.Objects.Parsing.PdfEncryptionNotSupportedException("Open it with its password to save it."))
            .Should().Contain("with its password").And.NotContain("Save As", "another place would not help (#2742)");
        SaveFailureReason.Details(new IOException("raw text")).Should().Be("IOException: raw text");
    }

    [Fact]
    public void SaveFailure_RefusedContent_KeepsTheDocumentsOwnReason()
    {
        var refused = new ArgumentException(
            "Typewriter text on page 1 does not fit its box; resize the box or reduce the font size before saving.",
            "operations");
        SaveFailureReason.Describe("/x/out.pdf", refused).Should().Be(
            "Could not save out.pdf: Typewriter text on page 1 does not fit its box; resize the box or reduce the font size before saving. Nothing was written and edits are kept.");
    }
}
