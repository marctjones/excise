using System.CommandLine;
using Excise.Core.Redaction;

namespace Excise.Cli.Commands;

internal static class RedactCommand
{
    /// <summary>
    /// Build the <c>excise redact</c> adapter. It owns argument validation,
    /// console presentation, and exit-code translation; the handler owns the
    /// mutation workflow.
    /// </summary>
    internal static Command Create()
    {
        var options = RedactCommandOptions.Build();
        var command = new Command(
            "redact",
            "Remove text from a PDF (glyph-level removal). Excise can only remove text it can read, and no other " +
            "program checks the result: open an important file in another PDF reader and search it for the text.");
        options.Attach(command);
        command.SetAction(parseResult => Run(parseResult, options));
        return command;
    }

    /// <summary>
    /// Validate the parsed flags, run the shared redact workflow, and translate
    /// the result into console output and an exit code.
    /// </summary>
    private static int Run(ParseResult parseResult, RedactCommandOptions options)
    {
        if (!RedactCommandValidation.TryValidate(parseResult, options, out var parsed))
            return 1;

        try
        {
            var progressReporter = parseResult.GetValue(options.Progress)
                ? new RedactCommandPresentation.PageProgressReporter(Console.Error)
                : null;
            Action<int, int>? progress = progressReporter == null
                ? null
                : progressReporter.Report;
            var result = RedactCommandHandler.Execute(new RedactCommandRequest(
                parsed.Input.FullName,
                parsed.Output.FullName,
                parsed.Text,
                parseResult.GetValue(options.CaseSensitive),
                parseResult.GetValue(options.AllowDecrypt),
                parseResult.GetValue(options.Password),
                parsed.CloseWidth,
                parsed.DrawBox,
                parsed.BoxColor,
                parsed.CarrierPolicy,
                parseResult.GetValue(options.WholeWord),
                parsed.OvershootBox,
                parsed.FixedMarker,
                parsed.KeepAttachments,
                parsed.Profile,
                parsed.QuantizeGap,
                parsed.PreserveLayout,
                ExactSeparators: parseResult.GetValue(options.ExactSeparators),
                MatchClosedCompounds: parseResult.GetValue(options.MatchClosedCompounds),
                ExactAccents: parseResult.GetValue(options.ExactAccents),
                MatchWordForms: parseResult.GetValue(options.MatchWordForms)),
                progress);
            return RedactCommandPresentation.Write(parseResult, options, result);
        }
#pragma warning disable CA1031 // process boundary: every failure, out of memory included, prints an error and exits non-zero (#1679)
        catch (Exception ex)
        {
            Console.Error.WriteLine($"Error: {ex.Message}");
            return 1;
        }
#pragma warning restore CA1031
    }

    /// <summary>
    /// Print the run's notes (#2057). Presentation only: <paramref name="notes"/> is the
    /// structured list and is not changed. Without <paramref name="verbose"/> the per-line
    /// width notes become one summary line; every other note prints, in order, before it.
    /// </summary>
    internal static void PrintNotes(IReadOnlyList<string> notes, bool verbose, TextWriter writer)
    {
        foreach (var note in Excise.Core.Redaction.RedactionNoteSummary.Condense(
                     notes, verbose, "Run with --verbose to list every line."))
            writer.WriteLine($"  note: {note}");
    }

    /// <summary>
    /// Parse repeated <c>carrier=mode</c> specs into a
    /// <see cref="Excise.Core.Redaction.CarrierScrubPolicy"/> (#1188/#1169).
    /// An unrecognised carrier or mode is an ERROR, never a silently ignored
    /// spec: a user who thinks they asked for remove-whole and got strip has a
    /// leak they cannot see. <paramref name="baseline"/> is what an unnamed
    /// carrier keeps: the output profile's policy, so naming one carrier under
    /// <c>--profile maximum</c> does not quietly downgrade the others (#2046).
    /// </summary>
    internal static bool TryParseCarrierPolicy(
        IReadOnlyList<string> specs,
        out Excise.Core.Redaction.CarrierScrubPolicy policy,
        out string? error,
        Excise.Core.Redaction.CarrierScrubPolicy? baseline = null)
    {
        policy = baseline ?? Excise.Core.Redaction.CarrierScrubPolicy.Default;
        error = null;

        foreach (var raw in specs)
        {
            var spec = (raw ?? "").Trim();
            if (spec.Length == 0) continue;

            var parts = spec.Split('=');
            if (parts.Length != 2)
            {
                error = $"'{spec}' is not '<carrier>=<mode>'";
                return false;
            }

            if (!TryParseCarrierName(parts[0].Trim(), out var carriers))
            {
                error = $"unknown carrier '{parts[0].Trim()}' ({CarrierNameList})";
                return false;
            }

            if (!TryParseCarrierMode(parts[1].Trim(), out var mode))
            {
                error = $"unknown mode '{parts[1].Trim()}' (strip, remove-whole, report-only)";
                return false;
            }

            policy = policy.With(carriers, mode);
        }

        return true;
    }

    /// <summary>
    /// Why a <c>report-only</c> in <paramref name="specs"/> can't take effect, or null. Some places are
    /// removed whole before the policy is read, so nothing is left there to keep and report.
    /// </summary>
    internal static string? ReportOnlyWithoutEffect(IReadOnlyList<string> specs, Excise.Core.Redaction.RedactionOptions options)
    {
        foreach (var spec in specs.Where(s => !string.IsNullOrWhiteSpace(s)))
        {
            var parts = spec.Split('=');
            if (!TryParseCarrierName(parts[0].Trim(), out var carrier)
                || !TryParseCarrierMode(parts[1].Trim(), out var mode)
                || mode != Excise.Core.Redaction.CarrierScrubMode.ReportOnly)
                continue;

            var reason = carrier switch
            {
                Excise.Core.Redaction.RedactionCarriers.Info or Excise.Core.Redaction.RedactionCarriers.Xmp
                    when options.StripDocumentMetadata => "a redaction always removes the document's metadata",
                Excise.Core.Redaction.RedactionCarriers.JavaScript
                    when options.RemoveScripts => "a redaction always removes scripts",
                Excise.Core.Redaction.RedactionCarriers.Xfa => "a redaction always removes the XFA form",
                Excise.Core.Redaction.RedactionCarriers.EmbeddedFiles
                    when !options.KeepAttachments => "attachments are removed unless you add --keep-attachments",
                Excise.Core.Redaction.RedactionCarriers.Outlines
                    when options.RemoveBookmarks => "--profile maximum removes all bookmarks",
                Excise.Core.Redaction.RedactionCarriers.FormFields
                    when options.FlattenInteractiveContent => "--profile maximum removes all form fields",
                _ => null,
            };
            if (reason != null)
                return $"'{spec.Trim()}' would have no effect: {reason}";
        }

        return null;
    }

    /// <summary>
    /// The one table behind <c>--carrier-policy</c>: the name a user types for
    /// each <see cref="Excise.Core.Redaction.RedactionCarriers"/> flag. The
    /// parser, the help text and the unknown-carrier error all read it, so a
    /// carrier the engine can scrub cannot be absent from the list a user sees
    /// (#1896). A test reflects the engine's carrier set against it.
    /// </summary>
    internal static readonly (string Name, Excise.Core.Redaction.RedactionCarriers Flag)[] CarrierNames =
    {
        ("info", Excise.Core.Redaction.RedactionCarriers.Info),
        ("xmp", Excise.Core.Redaction.RedactionCarriers.Xmp),
        ("xfa", Excise.Core.Redaction.RedactionCarriers.Xfa),
        ("outlines", Excise.Core.Redaction.RedactionCarriers.Outlines),
        ("annotations", Excise.Core.Redaction.RedactionCarriers.Annotations),
        ("form-fields", Excise.Core.Redaction.RedactionCarriers.FormFields),
        ("struct-tree", Excise.Core.Redaction.RedactionCarriers.StructTree),
        ("javascript", Excise.Core.Redaction.RedactionCarriers.JavaScript),
        ("embedded-files", Excise.Core.Redaction.RedactionCarriers.EmbeddedFiles),
        ("uri", Excise.Core.Redaction.RedactionCarriers.ActionUris),
        ("marked-content", Excise.Core.Redaction.RedactionCarriers.MarkedContent),
        ("page-labels", Excise.Core.Redaction.RedactionCarriers.PageLabels),
        ("name-tree-keys", Excise.Core.Redaction.RedactionCarriers.NameTreeKeys),
        ("signatures", Excise.Core.Redaction.RedactionCarriers.Signatures),
        ("optional-content", Excise.Core.Redaction.RedactionCarriers.OptionalContent),
        ("unexecuted-operands", Excise.Core.Redaction.RedactionCarriers.UnexecutedOperands),
        ("all", Excise.Core.Redaction.RedactionCarriers.All),
    };

    /// <summary>The names accepted by <c>--carrier-policy</c>, as shown in help and errors.</summary>
    internal static string CarrierNameList => string.Join(", ", CarrierNames.Select(c => c.Name));

    private static bool TryParseCarrierName(
        string name, out Excise.Core.Redaction.RedactionCarriers carriers)
    {
        var c = Excise.Core.Redaction.RedactionCarriers.None;
        var key = name.ToLowerInvariant();
        if (key == "action-uris") key = "uri";   // long-standing alias, not listed
        foreach (var (listed, flag) in CarrierNames)
        {
            if (listed == key) { c = flag; break; }
        }

        carriers = c;
        return c != Excise.Core.Redaction.RedactionCarriers.None;
    }

    private static bool TryParseCarrierMode(
        string name, out Excise.Core.Redaction.CarrierScrubMode mode)
    {
        switch (name.ToLowerInvariant())
        {
            case "strip":
                mode = Excise.Core.Redaction.CarrierScrubMode.Strip;
                return true;
            case "remove-whole":
                mode = Excise.Core.Redaction.CarrierScrubMode.RemoveWhole;
                return true;
            case "report-only":
                mode = Excise.Core.Redaction.CarrierScrubMode.ReportOnly;
                return true;
            default:
                mode = Excise.Core.Redaction.CarrierScrubMode.Strip;
                return false;
        }
    }

    /// <summary>Parse a box color into PDF <c>rg</c> components (0..1).</summary>
    internal static bool TryParseBoxColor(
        string spec,
        out (double R, double G, double B)? color,
        out string? error)
    {
        color = null;
        error = null;
        var trimmed = (spec ?? "").Trim();
        switch (trimmed.ToLowerInvariant())
        {
            case "black":
                color = (0.0, 0.0, 0.0);
                return true;
            case "white":
                color = (1.0, 1.0, 1.0);
                return true;
        }

        var parts = trimmed.Split(',');
        if (parts.Length != 3)
        {
            error = "expected 'black', 'white', or three comma-separated components 'R,G,B' (0-255)";
            return false;
        }

        var channels = new double[3];
        for (var index = 0; index < channels.Length; index++)
        {
            if (!int.TryParse(parts[index].Trim(), out var value) || value is < 0 or > 255)
            {
                error = "each of R,G,B must be an integer 0-255";
                return false;
            }

            channels[index] = value / 255.0;
        }

        color = (channels[0], channels[1], channels[2]);
        return true;
    }

}
