using System.CommandLine;
using Excise.Redaction;

namespace Excise.Cli.Commands;

/// <summary>
/// Console output and the exit code of a finished <c>excise redact</c> run.
/// Validation of the flags is <see cref="RedactCommandValidation"/>.
/// </summary>
internal static class RedactCommandPresentation
{
    internal static int Write(ParseResult parseResult, RedactCommandOptions options, TermRedactionResult result)
    {
        foreach (var diagnostic in result.Diagnostics)
            Console.Error.WriteLine(diagnostic);

        // #1052: the rule that ran is part of the result.
        Console.WriteLine(
            $"Redacted {result.Count} occurrence(s) of '{result.Text}'" +
            (result.WholeWord ? " (whole-word matching)" : "") +
            (parseResult.GetValue(options.ExactSeparators) ? " (exact separators)" : "") +
            (parseResult.GetValue(options.MatchClosedCompounds) ? " (closed compounds matched)" : "") +
            (parseResult.GetValue(options.ExactAccents) ? " (exact accents)" : "") +
            (parseResult.GetValue(options.MatchWordForms) ? " (word forms matched)" : ""));

        foreach (var removal in result.Removals)
            Console.WriteLine($"  removed: {removal}");

        if (result.Count > 0 && result.WidthMeasurable)
            Console.WriteLine(
                "  width: layout kept, nothing else on the page moved; the removed text's width is " +
                "still measurable from the file by someone with the font metrics. " +
                "--profile maximum or --fixed-marker closes it (the line reflows).");

        RedactCommand.PrintNotes(result.CarrierNotes, parseResult.GetValue(options.Verbose), Console.Out);
        Console.WriteLine($"Output: {result.OutputPath}");
        var notClean = result.HasUnremovedWrappedOccurrence
            || result.CarrierNotes.Any(n => n.StartsWith(
                Excise.Redaction.CopyCheck.RedactionNoteSummary.NotCleanClosingPrefix, StringComparison.Ordinal));
        return notClean ? 3 : 0;
    }

    /// <summary>
    /// Stable, line-oriented progress for non-interactive callers. Stderr keeps
    /// successful-result stdout usable in pipelines.
    /// </summary>
    internal sealed class PageProgressReporter(TextWriter writer)
    {
        private int _lastPercent = -1;

        internal void Report(int completed, int total)
        {
            var percent = total <= 0
                ? 100
                : Math.Clamp((int)Math.Floor(100.0 * completed / total), 0, 100);
            if (percent == _lastPercent)
                return;

            _lastPercent = percent;
            writer.WriteLine($"Progress: {percent}% ({completed}/{total} pages)");
        }
    }
}
