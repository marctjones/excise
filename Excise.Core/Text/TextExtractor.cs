using System.Linq;
using System.Text;
using System.Threading;
using Excise.Core.Content;
using Excise.Core.Document;
using Excise.Core.Fonts;
using Excise.Core.Graphics;
using Excise.Core.Primitives;
using Excise.Core.Redaction;

namespace Excise.Core.Text;

/// <summary>
/// Extracts text and letter information from PDF pages.
///
/// <para>This class owns no tokenizer and no state machine. It is a SINK over
/// <see cref="ContentStreamWalker"/> — the single content-stream walk — and its
/// whole job is the part that is genuinely extraction: turn each glyph the
/// walker reports into a <see cref="Letter"/>, carry the marked-content and
/// optional-content tagging that only extraction cares about, and descend into
/// form XObjects. Those three stay here: a letter is built from the walker's
/// glyph plus the tagging stacks this walk keeps, and a form is that same walk
/// nested, so a second owner would be a second walk. Field and annotation
/// letters are <see cref="FormAnnotationLetters"/>; nested-carrier reach is
/// <see cref="NestedCarrierReach"/>; RTL repair is
/// <see cref="BidiReorderer"/>. #992/#996.</para>
/// </summary>
public class TextExtractor
{
    internal readonly PdfPage _page;
    internal readonly byte[] _contentStream;

    // The walk. Created per extraction and kept afterwards so the annotation
    // and form-field passes — which run AFTER the page's content stream and
    // reach appearance streams that no `Do` points at — descend through the
    // same state machine rather than a second one.
    internal ContentStreamWalker? _walker;
    private readonly NestedCarrierReach _reach;
    private readonly FormAnnotationLetters _formLetters;

    internal readonly List<Letter> _letters = new();

    // Form XObject recursion: bounded depth plus cycle detection, so a form
    // that invokes itself (directly or through a ring) terminates. This is the
    // POLICY half of `Do`; the state half — /Matrix, /Resources, and restoring
    // everything afterwards per §8.10.1 — is ContentStreamWalker.RunNested.
    private readonly HashSet<PdfStream> _formXObjectStack = new();
    private int _formXObjectDepth;
    private const int MaxFormXObjectDepth = 64;
    private readonly List<PdfStream> _undecodableForms = new();

    // Content streams the page draws that are NOT form XObjects: a tiling
    // pattern cell (scn/SCN), a soft-mask group (gs /SMask /G), a Type3 glyph
    // procedure. Their glyphs never reach a page letter, so redaction can
    // neither match nor remove text they draw. Collected during the walk,
    // probed for text after it, and reported by redaction rather than left
    // in silence (CLAUDE.md rules 5 and 6).
    private readonly List<(PdfStream Stream, string Kind, PdfDictionary? Scope, PdfDictionary? ExtraResources)> _nestedCandidates = new();
    private readonly HashSet<PdfStream> _nestedSeen = new();
    private readonly HashSet<PdfDictionary> _type3FontsSeen = new();
    private PdfDictionary? _lastShowFont;
    private readonly List<NestedTextCarrier> _nestedTextCarriers = new();

    // Marked-content nesting depth of /OC spans that are hidden. Maintained in
    // lock-step with _optionalContentHiddenStack (BDC/BMC push, EMC pop) so the
    // per-glyph "am I inside any hidden span?" check is O(1) instead of a
    // per-letter LINQ Any() over the stack (#600).
    private readonly Stack<bool> _optionalContentHiddenStack = new();
    internal int _hiddenOptionalContentDepth;

    // Marked-content ID (/MCID) tracking for the accessibility MCID→letter
    // bridge (#776). Pushed/popped in lock-step with _optionalContentHiddenStack
    // (every BDC/BMC pushes, every EMC pops) so the nesting matches exactly.
    // Each entry is the EFFECTIVE MCID at that nesting level: a span carrying its
    // own /MCID sets it; a span without one inherits the enclosing level's value.
    // _currentMcid mirrors the top of the stack for O(1) per-glyph tagging.
    private readonly Stack<int?> _mcidStack = new();
    internal int? _currentMcid;

    // #2607: the outermost /ActualText span in force at each nesting level, in
    // lock-step with _mcidStack. The outer one replaces the inner one too
    // (§14.9.4). A letter keeps what its glyph says and points at the span.
    internal readonly Stack<ActualTextSpan?> _actualTextStack = new();
    internal ActualTextSpan? _currentActualText;

    // §14.6: "each sequence shall be entirely contained within a single content
    // stream". The stack depth at which the stream being walked began: its EMC
    // cannot close a span its invoker opened, and the spans it leaves open close
    // with it (#1894). The spans below stay in force, since a Do inside a hidden
    // span paints hidden.
    private int _markedContentFloor;

    // The same hidden flags with ONE stack across every Do, the way MuPDF and
    // Ghostscript paint: there a form's stray EMC closes its invoker's hidden span
    // and its unclosed hidden BDC hides the page text after it, while Poppler
    // follows the floor above. A letter is hidden only when both readings agree,
    // so a visible-only redaction never skips text some viewer paints (#1894).
    internal readonly Stack<bool> _unscopedHiddenStack = new();
    internal int _unscopedHiddenDepth;

    public TextExtractor(PdfPage page)
    {
        _page = page;
        _contentStream = page.GetContentStreamBytes();
        _reach = new NestedCarrierReach(page);
        _formLetters = new FormAnnotationLetters(this);
    }

    /// <summary>For <see cref="OnlyAsDrawn"/>: like the renderer, it passes over content that can't be decoded.</summary>
    internal static TextExtractor AsDrawn(PdfPage page)
    {
        page.TryGetContentStreamBytes(out var content, out _);
        return new TextExtractor(page, content) { OnlyAsDrawn = true };
    }

    private TextExtractor(PdfPage page, byte[] content)
    {
        _page = page;
        _contentStream = content;
        _reach = new NestedCarrierReach(page);
        _formLetters = new FormAnnotationLetters(this);
    }

    /// <summary>
    /// When true, AcroForm field values and FreeText annotation content
    /// (§12.5.6.6 — text drawn directly on the page via an annotation rather
    /// than a content-stream Tj, e.g. sticky-note-style comments left by
    /// Acrobat/Preview/Foxit) whose widget/rect is on this page are emitted
    /// as synthetic Letters in addition to the content-stream text. This
    /// makes both visible to search, text extraction, and — critically —
    /// redaction (#660: FreeText content was previously findable by nothing,
    /// a `RedactText` blind spot). Defaults to true; the only reason to turn
    /// it off is to inspect raw content-stream output for diagnostics.
    /// </summary>
    public bool IncludeFormFieldValues { get; set; } = true;

    /// <summary>
    /// Leaves out forms in layers that are off, reads right-to-left lines by place, and reads fields and notes as they are drawn: a value or a note's text that the appearance already
    /// draws, or draws otherwise, isn't given beside it, and hidden ones are left out. Not for redaction,
    /// which has to find all that the file holds.
    /// </summary>
    internal bool OnlyAsDrawn { get; private init; }

    /// <summary>
    /// Told the pen position and font of each glyph as it is read (#2621). A letter keeps only
    /// the font's resource name, which means nothing outside its own stream's resources.
    /// </summary>
    internal Action<double, double, PdfDictionary?>? FontObserver { get; init; }

    /// <summary>
    /// Form XObjects (appearance streams included) the last extraction reached
    /// but could not decode, so none of their text is in its letters (#1863).
    /// </summary>
    internal IReadOnlyList<PdfStream> UndecodableForms => _undecodableForms;

    /// <summary>
    /// Tiling-pattern cells, soft-mask groups and Type3 glyph procedures the
    /// last extraction found the page drawing that themselves draw text (or
    /// could not be decoded). None of that text is in its letters.
    /// </summary>
    internal IReadOnlyList<NestedTextCarrier> NestedTextCarriers => _nestedTextCarriers;

    /// <summary>
    /// Extract all letters from the page.
    /// </summary>
    /// <param name="cancellationToken">Cooperatively abandons a runaway
    /// extraction of hostile/huge input (#982), the twin of
    /// <see cref="Content.ContentStreamParser.Parse"/>'s (#346). Defaults to
    /// <c>default</c>, so existing callers are unchanged.</param>
    public IReadOnlyList<Letter> ExtractLetters(CancellationToken cancellationToken = default)
    {
        _letters.Clear();
        _undecodableForms.Clear();
        _nestedCandidates.Clear();
        _nestedSeen.Clear();
        _type3FontsSeen.Clear();
        _lastShowFont = null;
        _nestedTextCarriers.Clear();
        _reach.Reset();
        _reach.InPageSpace = true;
        ParseContentStream(cancellationToken);
        _reach.EndPageWalk();
        // Restore logical character order for RTL (Arabic/Hebrew) runs (#632).
        // Content streams usually carry RTL text in VISUAL order (reversed);
        // stream-order extraction would make a logical-order search string —
        // and therefore RedactText — silently miss the word. Applied only to
        // content-stream letters: the synthetic AcroForm/annotation letters
        // emitted below are laid out from logical-order source strings.
        // A line drawn in several pieces is read by where the letters stand (#2803).
        // Redaction uses the same letters, so Find and RedactText see the same order.
        BidiReorderer.ReorderByPlace(_letters);
        if (IncludeFormFieldValues)
        {
            _formLetters.EmitFormFieldLetters();
            _formLetters.EmitMarkupAnnotationLetters();
        }
        _reach.InPageSpace = false;
        ProbeNestedTextCarriers(cancellationToken);
        return _letters.AsReadOnly();
    }


    /// <summary>
    /// Extract plain text from the page.
    /// </summary>
    /// <param name="cancellationToken">See <see cref="ExtractLetters"/> (#982).</param>
    public string ExtractText(CancellationToken cancellationToken = default)
    {
        var letters = ExtractLetters(cancellationToken);
        var sb = new StringBuilder(letters.Count + 16); // most letters are 1 char (#600)
        foreach (var letter in ActualTextReading.Read(letters))
        {
            sb.Append(letter.Value);
        }
        return sb.ToString();
    }

    /// <summary>
    /// Extract words from the page. Words are sequences of letters
    /// separated by whitespace or large gaps.
    /// </summary>
    /// <param name="cancellationToken">See <see cref="ExtractLetters"/> (#982).</param>
    public IReadOnlyList<Word> ExtractWords(CancellationToken cancellationToken = default)
    {
        var letters = ExtractLetters(cancellationToken);
        return BuildWords(ActualTextReading.Read(letters));
    }

    internal static IReadOnlyList<Word> BuildWords(IReadOnlyList<Letter> letters)
    {
        if (letters.Count == 0)
            return Array.Empty<Word>();

        // #1047: a stack of overprinted copies of one glyph (faux bold) is one
        // letter of the word, so "Test" stamped three times per glyph reads
        // "Test", as MuPDF reads it, and search finds it. The page's letters
        // keep every stamp; only the words read the stack once.
        letters = OverprintedGlyphs.Representatives(letters);

        var words = new List<Word>();
        var currentWordLetters = new List<Letter>();

        // Threshold for word separation (in points)
        // Typical space width is ~3-4 points at 12pt font
        const double wordGapThreshold = 3.0;
        const double lineGapThreshold = 5.0;

        Letter? prevLetter = null;

        for (var index = 0; index < letters.Count; index++)
        {
            var letter = letters[index];
            bool startNewWord = false;

            if (prevLetter != null)
            {
                // #2008: measured in the frame of the line each glyph is written
                // along. An upright glyph's frame is its user-space box and
                // baseline, unchanged; a line a matrix turns would otherwise
                // break between every glyph, its baseline running along y.
                var (prevBox, prevBaseline) = TextSelectionEngine.LineFrame(prevLetter);
                var (box, baseline) = TextSelectionEngine.LineFrame(letter);

                // Check for line break
                var yDiff = Math.Abs(baseline - prevBaseline);
                if (TextSelectionEngine.DirectionChanges(prevLetter, letter) || yDiff > lineGapThreshold)
                {
                    startNewWord = true;
                }
                else
                {
                    // Check for horizontal gap
                    var gap = box.Left - prevBox.Right;
                    if (gap > wordGapThreshold || TextSelectionEngine.IsRightToLeftWordGap(letters, index))
                    {
                        startNewWord = true;
                    }
                }
            }

            // Check if letter is whitespace
            if (letter.Value.Length == 1 && char.IsWhiteSpace(letter.Value[0]))
            {
                // Don't add whitespace to words, but end current word
                if (currentWordLetters.Count > 0)
                {
                    words.Add(new Word(currentWordLetters.ToArray()));
                    currentWordLetters.Clear();
                }
                prevLetter = letter;
                continue;
            }

            if (startNewWord && currentWordLetters.Count > 0)
            {
                words.Add(new Word(currentWordLetters.ToArray()));
                currentWordLetters.Clear();
            }

            currentWordLetters.Add(letter);
            prevLetter = letter;
        }

        // Don't forget the last word
        if (currentWordLetters.Count > 0)
        {
            words.Add(new Word(currentWordLetters.ToArray()));
        }

        return words;
    }

    // ------------------------------------------------------------------
    // The walk. There is one, and it is ContentStreamWalker's (#992). What
    // follows is only the sink: what extraction does with each glyph, and the
    // two things extraction tracks that operator bounds do not — marked-content
    // tagging and optional-content visibility.
    // ------------------------------------------------------------------

    /// <summary>
    /// The walker's consumer. A STRUCT, dispatched through the walker's generic
    /// constraint, so the per-glyph callback on this — the extraction hot path
    /// #600 tuned — allocates nothing and devirtualizes. It holds two references
    /// and forwards; all accumulated state lives on the TextExtractor.
    /// </summary>
    private readonly struct LetterSink(TextExtractor owner, ContentStreamWalker walker)
        : IContentStreamSink
    {
        public void OnOperator(string name, List<PdfObject> operands)
        {
            owner._reach.NotePaintOperator(name, operands, walker);
            owner.ExecuteSinkOperator(name, operands, walker);
        }

        // The pixels are the renderer's business; extraction needs only that
        // they were skipped rather than tokenised, which the walker guarantees.
        // Where they land bounds a pattern that may fill an image mask (#2065).
        public void OnInlineImage(PdfDictionary imageParams, byte[] imageData) => owner._reach.NoteImagePaint(walker);

        // A Letter is per GLYPH, so the per-operator and per-string boundaries
        // carry no information here. ContentStreamParser is the sink that needs
        // them, to close an operator's bounding box.
        public void OnTextShowBegin() => owner.NoteType3Font(walker);
        public void OnStringBegin() { }
        public void OnStringEnd(int byteCount) { }
        public void OnTextShowEnd() { }
        public void OnTjAdjustment(double adjustment) { }
        public void OnUnexecutedOperands(string? keyword, List<PdfObject> operands) { }
        public void OnSkippedBytes(System.ReadOnlySpan<byte> skipped) { }

        public void OnGlyph(in WalkedGlyph glyph)
        {
            owner.AddLetter(in glyph);
            owner._reach.NoteGlyphPaint(in glyph, walker);
            owner.FontObserver?.Invoke(glyph.X, glyph.Y, walker.CurrentFont);
        }
    }

    internal ContentStreamWalker CreateWalker(byte[] content)
    {
        var walker = new ContentStreamWalker(content, _page);
        if (_page.Resources != null)
            walker.PushResources(_page.Resources);
        return walker;
    }

    /// <summary>
    /// #1098 — extract letters from an APPEARANCE stream (or any Form XObject
    /// content) that no page `Do` points at, using the appearance's OWN
    /// <paramref name="resources"/> so its fonts resolve. Positions are in the
    /// appearance's own coordinate space, which is exactly the space its glyph
    /// operators live in — so the redaction that follows needs no coordinate
    /// mapping (the whole reason #1098's fix is smaller than it looks). Reuses
    /// the same walker + LetterSink as the page walk; does NOT emit the synthetic
    /// AcroForm/annotation letters (those are the page's, not this stream's).
    /// </summary>
    public IReadOnlyList<Letter> ExtractLettersFrom(
        byte[] content, Primitives.PdfDictionary? resources, CancellationToken cancellationToken = default)
    {
        _letters.Clear();
        var walker = new ContentStreamWalker(content, _page);
        if (resources != null) walker.PushResources(resources);
        _walker = walker;
        var sink = new LetterSink(this, walker);
        walker.Walk(ref sink, cancellationToken);
        BidiReorderer.ReorderByPlace(_letters);
        return _letters.AsReadOnly();
    }

    private void ParseContentStream(CancellationToken cancellationToken)
    {
        var walker = CreateWalker(_contentStream);
        _walker = walker;
        var sink = new LetterSink(this, walker);
        walker.Walk(ref sink, cancellationToken);
    }

    /// <summary>
    /// One letter per glyph, from the numbers the walker computed. Nothing here
    /// re-derives geometry: the cell, the pen origin and the advance are the
    /// SAME values ContentStreamParser aggregates into operator bounds, which is
    /// what makes it structurally impossible for the two to disagree about where
    /// a glyph is (#833/#942/#980).
    /// </summary>
    private void AddLetter(in WalkedGlyph glyph)
    {
        // #2039: a widget appearance's glyph is the field's text, not page
        // content: it carries the "AcroForm:" font name redaction routes by, no
        // page operand offset, and no page structure MCID.
        var appearanceFont = _formLetters.AppearanceFontName;
        var letter = new Letter(
            // #1485: letters are retained for the document's lifetime, and a
            // per-page /ToUnicode map gives each page its own copy of every
            // one-char value. Share them; the value is unchanged.
            GlyphUnicodeDecoder.ShareSingleChar(glyph.Unicode),
            glyph.Cell,
            glyph.FontSize,
            appearanceFont ?? glyph.FontName,
            glyph.X,
            glyph.Y,
            glyph.Width,
            glyph.CharCode,
            glyph.ByteLength)
        {
            // O(1) counter kept in lock-step with _optionalContentHiddenStack;
            // equivalent to _optionalContentHiddenStack.Any(hidden => hidden)
            // without the per-letter enumeration (#600).
            IsInHiddenOptionalContent = _hiddenOptionalContentDepth > 0 && _unscopedHiddenDepth > 0,
            // §9.3.6, #1607. Mode 3 and 7 paint nothing, so this letter is
            // extractable text that never appeared on the page.
            TextRenderMode = glyph.TextRenderMode,
            IsCidFont = glyph.IsCidFont,
            IsVerticalWriting = glyph.IsVerticalWriting,
            // #2008: the direction a turned line runs along, for line grouping.
            BaselineAngle = glyph.BaselineAngle,
            // #2242: declared tracking after this glyph, for the copy word-gap rule.
            CharSpacingAfter = glyph.CharSpacingAlongAdvance,
            // #776: the innermost enclosing /MCID span, for the a11y bridge.
            MarkedContentId = appearanceFont == null ? _currentMcid : null,
            // #2041: which widget drew it, so redaction selects that field by
            // identity, wherever the glyph lands (outside /Rect, beyond /BBox).
            SourceWidget = appearanceFont == null ? null : _formLetters.AppearanceWidget,
            // #1091/#1092: where this glyph's code lives, for the operand rewrite.
            OperandByteOffset = appearanceFont == null ? glyph.OperandByteOffset : -1,
            TjElementIndex = appearanceFont == null ? glyph.TjElementIndex : -1,
            // #1091 advance compensation: the FULL §9.4.4 advance in TJ-number
            // units, so -sum over a removed run restores the exact pen movement
            // and following text does not shift. w0 alone misses the spacing
            // term (Tc + Tw), which a TJ number expresses as spacing·1000/Tfs
            // (Th cancels between the glyph advance and the TJ compensation).
            DisplacementThousandths = glyph.DisplacementThousandths
                + (glyph.FontSize > 1e-6 ? glyph.Spacing * 1000.0 / glyph.FontSize : 0)
        };
        if (_currentActualText is { } span)
        {
            letter.ActualText = span;
            span.LetterCount++;
        }
        _letters.Add(letter);
    }

    /// <summary>
    /// The operators extraction acts on beyond the glyph walk: <c>Do</c>, and
    /// the marked-content brackets. Everything else — the whole graphics and
    /// text state machine — the walker has already executed.
    /// </summary>
    private void ExecuteSinkOperator(string name, List<PdfObject> operands, ContentStreamWalker walker)
    {
        switch (name)
        {
            case "Do":
                if (operands.Count >= 1 && operands[0] is PdfName xObjectName)
                    ExecuteDo(xObjectName.Value, walker);
                break;

            case "BDC":
                var properties = SpanProperties(operands, walker);
                PushMarkedContentSpan(
                    IsHiddenOptionalContentSpan(operands, walker),
                    properties == null ? null : ReadMcid(properties),
                    properties == null ? null : ReadActualText(properties));
                break;

            case "BMC":
                PushMarkedContentSpan(hidden: false, spanMcid: null, actualText: null); // tag-only span carries no properties
                break;

            case "scn":
            case "SCN":
                // §8.7.3.1: a pattern colour names its pattern as the LAST operand.
                if (operands.Count >= 1 && operands[^1] is PdfName patternName &&
                    walker.ResolveResource("Pattern", patternName.Value) is PdfStream pattern &&
                    pattern.GetInt("PatternType", 0) == 1)
                {
                    NoteNestedCarrier(pattern, "tiling pattern", null, walker);
                    _reach.NotePatternColour(pattern, walker);
                }
                break;

            case "gs":
                if (operands.Count >= 1 && operands[0] is PdfName gsName &&
                    walker.ResolveResource("ExtGState", gsName.Value) is PdfDictionary gs &&
                    _page.Document.Resolve(gs.GetOptional("SMask") ?? PdfNull.Instance) is PdfDictionary smask &&
                    _page.Document.Resolve(smask.GetOptional("G") ?? PdfNull.Instance) is PdfStream group)
                {
                    NoteNestedCarrier(group, "soft-mask group", null, walker);
                    _reach.NoteSoftMaskGroup(group, walker);
                }
                break;

            case "EMC":
                if (_unscopedHiddenStack.Count > 0 && _unscopedHiddenStack.Pop())
                    _unscopedHiddenDepth--;
                if (_optionalContentHiddenStack.Count > _markedContentFloor)
                    PopMarkedContentSpan();
                break;
        }
    }

    private void PushMarkedContentSpan(bool hidden, int? spanMcid, string? actualText)
    {
        _optionalContentHiddenStack.Push(hidden);
        _unscopedHiddenStack.Push(hidden);
        if (hidden)
        {
            _hiddenOptionalContentDepth++;
            _unscopedHiddenDepth++;
        }
        PushMcid(spanMcid);
        _currentActualText ??= actualText == null ? null : new ActualTextSpan(actualText, _formLetters.AppearanceWidget);
        _actualTextStack.Push(_currentActualText);
    }

    private void PopMarkedContentSpan()
    {
        if (_optionalContentHiddenStack.Pop())
            _hiddenOptionalContentDepth--;
        PopMcid();
        _actualTextStack.Pop();
        _currentActualText = _actualTextStack.Count > 0 ? _actualTextStack.Peek() : null;
    }

    /// <summary>A Type3 font about to show glyphs: each glyph procedure is a nested carrier.</summary>
    private void NoteType3Font(ContentStreamWalker walker)
    {
        var font = walker.CurrentFont;
        if (font == null || ReferenceEquals(font, _lastShowFont)) return;
        _lastShowFont = font;
        _reach.ShowFontIsType3 = font.GetNameOrNull("Subtype") == "Type3";
        if (!_reach.ShowFontIsType3 || !_type3FontsSeen.Add(font)) return;
        if (_page.Document.Resolve(font.GetOptional("CharProcs") ?? PdfNull.Instance) is not PdfDictionary procs)
            return;
        // §9.6.5: a glyph procedure's resources are the font's /Resources.
        var fontResources = _page.Document.Resolve(font.GetOptional("Resources") ?? PdfNull.Instance) as PdfDictionary;
        foreach (var value in procs.Values)
            if (_page.Document.Resolve(value) is PdfStream proc)
            {
                NoteNestedCarrier(proc, "Type3 glyph procedure", fontResources, walker);
                _reach.NoteType3Procedure(proc, font);
            }
    }

    private void NoteNestedCarrier(PdfStream stream, string kind, PdfDictionary? extraResources, ContentStreamWalker walker)
    {
        if (_nestedSeen.Add(stream))
            _nestedCandidates.Add((stream, kind, walker.ActiveResources.FirstOrDefault(), extraResources));
    }

    /// <summary>
    /// Walk each nested carrier the page drew through the same walker and
    /// sink, keep only what it says (its letters never join the page's), and
    /// record those that draw text. A carrier found inside another is probed
    /// in turn; the form depth bound and cycle set apply as for <c>Do</c>.
    /// Geometry is not used: where a tiling cell repeats, or where a glyph
    /// procedure lands in glyph space, is not computed here.
    /// </summary>
    private void ProbeNestedTextCarriers(CancellationToken cancellationToken)
    {
        for (var i = 0; i < _nestedCandidates.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var (stream, kind, scope, extraResources) = _nestedCandidates[i];
            if (stream.IsFiltered && !stream.TryEnsureDecoded())
            {
                _nestedTextCarriers.Add(new NestedTextCarrier(stream, kind, extraResources ?? scope, null,
                    Reach: _reach.ReachOf(stream, drawn: null), Unread:
                    $"its /Filter {string.Join(" ", stream.Filters.Select(f => "/" + f))} could not be decoded" +
                    (stream.DecodeFailureReason is { } why ? $" ({why})" : "")));
                continue;
            }

            var walker = CreateWalker(Array.Empty<byte>());
            if (scope != null) walker.PushResources(scope);
            if (extraResources != null) walker.PushResources(extraResources);

            var start = _letters.Count;
            // Like an annotation appearance, a probed carrier starts outside
            // every marked-content span the page left open, and leaves none.
            var savedHidden = _hiddenOptionalContentDepth;
            var savedUnscoped = _unscopedHiddenDepth;
            var savedUnscopedCount = _unscopedHiddenStack.Count;
            var savedMcid = _currentMcid;
            var savedActualText = _currentActualText;
            _actualTextStack.Push(_currentActualText = null);
            _hiddenOptionalContentDepth = 0;
            _unscopedHiddenDepth = 0;
            string? unread = null;
            try
            {
                RunFormXObject(walker, stream, fromIdentityCtm: true);
            }
            catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex))
            {
                // A malformed carrier the page walk never entered must not
                // fail the page's extraction; it is reported unexamined.
                unread = $"it could not be read ({ex.Message})";
            }
            finally
            {
                while (_unscopedHiddenStack.Count > savedUnscopedCount)
                    _unscopedHiddenStack.Pop();
                _hiddenOptionalContentDepth = savedHidden;
                _unscopedHiddenDepth = savedUnscoped;
                _currentMcid = savedMcid;
                _actualTextStack.Pop();
                _currentActualText = savedActualText;
            }

            var drawn = _letters.GetRange(start, _letters.Count - start);
            _letters.RemoveRange(start, _letters.Count - start);
            BidiReorderer.ReorderByPlace(drawn);
            var text = string.Concat(drawn.Select(l => l.Value));
            if (unread != null)
                _nestedTextCarriers.Add(new NestedTextCarrier(stream, kind, extraResources ?? scope, null, unread,
                    _reach.ReachOf(stream, drawn: null)));
            else if (!string.IsNullOrWhiteSpace(text))
                _nestedTextCarriers.Add(new NestedTextCarrier(stream, kind, extraResources ?? scope, text,
                    Reach: _reach.ReachOf(stream, drawn)));
        }
    }

    private void ExecuteDo(string name, ContentStreamWalker walker)
    {
        if (_formXObjectDepth >= MaxFormXObjectDepth)
        {
            _reach.NoteUnwalkedPaint();
            return;
        }

        if (walker.ResolveXObject(name) is not PdfStream stream)
            return;
        if (stream.GetNameOrNull("Subtype") != "Form")
        {
            if (stream.GetNameOrNull("Subtype") == "Image")
                _reach.NoteImagePaint(walker);
            return;
        }

        if (!RunFormXObject(walker, stream, fromIdentityCtm: false))
            _reach.NoteUnwalkedPaint();
    }

    /// <summary>
    /// Walk a Form XObject's content through the same walker, bounded and
    /// cycle-checked. §8.10.1's <c>q &lt;Matrix&gt; cm … Q</c> semantics —
    /// concatenating /Matrix, bringing /Resources into scope, and restoring all
    /// graphics and text state afterwards — belong to the walker; the depth
    /// bound and the cycle set are policy and belong here.
    /// </summary>
    /// <param name="matrixOverride">The form-to-page transform to use in place
    /// of the stream's own <c>/Matrix</c>: an annotation appearance's
    /// Algorithm 8.1 <c>Matrix × A</c>, which already contains it.</param>
    /// <returns>False when the form was not walked (too deep, undecodable, or a cycle).</returns>
    internal bool RunFormXObject(ContentStreamWalker walker, PdfStream stream, bool fromIdentityCtm,
        double[]? matrixOverride = null)
    {
        if (_formXObjectDepth >= MaxFormXObjectDepth)
            return false;
        if (OnlyAsDrawn && !Document.OptionalContentVisibility.IsVisibleByDefault(_page.Document, stream.GetOptional("OC")))
            return true;

        // #1863: a form whose /Filter cannot be decoded is skipped and
        // recorded, never walked: redaction reports it instead of aborting.
        if (stream.IsFiltered && !stream.TryEnsureDecoded())
        {
            _undecodableForms.Add(stream);
            return false;
        }

        if (!_formXObjectStack.Add(stream))
            return false;

        _formXObjectDepth++;
        var invokerFloor = _markedContentFloor;
        _markedContentFloor = _optionalContentHiddenStack.Count;
        // §8.10.1: the form's graphics state, a pattern colour it sets
        // included, is discarded when it returns (#2065).
        var invokerPatterns = _reach.PaintingPatternCount;
        try
        {
            PdfDictionary? resources = null;
            var resourcesObj = stream.GetOptional("Resources");
            if (resourcesObj != null)
                resources = _page.Document.Resolve(resourcesObj) as PdfDictionary;

            var matrix = matrixOverride
                ?? (TryReadMatrix(stream.GetOptional("Matrix"), out var m)
                    ? new[] { m.a, m.b, m.c, m.d, m.e, m.f }
                    : null);

            var sink = new LetterSink(this, walker);
            walker.RunNested(stream.DecodedData, resources, matrix, fromIdentityCtm, ref sink);
        }
        finally
        {
            while (_optionalContentHiddenStack.Count > _markedContentFloor)
                PopMarkedContentSpan();
            _markedContentFloor = invokerFloor;
            _formXObjectDepth--;
            _formXObjectStack.Remove(stream);
            _reach.TrimPaintingPatterns(invokerPatterns);
        }
        return true;
    }

    // Push the effective MCID for a newly-opened marked-content span (#776):
    // its own /MCID when it has one, else it inherits the enclosing level's so
    // nested untagged spans (e.g. a /OC toggle inside a tagged paragraph) do not
    // orphan the glyphs from their structure element.
    private void PushMcid(int? spanMcid)
    {
        int? effective = spanMcid ?? _currentMcid;
        _mcidStack.Push(effective);
        _currentMcid = effective;
    }

    private void PopMcid()
    {
        if (_mcidStack.Count > 0)
            _mcidStack.Pop();
        _currentMcid = _mcidStack.Count > 0 ? _mcidStack.Peek() : null;
    }

    /// <summary>
    /// A BDC span's property list: an inline dictionary
    /// (<c>/Span &lt;&lt;/MCID 3&gt;&gt; BDC</c>) or from a named /Properties
    /// entry (<c>/Span /P1 BDC</c>, §14.6.2). Read from the PARSED dictionary
    /// operand — until #996 extraction skipped dictionaries entirely and had to
    /// scan the raw bytes of the skipped span for "/MCID" instead.
    /// </summary>
    private PdfDictionary? SpanProperties(List<PdfObject> operands, ContentStreamWalker walker)
    {
        if (operands.Count < 2)
            return null;

        if (operands[1] is PdfDictionary inlineProperties)
            return inlineProperties;

        if (operands[1] is not PdfName propertyName)
            return null;

        foreach (var resources in walker.ActiveResources)
        {
            var propertiesObj = resources.GetOptional("Properties");
            if (propertiesObj == null)
                continue;
            if (_page.Document.Resolve(propertiesObj) is not PdfDictionary properties)
                continue;
            var propObj = properties.GetOptional(propertyName.Value);
            if (propObj == null)
                continue;
            if (_page.Document.Resolve(propObj) is PdfDictionary propDict)
                return propDict;
        }

        return null;
    }

    private int? ReadMcid(PdfDictionary dict) =>
        dict.GetOptional("MCID") is { } mcidObj &&
        _page.Document.Resolve(mcidObj) is PdfInteger mcid
            ? (int)mcid.Value
            : null;

    private string? ReadActualText(PdfDictionary dict) =>
        dict.GetOptional("ActualText") is { } text && _page.Document.Resolve(text) is PdfString s
            ? s.Value
            : null;

    /// <summary>
    /// True when this BDC opens an <c>/OC</c> span whose optional-content group
    /// is OFF in the default configuration. Resolved through the shared
    /// <see cref="Document.OptionalContentVisibility"/> so extraction agrees
    /// with the renderer about hidden layers — OCG (reference-based
    /// OFF/ON/BaseState), OCMD (/P policy and /VE And/Or/Not expressions) and
    /// nested /OC alike. See issue #336. The property object is passed
    /// UN-resolved so reference identity survives for /OFF and /ON matching.
    /// </summary>
    private bool IsHiddenOptionalContentSpan(List<PdfObject> operands, ContentStreamWalker walker)
    {
        if (operands.Count < 2)
            return false;

        if (operands[0] is not PdfName tag || tag.Value != "OC")
            return false;

        if (operands[1] is not PdfName propertyName)
            return false;

        foreach (var resources in walker.ActiveResources)
        {
            var propertiesObj = resources.GetOptional("Properties");
            if (propertiesObj == null)
                continue;

            if (_page.Document.Resolve(propertiesObj) is not PdfDictionary properties)
                continue;

            var propertyObj = properties.GetOptional(propertyName.Value);
            if (propertyObj == null)
                continue;

            if (!Document.OptionalContentVisibility.IsVisibleByDefault(_page.Document, propertyObj))
                return true;
        }

        return false;
    }

    private static bool TryReadMatrix(PdfObject? matrixObj, out (double a, double b, double c, double d, double e, double f) matrix)
    {
        matrix = (1, 0, 0, 1, 0, 0);
        if (matrixObj is not PdfArray array || array.Count < 6)
            return false;

        if (!TryNumber(array[0], out var a) ||
            !TryNumber(array[1], out var b) ||
            !TryNumber(array[2], out var c) ||
            !TryNumber(array[3], out var d) ||
            !TryNumber(array[4], out var e) ||
            !TryNumber(array[5], out var f))
        {
            return false;
        }

        matrix = (a, b, c, d, e, f);
        return true;
    }

    private static bool TryNumber(PdfObject? obj, out double v)
    {
        switch (obj)
        {
            case PdfInteger i: v = i.Value; return true;
            case PdfReal r: v = r.Value; return true;
            default: v = 0; return false;
        }
    }

}

/// <summary>
/// A content stream a page draws that is not a form XObject (a tiling pattern
/// cell, a soft-mask group, a Type3 glyph procedure) and that itself draws
/// text. Extraction does not make its glyphs page letters, so the page's glyph
/// pass can neither match nor remove them: a term redaction rewrites the
/// carrier's own stream, and what it cannot rewrite is reported.
/// </summary>
/// <param name="Stream">The carrier's own content stream.</param>
/// <param name="Kind">"tiling pattern", "soft-mask group" or "Type3 glyph procedure".</param>
/// <param name="Resources">What its names resolve through when it has no
/// <c>/Resources</c> of its own: a Type3 font's, else those in scope where it was drawn.</param>
/// <param name="Text">What it draws, in logical order; null when it could not be read.</param>
/// <param name="Unread">Why it could not be read, when <paramref name="Text"/> is null.</param>
/// <param name="Reach">#2065: a page-space rectangle the carrier's text cannot
/// fall outside, from where the page used it; null when no such bound could be
/// computed, which an area redaction must read as "anywhere on the page".</param>
internal sealed record NestedTextCarrier(
    PdfStream Stream, string Kind, PdfDictionary? Resources, string? Text, string? Unread = null,
    PdfRectangle? Reach = null);
