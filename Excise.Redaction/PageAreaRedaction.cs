using Excise.Attachments;
using Excise.Content;
using Excise.Content.Text;
using Excise.Core.Document;
using Excise.HiddenContent;
using Excise.Objects.Primitives;
using Excise.Redaction.Carriers;
using Excise.Redaction.Drawings;
using Excise.Redaction.Fields;
using Excise.Redaction.Glyphs;
using Excise.Redaction.Matching;
using Excise.Redaction.Pictures;

namespace Excise.Redaction;

/// <summary>
/// One pass that removes everything inside a list of areas from a page: a mark, all the marks of a page, or the
/// matches of a term. One area is a list of one, so every caller goes through the same steps.
/// </summary>
/// <param name="page">The page to rewrite.</param>
/// <param name="glyphAreas">What the text, annotation and carrier steps remove.</param>
/// <param name="imageAreas">
/// What the image step removes (#1195), one for each of <paramref name="glyphAreas"/>. They differ only for a term:
/// its text is matched by a thin centreline, and its images by the full box of the glyphs.
/// </param>
internal sealed class PageAreaRedaction(
    PdfPage page, IReadOnlyList<GlyphArea> glyphAreas, IReadOnlyList<PdfRectangle> imageAreas)
{
    private readonly List<GlyphArea> _glyphAreas = glyphAreas.Select(a => a with { Box = a.Box.Normalize() }).ToList();
    private readonly List<PdfRectangle> _markedAreas = glyphAreas.Select(a => a.Box.Normalize()).ToList();
    private readonly List<PdfRectangle> _imageAreas = imageAreas.Select(a => a.Normalize()).ToList();

    /// <summary>The page's content after flattening: the bounds and source bytes the later steps work from.</summary>
    private ContentStream _content = new([]);

    /// <summary>The operators the page will keep, as far as the steps have come.</summary>
    private IReadOnlyList<ContentOperator> _working = [];

    /// <summary>#2656: the XFA packets and forms this pass took out of the page, which the file may still use elsewhere.</summary>
    private List<PdfStream> _originals = [];

    public required GlyphRemovalStrategy Strategy { get; init; }

    public required WidthPolicy Width { get; init; }

    /// <summary>#1689: <see cref="RedactionOptions.EvenOutLetterShifts"/>.</summary>
    public bool EvenOutLetterShifts { get; init; }

    /// <summary>Strip /Info and XMP whole (#897). A term redaction does it by term instead, at its end.</summary>
    public bool ScrubDocumentCarriers { get; init; }

    public bool RemoveAttachments { get; init; }

    /// <summary>#1725: the marker is the area itself, not a box sized by the width policy.</summary>
    public bool MarkerIsArea { get; init; }

    /// <summary>#1753: each image area is a matched word, so decorations sized to it go.</summary>
    public bool RemoveWordDecorations { get; init; }

    /// <summary>#1905: those of the areas that are text selections, whose runs are words.</summary>
    public IReadOnlyList<PdfRectangle> TextRunAreas { get; init; } = [];

    /// <summary>
    /// The letters behind each image area when the areas are matched words: in a scan, the ink those letters stand
    /// for goes, not only what lies in their boxes. A dragged area has none and is blanked as it was drawn.
    /// </summary>
    public IReadOnlyList<IReadOnlyList<Letter>> AreaLetters { get; init; } = [];

    /// <summary>#1904: how far each area's marker moved with its re-anchored line, by the area's index.</summary>
    public IReadOnlyDictionary<int, (double Dx, double Dy)> MarkerShifts { get; private set; } =
        new Dictionary<int, (double Dx, double Dy)>();

    private ILookup<int, PdfRectangle>? _lineMarkers;

    /// <summary>The fixed-size markers of the text selection at <paramref name="index"/>, one for each of its lines.</summary>
    /// <param name="letters">The page's, before the redaction.</param>
    public IReadOnlyList<PdfRectangle> FixedMarkersOf(int index, IReadOnlyList<Letter> letters)
    {
        if (_lineMarkers?[index].ToList() is { Count: > 0 } markers) return markers;
        // Text of a form field or a comment is on no line of the page.
        var area = _glyphAreas[index];
        return TextSelectionEngine.GroupIntoLines(letters.Where(l => !string.IsNullOrWhiteSpace(l.Value) && Strategy.Selects(l, area)))
            .Where(line => line.Count > 0)
            .Select(line => RedactionBoxes.FixedMarkerBoxFor(RedactionBoxes.BoundingBoxOf(line), line)).ToList();
    }

    /// <summary>
    /// The steps, in order. The order matters: a step moved past another can leave text in the saved file or make the
    /// report wrong. The comments in the steps say why.
    /// </summary>
    public ImageRedactionCounts Run()
    {
        if (_glyphAreas.Count == 0) return default;

        RemoveDocumentCarriers();
        // A matched word is found by its middle, so only a marked area can reach into the next row.
        if (MarkerIsArea && Strategy == GlyphRemovalStrategy.AnyOverlap) KeepRowsBelow();
        ScrubAnnotationsAndStructure();

        // Tracked spans: untouched operators keep their original bytes when the
        // rewritten stream is written back (#1093).
        _content = page.GetContentStream(trackSourceSpans: true);
        FlattenForms();
        // No operators means no work, and building an empty content stream would
        // overwrite any (legal-but-empty) stream that was there.
        if (_content.Operators.Count == 0) return new ImageRedactionCounts(0, 0, _originals);

        var sharedCarriers = ScrubMarkedContent();
        _working = _content.Operators;
        var letters = page.Letters;
        // #1905: read before the glyph pass removes them.
        var runs = TextRunAreas.Count > 0 ? TextRunsIn(letters, GlyphArea.Of(TextRunAreas)) : [];
        var words = TextRunAreas.Count > 0 ? runs.Select(RedactionBoxes.BoundingBoxOf).ToList()
            : RemoveWordDecorations ? _imageAreas : [];
        var pictureAreas = PictureAreas(runs, letters);
        var ledger = RemoveGlyphs(letters);
        var decorations = RemoveWordDecorationsAt(words);
        var drawings = RemoveDrawings();
        MoveDecorations(ledger);
        var images = RemoveImages(pictureAreas);

        _originals.AddRange(drawings.ReleaseResources(ref _working));
        page.SetContentStream(_content.With(_working));
        if (MarkerIsArea && ledger != null)
            RecordMarkedLettersLeft(letters);

        return new ImageRedactionCounts(0, 0, _originals, sharedCarriers, decorations,
            drawings.Count, drawings.Refusals) + images;
    }

    private void KeepRowsBelow()
    {
        var areas = AreaText.Of(page, _glyphAreas.ConvertAll(a => a.Box));
        for (var i = 0; i < areas.Count; i++)
        {
            if (areas[i] == _glyphAreas[i].Box) continue;
            page.Document.RedactionLedger.TextAreas[(page.PageNumber, _glyphAreas[i].Box)] = areas[i];
            _glyphAreas[i] = areas[i];
        }
    }

    private void RemoveDocumentCarriers()
    {
        var document = page.Document;

        // #1572: refuse a portfolio BEFORE anything changes.
        if (RemoveAttachments)
            PdfAttachmentGraph.ThrowIfPortfolio(document);

        // #1547/#1574: an XFA packet restates the form's values — every page
        // of a form excise laid out, and every field of a static form — and
        // XFA viewers put them back on the page. Redacting the page while that
        // packet survives would be undone by the next viewer, so it goes
        // whatever the carrier scope. #2037 (decision 17): first, the AcroForm
        // widgets excise generated for the form are stamped into their pages
        // (every page, not only this one) and removed. That must precede every
        // read of this page's content below: the stamped value is then
        // ordinary page content the glyph pass removes, and no hidden or
        // duplicate widget elsewhere keeps a copy of it. The rows go on the
        // redaction ledger; RedactAreasWithReport reports them.
        _originals = RetainedOriginals.XfaPackets(document);   // #2656
        XfaFormRedaction.Remove(document);

        // #1572: an area has no term to test an attachment with, so every
        // attachment goes (idempotent across the passes of one redaction).
        if (RemoveAttachments && PdfAttachmentGraph.RemoveAll(document) is { Count: > 0 } removed)
            document.RedactionLedger.RecordRemovedAttachments(removed);

        // Positionless document-level carriers (#897). Idempotent — a batch
        // applies it once per mark — because the underlying operations are
        // removals of keys that may already be absent, and the #1507 PDF/A
        // identification is re-read from the packet this call itself wrote.
        //
        // Runs BEFORE the scrubbers below on purpose: #1499's per-widget
        // appearance decision reads PdfDocument.TargetsPdfA, which is answered
        // from the XMP this strip rewrites.
        if (ScrubDocumentCarriers)
            document.ScrubMetadataPreservingPdfAIdentity();
    }

    private void ScrubAnnotationsAndStructure()
    {
        // By the area as it was marked: a comment or a field isn't a line of text.
        foreach (var area in _markedAreas)
            InteractiveRedactionScrubber.ScrubArea(page, area);

        // Structure-tree carriers (#636). Must run BEFORE the content stream is
        // rewritten: it reads the page's original operators and letters to learn
        // which /MCID spans the areas cover and which words are about to vanish.
        // A tagged PDF restates the same text in /ActualText, /Alt and /E, and
        // those survive glyph removal untouched — leaving a document whose
        // glyphs are gone, whose text extraction reports clean, and whose
        // structure tree still spells out the redacted name to Acrobat and to
        // every screen reader.
        StructureTreeRedactionScrubber.ScrubAreas(page, _glyphAreas.Select(a => a.Box).ToList());
    }

    /// <summary>
    /// Flatten the Form XObjects that overlap an area (#355). Form content
    /// streams are invisible to the text and image steps, so a form drawing
    /// over an area would only be covered, not removed. Inlining the form into
    /// the page stream — and re-extracting letters from it — is what lets the
    /// glyph step find and delete that text. Idempotent: a second redaction
    /// sees no forms left.
    /// </summary>
    private void FlattenForms()
    {
        foreach (var area in _markedAreas)
        {
            if (_content.Operators.Count == 0) return;
            if (!FormXObjectFlattener.FlattenOverlapping(
                    page, _content.Operators, area, out var flattened, out var inlinedForms, _originals))
                continue;

            page.SetContentStream(_content.With(flattened));
            _content = page.GetContentStream(trackSourceSpans: true); // re-parse: bounds + letters now in page space
            // Drop the now-orphaned form objects so the writer can't re-emit
            // their content — flattening alone would leak the redacted text,
            // since the writer serializes every in-use object (no GC).
            FormXObjectFlattener.PruneInlinedForms(page, _content.Operators, inlinedForms);
        }
    }

    /// <summary>
    /// Inline marked-content carriers (#1182/#1185). /ActualText, /Alt, /E in a
    /// content-stream BDC/DP property list survive glyph removal — the
    /// structure-tree scrubber reaches only StructElem carriers, not the inline
    /// form. Runs BEFORE the glyph step, on the SAME operator list that still
    /// carries the glyph bounding boxes, so a carrier span is matched by the
    /// glyphs it ENCLOSES (/ActualText substitutes text that differs from the
    /// painted glyphs, so content-matching alone misses it). The dicts are
    /// mutated in place and flow through the glyph step into the written stream.
    /// </summary>
    /// <returns>The shared property lists that were left alone (#1599).</returns>
    private List<string> ScrubMarkedContent()
    {
        var shared = new List<string>();
        foreach (var area in _glyphAreas)
        {
            MarkedContentCarrierScrubber.Scrub(_content.Operators, page, area.Box, out var skipped);
            shared.AddRange(skipped);
        }
        return shared.Distinct().ToList();
    }

    /// <summary>
    /// #1905: the text each area covers, one run per line: the letters the
    /// glyph step removes from it, spaces aside, as <c>RedactText</c> takes one
    /// line of a match. The decorations sized to a run go too (#1753).
    /// </summary>
    private List<List<Letter>> TextRunsIn(IReadOnlyList<Letter> letters, IReadOnlyList<GlyphArea> areas)
        => areas
            .SelectMany(area => TextSelectionEngine.GroupIntoLines(letters.Where(l =>
                !string.IsNullOrWhiteSpace(l.Value) && Strategy.Selects(l, area))))
            .Where(line => line.Count > 0)
            .ToList();

    /// <summary>
    /// What the image step blanks: the areas, and for the words of a scan their ink. Read before anything is blanked
    /// or removed, so one word is not judged by what another left.
    /// </summary>
    /// <param name="runs">The text of the areas that are selections.</param>
    /// <param name="letters">The page's letters.</param>
    private List<PictureArea> PictureAreas(List<List<Letter>> runs, IReadOnlyList<Letter> letters)
    {
        var areas = _imageAreas.Select(a => new PictureArea([a], IsWord(a))).ToList();
        if (!_working.Any(op => ImageRedactor.ResolveImageStream(op, page) != null)) return areas;

        var scanText = new ScanText(page);
        for (var i = 0; i < AreaLetters.Count; i++)
            if (InkOf(AreaLetters[i]) is { } ink) areas[i] = new PictureArea(ink, IsWord: true);
        // A selection can be larger than its text, so it goes as well.
        areas.AddRange(runs.Select(InkOf).OfType<IReadOnlyList<PdfRectangle>>().Select(ink => new PictureArea(ink, IsWord: true)));
        return areas;

        IReadOnlyList<PdfRectangle>? InkOf(IReadOnlyList<Letter> word)
        {
            if (!scanText.Contains(word) || ScanWordInk.Find(page, _working, word, letters) is not { } area) return null;
            if (!area.IsCertain) page.Document.RedactionLedger.RecordUncertainScanWord(page.PageNumber);
            return area.Parts;
        }
    }

    /// <returns>Where the text that stays was moved to, or null when none was.</returns>
    private WidthClosureLedger? RemoveGlyphs(IReadOnlyList<Letter> letters)
    {
        if (letters.Count == 0) return null;

        var remover = new GlyphRemover
        {
            Width = Width,
            EvenOutLetterShifts = EvenOutLetterShifts,
            PageBox = page.CropBox,
            // #1725: a dragged area is its own marker. A text selection is as long as its text, so it isn't.
            MarkerOf = MarkerIsArea ? area => TextRunAreas.Contains(area) ? AreaMarker.FixedPerLine : AreaMarker.Area : null,
        };
        _working = remover.ProcessOperations(_working, letters, _glyphAreas, Strategy);

        // #1751: what the width policy could not do, on the ledger the safety report reads.
        foreach (var note in remover.WidthNotes)
            page.Document.RedactionLedger.RecordWidthNote($"page {page.PageNumber}, {note}");
        MarkerShifts = remover.MarkerShifts;
        _lineMarkers = remover.LineMarkers;
        return remover.Ledger;
    }

    /// <summary>#1753: remove the drawn and annotated decorations sized to one of <paramref name="words"/>.</summary>
    /// <returns>How many were removed.</returns>
    private int RemoveWordDecorationsAt(IReadOnlyList<PdfRectangle> words)
    {
        if (words.Count == 0) return 0;
        _working = WordDecorationRemover.Remove(_working, words, out var drawn);
        return drawn + InteractiveRedactionScrubber.RemoveWordSizedAnnotations(page, words);
    }

    /// <summary>Whether an area was made from words, not drawn by a person.</summary>
    private bool IsWord(PdfRectangle area) => !MarkerIsArea || TextRunAreas.Contains(area);

    /// <summary>
    /// Lines, shapes and shadings. Before <see cref="MoveDecorations"/>, because the areas are places on the page as it
    /// was. By the image areas, for the same reason as the images.
    /// </summary>
    private AreaDrawingRemover RemoveDrawings()
    {
        var remover = new AreaDrawingRemover(page);
        foreach (var area in _imageAreas)
            _working = remover.Remove(_working, area, IsWord(area));
        return remover;
    }

    /// <summary>#1906: what is left of the decorations follows the text it was drawn for.</summary>
    private void MoveDecorations(WidthClosureLedger? ledger)
    {
        if (ledger != null)
            _working = MovedTextDecorations.Shift(page, _working, ledger);
    }

    /// <summary>
    /// Image XObjects (#279, region-level #1195), by the image areas: the
    /// blackout covers a term's visible extent, not its thin centreline.
    /// </summary>
    private ImageRedactionCounts RemoveImages(List<PictureArea> areas)
    {
        var touched = new List<PdfStream>();
        _working = ImageRedactor.ProcessOperations(
            _working, page, areas, Strategy, out var removed, out var regionEdited, touched);
        ImageRedactor.PruneUnusedImageXObjects(page, _working);
        return new ImageRedactionCounts(regionEdited, removed, touched);
    }

    /// <summary>
    /// Count the page again after a pass that moved text: every letter the areas covered must be gone. Only the
    /// letters are counted, not where they are, because closing a gap moves them. What is left goes on the ledger.
    /// </summary>
    private void RecordMarkedLettersLeft(IReadOnlyList<Letter> before)
    {
        var allowed = new Dictionary<char, int>();
        foreach (var letter in before.Where(l => !InteractiveLetters.Is(l)
                     && !_glyphAreas.Any(area => Strategy.Selects(l, area))))
            foreach (var c in Characters(letter)) allowed[c] = allowed.GetValueOrDefault(c) + 1;
        var left = 0;
        foreach (var letter in page.Letters.Where(l => !InteractiveLetters.Is(l)))
            foreach (var c in Characters(letter))
            {
                var count = allowed.GetValueOrDefault(c);
                if (count > 0) allowed[c] = count - 1;
                else left++;
            }
        if (left > 0) page.Document.RedactionLedger.RecordMarkedLettersLeft(page.PageNumber, left);

        // Decomposed, so a ligature counts as the letters it stands for.
        static IEnumerable<char> Characters(Letter letter) =>
            (letter.Value.All(char.IsAscii) ? letter.Value : Decomposed(letter.Value)).Where(c => !char.IsWhiteSpace(c));

        static string Decomposed(string value)
        {
            try { return value.Normalize(System.Text.NormalizationForm.FormKD); }
            catch (ArgumentException) { return value; }   // an unpaired surrogate from a damaged font
        }
    }
}
