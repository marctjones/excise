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
        var inputArgument = new Argument<FileInfo>("input") { Description = "Input PDF file" };
        var outputArgument = new Argument<FileInfo>("output") { Description = "Output PDF path" };
        var textArgument = new Argument<string>("text") { Description = "Text to remove (all occurrences)" };
        var caseSensitiveOption = new Option<bool>("--case-sensitive")
        {
            Description = "Match case exactly (default: case-insensitive)",
            DefaultValueFactory = _ => false,
        };
        var closeWidthOption = new Option<bool>("--close-width")
        {
            Description = "Close the width gap so the removed text's width can't be recovered (moves " +
                "surviving text), and draw NO covering box (#1725: the box would itself be a residue " +
                "oracle). #1715 measured this at 0% recall@5 vs 91% when the width is kept.",
            DefaultValueFactory = _ => false,
        };
        var fixedMarkerOption = new Option<bool>("--fixed-marker")
        {
            Description = "Close the width gap like --close-width AND draw a covering box of ONE " +
                "CONTENT-INDEPENDENT SIZE, so the redaction stays visibly marked (#1725) without the " +
                "box's width leaking the removed run's length (#1715: 0% recall@5, same as --close-width, " +
                "with a mark). The line keeps exactly the marker's width, so the box covers none of the " +
                "text that follows it. The line reflows; a centred, right-aligned or justified line keeps " +
                "its alignment, with the box moved along with it. What --profile maximum uses.",
            DefaultValueFactory = _ => false,
        };
        var preserveLayoutOption = new Option<bool>("--preserve-layout")
        {
            Description = "Keep the removed text's advance so nothing on the line moves, and draw the " +
                "covering box to the removed text's EXACT extent. Both the kept gap and the box state " +
                "how wide the removed text was: #1715 recovered 91% of names at rank 5 from that " +
                "width. The default (--overshoot-box) keeps the same layout with a widened box.",
            DefaultValueFactory = _ => false,
        };
        var quantizeGapOption = new Option<bool>("--quantize-gap")
        {
            Description = "Keep a gap where the removed text was, rounded UP to a whole em of its size, " +
                "so the layout states only a bucket, not the exact width (#1754); the rest of the line " +
                "moves right by at most one em. Draws no covering box. A line with no room to grow has " +
                "its gap closed fully instead, and says so. Weaker than --close-width: a bucket still " +
                "narrows the candidates.",
            DefaultValueFactory = _ => false,
        };
        var passwordOption = new Option<string?>("--password")
        {
            Description = "User password for encrypted PDFs. The output is re-encrypted with this " +
                "password by default (see --allow-decrypt).",
        };
        var allowDecryptOption = new Option<bool>("--allow-decrypt")
        {
            Description = "Write UNENCRYPTED output from an encrypted source. By default (#643) an " +
                "encrypted source is re-encrypted with the same algorithm and permissions (RC4 " +
                "sources are upgraded to AES-256) and the same password it was opened with; this " +
                "flag is the explicit opt-out that drops the protection instead.",
            DefaultValueFactory = _ => false,
        };
        var strictOption = new Option<bool>("--strict")
        {
            Description = "Require an independent extraction-confidence check (mutool or tesseract) " +
                "to run at all — fail rather than proceed unverified when neither is on PATH. " +
                "Mirrors `audit --deep`'s posture.",
            DefaultValueFactory = _ => false,
        };
        var allowLowConfidenceOption = new Option<bool>("--allow-low-confidence")
        {
            Description = "Proceed even when the extraction-confidence check (#650) finds excise's own " +
                "text extraction disagrees sharply with an independent oracle on this document — the " +
                "same signature as a real redaction leak. Without this flag, that case fails closed.",
            DefaultValueFactory = _ => false,
        };
        var noBoxOption = new Option<bool>("--no-box")
        {
            Description = "Remove the text but draw NO covering rectangle (glyph removal is unchanged).",
            DefaultValueFactory = _ => false,
        };
        var boxColorOption = new Option<string?>("--box-color")
        {
            Description = "Covering-box fill color: 'black' (default), 'white', or 'R,G,B' with each " +
                "component 0-255. Ignored with --no-box.",
        };
        var ocrImageTextOption = new Option<bool>("--ocr-image-text")
        {
            Description = "OCR every page first so text baked into images can be found and redacted. Requires tesseract; writes a temporary invisible OCR layer before structural redaction.",
            DefaultValueFactory = _ => false,
        };
        var flattenOcrOption = new Option<bool>("--flatten-ocr")
        {
            Description = "Create a fresh image-only PDF: rasterize every page, OCR the requested visible term, black out its pixels, and discard all original PDF carriers. Requires tesseract; intentionally removes selectable text, forms, links, and metadata.",
            DefaultValueFactory = _ => false,
        };
        var overshootBoxOption = new Option<bool>("--overshoot-box")
        {
            Description = "The default (standard profile): nothing on the page moves. Round the " +
                "covering box's width UP to a whole em, growing into the space beside it without " +
                "covering neighbouring text, so the box stops being a ruler for the removed " +
                "string's length (#1189). NOTE: this blurs only the RENDERED width -- the content " +
                "stream still carries the removed run's advance, so a determined analyst with the " +
                "font metrics can still measure how wide the removed text was. --profile maximum, " +
                "--fixed-marker or --close-width close that, at the cost of reflowing the line.",
            DefaultValueFactory = _ => false,
        };
        var wholeWordOption = new Option<bool>("--whole-word")
        {
            Description = "Match whole words only: the term must be bounded by a non-word " +
                "character (or the start/end of the run) on both sides. Default is substring " +
                "matching, which is right for a case number inside a longer citation and wrong " +
                "for 'Lee' inside 'Sleeman' -- the tool does not guess, you choose (#1052). " +
                "Applies to page content AND the document-level carrier scrub.",
            DefaultValueFactory = _ => false,
        };
        var exactSeparatorsOption = new Option<bool>("--exact-separators")
        {
            Description = "Match a hyphen or a space inside the term only as itself. By default " +
                "they match each other, so 'open source' also removes 'open-source', " +
                "'open–source' and 'open—source' (and the reverse), as the GUI search finds " +
                "them. Applies to page content AND the document-level carrier scrub.",
            DefaultValueFactory = _ => false,
        };
        var matchClosedCompoundsOption = new Option<bool>("--match-closed-compounds")
        {
            Description = "Also match the term with no separator where it has a hyphen or a " +
                "space: 'open source' also removes 'opensource'. Off by default because it " +
                "can match across a word boundary ('pen nest' in 'pennest'). Combines with " +
                "--exact-separators ('open source' then removes 'open source' and 'opensource' only).",
            DefaultValueFactory = _ => false,
        };
        var matchWordFormsOption = new Option<bool>("--match-word-forms")
        {
            Description = "Also remove the other English forms of a one-word term, as whole " +
                "words in any case: 'goose' also removes 'geese', 'burn' also removes 'burnt' " +
                "and 'burning', 'went' also removes 'go' and 'gone' (#2067). Irregular forms come " +
                "from a table; regular ones from suffix rules, which can over-match ('numb' also " +
                "removes 'number', 'man' the surname 'Manning'). Off by default. Applies to page content AND the document-level carrier scrub.",
            DefaultValueFactory = _ => false,
        };
        var exactAccentsOption = new Option<bool>("--exact-accents")
        {
            Description = "Match an accented letter only as itself. By default accents are " +
                "ignored in the term and the text, so 'cafe' also removes 'café' (and 'café' " +
                "removes 'cafe'), as the GUI search finds them. Only the accents of Latin, " +
                "Greek and Cyrillic letters. Applies to page content AND the document-level carrier scrub.",
            DefaultValueFactory = _ => false,
        };
        var carrierPolicyOption = new Option<string[]>("--carrier-policy")
        {
            Description = "How a document-level carrier holding the term is handled: " +
                "'<carrier>=<mode>', repeatable. Carriers: " + CarrierNameList + ". " +
                "Modes: strip (default; cut the term out), remove-whole (drop the entire value), " +
                "report-only (change nothing and report it). " +
                "Use remove-whole where the surrounding text is KNOWN -- stripping 'your' from " +
                "https://www.irs.gov/your-account leaves a residue that reveals the removed word (#1169).",
            Arity = ArgumentArity.ZeroOrMore,
            AllowMultipleArgumentsPerToken = true,
        };
        var keepAttachmentsOption = new Option<bool>("--keep-attachments")
        {
            Description = "Keep the PDF's embedded files. By default every attachment is removed " +
                "from the output (#1572). With this flag, text attachments (txt, csv, xml, html, " +
                "json, md) have the term cut out, nested PDFs are redacted with the same options, " +
                "and any other attachment is reported as NOT checked -- it may still contain the term.",
            DefaultValueFactory = _ => false,
        };
        var profileOption = new Option<string>("--profile")
        {
            Description = "Output profile (#1586). 'standard' (the default) removes the hidden " +
                "machinery a term scrub cannot make safe: all JavaScript, Launch/SubmitForm/" +
                "ImportData/GoToR/GoToE actions (internal navigation is kept), /PieceInfo, page " +
                "thumbnails, appearances of hidden annotations, content in optional-content " +
                "layers that are OFF by default, and the document /Info and XMP packet (keeping " +
                "the PDF/A and PDF/UA identification). Accessibility and navigation carriers -- " +
                "tooltips, /Alt, /ActualText, structure titles, field names, bookmark titles, " +
                "link targets -- are KEPT and term-scrubbed. " +
                "'maximum' adds: remove the whole value of every kept carrier, strip bookmarks, " +
                "link annotations, comments and field names, flatten forms and annotations, and " +
                "close the removed text's width (--fixed-marker: the line reflows). Standard keeps " +
                "the layout, so the removed text's width stays measurable. " +
                "THE MAXIMUM OUTPUT IS NO LONGER ACCESSIBLE OR INTERACTIVE.",
            DefaultValueFactory = _ => "standard",
        };
        profileOption.AcceptOnlyFromAmong("standard", "maximum");
        var progressOption = new Option<bool>("--progress")
        {
            Description = "Write page-based overall completion to stderr (0% through 100%).",
            DefaultValueFactory = _ => false,
        };

        var verboseOption = new Option<bool>("--verbose")
        {
            Description = "Print every per-line 'WIDTH NOT CLOSED' note. By default they are summarised in one line " +
                          "(count, pages, largest shift) after the notes about text that was not removed.",
            DefaultValueFactory = _ => false,
        };

        var command = new Command(
            "redact",
            "Remove text from a PDF (glyph-level removal; text extraction will not find it)")
        {
            inputArgument,
            outputArgument,
            textArgument,
            caseSensitiveOption,
            closeWidthOption,
            fixedMarkerOption,
            preserveLayoutOption,
            quantizeGapOption,
            passwordOption,
            allowDecryptOption,
            strictOption,
            allowLowConfidenceOption,
            noBoxOption,
            boxColorOption,
            ocrImageTextOption,
            flattenOcrOption,
            profileOption,
            overshootBoxOption,
            wholeWordOption,
            exactSeparatorsOption,
            matchClosedCompoundsOption,
            exactAccentsOption,
            matchWordFormsOption,
            carrierPolicyOption,
            keepAttachmentsOption,
            progressOption,
            verboseOption,
        };

        command.SetAction(parseResult =>
        {
            var input = parseResult.GetValue(inputArgument)!;
            var output = parseResult.GetValue(outputArgument)!;
            var text = parseResult.GetValue(textArgument)!;
            var noBox = parseResult.GetValue(noBoxOption);
            var boxColorSpec = parseResult.GetValue(boxColorOption);
            var flattenOcr = parseResult.GetValue(flattenOcrOption);
            var ocrImageText = parseResult.GetValue(ocrImageTextOption);
            var closeWidth = parseResult.GetValue(closeWidthOption);
            var overshootBox = parseResult.GetValue(overshootBoxOption);
            var fixedMarker = parseResult.GetValue(fixedMarkerOption);
            var quantizeGap = parseResult.GetValue(quantizeGapOption);
            var preserveLayout = parseResult.GetValue(preserveLayoutOption);
            var strict = parseResult.GetValue(strictOption);
            var allowLowConfidence = parseResult.GetValue(allowLowConfidenceOption);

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

            var keepAttachments = parseResult.GetValue(keepAttachmentsOption);
            if (flattenOcr &&
                (ocrImageText || noBox || boxColorSpec != null || closeWidth || overshootBox ||
                 fixedMarker || quantizeGap || preserveLayout || strict || allowLowConfidence || keepAttachments ||
                 parseResult.GetValue(exactSeparatorsOption) || parseResult.GetValue(matchClosedCompoundsOption) ||
                 parseResult.GetValue(exactAccentsOption) || parseResult.GetValue(matchWordFormsOption)))
            {
                Console.Error.WriteLine(
                    "--flatten-ocr cannot be combined with structural-redaction box, width, confidence, OCR-layer, attachment, separator-matching, accent-matching or word-forms options.");
                return 1;
            }

            var profileName = parseResult.GetValue(profileOption) ?? "standard";
            var profile = profileName == "maximum"
                ? Excise.Core.Redaction.RedactionProfile.Maximum
                : Excise.Core.Redaction.RedactionProfile.Standard;

            // An explicit --carrier-policy overrides only the carriers it names; every other
            // carrier keeps the PROFILE's mode. With no spec at all the request carries no
            // policy, and the handler uses the profile's whole policy. Passing the parse of an
            // empty spec list (all Strip) made `--profile maximum` run the Standard-strength
            // carrier policy (#2046).
            var carrierPolicySpecs = parseResult.GetValue(carrierPolicyOption) ?? Array.Empty<string>();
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
                var progressReporter = parseResult.GetValue(progressOption)
                    ? new PageProgressReporter(Console.Error)
                    : null;
                Action<int, int>? progress = progressReporter == null
                    ? null
                    : progressReporter.Report;
                var result = RedactCommandHandler.Execute(new RedactCommandRequest(
                    input.FullName,
                    output.FullName,
                    text,
                    parseResult.GetValue(caseSensitiveOption),
                    parseResult.GetValue(allowDecryptOption),
                    strict,
                    allowLowConfidence,
                    parseResult.GetValue(passwordOption),
                    closeWidth,
                    DrawBox: !noBox,
                    boxColor,
                    ocrImageText,
                    flattenOcr,
                    carrierPolicy,
                    parseResult.GetValue(wholeWordOption),
                    overshootBox,
                    fixedMarker,
                    keepAttachments,
                    profile,
                    quantizeGap,
                    preserveLayout,
                    ExactSeparators: parseResult.GetValue(exactSeparatorsOption),
                    MatchClosedCompounds: parseResult.GetValue(matchClosedCompoundsOption),
                    ExactAccents: parseResult.GetValue(exactAccentsOption),
                    MatchWordForms: parseResult.GetValue(matchWordFormsOption)),
                    progress);

                foreach (var diagnostic in result.Diagnostics)
                    Console.Error.WriteLine(diagnostic);

                if (result.Flattened)
                    Console.WriteLine($"Flattened and redacted {result.Count} OCR occurrence(s) of '{result.Text}'");
                else
                    // #1052: the rule that ran is part of the result. A user who
                    // does not know whether 'Lee' could have matched inside
                    // 'Sleeman' cannot reason about what was left behind.
                    Console.WriteLine(
                        $"Redacted {result.Count} occurrence(s) of '{result.Text}'" +
                        (result.WholeWord ? " (whole-word matching)" : "") +
                        (parseResult.GetValue(exactSeparatorsOption) ? " (exact separators)" : "") +
                        (parseResult.GetValue(matchClosedCompoundsOption) ? " (closed compounds matched)" : "") +
                        (parseResult.GetValue(exactAccentsOption) ? " (exact accents)" : "") +
                        (parseResult.GetValue(matchWordFormsOption) ? " (word forms matched)" : ""));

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
                PrintNotes(result.CarrierNotes, parseResult.GetValue(verboseOption), Console.Out);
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
        });

        return command;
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
