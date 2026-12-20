using System.IO;
using AwesomeAssertions;
using Excise.Cli;
using Excise.ReferenceTools;
using Excise.Rendering.Verification;
using Excise.TestSupport;
using Xunit;
using F = Excise.TestSupport.MultiPageWidgetFixtures;

namespace Excise.Cli.Tests;

/// <summary>
/// #2259 through <c>excise redact</c>: a text field whose <c>/V</c> and appearance hold an accented or
/// sharp-s word, redacted by its folded spelling. The value was cut and the appearance kept, so every
/// viewer still drew the word. MuPDF reads the saved page; the inflating scanner reads every carrier.
/// </summary>
public class RedactAppearanceTermRuleTests : IDisposable
{
    private readonly List<string> _temp = new();

    public void Dispose()
    {
        foreach (var f in _temp)
            if (File.Exists(f)) try { File.Delete(f); } catch (IOException) { }
    }

    private string TempPath(string tag)
    {
        var path = Path.Combine(Path.GetTempPath(), $"excise-cli-2259-{tag}-{Guid.NewGuid():N}.pdf");
        _temp.Add(path);
        return path;
    }

    [Theory]
    [InlineData("Résumé", "resume", false)]
    [InlineData("Straße", "strasse", false)]
    [InlineData("Résumé", "Resume", true)]
    public async Task Redact_TheFoldedSpelling_LeavesNoAppearanceDrawingTheWord(string word, string term, bool caseSensitive)
    {
        OracleTools.Require(MutoolReferenceRenderer.IsAvailable, "mutool not installed");
        var input = TempPath("in");
        var output = TempPath("out");
        File.WriteAllBytes(input, F.Build([word, "ZEBRAQUILL"], word));
        MutoolTextExtractor.ExtractPage(input, 1).Should().Contain(word, "positive control: mutool reads the drawn word");

        var args = new List<string> { "redact", input, output, term };
        if (caseSensitive) args.Add("--case-sensitive");
        var prevOut = Console.Out;
        var captured = new StringWriter();
        Console.SetOut(captured);
        int exitCode;
        try { exitCode = await Program.RunAsync(args.ToArray()); }
        finally { Console.SetOut(prevOut); }

        MutoolTextExtractor.ExtractPage(output, 1).Should().NotContain(word);
        SavedPdfLeakScanner.FindTerm(File.ReadAllBytes(output), word).Should().BeEmpty();
        MutoolTextExtractor.ExtractPage(output, 2).Should().Contain("ZEBRAQUILL", "the sibling never drew the word");
        exitCode.Should().Be(0, captured.ToString());
    }
}
