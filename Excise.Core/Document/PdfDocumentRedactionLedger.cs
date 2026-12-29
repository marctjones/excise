using Excise.Core.Primitives;
using Excise.Core.Redaction;

namespace Excise.Core.Document;

/// <summary>
/// What redaction removed WHOLE from this document instance, for the callers
/// that report it after the fact (#1572, #1574).
/// </summary>
/// <remarks>
/// <c>page.RedactArea</c> returns nothing, and its wholesale removals (every
/// attachment, the XFA form) happen before the caller's safety report runs.
/// Without this record that report could only count what was left, and it
/// used to print "none found" for attachments the area pass had just
/// deleted. The ledger lives as long as the in-memory document; it is never
/// saved.
/// </remarks>
internal sealed class PdfDocumentRedactionLedger
{
    private readonly List<AttachmentRedactionResult> _removedAttachments = new();
    private readonly List<string> _xfaRemovals = new();

    internal IReadOnlyList<AttachmentRedactionResult> RemovedAttachments => _removedAttachments;

    private readonly Dictionary<(object? File, string Location), AttachmentRedactionResult> _cutAttachments = [];

    /// <summary>
    /// #2758: the kept attachments a term was cut out of. The redacted copy's report reads them again, after
    /// the engine cleaned them, and would otherwise say that the term was not found.
    /// </summary>
    internal void RecordCutAttachments(IEnumerable<(PdfAttachmentGraph.Found File, AttachmentRedactionResult Result)> results)
    {
        foreach (var (file, result) in results)
            if (result.Disposition == AttachmentDisposition.KeptTermRemoved)
                _cutAttachments[KeyOf(file)] = result;
    }

    /// <summary><paramref name="result"/>, or what an earlier pass cut when this one found nothing left.</summary>
    internal AttachmentRedactionResult WithEarlierCut(PdfAttachmentGraph.Found file, AttachmentRedactionResult result) =>
        result.Disposition == AttachmentDisposition.KeptTermNotFound && _cutAttachments.TryGetValue(KeyOf(file), out var cut)
            ? cut with { SizeBytes = result.SizeBytes } : result;

    // The specification stays the same object when its stream is replaced.
    private static (object? File, string Location) KeyOf(PdfAttachmentGraph.Found file) =>
        ((object?)file.FileSpec ?? file.Payload, file.Location);

    internal IReadOnlyList<string> XfaRemovals => _xfaRemovals;

    internal void RecordRemovedAttachments(IEnumerable<AttachmentRedactionResult> removed)
        => _removedAttachments.AddRange(removed);

    /// <summary>
    /// #2277: the fields of a removed XFA form that drew another text than they stored. Read before the
    /// generated fields are flattened, and kept for every later term: by then nothing else ties the two.
    /// Held in memory only.
    /// </summary>
    internal List<RestatedFieldValue> RestatedXfaValues { get; } = [];

    internal void RecordXfaRemoval(string description) => _xfaRemovals.Add(description);

    /// <summary>
    /// Structure elements carrying <c>/Alt</c> or <c>/ActualText</c> that an
    /// AREA redaction could NOT check against the image(s) it blacked out
    /// (#1586) — no <c>/MCID</c> link, and no removed text to content-match
    /// against.
    /// </summary>
    /// <remarks>
    /// Recorded for the same reason the attachment rows are: the GUI calls the
    /// <c>void</c> <c>RedactArea</c> overload and DROPS the report, so without
    /// this the refusal is computed and thrown away and the redacted-copy
    /// dialog says clean over a carrier we know we could not check. Standard's
    /// contract for this carrier is "kept but REPORTED", and a report nobody
    /// receives is not one.
    /// </remarks>
    internal int UncheckableAlternateText { get; private set; }

    internal void RecordUncheckableAlternateText(int count)
    {
        if (count > UncheckableAlternateText) UncheckableAlternateText = count;
    }

    private readonly List<string> _widthNotes = new();

    /// <summary>
    /// Lines where a width-closing policy could not do what it promised
    /// (#1751) — the gap would reopen, or a line kept its old alignment. A user
    /// who asked for the width to be closed must not be handed a page that
    /// looks closed and is not, and the GUI drops the engine's report, so they
    /// are recorded here like the #1586 refusal above.
    /// </summary>
    internal IReadOnlyList<string> WidthNotes => _widthNotes;

    internal void RecordWidthNote(string note)
    {
        if (!_widthNotes.Contains(note)) _widthNotes.Add(note);
    }

    private readonly List<string> _markedLettersLeft = new();

    /// <summary>
    /// Pages where letters an area redaction covered are still drawn after it. Recorded here because the GUI
    /// drops the area report.
    /// </summary>
    internal IReadOnlyList<string> MarkedLettersLeft => _markedLettersLeft;

    internal void RecordMarkedLettersLeft(int page, int count) => _markedLettersLeft.Add(
        MessageText.Plural(nameof(Messages.MarkedCharactersStillOnPage_Other), count, page));

    private readonly List<int> _uncertainScanPages = new();

    /// <summary>
    /// The page of each redacted word of a scan whose searchable text doesn't fit the ink under it, so parts of the
    /// word may still be visible. Recorded here because the GUI drops the area report.
    /// </summary>
    internal IReadOnlyList<int> UncertainScanPages => _uncertainScanPages;

    internal void RecordUncertainScanWord(int page) => _uncertainScanPages.Add(page);

    /// <summary>One row for each page of <see cref="UncertainScanPages"/> after the first <paramref name="already"/>.</summary>
    internal IEnumerable<Excise.Core.Redaction.CarrierResult> UncertainScanRows(int already = 0) =>
        _uncertainScanPages.Skip(already).Distinct().Select(page => new Excise.Core.Redaction.CarrierResult(
            "scanned page", false, MessageText.Format(Messages.ScanTextBesideItsPicture, page)));

    private readonly List<Excise.Core.Redaction.CarrierResult> _annotationCutRefusals = new();

    /// <summary>
    /// #2045/#1753: structure-tree <c>/OBJR</c> items cut because they named an
    /// annotation a redaction took off its page (one over a redacted area, or
    /// sized to a redacted word). Recorded here because the scrubber runs
    /// below the report-building callers, and the GUI drops the report.
    /// </summary>
    internal int AnnotationStructureItemsCut { get; private set; }

    /// <summary>A removed annotation the object graph still reaches after the cut: its text is still in the file.</summary>
    internal IReadOnlyList<Excise.Core.Redaction.CarrierResult> AnnotationCutRefusals => _annotationCutRefusals;

    internal void RecordAnnotationCut(int cut, IEnumerable<Excise.Core.Redaction.CarrierResult> refusals)
    {
        AnnotationStructureItemsCut += cut;
        _annotationCutRefusals.AddRange(refusals);
    }

    private readonly List<Excise.Core.Redaction.CarrierResult> _fontScrubRefusals = new();

    /// <summary>
    /// #2066: a font an AREA redaction stopped drawing characters from that the
    /// #1920 edit could not take them out of. The GUI drops the area report,
    /// so they are recorded here for the redacted-copy dialog.
    /// </summary>
    internal IReadOnlyList<Excise.Core.Redaction.CarrierResult> FontScrubRefusals => _fontScrubRefusals;

    internal void RecordFontScrubRefusals(IEnumerable<Excise.Core.Redaction.CarrierResult> refusals)
    {
        // One row per font: area after area refuses the same font again.
        foreach (var refusal in refusals)
            if (!_fontScrubRefusals.Exists(r => r.Carrier == refusal.Carrier))
                _fontScrubRefusals.Add(refusal);
    }

    /// <summary>
    /// #1905: underlines, boxes and highlights an area redaction of a text
    /// selection removed because they were sized to the selected run.
    /// </summary>
    internal int DecorationsRemoved { get; private set; }

    internal void RecordDecorationsRemoved(int count) => DecorationsRemoved += count;

    /// <summary>
    /// #2142: images an area redaction removed WHOLE because it could not
    /// re-encode them with the area blacked out (DCT, JBIG2, JPX), including
    /// the part outside the area.
    /// </summary>
    internal int ImagesDroppedWhole { get; private set; }

    internal void RecordImagesDroppedWhole(int count) => ImagesDroppedWhole += count;

    /// <summary>Lines, shapes and shadings area redactions removed or cut.</summary>
    internal int DrawingsRemoved { get; private set; }

    internal void RecordDrawingsRemoved(int count) => DrawingsRemoved += count;

    private readonly List<Excise.Core.Redaction.CarrierResult> _drawingRefusals = new();

    /// <summary>What an area redaction left under a mark because it also paints elsewhere. The GUI drops the area report.</summary>
    internal IReadOnlyList<Excise.Core.Redaction.CarrierResult> DrawingRefusals => _drawingRefusals;

    internal void RecordDrawingRefusals(IEnumerable<Excise.Core.Redaction.CarrierResult> refusals) =>
        _drawingRefusals.AddRange(refusals.Except(_drawingRefusals).ToList());

    private readonly HashSet<PdfStream> _originals = new(ReferenceEqualityComparer.Instance);

    /// <summary>
    /// #2656: the pictures, forms and XFA packets area redactions replaced or removed. The redacted-copy
    /// report reads which of them the file still holds when it runs, after the last mark.
    /// </summary>
    internal IReadOnlyCollection<PdfStream> Originals => _originals;

    internal void RecordOriginals(IEnumerable<PdfStream>? originals) => _originals.UnionWith(originals ?? []);

    private readonly HashSet<PdfDictionary> _formattedFields = new(ReferenceEqualityComparer.Instance);

    /// <summary>
    /// #2059: dictionaries whose <c>/AA</c> held a format (<c>/F</c>) or
    /// keystroke (<c>/K</c>) action when the redaction profile removed it. The
    /// field's appearances may still show its value formatted ("$1,234.50"),
    /// and the term scrub of a later pass or term must still know it.
    /// </summary>
    internal bool HadFormatAction(PdfDictionary field) => _formattedFields.Contains(field);

    internal void RecordFormatAction(PdfDictionary field) => _formattedFields.Add(field);

    /// <summary>
    /// #2567: the fields and comments the running term redaction leaves alone, because the reviewer kept them.
    /// Null when no match of the term was kept. Set only while that term is redacted.
    /// </summary>
    internal KeptCarriers? Kept { get; set; }
}

public partial class PdfDocument
{
    internal PdfDocumentRedactionLedger RedactionLedger { get; } = new();

    /// <summary>
    /// #2662: give a redacted document an identifier of its own (§14.4). The source's links the copy to the
    /// original, and a program can have put readable text in it. A save derives any encryption key from
    /// the identifier it writes, so an encrypted copy still opens.
    /// </summary>
    internal void ReplaceFileId()
    {
        var id = new PdfString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(16), isHex: true);
        Trailer["ID"] = new PdfArray(id, id);
    }
}
