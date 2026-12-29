using System.CommandLine;

namespace Excise.Cli.Commands;

/// <summary>
/// The named arguments and options of <c>excise unredact</c>.
/// <see cref="UnredactCommand.Create"/> only attaches them.
/// </summary>
internal sealed class UnredactCommandOptions
{
    internal Argument<FileInfo> File { get; }
    internal Option<string> Mode { get; }
    internal Option<FileInfo?> Dictionary { get; }
    internal Option<string[]> WordsFrom { get; }
    internal Option<double> Tolerance { get; }
    internal Option<int> MaxCandidates { get; }
    internal Option<int> Guesses { get; }
    internal Option<FileInfo?> Restore { get; }
    internal Option<bool> RestoreGuesses { get; }
    internal Option<bool> Json { get; }
    internal Option<string> Carriers { get; }
    internal Option<bool> Verbose { get; }
    internal Option<bool> IncludeDeferred { get; }
    internal Option<string> FailOn { get; }
    internal Option<FileInfo?> Compare { get; } = new("--compare")
    {
        Description =
            "Another release of the same document, redacted differently. Lists the text that one of the two files " +
            "hides and the other still has. Scans and pages that are laid out differently give guesses only.",
    };

    private UnredactCommandOptions(
        Argument<FileInfo> file, Option<string> mode, Option<FileInfo?> dictionary,
        Option<string[]> wordsFrom, Option<double> tolerance, Option<int> maxCandidates, Option<int> guesses,
        Option<FileInfo?> restore, Option<bool> restoreGuesses,
        Option<bool> json, Option<string> carriers, Option<bool> verbose,
        Option<bool> includeDeferred, Option<string> failOn)
    {
        File = file; Mode = mode; Dictionary = dictionary; WordsFrom = wordsFrom; Tolerance = tolerance;
        MaxCandidates = maxCandidates; Guesses = guesses; Restore = restore; RestoreGuesses = restoreGuesses; Json = json; Carriers = carriers;
        Verbose = verbose; IncludeDeferred = includeDeferred; FailOn = failOn;
    }

    internal static UnredactCommandOptions Build()
    {
        var fileArg = new Argument<FileInfo>("file") { Description = "PDF suspected of a weak redaction" };
        var modeOption = new Option<string>("--mode")
        {
            Description = "certain (recover text actually present) | residue (recover from the width leak) | both",
            DefaultValueFactory = _ => "certain",
        };
        var dictOption = new Option<FileInfo?>("--dictionary")
        {
            Description = "Word list, one candidate per line. Words from it are also looked for in the metadata",
        };
        var wordsFromOption = new Option<string[]>("--words-from")
        {
            Description =
                "Also test the words and names in these files against each gap: PDFs, saved articles (text or HTML), a " +
                "downloaded language list, or a folder of them. The file's own words are always tested. Repeat it for more. " +
                "Nothing is fetched from the network.",
            AllowMultipleArgumentsPerToken = true,
        };
        var toleranceOption = new Option<double>("--tolerance")
        {
            Description = "Width-fit tolerance in points (residue mode)",
            DefaultValueFactory = _ => 0.5,
        };
        var maxOption = new Option<int>("--max-candidates")
        {
            Description = "Cap candidates per gap (residue mode)",
            DefaultValueFactory = _ => 200,
        };
        var guessesOption = new Option<int>("--guesses")
        {
            Description = "How many of the words that fit to print for each mark, the best first",
            DefaultValueFactory = _ => UnredactCommandInput.DefaultGuessesShown,
        };
        var restoreGuessesOption = new Option<bool>("--restore-guesses")
        {
            Description = "With --restore, also draw the best guess of each mark, in amber and with a question mark",
        };
        var restoreOption = new Option<FileInfo?>("--restore")
        {
            Description =
                "Write a rebuilt PDF with the text that was read drawn back in place, on green. " +
                "Guesses are only in the notes, unless --restore-guesses is given. ⚠️ The output CONTAINS the " +
                "recovered text by design. Refuses to overwrite the input.",
        };
        var jsonOption = new Option<bool>("--json") { Description = "Machine-readable JSON output" };
        var carriersOption = new Option<string>("--carriers")
        {
            Description = "certain mode: hidden (default: only carrier text a reader cannot already see) | " +
                          "all (also list carriers that restate visible text, e.g. a filled field's value or the title)",
            DefaultValueFactory = _ => "hidden",
        };
        var verboseOption = new Option<bool>("--verbose")
        {
            Description = "Same as --carriers all",
        };
        // #1690 — the deferred channels are OPT-IN, not gone. Without this
        // flag `covered-image` and `image-layer` are declared skipped with
        // their reason; with it they run exactly as before.
        var includeDeferredOption = new Option<bool>("--images", "--include-deferred")
        {
            Description =
                "Also look at pictures under a mark and at leftover image originals. " +
                "Off by default: they report that something is there, not what it says. " +
                "Text inside images is never checked: excise has no OCR.",
        };
        // #1707 — the caller picks the threshold instead of inheriting ours.
        var failOnOption = new Option<string>("--fail-on")
        {
            Description =
                "Exit non-zero at or above this evidence strength about the redacted VALUE: " +
                "any (default), text, constrained, present. Exit 3 = text a redaction left behind, " +
                "4 = constrained under a mark, 5 = material survives under a mark undecoded, " +
                "0 = nothing under any mark.",
        };

        return new UnredactCommandOptions(
            fileArg, modeOption, dictOption, wordsFromOption, toleranceOption, maxOption, guessesOption, restoreOption, restoreGuessesOption,
            jsonOption, carriersOption, verboseOption, includeDeferredOption, failOnOption);
    }

    internal void Attach(Command command)
    {
        command.Arguments.Add(File);
        command.Options.Add(Mode);
        command.Options.Add(Dictionary);
        command.Options.Add(WordsFrom);
        command.Options.Add(Tolerance);
        command.Options.Add(MaxCandidates);
        command.Options.Add(Guesses);
        command.Options.Add(Json);
        command.Options.Add(Restore);
        command.Options.Add(RestoreGuesses);
        command.Options.Add(Carriers);
        command.Options.Add(Verbose);
        command.Options.Add(IncludeDeferred);
        command.Options.Add(FailOn);
        command.Options.Add(Compare);
    }
}
