using Excise.Content.Text;
using Excise.Content.Text.Search;

namespace Excise.Redaction;

/// <summary>
/// How a redaction residue's per-character width is handled (#1187 surface for
/// #1045/#1145/#1189). Width is both a layout and a SECURITY decision: the
/// glyph-position / width de-redaction side channel is the research's top
/// unhardened gap, and each value trades differently against it. Read each
/// value's remarks for what it actually closes — none of them closes
/// everything, and two of them leave the content-stream advance intact.
/// </summary>
public enum WidthPolicy
{
    /// <summary>
    /// Keep each glyph's advance so surrounding layout does not reflow, but
    /// collapse the removed glyph to zero ink (#1045). The covering box is
    /// drawn to the removed run's exact extent, so the kept advance and the box
    /// both state the removed run's width (#1715: 91% of names recovered at
    /// rank 5). <see cref="OvershootPreserveLayout"/> keeps the same layout with
    /// a wider box where there is room for one.
    /// </summary>
    CollapsePreserveLayout,

    /// <summary>
    /// Close the gap the removed glyphs left, destroying the width residue
    /// channel at the cost of reflowing the line (#1145).
    /// </summary>
    CloseGap,

    /// <summary>
    /// As <see cref="CollapsePreserveLayout"/>, but draw the covering box WIDER
    /// than the removed run, up to a whole em, as far as the surviving
    /// neighbours on the line leave room (#1189). Within a line that is about a
    /// word space, so the box still shows roughly how wide the removed string
    /// was. Layout does not reflow. The default for
    /// <see cref="RedactionProfile.Standard"/> since 2026-10-10 (owner decision,
    /// Refs #1715): nothing on the page moves.
    /// </summary>
    /// <remarks>
    /// <para>⚠️ <b>The cost of the default, stated plainly:</b> the removed
    /// text's WIDTH is still recoverable by a determined analyst who has the
    /// font metrics. #1715 recovered 91% of names at rank 5 from that width
    /// under <see cref="CollapsePreserveLayout"/>; this policy blurs the box,
    /// not the content-stream advance. <see cref="FixedMarker"/>
    /// (<see cref="RedactionProfile.Maximum"/>, CLI <c>--profile maximum</c> or
    /// <c>--fixed-marker</c>) and <see cref="CloseGap"/> close that channel, at
    /// the cost of reflowing the line.</para>
    /// <para>
    /// ⚠️ <b>The file states the width exactly.</b> Preserving layout means the content stream still carries one
    /// <c>TJ</c> adjustment equal to the removed run's total advance
    /// (<c>OperandGlyphSplitter</c>), and that number is a direct measurement of
    /// the removed string's width to anyone who reads the file rather than looks
    /// at the page. <see cref="CloseGap"/> is what destroys that, at the
    /// cost of reflowing the line.</para>
    /// </remarks>
    OvershootPreserveLayout,

    /// <summary>
    /// Close the gap like <see cref="CloseGap"/> (destroying the content-stream
    /// width residue, not just the rendered one), AND draw a covering box of
    /// ONE CONTENT-INDEPENDENT SIZE at the mark — a fixed number of ems of the
    /// removed run's font size, never the removed run's actual width (#1755).
    /// Answers #1715 (91% of names recoverable at rank 5 via the width side
    /// channel; 0% once the gap is closed) and #1725 (no box at all is drawn
    /// today when the gap is closed, so a width-closed redaction is
    /// indistinguishable from an editing mistake) at the same time, rather
    /// than trading one for the other. The <see cref="RedactionProfile.Maximum"/>
    /// policy; the Standard default from #1715 until 2026-10-10, when the owner
    /// chose layout over it (see <see cref="OvershootPreserveLayout"/>).
    /// </summary>
    /// <remarks>
    /// <para><b>What "content-independent" means here.</b> Every redacted run
    /// on the same font size produces an IDENTICAL marker width, so the marker
    /// itself carries no information about how long the removed string was —
    /// unlike <see cref="OvershootPreserveLayout"/>'s box, which is rounded UP
    /// from the removed width and therefore still correlates with it, just more
    /// coarsely. Font size is not the secret; it is visible from the
    /// surrounding, unredacted text on the same line.</para>
    /// <para><b>The marker covers nothing that follows it</b> (#1725). The line
    /// keeps exactly the marker's width where the removed run was — one TJ
    /// number, the same for every removed string of that font size — and closes
    /// the rest, so the reflowed neighbour starts where the marker ends. A term
    /// split across runs is one area and keeps one marker's room
    /// (<c>WidthClosureLedger</c>).</para>
    /// <para><b>The line keeps its alignment</b> (#1904). A centred,
    /// right-aligned or justified line is re-anchored around the marker's
    /// room, as <see cref="CloseGap"/> re-anchors it, and the marker moves with
    /// its run, so neither the line's edge nor the marker's place states the
    /// removed width. An area redaction's marker is the caller's own rectangle
    /// and stays where it was drawn; there the line keeps its start and an
    /// aligned line's moved edge is reported.</para>
    /// </remarks>
    FixedMarker,

    /// <summary>
    /// Keep a gap where the removed run was, but ROUNDED UP to a whole em of its
    /// rendered size, so the layout states a bucket instead of the exact width
    /// (#1754); the rest of the line moves by the rounding difference, which is
    /// at most one em. Deterministic, not random: jitter is averaged away when
    /// the same term is redacted several times.
    /// </summary>
    /// <remarks>
    /// <para>A line with no room to grow before the next glyph on its baseline
    /// or the page edge has its gap closed fully instead, and that line is
    /// reported (<c>WIDTH NOT CLOSED</c>) — the secure fallback.</para>
    /// <para>Draws no covering box, like <see cref="CloseGap"/>: a box drawn to
    /// the removed run's extent would state the exact width this policy
    /// rounds away.</para>
    /// <para>⚠️ A bucket is still a measurement: rounding to one em leaves
    /// roughly 15× more dictionary candidates than an exact width (#1754), not
    /// none. <see cref="CloseGap"/> and <see cref="FixedMarker"/> state nothing.</para>
    /// </remarks>
    QuantizeGap,
}

/// <summary>
/// One place to see and set how redaction behaves (#1187). Every field here is
/// enforced by the <b>engine</b> (Excise.Core). The defaults reproduced the
/// pre-#1187 behaviour exactly until 2026-09-17, when
/// <see cref="KeepAttachments"/> made attachment removal the default (#1572),
/// and <see cref="Width"/> has been <see cref="WidthPolicy.OvershootPreserveLayout"/>
/// since 2026-10-10 (Refs #1715; <see cref="WidthPolicy.FixedMarker"/> from
/// 2026-09-27, and still under <see cref="RedactionProfile.Maximum"/>).
///
/// <para><b>Knobs NOT in this record, and why.</b> This type deliberately holds
/// only what Core can honour; a field Core would silently ignore is the
/// silent-fallback sin this project forbids. The remaining redaction knobs live
/// where they can actually execute:</para>
/// <list type="table">
///   <item><term>Scorched-earth carrier scrub</term><description>the engine-level
///   per-carrier surface SHIPPED with #1188 — see <see cref="Carriers"/> (scope)
///   and <see cref="CarrierPolicy"/> (mode).</description></item>
///   <item><term>Sub-3-char carrier match</term><description>the carrier policy's
///   3-character scrub floor is REPORTED, not configurable — a term below it is
///   surfaced in <see cref="RedactionReport.Carriers"/>. (Whole-word matching
///   IS here now: see <see cref="WholeWord"/>. The 2026-08-10 decision that
///   "word boundaries are not the fix" was about unmatched CARRIERS — the fix
///   there is to report them — and is compatible with #1052's explicit,
///   user-selected match rule for page content.)</description></item>
/// </list>
/// </summary>
public sealed record RedactionOptions
{
    /// <summary>Match the term case-sensitively. Default false. Enforced by: Core.</summary>
    public bool CaseSensitive { get; init; }

    /// <summary>
    /// Require the match to be bounded by a non-word character (or the start/end
    /// of the run) on both sides. Default false — substring matching, the #1000
    /// decision. Enforced by: Core.
    /// </summary>
    /// <remarks>
    /// <para>#1052. #1000 established that no single rule can be right:
    /// substring is correct for a case number inside a longer citation and
    /// wrong for <c>Lee</c> inside <c>Sleeman</c>. The tool must not guess —
    /// the person redacting knows which they mean — so the default stays
    /// substring and the strict reading is an explicit choice.</para>
    /// <para>⚠️ Whichever way this is set must be VISIBLE IN THE RESULT, not
    /// just at the moment of clicking: <see cref="RedactionReport.WholeWord"/>
    /// carries it. A user who does not know which rule ran cannot reason about
    /// what was left behind.</para>
    /// <para>The rule applies to page content AND to the document-level carrier
    /// scrub, together. #896 is the lesson: a safe option that existed only in
    /// one front end meant every other caller silently got the unsafe one.</para>
    /// </remarks>
    public bool WholeWord { get; init; }

    /// <summary>
    /// A hyphen and a space inside the term match each other, so <c>open source</c>
    /// also removes <c>open-source</c>, <c>open–source</c> and <c>open—source</c>, and
    /// <c>open-source</c> also removes <c>open source</c>. Default true. Enforced by: Core.
    /// </summary>
    /// <remarks>
    /// <para>The GUI search finds these spellings by default with the same rule
    /// (<see cref="Excise.Content.Text.SeparatorMatching"/>); what search shows,
    /// redaction must remove. Matching more spellings only removes more, so on is
    /// the safe default. Applies to page content and to every carrier scrubbed by
    /// term, together (#896). A term with no separator (<c>opensource</c>,
    /// <c>Anderson</c>) matches literally, also where a hyphen splits it at the end
    /// of a line (#1372).</para>
    /// </remarks>
    public bool MatchHyphenAsSpace { get; init; } = true;

    /// <summary>
    /// A separator inside the term also matches no separator: <c>open source</c>
    /// also removes <c>opensource</c>. Default false: it lets <c>pen nest</c> match
    /// inside <c>pennest</c>, so it is an explicit choice. Enforced by: Core.
    /// </summary>
    public bool MatchClosedCompounds { get; init; }

    /// <summary>
    /// Accents are ignored when matching the term: <c>cafe</c> also removes <c>café</c>
    /// and <c>CAFÉ</c> (with case-insensitive matching), <c>resume</c> removes
    /// <c>résumé</c>, and <c>café</c> also removes <c>cafe</c>: the term's own accents
    /// are ignored too. Default true. Enforced by: Core.
    /// </summary>
    /// <remarks>
    /// <para>Only the combining diacritical marks Latin, Greek and Cyrillic letters
    /// carry (U+0300–U+036F and its Extended, Supplement and Half Marks blocks) are
    /// ignored, whether stored precomposed or as a separate mark. The marks of Indic
    /// scripts, Thai, Japanese and Korean are part of the letter and always match
    /// exactly; Hebrew points and Arabic vowel marks are ignored whatever this says
    /// (#725). The GUI search finds the same spellings by default with the same rule
    /// (<see cref="Excise.Content.Text.MatchingKey"/>); what search shows, redaction must
    /// remove, and matching more spellings only removes more, so on is the safe
    /// default. Applies to page content and to every carrier scrubbed by term,
    /// together (#896).</para>
    /// </remarks>
    public bool IgnoreAccents { get; init; } = true;

    /// <summary>
    /// A one-word term also removes the whole words that are English forms of it:
    /// <c>goose</c> also removes <c>geese</c>, <c>Geese</c> and <c>GOOSE</c>; <c>burn</c> also
    /// removes <c>burnt</c>, <c>burns</c> and <c>burning</c>; <c>went</c> also removes <c>go</c>
    /// and <c>gone</c>. Default false. Enforced by: Core (#2067).
    /// </summary>
    /// <remarks>
    /// <para>Irregular forms come from a table and are exact; regular forms (-s, -es, -ed,
    /// -ing, -er, -est) come from suffix rules, which can over-match (<c>numb</c> also
    /// removes <c>number</c>, <c>man</c> the surname <c>Manning</c>). Forms match as whole words and in any case, whatever
    /// <see cref="CaseSensitive"/> and <see cref="WholeWord"/> say; the term itself still
    /// matches under them, so turning this on only ever removes more. A term with a space,
    /// a hyphen or punctuation in it matches as if this were off. English only. Applies to
    /// page content and to every carrier scrubbed by term, together (#896); the GUI search
    /// finds the same forms with the same rule.</para>
    /// </remarks>
    public bool MatchWordForms { get; init; }

    /// <summary>
    /// The rules a term is matched by: <see cref="CaseSensitive"/>, <see cref="WholeWord"/>, <see cref="MatchHyphenAsSpace"/>,
    /// <see cref="MatchClosedCompounds"/>, <see cref="IgnoreAccents"/> and <see cref="MatchWordForms"/>.
    /// </summary>
    internal Excise.Content.Text.MatchRules Rules => new(
        CaseSensitive, WholeWord,
        new Excise.Content.Text.SeparatorMatching(MatchHyphenAsSpace, MatchClosedCompounds, IgnoreAccents, WordForms: MatchWordForms));

    /// <summary><paramref name="term"/> under <see cref="Rules"/>.</summary>
    internal TermQuery QueryFor(string term) => new(term, Rules);

    /// <summary>Which glyph/image overlap rule selects content for removal.
    /// Default <see cref="GlyphRemovalStrategy.AnyOverlap"/>. Enforced by: Core.</summary>
    public GlyphRemovalStrategy Strategy { get; init; } = GlyphRemovalStrategy.AnyOverlap;

    /// <summary>How the removed glyphs' width residue is handled.
    /// Default <see cref="WidthPolicy.OvershootPreserveLayout"/>;
    /// <see cref="Maximum"/> sets <see cref="WidthPolicy.FixedMarker"/>.
    /// Enforced by: Core.</summary>
    /// <remarks>
    /// <para>The owner's decision of 2026-10-10 (Refs #1715): by default a
    /// redaction must not reflow, move or redraw anything else on the page. Each
    /// removed glyph keeps its advance, so no neighbour moves, and the covering
    /// box is rounded up to a whole em into the space beside it without
    /// covering surviving text (#1189).</para>
    /// <para>⚠️ <b>What this default does NOT protect:</b> the removed text's
    /// width shows roughly in the box and exactly in the content stream, and
    /// anyone with the font metrics can use it to narrow the candidates (#1715: 91% of
    /// names recovered at rank 5 from that width). To close it, use
    /// <see cref="RedactionProfile.Maximum"/> or set
    /// <see cref="WidthPolicy.FixedMarker"/> / <see cref="WidthPolicy.CloseGap"/>
    /// (CLI <c>--profile maximum</c>, <c>--fixed-marker</c>, <c>--close-width</c>);
    /// the line then reflows.</para>
    /// </remarks>
    public WidthPolicy Width { get; init; } = WidthPolicy.OvershootPreserveLayout;

    /// <summary>Draw the covering box over each redacted run or area (visual
    /// confirmation only — removal is what secures). Default true. Enforced by: Core.</summary>
    public bool DrawBox { get; init; } = true;

    /// <summary>Covering-box fill colour, RGB 0..1; null = black (#1158).
    /// Ignored when <see cref="DrawBox"/> is false. Enforced by: Core.</summary>
    public (double R, double G, double B)? BoxColor { get; init; }

    /// <summary>Also reach glyphs inside hidden optional-content layers.
    /// Default true. Enforced by: Core.</summary>
    public bool IncludeHiddenLayers { get; init; } = true;

    /// <summary>Scrub the document-level text carriers (/Info, XMP, outlines,
    /// annotation /Contents, link /URI). Default true. <b>Per-entry-point
    /// semantics</b>: <c>RedactText</c> scrubs BY TERM (#896); <c>RedactArea</c>
    /// strips positionless carriers WHOLESALE (#897) because it has no term —
    /// keeping only a PDF/A file's <c>pdfaid</c> identification, which is a
    /// conformance requirement and not a text carrier (#1507).
    /// Enforced by: Core.</summary>
    public bool ScrubDocumentCarriers { get; init; } = true;

    /// <summary>Which document-level text carriers the term scrub touches
    /// (#1188). Default <see cref="Excise.Redaction.RedactionCarriers.All"/> — the safe
    /// choice; disabling a carrier can leave the term in the document (turn one
    /// off only for the #1169 reveal-risk case). Enforced by: Core.</summary>
    public Excise.Redaction.RedactionCarriers Carriers { get; init; }
        = Excise.Redaction.RedactionCarriers.All;

    /// <summary>
    /// HOW each in-scope carrier is scrubbed (#1188/#1169): cut the term out
    /// (<see cref="Excise.Redaction.CarrierScrubMode.Strip"/>), drop the whole value it
    /// was found in, or change nothing and report the hit. By default link
    /// addresses, internal names and scripts go whole and the rest is cut.
    /// Enforced by: Core.
    /// </summary>
    /// <remarks>
    /// ⚠️ Orthogonal to <see cref="Carriers"/>: that says WHETHER a carrier is
    /// looked at, this says what happens when the term is there. A carrier that
    /// is off is not examined at all; a carrier set to
    /// <see cref="Excise.Redaction.CarrierScrubMode.ReportOnly"/> is examined, still
    /// holds the term, and says so in <see cref="RedactionReport.Carriers"/>.
    /// </remarks>
    public Excise.Redaction.CarrierScrubPolicy CarrierPolicy { get; init; }
        = Excise.Redaction.CarrierScrubPolicy.Default;

    /// <summary>
    /// Keep the document's embedded files instead of removing them. Default
    /// false: redacted output carries no attachments (#1572). Enforced by: Core.
    /// </summary>
    /// <remarks>
    /// <para><b>The default was flipped on 2026-09-17</b> (Marc's decision):
    /// before, only the GUI's redacted-copy flow removed attachments and
    /// <c>RedactText</c> removed just the ones whose name, description or
    /// content matched the term — so an attachment excise could not read (a
    /// spreadsheet, an image) always survived.</para>
    /// <para>With this set, kept attachments are still examined:
    /// text files (txt, csv, xml, html, json, md, or a <c>text/*</c> type) have
    /// the term cut out; nested PDFs are redacted with these same options, or
    /// the redaction is refused (<see cref="Excise.Attachments.AttachmentRedactionRefusedException"/>);
    /// anything else is reported as not checked, and
    /// <see cref="RedactionReport.IsCleanSuccess"/> is false.</para>
    /// <para>A PDF portfolio (<c>/Collection</c>) is refused when this is
    /// false (<see cref="Excise.Attachments.PdfPortfolioRedactionException"/>): its
    /// attachments are the documents.</para>
    /// </remarks>
    public bool KeepAttachments { get; init; }

    /// <summary>
    /// #1920: remove the glyphs, widths and /ToUnicode entries of the removed
    /// characters from the embedded fonts. Always on in both profiles; internal
    /// so a test can produce the same redaction without it and prove the font
    /// edit changes no rendered pixel and no extracted character.
    /// </summary>
    internal bool ScrubFontGlyphs { get; init; } = true;

    // ── #1586: output profile ───────────────────────────────────────────────

    /// <summary>
    /// Which output profile this run was asked for — a LABEL for the report,
    /// not something the engine branches on. Build options with
    /// <see cref="ForProfile"/>; the individual flags below are what actually
    /// runs, so a flag changed afterwards wins over the label.
    /// Default <see cref="RedactionProfile.Standard"/>. Enforced by: Core.
    /// </summary>
    public RedactionProfile Profile { get; init; } = RedactionProfile.Standard;

    /// <summary>
    /// Remove every JavaScript action — the document name tree,
    /// <c>/OpenAction</c>, and catalog/page/annotation/field <c>/A</c> and
    /// <c>/AA</c>, including <c>/JS</c> held as a STREAM — whether or not the
    /// term matches. Default true (#1586, #1581). Enforced by: Core.
    /// </summary>
    /// <remarks>
    /// Turning this off falls back to the TERM SCRUB, which reaches the same
    /// places but can only cut out the term it was given: a script that
    /// restates the redacted value in a form excise cannot match still ships.
    /// </remarks>
    public bool RemoveScripts { get; init; } = true;

    /// <summary>
    /// Remove every action whose effect reaches outside this document —
    /// <c>/Launch</c>, <c>/SubmitForm</c>, <c>/ImportData</c>, <c>/GoToR</c>,
    /// <c>/GoToE</c>. Internal <c>/GoTo</c> and <c>/Named</c> navigation is
    /// kept. Default true (#1586, #1581). Enforced by: Core.
    /// </summary>
    public bool RemoveExternalActions { get; init; } = true;

    /// <summary>
    /// Remove <c>/PieceInfo</c> private application data from the catalog and
    /// every page. Default true (#1586, #1583). Enforced by: Core.
    /// </summary>
    /// <remarks>
    /// A producer's private dictionary can hold anything, including a draft of
    /// the text on the page, and no consumer other than the producer can read
    /// it — so there is nothing to lose and no way to scrub it selectively.
    /// </remarks>
    public bool RemovePieceInfo { get; init; } = true;

    /// <summary>
    /// Remove each page's <c>/Thumb</c> thumbnail image. Default true (#1586).
    /// Enforced by: Core.
    /// </summary>
    /// <remarks>
    /// A thumbnail is a pre-rendered picture of the page BEFORE the redaction.
    /// Nothing regenerates it, so it survives as a small but complete image of
    /// what was removed.
    /// </remarks>
    public bool RemoveThumbnails { get; init; } = true;

    /// <summary>
    /// Remove content in optional-content groups that are OFF in the
    /// document's default configuration, and the groups themselves.
    /// Default true (#1586). Enforced by: Core.
    /// </summary>
    /// <remarks>
    /// ⚠️ <b>The most destructive Standard step on a real document.</b> A
    /// hidden layer is often a watermark, a print-only mark or an alternate
    /// language, and this deletes it. It is on by default because a layer that
    /// is invisible in the default view is fully extractable by any tool, so a
    /// reviewer who checked the page has not seen it — and
    /// <see cref="IncludeHiddenLayers"/> only redacts the TERM there.
    /// Every removal is counted in <see cref="RedactionReport.Removals"/>.
    /// </remarks>
    public bool RemoveHiddenLayerContent { get; init; } = true;

    /// <summary>
    /// Remove the appearance stream of any annotation or widget flagged Hidden
    /// or NoView. Default true (#1586, #1581). Enforced by: Core.
    /// </summary>
    /// <remarks>
    /// The appearance of an annotation nothing paints is text with no reader —
    /// the #1581 <c>widget-appearance</c> trap. Same class as a hidden layer.
    /// </remarks>
    public bool RemoveHiddenAnnotationAppearances { get; init; } = true;

    /// <summary>
    /// Strip the document <c>/Info</c> dictionary and the XMP <c>/Metadata</c>
    /// packet WHOLESALE instead of cutting the term out of them, keeping only
    /// the PDF/A and PDF/UA identifications (#1507/#1586). The metadata inside
    /// each JPEG or JPEG 2000 picture goes too (#1689, #2610). Default true.
    /// Enforced by: Core.
    /// </summary>
    /// <remarks>
    /// <para>This is what makes the library, CLI and batch paths match the GUI
    /// safe copy, which has always done the wholesale strip. It also closes the
    /// #1583 custom-<c>/Info</c>-key leak by construction: a targeted scrub has
    /// to know the key names, and a producer can invent any.</para>
    /// <para>⚠️ <b>Changes existing behaviour.</b> Before #1586, a
    /// <c>RedactText</c> run kept <c>/Title</c>, <c>/Author</c>, the XMP
    /// packet and every custom schema, minus the term. Set this false to get
    /// that back.</para>
    /// </remarks>
    public bool StripDocumentMetadata { get; init; } = true;

    /// <summary>
    /// Remove the certificate signatures and the certification a redacted copy can no longer carry: each
    /// signature with what its box shows, and for a certification the catalog
    /// <c>/Perms</c> DocMDP and UR3 signatures, the signature dictionaries they name, the
    /// <c>/Legal</c> attestation and the AppendOnly bit, each reported (#2042, the policy of
    /// #2024). Default true. Enforced by: Core.
    /// </summary>
    /// <remarks>
    /// excise rewrites the whole file, so the digest of a signature's <c>/ByteRange</c> can never
    /// verify again; a copy that kept <c>/Perms</c> would claim a certification it does not have
    /// and keep the signer's name and certificate chain. Read from this flag in both profiles,
    /// never from <see cref="Profile"/>. A signature field stays, empty; Maximum flattens it.
    /// </remarks>
    public bool RemoveVoidedCertification { get; init; } = true;

    // ── Maximum-only removals (off by default) ──────────────────────────────

    /// <summary>
    /// Remove the document outline (bookmarks) entirely. Default false;
    /// <see cref="RedactionProfile.Maximum"/> sets it. Enforced by: Core.
    /// </summary>
    public bool RemoveBookmarks { get; init; }

    /// <summary>
    /// Remove every Link annotation. Default false;
    /// <see cref="RedactionProfile.Maximum"/> sets it. Enforced by: Core.
    /// </summary>
    public bool RemoveLinkAnnotations { get; init; }

    /// <summary>
    /// Remove every markup/comment annotation (§12.5.6.2 — Text, Highlight,
    /// StrikeOut, FreeText, Stamp, Ink, Popup, …). Default false;
    /// <see cref="RedactionProfile.Maximum"/> sets it. Enforced by: Core.
    /// </summary>
    public bool RemoveMarkupAnnotations { get; init; }

    /// <summary>
    /// Remove AcroForm field names (<c>/T</c>) and tooltips (<c>/TU</c>).
    /// Default false; <see cref="RedactionProfile.Maximum"/> sets it.
    /// Enforced by: Core.
    /// </summary>
    /// <remarks>
    /// A field name is frequently a sentence ("Your name as printed on your
    /// passport") and is the last carrier a reviewer looks at. Removing it
    /// breaks form submission and screen-reader labelling, which is why this
    /// belongs to Maximum.
    /// </remarks>
    public bool RemoveFieldNames { get; init; }

    /// <summary>
    /// Flatten forms and annotations into page content, so no interactive
    /// object survives to carry text. A signature is removed, with the
    /// <c>/Perms</c> entry and the <c>/DSS</c> that name its signer (#1861).
    /// Default false; <see cref="RedactionProfile.Maximum"/> sets it. Enforced by: Core.
    /// </summary>
    public bool FlattenInteractiveContent { get; init; }

    /// <summary>
    /// Give the letters that remain in a redacted line even distances (#1689). Some programs shift each letter
    /// a little by a rule that depends on the whole line, the removed text included. Kerning in that line is
    /// lost too. It works with the policies that close the width, because the others keep every letter where
    /// it was. Default false; <see cref="RedactionProfile.Maximum"/> sets it. Enforced by: Core.
    /// </summary>
    public bool EvenOutLetterShifts { get; init; }

    /// <summary>The all-defaults options — the <see cref="RedactionProfile.Standard"/> profile.</summary>
    public static RedactionOptions Default { get; } = new();

    /// <summary>
    /// The options for <paramref name="profile"/>. Everything else keeps its
    /// default; use a <c>with</c> expression to adjust.
    /// </summary>
    public static RedactionOptions ForProfile(RedactionProfile profile) => profile switch
    {
        RedactionProfile.Maximum => Maximum,
        _ => Default,
    };

    /// <summary>
    /// <see cref="RedactionProfile.Maximum"/>: every Standard removal, plus
    /// remove-whole on each kept carrier, bookmarks / links / markup / field
    /// names stripped, forms and annotations flattened, and the removed text's
    /// width closed (<see cref="WidthPolicy.FixedMarker"/>: the line reflows).
    /// </summary>
    /// <remarks>
    /// The <see cref="CarrierPolicy"/> is <see cref="Excise.Redaction.CarrierScrubMode.RemoveWhole"/>
    /// on the carriers that are KEPT under Standard, and left at
    /// <see cref="Excise.Redaction.CarrierScrubMode.Strip"/> on the rest: <c>/Info</c>,
    /// XMP, JavaScript, embedded files and XFA are removed wholesale by the
    /// flags above, so asking for RemoveWhole there would only produce refusal
    /// rows (the XFA carrier refuses it by design) about carriers that are
    /// already gone.
    /// </remarks>
    public static RedactionOptions Maximum { get; } = new()
    {
        Profile = RedactionProfile.Maximum,
        // Stated, not inherited: Standard keeps the layout and leaves the width
        // measurable; Maximum closes it (Refs #1715).
        Width = WidthPolicy.FixedMarker,
        RemoveBookmarks = true,
        RemoveLinkAnnotations = true,
        RemoveMarkupAnnotations = true,
        RemoveFieldNames = true,
        FlattenInteractiveContent = true,
        EvenOutLetterShifts = true,
        CarrierPolicy = Excise.Redaction.CarrierScrubPolicy.Default.With(
            Excise.Redaction.RedactionCarriers.Outlines
            | Excise.Redaction.RedactionCarriers.Annotations
            | Excise.Redaction.RedactionCarriers.FormFields
            | Excise.Redaction.RedactionCarriers.StructTree
            | Excise.Redaction.RedactionCarriers.ActionUris
            | Excise.Redaction.RedactionCarriers.MarkedContent
            | Excise.Redaction.RedactionCarriers.PageLabels
            | Excise.Redaction.RedactionCarriers.NameTreeKeys
            | Excise.Redaction.RedactionCarriers.Signatures
            | Excise.Redaction.RedactionCarriers.OptionalContent
            | Excise.Redaction.RedactionCarriers.UnexecutedOperands,
            Excise.Redaction.CarrierScrubMode.RemoveWhole),
    };

    // #1755: FixedMarker closes the gap the same way CloseGap does (that is
    // what destroys the content-stream width residue); the two differ only in
    // what gets drawn at the mark.
    // #1754: QuantizeGap closes the exact width the same way and keeps a
    // rounded gap in its place; like CloseGap it draws no box.
    internal bool CloseWidth => Width is WidthPolicy.CloseGap or WidthPolicy.FixedMarker or WidthPolicy.QuantizeGap;

    internal bool FixedMarker => Width == WidthPolicy.FixedMarker;

    /// <summary>
    /// Whether these options remove the accessibility and interactive structure, which
    /// <see cref="RedactionReport.AccessibilityAndInteractivityRemoved"/> reports. Read from the
    /// flags, not from <see cref="Profile"/>, so a hand-built option set that does the same damage says so too.
    /// </summary>
    internal bool DestroysAccessibility =>
        FlattenInteractiveContent || RemoveFieldNames || RemoveBookmarks || RemoveLinkAnnotations || RemoveMarkupAnnotations;
}
