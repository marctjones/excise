using System.CommandLine;

namespace Excise.Cli.Commands;

/// <summary>
/// Output, encryption, covering box, carriers, profile and progress of
/// <c>excise redact</c>. Match flags are <see cref="RedactCommandMatchOptions"/>;
/// width flags are <see cref="RedactCommandWidthOptions"/>.
/// </summary>
internal static class RedactCommandOutputOptions
{
    internal static (
        Option<string?> Password,
        Option<bool> AllowDecrypt,
        Option<bool> NoBox,
        Option<string?> BoxColor,
        Option<string[]> CarrierPolicy,
        Option<bool> KeepAttachments,
        Option<string> Profile,
        Option<bool> Progress,
        Option<bool> Verbose) Build()
    {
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
                "component 0-255. Not with --no-box, --close-width or --quantize-gap, which draw no box.",
        };
        var carrierPolicyOption = new Option<string[]>("--carrier-policy")
        {
            Description = "How a document-level carrier holding the term is handled: " +
                "'<carrier>=<mode>', repeatable. Carriers: " + RedactCommand.CarrierNameList + ". " +
                "Modes: strip (cut the term out), remove-whole (drop the entire value), " +
                "report-only (change nothing and report it; refused where the profile removes the whole " +
                "carrier anyway: info, xmp, xfa and javascript always). " +
                "The default is remove-whole for link addresses, internal names and scripts, and strip " +
                "for the rest: stripping 'your' from https://www.irs.gov/your-account leaves a residue " +
                "that reveals the removed word (#1169).",
            Arity = ArgumentArity.ZeroOrMore,
            AllowMultipleArgumentsPerToken = true,
        };
        var keepAttachmentsOption = new Option<bool>("--keep-attachments")
        {
            Description = "Keep the PDF's embedded files. By default every attachment is removed " +
                "from the output (#1572). With this flag, text attachments (txt, csv, xml, html, " +
                "json, md) lose the term, and a whole entry where the rest of it would show the term; nested PDFs are redacted with the same options, " +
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
        return (passwordOption, allowDecryptOption, noBoxOption, boxColorOption, carrierPolicyOption,
            keepAttachmentsOption, profileOption, progressOption, verboseOption);
    }
}
