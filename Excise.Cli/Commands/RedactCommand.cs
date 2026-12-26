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
        var input = parseResult.GetValue(options.Input)!;
        var output = parseResult.GetValue(options.Output)!;
        var text = parseResult.GetValue(options.Text)!;
        var noBox = parseResult.GetValue(options.NoBox);
        var boxColorSpec = parseResult.GetValue(options.BoxColor);
        var closeWidth = parseResult.GetValue(options.CloseWidth);
        var overshootBox = parseResult.GetValue(options.OvershootBox);
        var fixedMarker = parseResult.GetValue(options.FixedMarker);
        var quantizeGap = parseResult.GetValue(options.QuantizeGap);
        var preserveLayout = parseResult.GetValue(options.PreserveLayout);

        if (!input.Exists)
        {
            Console.Error.WriteLine($"File not found: {input.FullName}");
            return 1;
        }

        if (string.IsNullOrEmpty(text))
        {
            Console.Error.WriteLine("Redaction text must not be empty.");
            return 1;
        }

        if (overshootBox && closeWidth)
        {
            // Two different answers to the same question, and --close-width
            // draws no box at all (#1140), so there would be nothing to
            // overshoot. Refuse rather than silently pick one.
            Console.Error.WriteLine(
                "--overshoot-box and --close-width are mutually exclusive: --close-width " +
                "removes the advance and draws no box, so there is no box width to obscure.");
            return 1;
        }

        // #1755/#1754/#1715: --close-width, --overshoot-box, --fixed-marker,
        // --quantize-gap and --preserve-layout are different, mutually
        // exclusive answers to the same width-policy question.
        if ((fixedMarker ? 1 : 0) + (quantizeGap ? 1 : 0) + (preserveLayout ? 1 : 0) +
            (closeWidth || overshootBox ? 1 : 0) > 1)
        {
            Console.Error.WriteLine(
                "--fixed-marker, --quantize-gap, --preserve-layout, --close-width and --overshoot-box " +
                "are mutually exclusive width policies.");
            return 1;
        }

        if (overshootBox && noBox)
        {
            Console.Error.WriteLine(
                "--overshoot-box and --no-box are mutually exclusive: there is no box to widen.");
            return 1;
        }

        if (noBox && boxColorSpec != null)
        {
            Console.Error.WriteLine(
                "--no-box and --box-color are mutually exclusive: --no-box draws no box to colour.");
            return 1;
        }

        var keepAttachments = parseResult.GetValue(options.KeepAttachments);

        var profileName = parseResult.GetValue(options.Profile) ?? "standard";
        var profile = profileName == "maximum"
            ? Excise.Core.Redaction.RedactionProfile.Maximum
            : Excise.Core.Redaction.RedactionProfile.Standard;

        // An explicit --carrier-policy overrides only the carriers it names; every other
        // carrier keeps the PROFILE's mode. With no spec at all the request carries no
        // policy, and the handler uses the profile's whole policy. Passing the parse of an
        // empty spec list (all Strip) made `--profile maximum` run the Standard-strength
        // carrier policy (#2046).
        var carrierPolicySpecs = parseResult.GetValue(options.CarrierPolicy) ?? Array.Empty<string>();
        if (!TryParseCarrierPolicy(
                carrierPolicySpecs, out var parsedCarrierPolicy, out var policyError,
                Excise.Core.Redaction.RedactionOptions.ForProfile(profile).CarrierPolicy))
        {
            Console.Error.WriteLine($"Invalid --carrier-policy: {policyError}");
            return 1;
        }
        Excise.Core.Redaction.CarrierScrubPolicy? carrierPolicy =
            carrierPolicySpecs.Any(spec => !string.IsNullOrWhiteSpace(spec)) ? parsedCarrierPolicy : null;

        (double R, double G, double B)? boxColor = null;
        if (boxColorSpec != null && !TryParseBoxColor(boxColorSpec, out boxColor, out var colorError))
        {
            Console.Error.WriteLine($"Invalid --box-color '{boxColorSpec}': {colorError}");
            return 1;
        }

        try
        {
            var progressReporter = parseResult.GetValue(options.Progress)
                ? new PageProgressReporter(Console.Error)
                : null;
            Action<int, int>? progress = progressReporter == null
                ? null
                : progressReporter.Report;
            var result = RedactCommandHandler.Execute(new RedactCommandRequest(
                input.FullName,
                output.FullName,
                text,
                parseResult.GetValue(options.CaseSensitive),
                parseResult.GetValue(options.AllowDecrypt),
                parseResult.GetValue(options.Password),
                closeWidth,
                DrawBox: !noBox,
                boxColor,
                carrierPolicy,
                parseResult.GetValue(options.WholeWord),
                overshootBox,
                fixedMarker,
                keepAttachments,
                profile,
                quantizeGap,
                preserveLayout,
                ExactSeparators: parseResult.GetValue(options.ExactSeparators),
                MatchClosedCompounds: parseResult.GetValue(options.MatchClosedCompounds),
                ExactAccents: parseResult.GetValue(options.ExactAccents),
                MatchWordForms: parseResult.GetValue(options.MatchWordForms)),
                progress);

            foreach (var diagnostic in result.Diagnostics)
                Console.Error.WriteLine(diagnostic);

            // #1052: the rule that ran is part of the result. A user who
            // does not know whether 'Lee' could have matched inside
            // 'Sleeman' cannot reason about what was left behind.
            Console.WriteLine(
                $"Redacted {result.Count} occurrence(s) of '{result.Text}'" +
                (result.WholeWord ? " (whole-word matching)" : "") +
                (parseResult.GetValue(options.ExactSeparators) ? " (exact separators)" : "") +
                (parseResult.GetValue(options.MatchClosedCompounds) ? " (closed compounds matched)" : "") +
                (parseResult.GetValue(options.ExactAccents) ? " (exact accents)" : "") +
                (parseResult.GetValue(options.MatchWordForms) ? " (word forms matched)" : ""));

            // #1586: a removal made WITHOUT a term match is destruction the
            // user is entitled to know about. Printing it is the only thing
            // between the profile and "the tool mangled my document".
            foreach (var removal in result.Removals)
                Console.WriteLine($"  removed: {removal}");

            // Refs #1715: the keep-layout default leaves the removed text's
            // width in the file. Say so on every run that removed something,
            // with the way to close it.
            if (result.Count > 0 && result.WidthMeasurable)
                Console.WriteLine(
                    "  width: layout kept, nothing else on the page moved; the removed text's width is " +
                    "still measurable from the file by someone with the font metrics. " +
                    "--profile maximum or --fixed-marker closes it (the line reflows).");

            // The Maximum accessibility warning arrives here, from the
            // safety pass the GUI dialog reads too (#1857).
            // #2057: survivors first, the per-line width notes rolled up unless --verbose.
            PrintNotes(result.CarrierNotes, parseResult.GetValue(options.Verbose), Console.Out);
            Console.WriteLine($"Output: {result.OutputPath}");
            // #1750: a term excise located but could not structurally
            // remove (a hyphen- or line-wrapped occurrence) is still fully
            // readable in the saved output. The notes above say so, but a
            // caller that only checks the exit code must not see success.
            // The same holds for every other reason the report is not clean (a font or other carrier
            // excise could not scrub, an unclean attachment, a survivor): the closing "NOT clean" note
            // above is added exactly when the report's IsCleanSuccess is false, and the C API returns
            // EXCISE_ERR_REDACTION_INCOMPLETE for it, so the exit code says the same (#2078 follow-up
            // found by the full tier: `redact irs-w9.pdf Taxpayer` printed NOT clean and exited 0).
            var notClean = result.HasUnremovedWrappedOccurrence
                || result.CarrierNotes.Any(n => n.StartsWith(
                    Excise.Core.Redaction.RedactionNoteSummary.NotCleanClosingPrefix, StringComparison.Ordinal));
            return notClean ? 3 : 0;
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

    /// <summary>
    /// Stable, line-oriented progress for non-interactive callers. Stderr keeps
    /// successful-result stdout usable in pipelines.
    /// </summary>
    private sealed class PageProgressReporter(TextWriter writer)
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
