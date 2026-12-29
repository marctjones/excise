using System;
using System.IO;
using System.Linq;
using AwesomeAssertions;
using Excise.Cli.Commands;
using Excise.TestSupport;
using Xunit;

namespace Excise.Cli.Tests;

/// <summary><c>excise unredact --words-from</c>, and the words it takes from the redacted file itself.</summary>
public sealed class UnredactWordFilesTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("excise-words-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private string Write(string name, byte[] bytes)
    {
        var path = Path.Combine(_folder, name);
        File.WriteAllBytes(path, bytes);
        return path;
    }

    /// <summary>"Paid to Harper today" with the name gone, a box in its place, and another line of text below it.</summary>
    private string RedactedFile(string otherLine, string author = "")
    {
        // Harper in Helvetica: 722 + 556 + 333 + 556 + 556 + 333.
        const double Width = 3.056 * 12;
        // "Paid to " in Helvetica: 667 + 556 + 222 + 556 + 278 + 278 + 556 + 278.
        const double Start = 72 + 3.391 * 12;
        var pdf = new RawPdf();
        FormattableString content = $"BT /F1 12 Tf 72 700 Td [(Paid to ) {-Width * 1000 / 12:0.###} ( today)] TJ ET\n{RawPdf.ShowText(otherLine, 600)}\n0 g {Start:0.###} 697 {Width:0.###} 12 re f";
        pdf.SetStream(5, "", FormattableString.Invariant(content));
        if (author.Length > 0) pdf.Trailer = $"/Info << /Author ({author}) >>";
        return Write("redacted.pdf", pdf.Build());
    }

    private static UnredactCommandInput Input(string path, params string[] wordsFrom) =>
        new(path, "certain", DictionaryPath: null, Tolerance: 0.5, MaxCandidates: 200, WordFiles: wordsFrom);

    private static UnredactCommandOutcome Run(UnredactCommandInput input) =>
        UnredactCommandHandler.Execute(input, TestContext.Current.CancellationToken);

    private static string Printed(UnredactCommandOutcome outcome)
    {
        var writer = new StringWriter();
        UnredactCommandOutput.Write(outcome, json: false, writer, TextWriter.Null);
        return writer.ToString();
    }

    [Fact]
    public void ANameLeftElsewhereInTheFile_IsSuggestedWithItsSource()
    {
        var outcome = Run(Input(RedactedFile("Regards, Harper")));

        var fit = outcome.Report!.Recovery!.MarkSummaries.Single().Fit!;
        fit.CandidateSources[0].Text.Should().Be("Harper");
        var text = Printed(outcome);
        text.Should().Contain("Harper? (this file)").And.Contain("nothing was read").And.Contain("0 read from the file");
        outcome.ExitCode.Should().Be(0, "a suggestion is no recovered text");
    }

    [Fact]
    public void OtherFiles_SupplyNamesThisOneDoesNotHave()
    {
        var folder = Directory.CreateDirectory(Path.Combine(_folder, "words")).FullName;
        File.WriteAllText(Path.Combine(folder, "article.html"), "<html><body><p>By Ann Harper.</p></body></html>");
        File.WriteAllBytes(Path.Combine(folder, "other.pdf"), new RawPdf("Harper was here").Build());
        File.WriteAllText(Path.Combine(folder, "broken.pdf"), "not a PDF");

        var outcome = Run(Input(RedactedFile("Regards"), folder));

        var best = outcome.Report!.Recovery!.MarkSummaries.Single().Fit!.CandidateSources[0];
        best.Text.Should().Be("Harper");
        best.Sources.Should().Equal("article.html", "other.pdf");
        Printed(outcome).Should().Contain("broken.pdf");
    }

    [Fact]
    public void ACollectedWordInTheMetadata_DoesNotSetTheExitCode()
    {
        // Only a word the caller lists says that it was redacted (#1704). Most files name someone in their metadata.
        var path = RedactedFile("Regards", author: "Harper");
        var list = Path.Combine(_folder, "names.txt");
        File.WriteAllText(list, "Harper\n");

        Run(Input(path, list)).ExitCode.Should().Be(0);
        Run(Input(path) with { DictionaryPath = list }).ExitCode.Should().Be(3);
    }

    [Fact]
    public void AFileThatIsNotThere_IsAUsageError()
    {
        Run(Input(RedactedFile("Regards"), Path.Combine(_folder, "missing.pdf"))).ExitCode.Should().Be(2);
    }
}
