using System.CommandLine;

namespace Excise.Cli.Commands;

/// <summary>
/// The named arguments and options of <c>excise redact</c>. Building them is this type's job;
/// <see cref="RedactCommand.Create"/> only attaches them to the command.
/// </summary>
internal sealed class RedactCommandOptions
{
    internal Argument<FileInfo> Input { get; }
    internal Argument<FileInfo> Output { get; }
    internal Argument<string> Text { get; }
    internal Option<bool> CaseSensitive { get; }
    internal Option<bool> CloseWidth { get; }
    internal Option<bool> FixedMarker { get; }
    internal Option<bool> PreserveLayout { get; }
    internal Option<bool> QuantizeGap { get; }
    internal Option<string?> Password { get; }
    internal Option<bool> AllowDecrypt { get; }
    internal Option<bool> NoBox { get; }
    internal Option<string?> BoxColor { get; }
    internal Option<bool> OvershootBox { get; }
    internal Option<bool> WholeWord { get; }
    internal Option<bool> ExactSeparators { get; }
    internal Option<bool> MatchClosedCompounds { get; }
    internal Option<bool> MatchWordForms { get; }
    internal Option<bool> ExactAccents { get; }
    internal Option<string[]> CarrierPolicy { get; }
    internal Option<bool> KeepAttachments { get; }
    internal Option<string> Profile { get; }
    internal Option<bool> Progress { get; }
    internal Option<bool> Verbose { get; }

    private RedactCommandOptions(
        Argument<FileInfo> input, Argument<FileInfo> output, Argument<string> text,
        Option<bool> caseSensitive, Option<bool> closeWidth, Option<bool> fixedMarker,
        Option<bool> preserveLayout, Option<bool> quantizeGap, Option<string?> password,
        Option<bool> allowDecrypt, Option<bool> noBox, Option<string?> boxColor,
        Option<bool> overshootBox, Option<bool> wholeWord, Option<bool> exactSeparators,
        Option<bool> matchClosedCompounds, Option<bool> matchWordForms, Option<bool> exactAccents,
        Option<string[]> carrierPolicy, Option<bool> keepAttachments, Option<string> profile,
        Option<bool> progress, Option<bool> verbose)
    {
        Input = input; Output = output; Text = text;
        CaseSensitive = caseSensitive; CloseWidth = closeWidth; FixedMarker = fixedMarker;
        PreserveLayout = preserveLayout; QuantizeGap = quantizeGap; Password = password;
        AllowDecrypt = allowDecrypt; NoBox = noBox; BoxColor = boxColor;
        OvershootBox = overshootBox; WholeWord = wholeWord; ExactSeparators = exactSeparators;
        MatchClosedCompounds = matchClosedCompounds; MatchWordForms = matchWordForms;
        ExactAccents = exactAccents; CarrierPolicy = carrierPolicy; KeepAttachments = keepAttachments;
        Profile = profile; Progress = progress; Verbose = verbose;
    }

    internal static RedactCommandOptions Build()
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
            Description = "The user's or the owner's password for encrypted PDFs. The output is re-encrypted " +
                "with it by default (see --allow-decrypt).",
        };
        var allowDecryptOption = new Option<bool>("--allow-decrypt")
        {
            Description = "Write UNENCRYPTED output from an encrypted source. By default (#643) an " +
                "encrypted source is re-encrypted with the same algorithm and permissions (RC4 " +
                "sources are upgraded to AES-256) and the same password it was opened with; this " +
                "flag is the explicit opt-out that drops the protection instead.",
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
                "'<carrier>=<mode>', repeatable. Carriers: " + RedactCommand.CarrierNameList + ". " +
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

        return new RedactCommandOptions(
            inputArgument, outputArgument, textArgument, caseSensitiveOption, closeWidthOption,
            fixedMarkerOption, preserveLayoutOption, quantizeGapOption, passwordOption,
            allowDecryptOption, noBoxOption, boxColorOption, overshootBoxOption, wholeWordOption,
            exactSeparatorsOption, matchClosedCompoundsOption, matchWordFormsOption, exactAccentsOption,
            carrierPolicyOption, keepAttachmentsOption, profileOption, progressOption, verboseOption);
    }

    internal void Attach(Command command)
    {
        command.Arguments.Add(Input);
        command.Arguments.Add(Output);
        command.Arguments.Add(Text);
        command.Options.Add(CaseSensitive);
        command.Options.Add(CloseWidth);
        command.Options.Add(FixedMarker);
        command.Options.Add(PreserveLayout);
        command.Options.Add(QuantizeGap);
        command.Options.Add(Password);
        command.Options.Add(AllowDecrypt);
        command.Options.Add(NoBox);
        command.Options.Add(BoxColor);
        command.Options.Add(Profile);
        command.Options.Add(OvershootBox);
        command.Options.Add(WholeWord);
        command.Options.Add(ExactSeparators);
        command.Options.Add(MatchClosedCompounds);
        command.Options.Add(ExactAccents);
        command.Options.Add(MatchWordForms);
        command.Options.Add(CarrierPolicy);
        command.Options.Add(KeepAttachments);
        command.Options.Add(Progress);
        command.Options.Add(Verbose);
    }
}
