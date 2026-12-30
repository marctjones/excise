using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

using Excise.Unredact;

namespace Excise.Cli.Commands;

/// <summary>CLI JSON and human presentation for a typed unredact report.</summary>
internal static class UnredactCommandOutput
{
    /// <summary>Characters printed of each block of a scan's text.</summary>
    private const int MaxPrintedScanText = 80;

    /// <summary>Marks printed that nothing was recovered under. The rest are counted.</summary>
    private const int MaxPrintedEmptyMarks = 50;

    public static void Write(
        UnredactCommandOutcome outcome,
        bool json,
        TextWriter output,
        TextWriter error,
        UnredactCommandInput? input = null)
    {
        if (json)
        {
            output.WriteLine(CliJson.Serialize(
                Envelope(outcome, input),
                UnredactJsonContext.Default.UnredactJsonEnvelope));
            return;
        }

        if (outcome.Error != null)
        {
            error.WriteLine(outcome.Error);
            return;
        }

        WriteHuman(outcome.Report!, input?.GuessesShown ?? UnredactCommandInput.DefaultGuessesShown, output);
    }

    /// <summary>
    /// The heading for one class. The wording is the point: a reader has to be
    /// able to tell why two sections exist without consulting the docs.
    /// </summary>
    private static string Heading(RecoveryFindingClass c, int n) => c switch
    {
        // ⚠️ Says "not visible", NOT "where a redaction was applied". The
        // class covers text under a mark AND invisible text with no mark, and
        // the second has no redaction to have been applied — the earlier
        // wording asserted something untrue of half the section.
        RecoveryFindingClass.RedactionResidue =>
            $"✗ HIDDEN — text present in the file but not visible on the page ({n}):",
        RecoveryFindingClass.ContentCarrier =>
            $"✗ RESTATED — a carrier still holds page content ({n}):",
        RecoveryFindingClass.ScanText =>
            $"! TEXT OF SCANNED PAGES — every searchable scan has it. Words under a dark box in the picture are looked for; " +
            $"words covered in white or a light color are missed, so check that they are not in this text " +
            $"({n}, --json lists it in full):",
        _ =>
            $"· metadata and navigation — present in most documents, redacted or not ({n}):",
    };

    /// <summary>
    /// A one-line caveat when one carrier dominates a section — ranking
    /// without hiding, which is the whole design of #1669.
    ///
    /// <para>A scanned filing produced <b>191</b> render-mode-3 findings and
    /// another produced 13,686. Every one is real: the text IS invisible and
    /// extractable. But an OCR layer is how scanning works, and a reader who
    /// is not told that reads 191 lines as 191 redaction failures. Saying so
    /// costs one line and is the difference between a report and a dump.</para>
    ///
    /// <para>⚠️ Nothing is removed. The count stays in the heading and every
    /// finding is still printed — a caveat that suppressed its subject would
    /// be the silent-leak trade this design exists to refuse.</para>
    /// </summary>
    private static IEnumerable<string> Caveats(IReadOnlyList<UnredactCertainFinding> group)
    {
        var ocr = group.Count(f => f.HiddenBy.Contains("render mode 3", StringComparison.Ordinal));
        if (ocr > 0 && ocr >= group.Count / 2)
            yield return
                $"  ⓘ {ocr} of these are an invisible text layer (render mode 3). That is how a " +
                "SCANNED page carries its text, and on a document nobody redacted it is normal — " +
                "but it is also exactly how text is hidden deliberately, so it is reported.";
    }

    /// <summary>
    /// #1690 — what this report does NOT cover, in the reader's own terms.
    /// Built by the engine from the channels actually skipped; the CLI only
    /// prints it, so the wording cannot drift from the tier decision.
    /// </summary>
    private static void WriteLimitations(IReadOnlyList<string>? limitations, TextWriter output)
    {
        if (limitations is not { Count: > 0 }) return;
        output.WriteLine("  ⚠ NOT COVERED BY THIS REPORT:");
        foreach (var line in limitations)
            output.WriteLine($"    • {line}");
    }

    /// <summary>Text set letter below letter has a line break after each of them.</summary>
    private static string OneLine(string text) =>
        string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    private static string Shortened(string text) =>
        text.Length <= MaxPrintedScanText ? text : string.Concat(text.AsSpan(0, MaxPrintedScanText), "…");

    private static string CarrierLine(UnredactCertainFinding finding) =>
        $"  {Where(finding.Page, finding.Object, finding.Location)} " +
        $"[{finding.HiddenBy}]" +
        (finding.Proximity is null ? "" : $" [{finding.Proximity}]") +
        $": \"{OneLine(finding.Text)}\"";

    private static string Where(int page, int? obj, string? location)
    {
        var where = page > 0 ? $"page {page}" : "document";
        if (obj is { } n) where += $" obj {n}";
        if (!string.IsNullOrEmpty(location)) where += $" ({location})";
        return where;
    }

    private static string Letters(string missing)
    {
        const int Most = 12;
        return string.Join(' ', missing.Take(Most)) + (missing.Length > Most ? $" and {missing.Length - Most} more" : "");
    }

    private static void WriteHuman(UnredactReport report, int guessesShown, TextWriter output)
    {
        var quantification = report.Quantification;
        WriteRecoveryModel(report.Recovery, guessesShown, output);
        foreach (var reason in report.WordFilesNotRead ?? [])
            output.WriteLine($"  ⚠ no words from {reason}");

        // The all-clear must account for EVERY channel. The legacy Certain and
        // Residue lists predate #1587/#1592, and the channels added there report
        // only into the recovery model -- so this line printed the green tick
        // over a document whose redacted name the prior-revision channel had
        // just recovered. An all-clear that cannot see a channel is the exact
        // false reassurance this tool exists to remove.
        if (report.Restore is { } restore)
        {
            output.WriteLine(
                $"RESTORED → {restore.Path} — {restore.ItemsDrawn} item(s) drawn in place" +
                (restore.DocumentLevelItems > 0
                    ? $", {restore.DocumentLevelItems} document-level item(s) " +
                      (restore.SummaryIncluded ? "in a summary note" : "NOT included")
                    : ""));
            // ⚠️ #1644 — a lossy DRAWN layer must announce itself. The page's
            // font is WinAnsi and has no byte for CJK, Cyrillic, Greek or
            // U+0100+ Latin, so on those documents the reconstruction shows
            // substitutes. An artifact offered as evidence of what a redaction
            // leaked must not understate it quietly; the JSON and each
            // finding's annotation still carry the text verbatim.
            if (restore.UndrawableCharacters > 0)
                output.WriteLine(
                    $"  ⚠ {restore.UndrawableCharacters} character(s) could not be DRAWN with the " +
                    "page's own font and appear as '?'. The recovered text is intact in the JSON " +
                    "report and in each finding's annotation — only the drawn layer is lossy.");
            output.WriteLine(
                "  ⚠️ this file CONTAINS the recovered text by design, and is watermarked " +
                "as a reconstruction. Handle it as you would the unredacted original.");
            output.WriteLine();
        }

        var recovered = report.Recovery is { } model
            ? model.Linked.Concat(model.Unlinked).Concat(model.DocumentLevel).Count(f => !UnredactCommandHandler.IsLooseBreak(f.Channel, f.MarkId))
            : 0;
        if (report.Certain.Count == 0 && report.Residue.Count == 0 && recovered == 0
            && report.Comparison is not { HiddenInOther.Count: > 0 })
        {
            output.WriteLine(report.Present is { Count: > 0 }
                ? "✓ No recoverable text or measurable residue found (content listed below is present but was not decoded)."
                : "✓ No recoverable text or measurable residue found.");
        }
        else
        {
            output.WriteLine(
                $"QUANTIFICATION — {quantification.Findings} finding(s), " +
                $"{quantification.Recovered} RECOVERED (read from the file), " +
                $"{quantification.WidthResidueGaps} gap(s) whose width only allows guesses." +
                (quantification.ScanText > 0 ? $" {quantification.ScanText} are the searchable text of scanned pages." : "") +
                (quantification.Metadata > 0 ? $" {quantification.Metadata} are ordinary document metadata." : ""));
        }

        // ⚠️ #1690 — ADJACENT TO THE SCORE, and to the ALL-CLEAR above it,
        // which is the branch that matters most: a green tick over a document
        // whose only leak is under a deferred channel is precisely the false
        // reassurance this tool exists to remove. A footer would let a reader
        // stop at the tick.
        WriteLimitations(report.Limitations, output);

        if (report.Comparison is { } comparison) UnredactComparisonOutput.Write(comparison, output);
        WriteCertain(report.Certain, output);
        if (report.RedactedTermsInMetadata is { Count: > 0 } terms)
            output.WriteLine($"✗ The metadata still holds {string.Join(", ", terms.Select(term => $"\"{term}\""))}, which fits a redaction mark.");

        if (report.VisibleDuplicates is { Count: > 0 } duplicates)
        {
            output.WriteLine($"= VISIBLE DUPLICATES — carriers restating text the reader already sees ({duplicates.Count}):");
            foreach (var finding in duplicates)
                output.WriteLine(CarrierLine(finding));
        }

        if (report.Present is { Count: > 0 } present)
        {
            output.WriteLine($"! PRESENT — content not decoded, inspect it yourself ({present.Count}):");
            foreach (var finding in present)
            {
                output.WriteLine(
                    $"  {Where(finding.Page, finding.Object, finding.Location)} " +
                    $"[{finding.Carrier}]: {finding.Description}");
            }
        }

        WriteOrdinarySpaces(report.Residue, output);
    }

    private static void WriteCertain(IReadOnlyList<UnredactCertainFinding> findings, TextWriter output)
    {
        if (findings.Count == 0) return;

        // ⚠️ THE ONE LINE A READER ACTS ON. Counting only the classes that
        // indicate a failed redaction: "191 findings" on a scanned filing
        // and "31 findings" on the Manafort leak looked identical before
        // this, and only one of them is news.
        //
        // The exit code leaves ordinary metadata out as well (#1704), and the
        // text of a scan whose pictures were all checked (#1669).
        var meaningful = findings.Count(
            f => RecoveryFindingClassifier.IndicatesAFailedRedaction(f.Class));
        var scanText = findings.Count(f => f.Class == RecoveryFindingClass.ScanText);
        var furniture = findings.Count - meaningful - scanText;
        output.WriteLine(
            $"  → {meaningful} finding(s) indicate a failed redaction" +
            (furniture > 0 ? $"; {furniture} are ordinary document metadata" : "") +
            (scanText > 0 ? $"; {scanText} are the searchable text of scanned pages" : "") + ".");

        // #1669 — GROUPED BY WHAT IT INDICATES, loudest first.
        //
        // Ungrouped, this list buried its own answer. Measured on 57 clean
        // court filings: 28 reported something, and three quarters of that
        // was link /URI targets and XMP metadata — one document produced
        // 13,686 findings from its OCR layer. A reader cannot act on a list
        // where "the name under the black box" and "dc:creator" are the
        // same shape of line.
        //
        // ⚠️ Furniture is still PRINTED, below the line and labelled. #608
        // is a redacted term leaking into XMP; suppressing it would trade a
        // flood for a silent leak, which is the worse of the two.
        foreach (var group in findings.GroupBy(f => f.Class).OrderBy(g => (int)g.Key))
        {
            output.WriteLine(Heading(group.Key, group.Count()));
            if (group.Key == RecoveryFindingClass.ScanText)
            {
                // One searchable scan has pages of it, which would bury everything else.
                foreach (var finding in group)
                    output.WriteLine($"  page {finding.Page}: \"{Shortened(OneLine(finding.Text))}\"");
                continue;
            }
            foreach (var note in Caveats(group.ToList())) output.WriteLine(note);
            foreach (var finding in group)
            {
                if (finding.FromCarrier)
                {
                    output.WriteLine(CarrierLine(finding));
                    continue;
                }
                output.WriteLine(
                    $"  page {finding.Page} ({finding.X},{finding.Y}) " +
                    $"[{finding.HiddenBy}]: \"{OneLine(finding.Text)}\"");
            }
        }
    }

    /// <summary>#2753: named, so nobody wonders whether they were seen, and counted together so they bury nothing.</summary>
    private static void WriteOrdinarySpaces(IReadOnlyList<UnredactResidueFinding> findings, TextWriter output)
    {
        // The other gaps are marks, and are listed with their guesses.
        var spaces = findings.Where(finding => finding.Status == "no-box").ToList();
        if (spaces.Count == 0)
            return;
        output.WriteLine($"· {spaces.Count} wide space(s) that the page's layout explains, not counted (--json lists them):");
        foreach (var reason in spaces.GroupBy(space => space.OrdinarySpace).OrderByDescending(group => group.Count()))
            output.WriteLine($"  {reason.Count()} × {reason.Key}");
    }

    /// <summary>
    /// #1587 — the per-mark summary, printed FIRST and deliberately so. The
    /// finding lists below answer "what did we get"; this answers "out of how
    /// much", and a reader who sees only the former will overestimate the
    /// recovery every time.
    /// </summary>
    private static void WriteRecoveryModel(UnredactRecoveryModel? recovery, int guessesShown, TextWriter output)
    {
        if (recovery == null) return;

        if (recovery.Marks == 0)
        {
            output.WriteLine("MARKS — no redaction mark found (no box, /Redact annotation or emptied region).");
        }
        else
        {
            WriteMarks(recovery, guessesShown, output);
        }

        var scanText = recovery.Unlinked.Count(f => f.Class == RecoveryFindingClass.ScanText);
        if (scanText > 0)
            output.WriteLine($"  … plus {scanText} passage(s) of the searchable text of scanned pages, under no mark.");
        var unlinked = recovery.Unlinked.Count(f => f.Class is not (RecoveryFindingClass.ScanText or RecoveryFindingClass.DocumentFurniture));
        var metadata = recovery.Unlinked.Count - scanText - unlinked;
        if (metadata > 0)
            output.WriteLine($"  … plus {metadata} located finding(s) of ordinary metadata, such as links, under no mark.");
        if (unlinked > 0)
        {
            // Not an error and not noise: a carrier the redactor never scrubbed,
            // on a page where no box was drawn, is the commonest real leak.
            output.WriteLine(
                $"  … plus {unlinked} located finding(s) under NO mark " +
                "(a leak where nothing was redacted on the page).");
        }

        var documentLevel = recovery.DocumentLevel.Count(f => !UnredactCommandHandler.IsLooseBreak(f.Channel, f.MarkId));
        if (documentLevel > 0)
        {
            output.WriteLine(
                $"  … plus {documentLevel} document-level finding(s) with no page location.");
        }

        // #1689: these have no text that another part of the report would show.
        const int MostSpacing = 20;
        var spacing = recovery.Linked.Concat(recovery.Unlinked).Concat(recovery.DocumentLevel)
            .Where(f => f.Channel == RecoveryScanner.Channels.Spacing).ToList();
        if (spacing.Count > 0)
            output.WriteLine("  spacing on redacted lines:");
        foreach (var finding in spacing.Take(MostSpacing))
            output.WriteLine($"      {(finding.Page is { } page ? $"page {page}: " : "")}{finding.Carrier}");
        if (spacing.Count > MostSpacing)
            output.WriteLine($"      … and {spacing.Count - MostSpacing} more (--json lists them)");

        WriteBrokenText(recovery, output);

        output.WriteLine($"  channels run: {string.Join(", ", recovery.ChannelsRun)}");
        if (recovery.ChannelsSkipped.Count > 0)
        {
            // A DEFERRED channel's full reason is a sentence and a half, and it
            // is printed in full under NOT COVERED below. Repeating it here
            // pushed the coverage line past four hundred characters on an
            // ordinary form, which buries the channels skipped for some OTHER
            // reason — the ones this line exists to surface.
            output.WriteLine(
                "  ⚠ channels NOT run (this report does not cover them): " +
                string.Join(", ", recovery.ChannelsSkipped.Select(c =>
                    RecoveryChannelTiers.IsDeferred(c.Key)
                        ? $"{c.Key} (not checked by default — see NOT COVERED below)"
                        : $"{c.Key} ({c.Value})")));
        }

        output.WriteLine();
    }

    /// <summary>
    /// The marks in four parts, so that a word that only fits never stands beside one that was read. Read text comes
    /// first, then guesses, then what is there and was not read, then the marks with nothing.
    /// </summary>
    private static void WriteMarks(UnredactRecoveryModel recovery, int guessesShown, TextWriter output)
    {
        var parts = recovery.MarkSummaries.ToLookup(PartOf);
        output.WriteLine(
            $"MARKS — {recovery.Marks} redaction mark(s): " +
            $"{parts[MarkPart.Read].Count()} read from the file, " +
            $"{parts[MarkPart.Guesses].Count()} with guesses only, " +
            $"{parts[MarkPart.NotRead].Count()} with content that was not read, " +
            $"{parts[MarkPart.Nothing].Count()} with nothing found.");

        var readText = recovery.Linked.Where(f => f is { Confidence: "certain", Text: not null }).ToLookup(f => f.MarkId);
        Part(MarkPart.Read, "READ FROM THE FILE", mark =>
        {
            foreach (var text in readText[mark.Id].Select(f => $"\"{OneLine(f.Text!)}\" [{f.Carrier}]").Distinct())
                output.WriteLine($"        {text}");
            foreach (var passage in recovery.Linked.Where(f => f.MarkId != mark.Id && f.MarkIds?.Contains(mark.Id) == true))
                output.WriteLine($"        more of the text at {passage.MarkId}");
            WriteGuesses(mark, guessesShown, output);
        });
        Part(MarkPart.Guesses, "GUESSES (these words only fit; nothing was read)", mark =>
        {
            WriteGuesses(mark, guessesShown, output);
            WriteFit(mark.Fit, output);
        });
        Part(MarkPart.NotRead, "CONTENT LEFT, NOT READ", mark => WriteFit(mark.Fit, output));
        Part(MarkPart.Nothing, "NOTHING FOUND", mark => WriteFit(mark.Fit, output));

        void Part(MarkPart part, string title, Action<UnredactMarkSummary> writeDetails)
        {
            var marks = parts[part].ToList();
            if (marks.Count == 0)
                return;
            output.WriteLine($"  {title}: {marks.Count} of {recovery.Marks} mark(s)");
            // Some programs draw each letter as a filled shape, thousands of them.
            var most = part is MarkPart.Read or MarkPart.NotRead ? marks.Count : MaxPrintedEmptyMarks;
            foreach (var mark in marks.Take(most))
            {
                var symbol = part switch
                {
                    MarkPart.Guesses => "~",
                    MarkPart.Nothing => "✓",
                    // #1707: the redaction did not hold, also where what is left was not read.
                    _ => "✗",
                };
                output.WriteLine(
                    $"    {symbol} {mark.Id} page {mark.Page} [{mark.Kind}] " +
                    $"({mark.Rect[0]},{mark.Rect[1]})-({mark.Rect[2]},{mark.Rect[3]})" +
                    (mark.Label is { } label ? $" labeled \"{label}\"" : "") + $": {mark.Outcome}" +
                    (mark.Findings > 0 ? $" — {mark.Findings} finding(s), {mark.CertainFindings} certain" : ""));
                writeDetails(mark);
            }
            if (marks.Count > most)
                output.WriteLine($"    … and {marks.Count - most} more (--json lists them)");
        }
    }

    private enum MarkPart { Read, Guesses, NotRead, Nothing }

    private static MarkPart PartOf(UnredactMarkSummary mark) => mark.Outcome switch
    {
        "recovered" or "partially-recovered" => MarkPart.Read,
        "content-survives" => MarkPart.NotRead,
        // A gap that no word fits is still a gap.
        "candidates-only" => MarkPart.Guesses,
        _ => mark.Guesses == null ? MarkPart.Nothing : MarkPart.Guesses,
    };

    /// <summary>The words that fit one mark, each with a question mark, and below them those that more than the width speaks for.</summary>
    private static void WriteGuesses(UnredactMarkSummary mark, int shown, TextWriter output)
    {
        if (mark.Guesses is not { } guesses)
        {
            if (mark.Outcome == "candidates-only")
                output.WriteLine("        no word that was tested fits");
            return;
        }
        var words = guesses.Words.Take(shown).ToList();
        var more = guesses.Fitting - words.Count;
        output.WriteLine(
            $"        {guesses.Fitting}{(guesses.Tested > 0 ? $" of {guesses.Tested}" : "")} word(s) fit" +
            (words.Count == 0 ? "" : ": " + string.Join("  ", words.Select(WithSource)) + (more > 0 ? $"  +{more}" : "")));
        foreach (var word in words.Where(w => w.Strength > 1))
            output.WriteLine($"          {word.Word}: {string.Join(", ", word.Clues)}");
    }

    /// <summary>"Miller? (this file and 2 more)": a guess, and where its word was found.</summary>
    private static string WithSource(UnredactGuess guess) =>
        guess.Word + "?" +
        (guess.FoundIn == null ? "" : $" ({guess.FoundIn}{(guess.FoundInFiles > 1 ? $" and {guess.FoundInFiles - 1} more" : "")})");

    /// <summary>#1589: how much room there is, which is all there is to say about a mark that held.</summary>
    private static void WriteFit(UnredactMarkFit? fit, TextWriter output)
    {
        if (fit == null)
            return;
        var patterns = fit.PatternClasses.Count > 0 ? string.Join("; ", fit.PatternClasses) : "no named pattern fits";
        output.WriteLine(
            $"        room for {fit.MinCharacters}-{fit.MaxCharacters} characters; {patterns}" +
            $" ({fit.WidthPt}pt, {fit.WidthBasis})");
        if (fit.CandidatesConsidered > 0)
            output.WriteLine($"        the width narrows {fit.CandidatesConsidered} word(s) by {fit.BitsLeaked} bits: {fit.Confidence}");
        else if (fit.Note != null)
            output.WriteLine($"        {fit.Note}");
        if (fit.CandidatesNotMeasured > 0)
            output.WriteLine(
                $"        {fit.CandidatesNotMeasured} word(s) not tested: the font in the file has no width for {Letters(fit.MissingLetters)}");
    }

    /// <summary>Text a word was cut out of. The words are guesses, and the ones that fit a mark come first.</summary>
    private static void WriteBrokenText(UnredactRecoveryModel recovery, TextWriter output)
    {
        const int most = 20, mostWords = 8;
        var broken = recovery.Linked.Concat(recovery.DocumentLevel)
            .Where(f => f.Channel == RecoveryScanner.Channels.BrokenText).ToList();
        if (broken.Count == 0) return;

        output.WriteLine("  text that looks cut (guesses; links and scripts are broken in ordinary files too):");
        foreach (var finding in broken.Take(most))
        {
            var words = string.Join(", ", finding.Candidates.Take(mostWords).Select(word => word + "?"))
                + (finding.Candidates.Count > mostWords ? $" and {finding.Candidates.Count - mostWords} more" : "");
            output.WriteLine($"      {finding.Carrier}" + (finding switch
            {
                { MarkId: { } mark } => $": {words} fits mark {mark}",
                { Candidates.Count: > 0 } => $": may be {words}, which fits no mark",
                _ => "",
            }));
        }
        if (broken.Count > most)
            output.WriteLine($"      … and {broken.Count - most} more (--json lists them)");
    }

    private static UnredactJsonEnvelope Envelope(
        UnredactCommandOutcome outcome, UnredactCommandInput? input)
    {
        var assembly = typeof(UnredactCommandOutput).Assembly;
        var informational = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()
            ?.InformationalVersion;
        var version = informational ?? assembly.GetName().Version?.ToString() ?? "unknown";
        string? commit = null;
        var plus = version.IndexOf('+');
        if (plus >= 0 && plus < version.Length - 1)
        {
            commit = version[(plus + 1)..];
            version = version[..plus];
        }

        UnredactInputIdentity? identity = null;
        if (input != null && File.Exists(input.FilePath))
        {
            var bytes = File.ReadAllBytes(input.FilePath);
            identity = new UnredactInputIdentity(
                Path.GetFullPath(input.FilePath),
                bytes.LongLength,
                Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant());
        }
        else if (input != null)
        {
            identity = new UnredactInputIdentity(Path.GetFullPath(input.FilePath), 0, "");
        }

        UnredactOptionsIdentity? options = input == null ? null : new(
            input.Mode,
            input.DictionaryPath,
            input.Tolerance,
            input.MaxCandidates,
            input.RestorePath,
            input.IncludeVisibleCarriers,
            input.IncludeDeferred,
            input.FailOn ?? "any",
            input.WordFiles ?? [],
            input.ComparePath);

        var report = outcome.Report;
        if (report != null)
        {
            report = report with
            {
                Present = report.Present ?? Array.Empty<UnredactPresenceFinding>(),
                VisibleDuplicates = report.VisibleDuplicates ?? Array.Empty<UnredactCertainFinding>(),
                Limitations = report.Limitations ?? Array.Empty<string>(),
            };
        }

        return new UnredactJsonEnvelope(
            SchemaVersion: 1,
            Tool: new UnredactToolIdentity("excise", version, commit),
            Input: identity,
            RanAt: DateTimeOffset.Now.ToString("o"),
            Options: options,
            Report: report,
            Error: outcome.Error);
    }
}
