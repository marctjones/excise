using System;
using System.IO;
using System.Text.Json;
using AwesomeAssertions;
using Excise.Cli.Commands;
using Excise.TestSupport.Redaction.Recovery;
using Xunit;
using static Excise.TestSupport.Redaction.Recovery.ReleasePairFixture;

namespace Excise.Cli.Tests;

/// <summary><c>excise unredact --compare</c>: what it prints and how it exits.</summary>
public sealed class UnredactCompareTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("excise-compare-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    [Fact]
    public void TextReadFromTheOtherRelease_IsPrinted_AndExits3()
    {
        var (outcome, text) = Run(Pdf(Page(Memo, 1, HidingStyle.Hole)), Pdf(Page(Memo, 2, HidingStyle.Hole)));

        outcome.ExitCode.Should().Be(3);
        text.Should().Contain("hidden in this file, still in other.pdf (2)").And.Contain("page 1: \"Harper Lindqvist\"");
        text.Should().Contain("hidden in other.pdf, still in this file (1)").And.Contain("page 1: \"Olena Marsh\"");
    }

    [Fact]
    public void WhatOnlyTheOtherFileHides_SetsTheExitCodeToo()
    {
        var (outcome, text) = Run(Pdf(Page(Memo, 0)), Pdf(Page(Memo, 2, HidingStyle.Hole)));

        outcome.ExitCode.Should().Be(3);
        text.Should().NotContain("No recoverable text");
    }

    [Fact]
    public void AGuess_IsPrintedWithItsReason_AndExits4()
    {
        string[] ending = [.. Memo[5..], "The minutes were signed by {1:Harper Lindqvist}"];
        var (outcome, text) = Run(Pdf(Page(ending, 1)), Pdf(Page(ending, 2)));

        outcome.ExitCode.Should().Be(4);
        text.Should().Contain("GUESSES").And.Contain("\"Harper Lindqvist\" (the words after it don't match)");
        text.Should().NotContain("READ —");
    }

    [Fact]
    public void TheSameRedactions_Exit0()
    {
        var file = Pdf(Page(Memo, 1));
        var (outcome, text) = Run(file, file);

        outcome.ExitCode.Should().Be(0);
        text.Should().Contain("Neither file shows text that the other one hides");
    }

    [Fact]
    public void DifferentDocuments_SayThatNothingWasCompared()
    {
        var (outcome, text) = Run(Pdf(Page(Memo, 1)), Pdf(Page(["Quite another text about the library roof and its slates."], 2)));

        outcome.ExitCode.Should().Be(0);
        text.Should().Contain("Nothing could be compared");
    }

    [Fact]
    public void TheJsonHoldsBothDirections()
    {
        var (outcome, _) = Run(Pdf(Page(Memo, 1)), Pdf(Page(Memo, 2)));
        var writer = new StringWriter();
        UnredactCommandOutput.Write(outcome, json: true, writer, TextWriter.Null);

        using var json = JsonDocument.Parse(writer.ToString());
        var comparison = json.RootElement.GetProperty("report").GetProperty("comparison");
        comparison.GetProperty("hiddenHere")[0].GetProperty("text").GetString().Should().Be("Harper Lindqvist");
        comparison.GetProperty("hiddenHere")[0].GetProperty("certainty").GetString().Should().Be("read");
        comparison.GetProperty("hiddenInOther")[0].GetProperty("text").GetString().Should().Be("Olena Marsh");
    }

    [Fact]
    public void AMissingOrDamagedOtherFile_IsAnError()
    {
        var file = Write("this.pdf", Pdf(Page(Memo, 1)));

        Execute(file, Path.Combine(_folder, "none.pdf")).Error.Should().Contain("File not found");
        var damaged = Execute(file, Write("damaged.pdf", [1, 2, 3]));
        damaged.ExitCode.Should().Be(1);
        damaged.Error.Should().Contain("damaged.pdf");
    }

    private (UnredactCommandOutcome Outcome, string Text) Run(byte[] file, byte[] other)
    {
        var outcome = Execute(Write("this.pdf", file), Write("other.pdf", other));
        outcome.Error.Should().BeNull();
        var writer = new StringWriter();
        UnredactCommandOutput.Write(outcome, json: false, writer, TextWriter.Null);
        return (outcome, writer.ToString());
    }

    private static UnredactCommandOutcome Execute(string file, string other) => UnredactCommandHandler.Execute(
        new UnredactCommandInput(file, "certain", DictionaryPath: null, Tolerance: 0.5, MaxCandidates: 200, ComparePath: other),
        TestContext.Current.CancellationToken);

    private string Write(string name, byte[] bytes)
    {
        var path = Path.Combine(_folder, name);
        File.WriteAllBytes(path, bytes);
        return path;
    }
}
