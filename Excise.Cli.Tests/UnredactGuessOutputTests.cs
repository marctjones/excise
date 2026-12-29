using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using AwesomeAssertions;
using Excise.Cli.Commands;
using Excise.Core.Document;
using Excise.TestSupport;
using Xunit;

namespace Excise.Cli.Tests;

/// <summary>What was read and what is only a guess stay apart in the report of <c>excise unredact</c> and in a restored copy.</summary>
public sealed class UnredactGuessOutputTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("excise-guesses-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    /// <summary>
    /// "Jane Doe" under a box, a gap of the width of "Harper" with a box over it, and lines that hold words of the
    /// same width as that gap.
    /// </summary>
    private string Redacted()
    {
        const double Width = 3.056 * 12;
        const double Start = 72 + 3.391 * 12;
        FormattableString content =
            $"BT /F1 12 Tf 72 740 Td (Jane Doe) Tj ET 0 g 71 737 52 14 re f\nBT /F1 12 Tf 72 700 Td [(Paid to ) {-Width * 1000 / 12:0.###} ( today)] TJ ET\n{RawPdf.ShowText("Regards, Harper", 600)}\n0 g {Start:0.###} 697 {Width:0.###} 12 re f";
        var pdf = new RawPdf();
        pdf.SetStream(5, "", FormattableString.Invariant(content));
        var path = Path.Combine(_folder, "redacted.pdf");
        File.WriteAllBytes(path, pdf.Build());
        return path;
    }

    private static UnredactCommandInput Input(string path) =>
        new(path, "certain", DictionaryPath: null, Tolerance: 0.5, MaxCandidates: 200);

    private static UnredactCommandOutcome Run(UnredactCommandInput input) =>
        UnredactCommandHandler.Execute(input, TestContext.Current.CancellationToken);

    private static string Written(UnredactCommandInput input, bool json = false)
    {
        var writer = new StringWriter();
        UnredactCommandOutput.Write(Run(input), json, writer, TextWriter.Null, input);
        return writer.ToString();
    }

    [Fact]
    public void ReadTextAndGuesses_StandInPartsOfTheirOwn()
    {
        var text = Written(Input(Redacted()));

        text.Should().Contain("1 read from the file, 1 with guesses only");
        var read = text.IndexOf("READ FROM THE FILE: 1 of 2", StringComparison.Ordinal);
        var guesses = text.IndexOf("GUESSES (these words only fit; nothing was read): 1 of 2", StringComparison.Ordinal);
        read.Should().BePositive();
        guesses.Should().BeGreaterThan(read);
        text[read..guesses].Should().Contain("\"Jane Doe\"").And.NotContain("Harper");
        text[guesses..].Should().Contain("Harper? (this file)");
        text.Should().NotContain("\"Harper\"", "quotation marks are for text that was read");
    }

    [Fact]
    public void FewerGuesses_AreCounted()
    {
        var input = Input(Redacted());
        var fitting = Run(input).Report!.Recovery!.MarkSummaries.Single(m => m.Guesses != null).Guesses!.Fitting;

        Written(input with { GuessesShown = 0 }).Should().Contain($" word(s) fit").And.NotContain("Harper?");
        fitting.Should().BePositive();
        Run(input with { GuessesShown = -1 }).ExitCode.Should().Be(2);
    }

    [Fact]
    public void TheJson_NamesTheCluesOfEachGuess()
    {
        using var json = JsonDocument.Parse(Written(Input(Redacted()), json: true));

        var marks = json.RootElement.GetProperty("report").GetProperty("recovery").GetProperty("markSummaries").EnumerateArray().ToList();
        marks.Single(m => m.GetProperty("outcome").GetString() == "recovered").GetProperty("guesses").ValueKind.Should().Be(JsonValueKind.Null);
        var guess = marks.Single(m => m.GetProperty("outcome").GetString() == "not-recovered")
            .GetProperty("guesses").GetProperty("words").EnumerateArray().Single(w => w.GetProperty("word").GetString() == "Harper");
        guess.GetProperty("strength").GetInt32().Should().Be(1);
        guess.GetProperty("clues").EnumerateArray().Select(c => c.GetString()).Should().Equal("width");
        guess.GetProperty("foundIn").GetString().Should().Be("this file");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ARestoredCopy_DrawsAGuessOnlyWhenAsked(bool asked)
    {
        // A gap without a box, so that the width channel reports it.
        var pdf = new RawPdf();
        pdf.SetStream(5, "", "BT /F1 12 Tf 72 700 Td [(Paid to ) -3056 ( today)] TJ ET");
        var path = Path.Combine(_folder, "gap.pdf");
        File.WriteAllBytes(path, pdf.Build());
        var list = Path.Combine(_folder, "names.txt");
        File.WriteAllText(list, "Harper\n");
        var restored = Path.Combine(_folder, "restored.pdf");

        Run(new UnredactCommandInput(path, "residue", list, 0.5, 200, restored, RestoreGuesses: asked)).Error.Should().BeNull();

        using var document = PdfDocument.Open(restored);
        document.GetPage(1).Text.Contains("Harper?", StringComparison.Ordinal).Should().Be(asked);
        document.GetPage(1).GetAnnotations().Should().Contain(a => a.Contents != null && a.Contents.Contains("Harper?"), "the note lists it either way");
    }

    [Fact]
    public void RestoreGuesses_NeedsARestoredCopy() =>
        Run(Input(Redacted()) with { RestoreGuesses = true }).ExitCode.Should().Be(2);
}
