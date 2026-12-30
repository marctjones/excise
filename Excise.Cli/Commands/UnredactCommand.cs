using System.CommandLine;

namespace Excise.Cli.Commands;

/// <summary>
/// Command-line composition for the delivery-neutral recovery engines used by
/// <c>excise unredact</c>.
/// </summary>
internal static class UnredactCommand
{
    public static Command Create()
    {
        var options = UnredactCommandOptions.Build();
        var command = new Command(
            "unredact",
            "Recover or estimate TEXT a redaction leaked (audit; reports constraints, not asserted secrets). " +
            "Looks at text by default. Add --images to also look at pictures under a mark. " +
            "Exit codes: 0 nothing under a mark, 1 the run failed, 2 usage, " +
            "3 text a redaction left behind was recovered (ordinary metadata and the searchable text of a scan are listed but don't count), 4 the value is constrained, 5 material survives undecoded.");
        options.Attach(command);
        command.SetAction((parseResult, cancellationToken) => Run(parseResult, options, cancellationToken));
        return command;
    }

    private static Task<int> Run(ParseResult parseResult, UnredactCommandOptions options, CancellationToken cancellationToken)
    {
        var file = parseResult.GetValue(options.File)!;
        var carriers = (parseResult.GetValue(options.Carriers) ?? "hidden").ToLowerInvariant();
        if (carriers is not ("hidden" or "all"))
        {
            Console.Error.WriteLine("--carriers must be hidden or all");
            return Task.FromResult(2);
        }
        var dictionary = parseResult.GetValue(options.Dictionary);
        var input = new UnredactCommandInput(
            file.FullName,
            parseResult.GetValue(options.Mode) ?? "certain",
            dictionary?.FullName,
            parseResult.GetValue(options.Tolerance),
            parseResult.GetValue(options.MaxCandidates),
            parseResult.GetValue(options.Restore)?.FullName,
            IncludeVisibleCarriers: carriers == "all" || parseResult.GetValue(options.Verbose),
            IncludeDeferred: parseResult.GetValue(options.IncludeDeferred),
            FailOn: parseResult.GetValue(options.FailOn),
            WordFiles: parseResult.GetValue(options.WordsFrom),
            GuessesShown: parseResult.GetValue(options.Guesses),
            RestoreGuesses: parseResult.GetValue(options.RestoreGuesses),
            ComparePath: parseResult.GetValue(options.Compare)?.FullName);

        var outcome = UnredactCommandHandler.Execute(input, cancellationToken);
        UnredactCommandOutput.Write(
            outcome,
            parseResult.GetValue(options.Json),
            Console.Out,
            Console.Error,
            input);
        return Task.FromResult(outcome.ExitCode);
    }
}
