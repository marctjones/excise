using System;
using System.Diagnostics.CodeAnalysis;
using System.Text;
using System.Threading;
using Excise.Core.Document;
using Excise.Core.Fonts;
using Excise.Core.Graphics;
using Excise.Core.Primitives;
using Excise.Core.Parsing;

namespace Excise.Core.Content;

/// <summary>
/// One glyph, as the walker resolved it: the decoded Unicode, the pen origin
/// and cell in USER space, and the raw §9.4.4 displacement terms a sink needs
/// to reproduce the advance in its own units.
///
/// <para>Passed by <c>in</c> reference to <see cref="IContentStreamSink.OnGlyph"/>
/// so a per-glyph callback costs no allocation (#966) — the walker computes
/// each field once and every sink reads the same numbers, which is the whole
/// point of #992: two machines can no longer disagree about where a glyph is.</para>
/// </summary>
/// <param name="CharCode">The source character code, as segmented from the string bytes.</param>
/// <param name="Cid">The CID the code maps to (== <paramref name="CharCode"/> outside a registered CMap).</param>
/// <param name="ByteLength">Content-stream bytes this code occupied (1, 2, or per-code under a mixed CMap).</param>
/// <param name="Unicode">The decoded Unicode text for this code.</param>
/// <param name="X">Pen origin in user space, with the §9.4.4 text rise applied.</param>
/// <param name="Y">Pen origin in user space, with the §9.4.4 text rise applied.</param>
/// <param name="Cell">The glyph cell in user space (§9.4.4 advance × ascent, matrix-mapped).</param>
/// <param name="Width">Magnitude of the user-space advance vector.</param>
/// <param name="FontSize">Active font size (Tfs) at this glyph.</param>
/// <param name="FontName">Active font resource name at this glyph.</param>
/// <param name="DisplacementThousandths">
/// Glyph-space displacement along the writing direction, in 1000ths of an em:
/// w0 horizontally, w1y vertically. #758's advance accounting needs the raw
/// term, not the composed matrix delta.
/// </param>
/// <param name="Spacing">The Tc (+Tw where §9.3.3 allows) contribution, in text space.</param>
/// <param name="IsVerticalWriting">True when the active font is in vertical writing mode (§9.7.4.3).</param>
/// <param name="IsCidFont">True when the active font is a composite (Type0/CID) font (§9.7).</param>
internal readonly record struct WalkedGlyph(
    int CharCode,
    int Cid,
    int ByteLength,
    string Unicode,
    double X,
    double Y,
    PdfRectangle Cell,
    double Width,
    double FontSize,
    string FontName,
    double DisplacementThousandths,
    double Spacing,
    bool IsVerticalWriting,
    bool IsCidFont,
    // #1092: where this glyph's CODE sits, for operand-level rewrite (#1091).
    // OperandByteOffset is the byte offset of the code WITHIN its string operand
    // (not a decoded character index — the two differ for multi-byte/CID codes,
    // which is exactly where writing to the wrong one corrupts a neighbour).
    // TjElementIndex is which TJ array element the string was, or -1 for a plain
    // Tj/'/" show. Tracking only, computed on the one walk — no second parser.
    int OperandByteOffset,
    int TjElementIndex,
    // §9.3.6 render mode in force when this glyph was shown. 3 and 7 paint
    // nothing, so a glyph carrying either is extractable and invisible (#1607).
    int TextRenderMode,
    // #2008: the user-space direction of a horizontal glyph's advance, in
    // radians counterclockwise: text space +x (signed by Th) through Tm × CTM
    // (§9.4.2, §9.4.4). 0 for upright text, including a show with no Tm, Tz
    // or cm (identity Tm at BT, Th 100, identity CTM). Text a matrix turns
    // writes its line along this direction, not along user-space x.
    double BaselineAngle,
    // #2242: the declared character spacing Tc this glyph's advance carries, in
    // user space along the advance (Tc·Th through Tm × CTM, signed against the
    // glyph advance). Tracking, not blank: copy subtracts it before judging a
    // word gap. 0 in vertical writing.
    double CharSpacingAlongAdvance = 0);

/// <summary>
/// What a <see cref="ContentStreamWalker"/> consumer implements. Implemented by
/// a STRUCT and dispatched through a generic constraint, never through an
/// interface-typed field: the JIT specializes and devirtualizes each sink, so
/// the per-glyph callback on the extraction hot path allocates nothing and
/// costs no virtual dispatch (#966/#600).
/// </summary>
internal interface IContentStreamSink
{
    /// <summary>
    /// Every operator the walker recognises, in stream order, BEFORE the walker
    /// executes it. Inline images arrive through
    /// <see cref="OnInlineImage"/> instead; <c>ID</c>/<c>EI</c> never arrive at
    /// all.
    /// </summary>
    void OnOperator(string name, List<PdfObject> operands);

    /// <summary>
    /// Whether this sink reads <see cref="OnOperator"/>. A sink that only follows
    /// state and glyphs returns false, and <see cref="ContentStreamWalker.Execute{TSink}(ContentOperator, ref TSink)"/>
    /// then neither copies the operands nor calls it: the copy was most of the walk's
    /// per-operator cost on drawing-heavy pages (#2386). Static, so the JIT folds it
    /// away for each sink type.
    /// </summary>
    static virtual bool ObservesOperators => true;

    /// <summary>An inline image (§8.9.7): its normalized parameter dict and raw sample bytes.</summary>
    void OnInlineImage(PdfDictionary imageParams, byte[] imageData);

    /// <summary>
    /// A text-showing operator is about to show glyphs, after any implicit
    /// line/spacing side effects of <c>'</c> and <c>"</c> have been applied.
    /// </summary>
    void OnTextShowBegin();

    /// <summary>One shown string is about to be decoded (a <c>TJ</c> array holds several).</summary>
    void OnStringBegin();

    /// <summary>One glyph, fully resolved. See <see cref="WalkedGlyph"/>.</summary>
    void OnGlyph(in WalkedGlyph glyph);

    /// <summary>The shown string is finished; <paramref name="byteCount"/> is its source byte length.</summary>
    void OnStringEnd(int byteCount);

    /// <summary>The text-showing operator is finished.</summary>
    void OnTextShowEnd();

    /// <summary>A numeric <c>TJ</c> array element, in TJ-adjustment units (§9.4.3).</summary>
    void OnTjAdjustment(double adjustment);

    /// <summary>
    /// Objects the stream lists as operands that no operator takes (#2256): those
    /// ended by a <paramref name="keyword"/> that is no ISO 32000-2 operator (no
    /// reader executes it; inside <c>BX</c>…<c>EX</c> or not), or by a stray
    /// <c>ID</c>/<c>EI</c>, and, with a null keyword, those before a <c>BI</c>
    /// and those left at the end of the stream. Nothing draws them, so only a carrier scrub needs them: their
    /// bytes are still in the file. The objects are the walker's; copy to keep.
    /// </summary>
    void OnUnexecutedOperands(string? keyword, List<PdfObject> operands);

    /// <summary>
    /// Bytes the walk read past without producing an object (#2257): a comment
    /// (§7.2.4), from its <c>%</c> to the end of its line, or a token an array
    /// or dictionary dropped (a bareword element, a key that is not a name, a
    /// value that is no object). In the stream being walked, not in a form a
    /// <c>Do</c> walks into. Nothing executes them, but they are in the file.
    /// Delivered before the next operator or inline image, whose source span
    /// holds them, or at the end.
    /// </summary>
    void OnSkippedBytes(ReadOnlySpan<byte> skipped);
}

/// <summary>
/// THE content-stream state machine: tokenizer, graphics state (§8.4.1 Table
/// 52, including the text parameters <c>q</c>/<c>Q</c> save and restore), text
/// state, §9.4.2 line stepping, §9.4.4 glyph advance, the glyph cell transform,
/// font resolution and the shared <see cref="Fonts.GlyphUnicodeDecoder"/>
/// cascade. It walks the bytes once and hands each glyph to a sink.
///
/// <para><b>One walk, many sinks — a new consumer adds a sink, never a
/// parser.</b> This class exists because the walk used to exist twice
/// (<see cref="ContentStreamParser"/> aggregating glyph cells into operator
/// bounding boxes, <c>TextExtractor</c> emitting letters) and every
/// RC1 defect lived in the divergence between the copies: §9.4.2 line stepping
/// (#942/#899), the advance terms inside horizontal scaling (#734), the glyph
/// cell (#833/#980), the array nesting bound (#971), the hex-digit skip (#974),
/// <c>sh</c>/<c>d0</c>/<c>d1</c> and inline images (#980), the decode cascade
/// (#981), cancellation (#982) and the Table 52 text state (#983). A second
/// implementation of any of this re-opens all of them. See #992.</para>
/// </summary>
internal sealed class ContentStreamWalker
{
    // Not readonly: RunNested swaps in a form XObject's bytes and swaps them
    // back, so one walker (one state machine) covers the whole nested walk.
    private byte[] _content;

    // #2257: comments and dropped tokens since the last operator, as (start,
    // end) in _content; not recorded while a nested walk has swapped in a
    // form's bytes.
    private List<(int Start, int End)>? _pendingComments;
    private bool _walkingNested;
    private readonly PdfPage? _page;
    private int _pos;

    // Hostile-input guards (#346): bound recursion (nested arrays and
    // dictionaries) and offer a cooperative cancellation point so a
    // pathological stream can't spin or overflow the stack past the caller's
    // timeout.
    private int _nestingDepth;
    private CancellationToken _cancellationToken;

    /// <summary>Max nesting depth for content-stream arrays/dictionaries before bailing (#346/#971).</summary>
    public int MaxNestingDepth { get; set; } = 256;

    /// <summary>
    /// When false the walker only TOKENIZES: operators and their operands are
    /// delivered verbatim, but no graphics/text state is tracked, no font is
    /// resolved and no glyph is emitted. This is the mode a caller uses when it
    /// only needs the operators tokenized and never reads the derived metadata
    /// (see #598 and <see cref="ContentStreamParser.ComputeOperatorMetadata"/>).
    /// Excise.Rendering is a sink on this walker and does not keep a second
    /// interpreter.
    /// </summary>
    public bool TrackState { get; set; } = true;

    /// <summary>
    /// The tokenizer's byte offset into the content currently being walked.
    /// Read from inside a sink callback it is the offset just PAST the token
    /// that triggered the callback — which is what lets a sink record the
    /// source span an operator occupied without tokenizing the bytes a second
    /// time (#1093).
    ///
    /// <para>⚠️ Offsets are relative to the bytes the walker is walking RIGHT
    /// NOW. <see cref="RunNested"/> swaps in a form XObject's bytes, so a sink
    /// that follows nested walks (only <c>TextExtractor</c> does) must not
    /// treat these as offsets into the outer stream.
    /// <see cref="ContentStreamParser"/>, the sink that uses this, never
    /// nests.</para>
    /// </summary>
    internal int SourcePosition => _pos;

    /// <summary>
    /// Upper bound on an inline image's data scan when no <c>/L</c> length is
    /// declared (#347). Inline images are meant to be small (§8.9.7); this is
    /// far larger than any legitimate one and just bounds malicious input.
    /// </summary>
    private const int MaxInlineImageScanBytes = 64 * 1024 * 1024;

    // Graphics state tracking
    private readonly Stack<GraphicsState> _stateStack = new();
    // #1901: the stack depth on entry to the stream being walked right now.
    // A `Q` may only pop entries that stream pushed itself: §8.4.2 requires
    // q/Q to balance within a content stream and §8.10.1 brackets a `Do` in
    // an implicit q/Q, so a stray `Q` in a form or appearance is ignored
    // (mutool does the same). 0 for the page stream.
    private int _stateStackFloor;
    private GraphicsState _state = new();

    // Text state tracking
    private double _fontSize = 12;
    private string _fontName = "";
    // #1485: one string per distinct Tf font name for this walk. The tokenizer
    // allocates a fresh name string for every Tf operand, and the letter model
    // retains FontName per glyph for the document's lifetime (36,084 copies of
    // 19 names on irs-1040-instructions.pdf). Value-equal, so nothing reads it
    // differently.
    private Dictionary<string, string>? _fontNames;
    private string? _fontExtGState;
    private PdfDictionary? _currentFont;
    // The shared code→Unicode cascade (#981) — /ToUnicode, /Differences, the
    // embedded reverse cmap, the Mac glyph order and the symbol cmap all live
    // in this object.
    private Fonts.GlyphUnicodeDecoder _decoder = Fonts.GlyphUnicodeDecoder.None;
    // #1102: parsed embedded TrueType programs, keyed by FontDescriptor, so a
    // font with no /Widths gets its real advances from the program instead of
    // the flat-600 guess. null cached for descriptors with no /FontFile2 or an
    // unparseable one, so a bad font is not re-parsed on every glyph.
    private readonly Dictionary<PdfDictionary, Fonts.TrueTypeFontFile?> _embeddedTtfCache =
        new(ReferenceEqualityComparer.Instance);
    // #1148: parsed embedded CFF/OpenType-CFF programs (/FontFile3), keyed by
    // FontDescriptor — the other half of #1102. A CFF carries no hmtx, so the
    // Type2 charstring is the only advance source when a /FontFile3 simple font
    // ships no /Widths. null cached for descriptors with no /FontFile3, an
    // unparseable program, or a CID-keyed CFF (its advances are unreachable
    // here — the 2-byte /W+/DW branch returns first), so a bad font is not
    // re-parsed on every glyph.
    private readonly Dictionary<PdfDictionary, Fonts.CffParser.CffFontInfo?> _embeddedCffCache =
        new(ReferenceEqualityComparer.Instance);
    // #1103: the horizontal scale (FontMatrix[0], the `a` term) that maps a
    // Type3 font's glyph-space /Widths to text space (§9.6.5). NaN cached for a
    // non-Type3 font so GetCharWidth's hot path skips the /FontMatrix read
    // entirely. Every other font type has the implicit [0.001 …] matrix, which
    // is why the rest of GetCharWidth treats /Widths as 1000ths of an em.
    private readonly Dictionary<PdfDictionary, double> _type3HeightScaleCache =
        new(ReferenceEqualityComparer.Instance);

    // The face that prices a simple font with no /Widths (MetricsBaseFont), keyed by
    // the font dictionary so the descriptor is read once per font, not per glyph.
    private readonly Dictionary<PdfDictionary, string?> _metricsBaseFontCache =
        new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<PdfDictionary, double> _type3WidthScaleCache =
        new(ReferenceEqualityComparer.Instance);
    // Font-derived state, keyed by font dictionary; shared between walkers when a caller
    // passes one cache to several (#2386). See FontCache.
    private readonly FontCache _fonts;
    // A CID font's /DW, /W, /DW2, /W2, keyed by the CIDFont dictionary. Without it every Tf that selects a
    // Type0 font rebuilt the width tables: a third of the memory a form redaction allocated (#2075).
    private bool _is2ByteFont;
    // Composite (Type0/CID) font, per §9.7. Distinct from _is2ByteFont, which
    // #659's explicitly-uniform-1-byte codespace can turn off on a font that is
    // still CID-keyed.
    private bool _isCidFont;
    private PdfDictionary? _cidFontDict;
    private Fonts.CidFontWidths? _cidMetrics;
    private bool _isVerticalWriting;
    // Registered (predefined) CJK CMap support (#515): the CMap's codespaces
    // drive byte segmentation and its mapping gives the CID for width lookup
    // and CID→Unicode decoding.
    private Fonts.CidCMap? _registeredEncodingCMap;
    private IReadOnlyDictionary<int, string>? _registeredCidToUnicode;
    private double _textLeading;
    private double _charSpacing;
    private double _wordSpacing;
    private double _horizontalScaling = 100;
    private double _textRise;

    /// <summary>
    /// §9.3.6 text rendering mode (Tr). 3 = INVISIBLE (neither filled nor
    /// stroked), 7 = clip only; both paint nothing. Tracked because a sink
    /// cannot otherwise tell a painted glyph from one that is fully extractable
    /// and never appears on the page -- which is how every OCR layer is
    /// written, and was the #1607 blind spot. Until then this operator was
    /// parsed and discarded as "write-only state".
    /// </summary>
    private int _textRenderMode;

    // Text matrix
    private double _tm_a = 1, _tm_b, _tm_c, _tm_d = 1, _tm_e, _tm_f;
    private double _tlm_e, _tlm_f;

    // Scratch byte buffer reused by ParseStringLiteral/ParseHexString across
    // calls (#600's trick, ported here because this tokenizer is now the one on
    // the extraction hot path): each call resets the length, appends its decoded
    // bytes and copies them into an exact-size result array before returning, so
    // nothing aliases the scratch. String/hex token parses never nest inside one
    // another, and a walker instance is single-threaded by construction.
    private byte[] _stringScratch = new byte[128];
    private int _stringScratchLen;

    private void ScratchAdd(byte b)
    {
        if (_stringScratchLen == _stringScratch.Length)
            Array.Resize(ref _stringScratch, _stringScratch.Length * 2);
        _stringScratch[_stringScratchLen++] = b;
    }

    // Cached PdfInteger instances for the small values content streams are made
    // of — TJ kern adjustments, Td/Tm/cm coordinates (#600 measured the boxing
    // of exactly these as a large share of extraction allocation). PdfInteger is
    // immutable and only ever read back through Value, so sharing instances is
    // observably identical to allocating one each time.
    private const int SmallIntMin = -1024;
    private const int SmallIntMax = 1024;
    private static readonly PdfInteger[] SmallIntegers = CreateSmallIntegers();

    private static PdfInteger[] CreateSmallIntegers()
    {
        var values = new PdfInteger[SmallIntMax - SmallIntMin + 1];
        for (int i = 0; i < values.Length; i++)
            values[i] = new PdfInteger(SmallIntMin + i);
        return values;
    }

    private static PdfInteger IntegerFor(int value) =>
        value >= SmallIntMin && value <= SmallIntMax
            ? SmallIntegers[value - SmallIntMin]
            : new PdfInteger(value);

    // Resource dictionaries in scope, innermost first (§8.10.1: a form XObject's
    // /Resources shadow the page's for the duration of its content). EMPTY by
    // default, which is exactly the page-only lookup ContentStreamParser has
    // always done; only a sink that walks INTO a form pushes onto it.
    private readonly Stack<PdfDictionary> _resourcesStack = new();

    /// <summary>
    /// Create a walker over the given content bytes.
    /// </summary>
    /// <param name="content">Raw content stream bytes.</param>
    /// <param name="page">Optional page reference for font/ExtGState resolution.</param>
    public ContentStreamWalker(byte[] content, PdfPage? page = null)
        : this(content, page, fonts: null)
    {
    }

    /// <summary>
    /// Create a walker that shares <paramref name="fonts"/> with other walkers of the same
    /// document, so each font's decode tables and metrics are built once (#2386). Share a
    /// cache only while the document's font dictionaries cannot change, as within one render.
    /// </summary>
    internal ContentStreamWalker(byte[] content, PdfPage? page, FontCache? fonts)
    {
        _content = content ?? throw new ArgumentNullException(nameof(content));
        _page = page;
        _fonts = fonts ?? new FontCache();
        MarkStreamEntry();
    }

    // The current state becomes the entry state of the stream about to be walked.
    private void MarkStreamEntry()
    {
        var frozen = _state.Clone();
        _state.Entry = new StreamEntry(frozen, CaptureTextState());
        frozen.Entry = _state.Entry;
    }

    /// <summary>
    /// Everything a walker derives from a font dictionary alone: the Unicode decoder (#981),
    /// the simple-font encoding (#2210), CID widths (#2075) and the selected-font state.
    /// Keyed by dictionary reference. Nothing in it depends on the graphics or text state.
    /// </summary>
    internal sealed class FontCache
    {
        internal Dictionary<PdfDictionary, Fonts.GlyphUnicodeDecoder> Decoders { get; } =
            new(ReferenceEqualityComparer.Instance);
        internal Dictionary<PdfDictionary, Fonts.SimpleFontEncoding?> SimpleEncodings { get; } =
            new(ReferenceEqualityComparer.Instance);
        internal Dictionary<PdfDictionary, Fonts.CidFontWidths> CidMetrics { get; } =
            new(ReferenceEqualityComparer.Instance);
        internal Dictionary<PdfDictionary, FontState> FontStates { get; } =
            new(ReferenceEqualityComparer.Instance);

        /// <summary>How many decoders this cache built; for tests and benchmarks.</summary>
        internal int DecoderBuilds { get; set; }
    }

    /// <summary>
    /// Bring a resource dictionary into scope for name lookups (fonts,
    /// XObjects, /Properties). The page's own resources are NOT pushed
    /// automatically — a sink that wants them says so.
    /// </summary>
    public void PushResources(PdfDictionary resources) => _resourcesStack.Push(resources);

    /// <summary>The resource dictionaries in scope, innermost first.</summary>
    public IEnumerable<PdfDictionary> ActiveResources => _resourcesStack;

    /// <summary>
    /// Resolve a named XObject through the resources in scope, falling back to
    /// the page's own — the §8.10.1 lookup a <c>Do</c> operand needs.
    /// </summary>
    public PdfObject? ResolveXObject(string name)
    {
        foreach (var resources in _resourcesStack)
        {
            var xObjectsObj = resources.GetOptional("XObject");
            if (xObjectsObj == null) continue;
            if (_page?.Document.Resolve(xObjectsObj) is not PdfDictionary xObjects)
                continue;
            var xObject = xObjects.GetOptional(name);
            if (xObject == null) continue;
            return _page.Document.Resolve(xObject);
        }

        return _page?.GetXObject(name);
    }

    /// <summary>
    /// Resolve a named resource of any category (<c>/Pattern</c>,
    /// <c>/ExtGState</c>, …) through the resources in scope, innermost first,
    /// falling back to the page's own: the §8.10.1 lookup, as
    /// <see cref="ResolveXObject"/> does it for <c>Do</c>.
    /// </summary>
    public PdfObject? ResolveResource(string category, string name)
    {
        if (_page == null) return null;
        foreach (var resources in _resourcesStack)
        {
            if (Lookup(resources) is { } found) return found;
        }

        return _page.Resources is { } pageResources ? Lookup(pageResources) : null;

        PdfObject? Lookup(PdfDictionary resources)
        {
            var categoryObj = resources.GetOptional(category);
            if (categoryObj == null) return null;
            if (_page.Document.Resolve(categoryObj) is not PdfDictionary entries) return null;
            var entry = entries.GetOptional(name);
            return entry == null ? null : _page.Document.Resolve(entry);
        }
    }

    /// <summary>The font dictionary the text state selects now (<c>Tf</c> or <c>gs /Font</c>).</summary>
    public PdfDictionary? CurrentFont => _currentFont;

    private PdfDictionary? ResolveFont(string fontName)
    {
        foreach (var resources in _resourcesStack)
        {
            var fontsObj = resources.GetOptional("Font");
            if (fontsObj == null) continue;
            if (_page?.Document.Resolve(fontsObj) is not PdfDictionary fonts)
                continue;
            var fontObj = fonts.GetOptional(fontName);
            if (fontObj == null) continue;
            return _page.Document.Resolve(fontObj) as PdfDictionary;
        }

        return _page?.GetFont(fontName);
    }

    #region State accessors

    /// <summary>Current transformation matrix (§8.3.4).</summary>
    public ContentTransform Ctm => new(_state.Ctm_a, _state.Ctm_b, _state.Ctm_c, _state.Ctm_d, _state.Ctm_e, _state.Ctm_f);

    /// <summary>
    /// Current rendering intent (§8.6.5.8): set by <c>ri</c> and ExtGState <c>/RI</c>,
    /// saved and restored by <c>q</c>/<c>Q</c>, RelativeColorimetric initially (#2224).
    /// An image's own <c>/Intent</c> overrides it for that image only; see
    /// <see cref="ColorSpaces.PdfRenderingIntents.ForImage"/>.
    /// </summary>
    public ColorSpaces.PdfRenderingIntent RenderingIntent => _state.RenderingIntent;

    /// <summary>Current text matrix (§9.4.2).</summary>
    public ContentTransform Tm => new(_tm_a, _tm_b, _tm_c, _tm_d, _tm_e, _tm_f);

    /// <summary>
    /// Translation of the text line matrix (§9.4.2). Its linear part always equals
    /// <see cref="Tm"/>'s: only <c>Tm</c> sets it, and <c>Td</c>/<c>T*</c> move the origin.
    /// </summary>
    internal (double E, double F) TextLineOrigin => (_tlm_e, _tlm_f);

    /// <summary>
    /// The §9.3 text state parameters (Table 103) as the walk leaves them: font size (Tf, or an
    /// ExtGState /Font), Tc, Tw, Tz, TL, Ts and Tr. The renderer draws with these (#2386 step 6),
    /// so q/Q, gs and nested frames restore them for drawing as they do for extraction.
    /// </summary>
    internal (double FontSize, double CharSpacing, double WordSpacing, double HorizontalScaling,
        double Leading, double Rise, int RenderMode) TextParameters =>
        (_fontSize, _charSpacing, _wordSpacing, _horizontalScaling, _textLeading, _textRise, _textRenderMode);

    /// <summary>
    /// The §9.4.4 text rendering matrix at the pen:
    /// <c>[Tfs·Th 0 0 Tfs 0 Trise] × Tm × CTM</c>. Read in a sink's
    /// <c>OnGlyph</c>, before the walker advances the pen, it maps the glyph's
    /// text space (after <c>/FontMatrix</c>) to user space.
    /// </summary>
    internal ContentTransform TextRenderingMatrix =>
        new ContentTransform(_fontSize * _horizontalScaling / 100.0, 0, 0, _fontSize, 0, _textRise)
            .Multiply(Tm).Multiply(Ctm);

    /// <summary>
    /// The default coordinate space of the content stream being walked
    /// (§8.7.2): the CTM it began with. The page's starting CTM, a form's CTM
    /// after its <c>/Matrix</c>, a Type 3 glyph's glyph space, a tiling cell's
    /// pattern space. A pattern selected in this stream maps its <c>/Matrix</c>
    /// onto it.
    /// </summary>
    public ContentTransform ContentStreamBase => _state.Entry!.State.CtmTransform;

    /// <summary>The pattern resource name <c>scn</c> selected for filling, or null when the fill colour is not a pattern.</summary>
    public string? FillPatternName => _state.FillPatternName;

    /// <summary>The pattern resource name <c>SCN</c> selected for stroking, or null when the stroke colour is not a pattern.</summary>
    public string? StrokePatternName => _state.StrokePatternName;

    /// <summary>
    /// The pattern space base of the fill pattern: the default coordinate
    /// space of the content stream whose <c>scn</c> selected it (§8.7.2), so
    /// pattern space = <c>/Matrix × FillPatternSpace</c>. Equals
    /// <see cref="ContentStreamBase"/> when no pattern is selected.
    /// </summary>
    public ContentTransform FillPatternSpace => (_state.FillPatternEntry ?? _state.Entry!).State.CtmTransform;

    /// <summary>The stroking twin of <see cref="FillPatternSpace"/>.</summary>
    public ContentTransform StrokePatternSpace => (_state.StrokePatternEntry ?? _state.Entry!).State.CtmTransform;

    /// <summary>
    /// True where colour operators are ignored: in a Type 3 glyph procedure
    /// after <c>d1</c> (§9.6.5) and inside an uncoloured (PaintType 2) tiling
    /// cell (§8.7.3.3). The walker leaves its colour state alone there; a sink
    /// that paints must do the same.
    /// </summary>
    public bool ColorOperatorsIgnored => _state.ColorLocked;

    /// <summary>Constant alpha, <c>/ca</c> (§11.6.4.4), clamped to 0..1.</summary>
    internal double FillAlpha => Math.Clamp(_state.FillAlpha, 0, 1);

    /// <summary>Constant alpha, <c>/CA</c>, clamped to 0..1.</summary>
    internal double StrokeAlpha => Math.Clamp(_state.StrokeAlpha, 0, 1);

    /// <summary>The §11.3.5 blend mode name, <c>Normal</c> initially.</summary>
    internal string BlendMode => _state.BlendMode;

    /// <summary>The innermost intersection of the clipping path (§8.5.4), or null for none.</summary>
    internal ClipSetting? Clip => _state.Clip;

    /// <summary>The soft mask the last <c>gs</c> set (§11.6.5), or null.</summary>
    internal SoftMaskSetting? SoftMask => _state.SoftMask;

    internal bool FillOverprint => _state.FillOverprint;
    internal bool StrokeOverprint => _state.StrokeOverprint;
    internal int OverprintMode => _state.OverprintMode;

    /// <summary>The non-stroking colour as the stream set it (#2386 step 6e).</summary>
    internal ColorSetting FillColor => _state.FillColor;

    /// <summary>The stroking twin of <see cref="FillColor"/>.</summary>
    internal ColorSetting StrokeColor => _state.StrokeColor;

    /// <summary>True while a Type 3 glyph procedure is being walked (<see cref="RunType3Glyph"/>).</summary>
    public bool InType3Glyph => _state.InType3Glyph;

    /// <summary>How many graphics states <c>q</c> has saved and <c>Q</c> not yet restored.</summary>
    internal int GraphicsStateDepth => _stateStack.Count;

    /// <summary>Current line width (§8.4.3.2), in user space.</summary>
    internal double LineWidth => _state.LineWidth;

    /// <summary>Current miter limit (§8.4.3.5).</summary>
    internal double MiterLimit => _state.MiterLimit;
    internal int LineCap => _state.LineCap;
    internal int LineJoin => _state.LineJoin;

    /// <summary>The dash array (null for a solid line) and phase in force (§8.4.3.6).</summary>
    internal (double[]? Array, double Phase) Dash => (_state.DashArray, _state.DashPhase);

    /// <summary>
    /// §8.4.3.6: the array's elements are non-negative lengths; an empty array, or one whose
    /// lengths are all zero, is a solid line. Negative or non-numeric entries are dropped,
    /// as the renderer has always read them.
    /// </summary>
    private void SetDash(PdfArray? array, double phase)
    {
        List<double>? lengths = null;
        if (array != null)
        {
            foreach (var item in array)
            {
                if (Resolve(item) is { } value && value.TryGetNumber(out var length) && length >= 0)
                    (lengths ??= new()).Add(length);
            }
        }

        if (lengths == null || lengths.TrueForAll(l => l <= 0))
        {
            _state.DashArray = null;
            _state.DashPhase = 0;
        }
        else
        {
            _state.DashArray = lengths.ToArray();
            _state.DashPhase = phase;
        }
    }

    /// <summary>Transform a point from user space through the CTM.</summary>
    public (double x, double y) TransformPoint(double x, double y)
    {
        var tx = x * _state.Ctm_a + y * _state.Ctm_c + _state.Ctm_e;
        var ty = x * _state.Ctm_b + y * _state.Ctm_d + _state.Ctm_f;
        return (tx, ty);
    }

    /// <summary>
    /// Axis-aligned extent of a rectangle's four corners transformed through
    /// the CTM.
    /// </summary>
    public PdfRectangle TransformBounds(double minX, double minY, double maxX, double maxY) =>
        Ctm.TransformBounds(new PdfRectangle(minX, minY, maxX, maxY));

    #endregion

    /// <summary>
    /// Walk the whole content stream, driving <paramref name="sink"/>.
    /// </summary>
    /// <param name="sink">The consumer, by reference so a struct sink keeps its state.</param>
    /// <param name="cancellationToken">Cooperatively cancels a runaway walk of
    /// hostile/huge input (#346/#982).</param>
    public void Walk<TSink>(ref TSink sink, CancellationToken cancellationToken = default)
        where TSink : struct, IContentStreamSink
    {
        _cancellationToken = cancellationToken;
        _nestingDepth = 0;
        _pos = 0;
        _pendingComments?.Clear();
        _walkingNested = false;
        MarkStreamEntry();
        WalkOperators(ref sink);
    }

    /// <summary>
    /// Execute operators a <see cref="ContentStreamParser"/> already tokenized (#2386 step 1),
    /// with the same sink callbacks and state machine as <see cref="Walk"/>. The renderer
    /// caches one parsed list per form, tiling cell and Type 3 glyph and replays it per
    /// execution, so it cannot hand the walker bytes. Operands that no operator took and
    /// skipped bytes are not replayed: they were reported to the parser's own sink.
    /// </summary>
    public void Execute<TSink>(
        IReadOnlyList<ContentOperator> operators, ref TSink sink, CancellationToken cancellationToken = default)
        where TSink : struct, IContentStreamSink
    {
        ArgumentNullException.ThrowIfNull(operators);
        _cancellationToken = cancellationToken;
        foreach (var op in operators)
        {
            _cancellationToken.ThrowIfCancellationRequested();
            ExecuteOne(op, ref sink);
        }
    }

    /// <summary>
    /// Execute ONE already-tokenized operator (#2386 step 3). The renderer interleaves its
    /// own drawing with the walker's state machine operator by operator, reading the
    /// walker's text position between them, so it cannot hand over a whole list.
    /// </summary>
    public void Execute<TSink>(ContentOperator op, ref TSink sink)
        where TSink : struct, IContentStreamSink
    {
        ArgumentNullException.ThrowIfNull(op);
        ExecuteOne(op, ref sink);
    }

    private void ExecuteOne<TSink>(ContentOperator op, ref TSink sink)
        where TSink : struct, IContentStreamSink
    {
        if (op.InlineImageData is { } imageData && op.Name == "BI"
            && op.Operands.Count == 1 && op.Operands[0] is PdfDictionary imageParams)
        {
            sink.OnInlineImage(imageParams, imageData);
            return;
        }

        // The walker only reads the operands, so it executes straight from the
        // parser's list. A sink gets a copy: it may keep or change what it is
        // handed, and the parsed list can be cached and executed again.
        List<PdfObject> operands;
        if (!TSink.ObservesOperators && op.Operands is List<PdfObject> parsed)
        {
            operands = parsed;
        }
        else
        {
            operands = _replayOperands ??= new List<PdfObject>();
            operands.Clear();
            operands.AddRange(op.Operands);
            if (TSink.ObservesOperators)
                sink.OnOperator(op.Name, operands);
        }

        if (!TrackState)
            return;
        if (IsPathConstruction(op.Name))
        {
            RecordPathOperator(op.Name, new OperandView(operands, 0, operands.Count));
            return;
        }

        _executingOp = op;
        try
        {
            ExecuteOperator(op.Name, Arguments(op.Name, operands), ref sink);
        }
        finally
        {
            _executingOp = null;
        }
    }

    // The parsed operator now executing, when the walker was handed one (not walking bytes).
    // A parsed operator is executed again unchanged (every cell of a tiling pattern), so
    // what it sets can be kept on it.
    private ContentOperator? _executingOp;

    /// <summary>
    /// §8.5.2 path construction: it builds the current path and changes no other state, so a
    /// replayed one skips the operator dispatch and only records the path (#2386 step 6g).
    /// </summary>
    private static bool IsPathConstruction(string name) => name.Length switch
    {
        1 => name[0] is 'm' or 'l' or 'c' or 'v' or 'y' or 'h',
        2 => name == "re",
        _ => false,
    };

    private List<PdfObject>? _replayOperands;

    /// <summary>
    /// Walk a NESTED content stream — a form XObject invoked by <c>Do</c>, or an
    /// annotation's <c>/AP</c> appearance — under §8.10.1 semantics: the form's
    /// <c>/Matrix</c> is concatenated onto the CTM, its <c>/Resources</c> come
    /// into scope, and every graphics and text parameter is restored afterwards
    /// as if the whole invocation were bracketed in <c>q … Q</c>.
    ///
    /// <para>This lives in the walker rather than in a sink because it is state
    /// machinery, and a second copy of state machinery is what #992 exists to
    /// remove. Nesting DEPTH and cycle detection stay with the caller: whether
    /// to descend at all is a policy decision, not a parsing one. So does
    /// marked-content scoping, which only the sink tracks (TextExtractor, #1894).</para>
    /// </summary>
    /// <param name="content">The nested stream's decoded bytes.</param>
    /// <param name="resources">The nested stream's <c>/Resources</c>, if any.</param>
    /// <param name="matrix">The nested stream's <c>/Matrix</c>, or null for identity.</param>
    /// <param name="fromIdentityCtm">
    /// Start the nested walk from an IDENTITY CTM rather than the current one.
    /// For an appearance stream reached outside the page's content stream, the
    /// leftover page CTM is unrelated to it and would only corrupt the positions.
    /// </param>
    /// <param name="sink">The consumer, by reference.</param>
    public void RunNested<TSink>(
        byte[] content,
        PdfDictionary? resources,
        double[]? matrix,
        bool fromIdentityCtm,
        ref TSink sink)
        where TSink : struct, IContentStreamSink
    {
        var frame = EnterNested(resources, matrix, fromIdentityCtm);
        WalkNestedBytes(content, frame, ref sink);
    }

    /// <summary>
    /// The state half of <see cref="RunNested"/> without the walk: set up the
    /// nested stream's state and return the frame <see cref="ExitNested"/>
    /// restores. For a caller that executes pre-tokenized operators between
    /// the two. <see cref="RunNested"/> is exactly Enter, walk, Exit.
    /// </summary>
    public NestedFrame EnterNested(PdfDictionary? resources, double[]? matrix, bool fromIdentityCtm)
        => EnterNested(resources, matrix, fromIdentityCtm, startsStream: true);

    /// <summary>
    /// <see cref="EnterNested(PdfDictionary?, double[], bool)"/>, where
    /// <paramref name="startsStream"/> false brackets state without starting a content stream
    /// of its own: a pattern selected inside keeps the enclosing stream's entry (§8.7.3.3).
    /// The renderer brackets each Type 3 glyph this way to put the walker back at the glyph's pen.
    /// </summary>
    public NestedFrame EnterNested(PdfDictionary? resources, double[]? matrix, bool fromIdentityCtm, bool startsStream)
    {
        var state = _state.Clone();
        if (fromIdentityCtm)
            state.SetCtm(ContentTransform.Identity);
        if (matrix is { Length: >= 6 })
            state.MultiplyCtm(matrix[0], matrix[1], matrix[2], matrix[3], matrix[4], matrix[5]);
        return Enter(resources, state, entryText: null, markEntry: startsStream);
    }

    /// <summary>
    /// <see cref="EnterNested(PdfDictionary?, double[], bool)"/> for a transparency group
    /// XObject (§11.6.6): its content starts at blend mode Normal, alpha constants 1.0 and no
    /// soft mask; the invocation's values apply once, to the finished group.
    /// </summary>
    public NestedFrame EnterTransparencyGroup(PdfDictionary? resources, double[]? matrix)
    {
        var state = _state.Clone();
        if (matrix is { Length: >= 6 })
            state.MultiplyCtm(matrix[0], matrix[1], matrix[2], matrix[3], matrix[4], matrix[5]);
        state.FillAlpha = state.StrokeAlpha = 1;
        state.BlendMode = "Normal";
        state.HasSoftMask = false;
        state.SoftMask = null;
        return Enter(resources, state, entryText: null);
    }

    /// <summary>
    /// Enter the group of the current soft mask (§11.6.5.1), the <c>/G</c> form with
    /// <paramref name="resources"/> and <paramref name="matrix"/>: it is drawn in the CTM and
    /// with the text state in force at the <c>gs</c> that set the mask (#2432), at Normal,
    /// alpha 1 and no soft mask (§11.6.5.2: the caller's compositing is not part of the mask).
    /// Without a current soft mask it enters as a transparency group.
    /// </summary>
    public NestedFrame EnterSoftMaskGroup(PdfDictionary? resources, double[]? matrix)
    {
        if (_state.SoftMask is not { } mask)
            return EnterTransparencyGroup(resources, matrix);

        var state = _state.Clone();
        state.SetCtm(mask.Ctm);
        if (matrix is { Length: >= 6 })
            state.MultiplyCtm(matrix[0], matrix[1], matrix[2], matrix[3], matrix[4], matrix[5]);
        state.FillAlpha = state.StrokeAlpha = 1;
        state.BlendMode = "Normal";
        state.HasSoftMask = false;
        state.SoftMask = null;
        return Enter(resources, state, entryText: mask.Text);
    }

    /// <summary>
    /// Walk a Type 3 glyph procedure (§9.6.5) for the glyph the walker is
    /// showing. Call it from <see cref="IContentStreamSink.OnGlyph"/>, before
    /// the pen advances: the procedure runs with
    /// <c>CTM = /FontMatrix × </c><see cref="TextRenderingMatrix"/>, the font's
    /// <c>/Resources</c> in scope (else those already in scope, the PDF 1.2
    /// fallback), and the graphics state at the show inherited. Everything is
    /// restored afterwards, as for a form. After <c>d1</c> in the procedure,
    /// colour operators are ignored (<see cref="ColorOperatorsIgnored"/>).
    ///
    /// <para>Depth bounding and cycle detection stay with the caller, as for
    /// <see cref="RunNested"/>.</para>
    /// </summary>
    /// <param name="charProc">The glyph procedure's decoded bytes (see <see cref="TryGetType3CharProc"/>).</param>
    /// <param name="sink">The consumer, by reference.</param>
    public void RunType3Glyph<TSink>(byte[] charProc, ref TSink sink)
        where TSink : struct, IContentStreamSink
    {
        var frame = EnterType3Glyph();
        WalkNestedBytes(charProc, frame, ref sink);
    }

    /// <summary>The state half of <see cref="RunType3Glyph"/>; undo it with <see cref="ExitNested"/>.</summary>
    public NestedFrame EnterType3Glyph()
    {
        var font = _currentFont;
        var fontMatrix = font?.GetOptional("FontMatrix") is { } fm
            ? ContentTransform.FromArray(Resolve(fm) as PdfArray)
            : new ContentTransform(0.001, 0, 0, 0.001, 0, 0);
        var resources = Resolve(font?.GetOptional("Resources")) as PdfDictionary;

        var glyphCtm = fontMatrix.Multiply(TextRenderingMatrix);
        var state = _state.Clone();
        state.SetCtm(glyphCtm);
        state.InType3Glyph = true;
        var frame = Enter(resources, state, entryText: null, markEntry: false);

        // A pattern a glyph procedure selects lives in glyph space (§8.7.2: the default space
        // of its parent content stream), but its cells start from the enclosing page's or
        // form's entry state, as the renderer has always drawn it and as mutool and
        // pdftocairo stroke it (pdf.js ContentStreamNoCycleType3insideType3, #2386 steps 6c, 6d).
        var outer = _state.Entry!;
        var frozen = outer.State.Clone();
        frozen.SetCtm(glyphCtm);
        _state.Entry = new StreamEntry(frozen, outer.Text);
        frozen.Entry = _state.Entry;
        return frame;
    }

    /// <summary>
    /// The glyph procedure the current Type 3 font draws for
    /// <paramref name="charCode"/>: §9.6.5 maps the code through the font's
    /// <c>/Encoding</c> (<c>/Differences</c>) to a glyph name, and the name to
    /// a stream in <c>/CharProcs</c>. False for any other font, an unmapped
    /// code or a missing procedure; such a code paints nothing.
    /// </summary>
    public bool TryGetType3CharProc(int charCode, [NotNullWhen(true)] out PdfStream? charProc)
    {
        charProc = null;
        var font = _currentFont;
        if (font == null || font.GetNameOrNull("Subtype") != "Type3") return false;
        var glyphName = GetSimpleEncoding(font)?.GlyphName(charCode);
        if (string.IsNullOrEmpty(glyphName)) return false;
        if (Resolve(font.GetOptional("CharProcs")) is not PdfDictionary procs) return false;
        charProc = Resolve(procs.GetOptional(glyphName)) as PdfStream;
        return charProc != null;
    }

    /// <summary>
    /// Walk one cell of the tiling pattern (§8.7.3) selected for filling, or
    /// for stroking when <paramref name="stroking"/>, placed at
    /// (<paramref name="cellX"/>, <paramref name="cellY"/>) in pattern space
    /// (a multiple of <c>/XStep</c>, <c>/YStep</c>; 0, 0 for the first cell).
    ///
    /// <para>§8.7.3.3: the cell starts from the graphics state in effect at
    /// the BEGINNING of the pattern's parent content stream (the stream whose
    /// <c>scn</c>/<c>SCN</c> selected it), not the state at the paint, with
    /// <c>CTM = T(cellX, cellY) × /Matrix × </c><see cref="FillPatternSpace"/>.
    /// MuPDF does the same (<c>pdf_copy_pattern_gstate</c>). The pattern's
    /// <c>/Resources</c> come into scope, an uncoloured (PaintType 2) cell
    /// ignores colour operators, and everything is restored afterwards.</para>
    ///
    /// <para>Which cells to walk, clipping, depth bounding and cycle detection
    /// stay with the caller.</para>
    /// </summary>
    /// <param name="pattern">The pattern stream dictionary (<c>/Matrix</c>, <c>/Resources</c>, <c>/PaintType</c>).</param>
    /// <param name="content">The pattern's decoded bytes.</param>
    public void RunTilingPatternCell<TSink>(
        PdfDictionary pattern,
        byte[] content,
        bool stroking,
        double cellX,
        double cellY,
        ref TSink sink)
        where TSink : struct, IContentStreamSink
    {
        var frame = EnterTilingPatternCell(pattern, stroking, cellX, cellY);
        WalkNestedBytes(content, frame, ref sink);
    }

    /// <summary>The state half of <see cref="RunTilingPatternCell"/>; undo it with <see cref="ExitNested"/>.</summary>
    public NestedFrame EnterTilingPatternCell(PdfDictionary pattern, bool stroking, double cellX, double cellY) =>
        EnterTilingPatternCell(PrepareTilingPatternCells(pattern, stroking), cellX, cellY);

    /// <summary>
    /// What every cell of one tiling-pattern paint starts from: the state
    /// <see cref="EnterTilingPatternCell(TilingCells, double, double)"/> enters, before the
    /// cell's offset. Prepare it once per paint, at the paint, and enter each cell from it
    /// while the walker's state is still the paint's: a pattern stamps thousands of cells, and
    /// each one built from scratch allocated a page's worth of state (#2386 step 6h).
    /// </summary>
    public TilingCells PrepareTilingPatternCells(PdfDictionary pattern, bool stroking)
    {
        var entry = (stroking ? _state.StrokePatternEntry : _state.FillPatternEntry) ?? _state.Entry!;
        var patternMatrix = ContentTransform.FromArray(Resolve(pattern.GetOptional("Matrix")) as PdfArray);
        var resources = Resolve(pattern.GetOptional("Resources")) as PdfDictionary;

        var state = entry.State.Clone();
        var patternSpace = patternMatrix.Multiply(entry.State.CtmTransform);
        state.SetCtm(patternSpace);
        state.PendingClip = null;
        // A cell drawn inside a glyph procedure or an uncoloured cell keeps
        // that context's colour lock; its own PaintType 2 adds one.
        state.InType3Glyph = _state.InType3Glyph;
        var uncoloured = Resolve(pattern.GetOptional("PaintType")) is { } paintType
            && paintType.TryGetNumber(out var pt) && pt == 2;
        state.ColorLocked = _state.ColorLocked || uncoloured;

        // The colours a cell starts with (#2386 step 6e, as the renderer has drawn them): an
        // uncoloured cell paints both sides with the selection's tint (§8.7.3.3); a coloured
        // cell takes the painted side from the selecting stream's start and keeps the other
        // side as it was at the paint.
        var painted = stroking ? _state.StrokeColor : _state.FillColor;
        if (uncoloured)
        {
            state.FillColor = state.StrokeColor =
                new ColorSetting(ColorSettingKind.Tint, painted.Space, painted.Operands, painted, painted.Resources);
        }
        else if (stroking)
        {
            state.FillColor = _state.FillColor;
        }
        else
        {
            state.StrokeColor = _state.StrokeColor;
        }
        state.FillPatternName = state.StrokePatternName = null;
        state.FillPatternEntry = state.StrokePatternEntry = null;
        // The cell paints inside the clip in force at the paint (the renderer also clips it to
        // the painted path and the cell's /BBox, which are drawing, not state).
        state.Clip = _state.Clip;

        // Compositing stays as it was at the paint (#2386 step 6f, as the renderer has drawn
        // it). The painted side's alpha applies to everything the cell paints; a stroke's
        // soft mask is applied once, to the finished stroke, not inside its cell.
        var paintedAlpha = stroking ? _state.StrokeAlpha : _state.FillAlpha;
        state.FillAlpha = stroking || uncoloured ? paintedAlpha : _state.FillAlpha;
        state.StrokeAlpha = stroking || uncoloured ? paintedAlpha : _state.StrokeAlpha;
        state.BlendMode = _state.BlendMode;
        state.SoftMask = stroking ? null : _state.SoftMask;
        state.HasSoftMask = state.SoftMask != null;
        state.AlphaIsShape = _state.AlphaIsShape;
        state.StrokeAdjustment = _state.StrokeAdjustment;
        state.RenderingIntent = _state.RenderingIntent;
        state.FillOverprint = _state.FillOverprint;
        state.StrokeOverprint = _state.StrokeOverprint;
        state.OverprintMode = _state.OverprintMode;
        return new TilingCells(this, _state, state, patternSpace, resources, entry.Text, CaptureTextState());
    }

    /// <summary>Enter one cell of a paint prepared by <see cref="PrepareTilingPatternCells"/>.</summary>
    /// <exception cref="InvalidOperationException">The walker is no longer in the state the paint was prepared in.</exception>
    public NestedFrame EnterTilingPatternCell(TilingCells cells, double cellX, double cellY)
    {
        ArgumentNullException.ThrowIfNull(cells);
        if (!ReferenceEquals(cells.Walker, this) || !ReferenceEquals(cells.PaintState, _state))
            throw new InvalidOperationException("Tiling cells are entered at the paint they were prepared for.");

        // A pattern stamps thousands of cells, one after another at the same depth, and nothing
        // a cell's state or entry holds outlives the cell: each depth reuses one of each.
        var depth = (_innermostFrame?.Depth ?? 0) + 1;
        while (_cellStates.Count < depth)
        {
            _cellStates.Add(new GraphicsState());
            _cellEntries.Add(new StreamEntry(new GraphicsState(), ContentTransform.Identity, CaptureTextState()));
        }

        var ctm = new ContentTransform(1, 0, 0, 1, cellX, cellY).Multiply(cells.PatternSpace);
        var state = _cellStates[depth - 1];
        state.CopyFrom(cells.Template);
        state.SetCtm(ctm);
        var frame = Enter(cells.Resources, state, cells.EntryText, markEntry: false, savedText: cells.PaintText);
        // The cell's entry state is the template at this cell's offset, frozen only if
        // something in the cell asks for it (an inner pattern's space, a nested cell).
        var entry = _cellEntries[depth - 1];
        entry.Rearm(cells.Template, ctm, cells.EntryText);
        state.Entry = entry;
        return frame;
    }

    private readonly List<GraphicsState> _cellStates = [];
    private readonly List<StreamEntry> _cellEntries = [];

    /// <summary>
    /// One tiling-pattern paint's cell state, from <see cref="PrepareTilingPatternCells"/>.
    /// Opaque; valid only while the walker's state is the one it was prepared at.
    /// </summary>
    public sealed class TilingCells
    {
        internal TilingCells(
            ContentStreamWalker walker,
            GraphicsState paintState,
            GraphicsState template,
            ContentTransform patternSpace,
            PdfDictionary? resources,
            TextStateSnapshot entryText,
            TextStateSnapshot paintText)
        {
            Walker = walker;
            PaintState = paintState;
            Template = template;
            PatternSpace = patternSpace;
            Resources = resources;
            EntryText = entryText;
            PaintText = paintText;
        }

        internal ContentStreamWalker Walker { get; }

        // The walker's live state at the paint; its text state is PaintText.
        internal GraphicsState PaintState { get; }

        // Never changed after preparing: cells clone it, and their entry states freeze from it.
        internal GraphicsState Template { get; }

        internal ContentTransform PatternSpace { get; }
        internal PdfDictionary? Resources { get; }
        internal TextStateSnapshot EntryText { get; }
        internal TextStateSnapshot PaintText { get; }
    }

    private PdfObject? Resolve(PdfObject? obj) =>
        obj == null ? null : _page != null ? _page.Document.Resolve(obj) : obj;

    /// <summary>
    /// What a nested stream's Enter saved and <see cref="ExitNested"/>
    /// restores. Opaque; frames nest and must be exited innermost first.
    /// </summary>
    public sealed class NestedFrame
    {
        internal NestedFrame() { }
        internal GraphicsState SavedState = null!;
        internal int SavedStackDepth;
        internal int SavedStackFloor;
        internal TextStateSnapshot SavedTextState = null!;
        internal (double, double, double, double, double, double, double, double) SavedTm;
        internal bool PushedResources;
        internal NestedFrame? Outer;
        internal PathRecorder SavedPath = null!;
        internal int Depth;
    }

    private NestedFrame? _innermostFrame;
    private readonly List<PathRecorder> _nestedPaths = [];
    private readonly List<NestedFrame> _frames = [];

    /// <summary>
    /// The one nested-stream bracket: <paramref name="state"/> (CTM already
    /// set) becomes the live state and the new stream's entry state, and the
    /// resources come into scope. <see cref="ExitNested"/> restores every
    /// graphics and text parameter (§8.10.1's implicit q/Q, which glyph
    /// procedures and pattern cells share).
    /// </summary>
    /// <param name="entryText">The text state to start from, or null to inherit the current one.</param>
    /// <param name="savedText">The current text state if the caller already captured it, or null to capture it.</param>
    private NestedFrame Enter(
        PdfDictionary? resources,
        GraphicsState state,
        TextStateSnapshot? entryText,
        bool markEntry = true,
        TextStateSnapshot? savedText = null)
    {
        // One frame per nesting depth, reused by every stream entered at that depth: the
        // frame entered last at a depth has exited before another enters there.
        var depth = (_innermostFrame?.Depth ?? 0) + 1;
        while (_frames.Count < depth)
            _frames.Add(new NestedFrame());
        var frame = _frames[depth - 1];
        frame.SavedState = _state;
        frame.SavedStackDepth = _stateStack.Count;
        frame.SavedStackFloor = _stateStackFloor;
        frame.SavedTextState = savedText ?? CaptureTextState();
        frame.SavedTm = (_tm_a, _tm_b, _tm_c, _tm_d, _tm_e, _tm_f, _tlm_e, _tlm_f);
        frame.PushedResources = false;
        frame.Outer = _innermostFrame;
        frame.Depth = depth;

        _state = state;
        // A nested stream builds its own paths: a tiling cell runs while the enclosing path
        // is still to be painted and clipped (#2386 step 6g).
        // One recorder per nesting depth, reused by every stream entered at that depth.
        frame.SavedPath = _path;
        while (_nestedPaths.Count < depth)
            _nestedPaths.Add(new PathRecorder());
        _path = _nestedPaths[depth - 1];
        _path.Clear();
        if (entryText != null)
            RestoreTextState(entryText);
        if (markEntry)
            MarkStreamEntry();
        if (resources != null)
        {
            _resourcesStack.Push(resources);
            frame.PushedResources = true;
        }
        _stateStackFloor = frame.SavedStackDepth;
        _innermostFrame = frame;
        return frame;
    }

    /// <summary>
    /// Leave the nested stream <paramref name="frame"/> entered: pop its
    /// resources, drop any state an unbalanced <c>q</c> left, and restore the
    /// graphics and text state as they were before the Enter.
    /// </summary>
    /// <exception cref="InvalidOperationException">The frame is not the innermost one entered.</exception>
    public void ExitNested(NestedFrame frame)
    {
        if (!ReferenceEquals(frame, _innermostFrame))
            throw new InvalidOperationException("Nested frames must be exited innermost first.");
        _innermostFrame = frame.Outer;

        if (frame.PushedResources)
            _resourcesStack.Pop();

        // An unbalanced `q` inside the stream must not leak saved states out
        // of it (§8.10.1 brackets the invocation).
        while (_stateStack.Count > frame.SavedStackDepth)
            _stateStack.Pop();
        _stateStackFloor = frame.SavedStackFloor;

        _state = frame.SavedState;
        _path = frame.SavedPath;
        RestoreTextState(frame.SavedTextState);
        (_tm_a, _tm_b, _tm_c, _tm_d, _tm_e, _tm_f, _tlm_e, _tlm_f) = frame.SavedTm;
    }

    // Walk a nested stream's bytes inside an entered frame, then exit it.
    private void WalkNestedBytes<TSink>(byte[] content, NestedFrame frame, ref TSink sink)
        where TSink : struct, IContentStreamSink
    {
        var savedContent = _content;
        var savedPos = _pos;
        var savedNesting = _nestingDepth;
        var savedWalkingNested = _walkingNested;
        try
        {
            _content = content;
            _pos = 0;
            _nestingDepth = 0;
            _walkingNested = true;
            WalkOperators(ref sink);
        }
        finally
        {
            _content = savedContent;
            _pos = savedPos;
            _walkingNested = savedWalkingNested;
            _nestingDepth = savedNesting;
            ExitNested(frame);
        }
    }

    private void WalkOperators<TSink>(ref TSink sink)
        where TSink : struct, IContentStreamSink
    {
        var operands = new List<PdfObject>();

        while (_pos < _content.Length)
        {
            _cancellationToken.ThrowIfCancellationRequested();
            SkipWhitespaceAndComments();
            if (_pos >= _content.Length) break;

            var token = ParseToken();
            if (token == null) continue;

            if (token is string op && IsOperator(op))
            {
                if (op == "BI")
                {
                    // Inline image — parse the image dict + binary data in one shot
                    // so that the raw pixel bytes never enter the general token stream
                    // Operands before BI are no image's (#2256); null: not written back as an operator.
                    if (operands.Count > 0) sink.OnUnexecutedOperands(null, operands);
                    ParseInlineImage(ref sink);
                    operands.Clear();
                }
                else if (op is "ID" or "EI")
                {
                    // Should only appear inside BI handling above; skip if stray
                    if (operands.Count > 0) sink.OnUnexecutedOperands(op, operands);
                    operands.Clear();
                }
                else
                {
                    FlushComments(ref sink);
                    sink.OnOperator(op, operands);
                    if (TrackState)
                        ExecuteOperator(op, Arguments(op, operands), ref sink);
                    operands.Clear();
                }
            }
            else if (token is PdfObject pdfObj)
            {
                operands.Add(pdfObj);
            }
            else if (token is string keyword)
            {
                // §7.8.2: `true`/`false`/`null` are operand literals; anything
                // else here is an operator this walker does not implement, and
                // an unimplemented operator still TERMINATES its operands —
                // leaving them queued would let the next real operator read
                // them as its own (#980).
                if (keyword == "true") operands.Add(PdfBoolean.True);
                else if (keyword == "false") operands.Add(PdfBoolean.False);
                else if (keyword == "null") operands.Add(PdfNull.Instance);
                else
                {
                    if (operands.Count > 0) sink.OnUnexecutedOperands(keyword, operands);
                    operands.Clear();
                }
            }
        }

        // Operands no operator followed (#2256), and comments (#2257).
        if (operands.Count > 0) sink.OnUnexecutedOperands(null, operands);
        FlushComments(ref sink);
    }

    private void FlushComments<TSink>(ref TSink sink)
        where TSink : struct, IContentStreamSink
    {
        if (_pendingComments is not { Count: > 0 } comments) return;
        foreach (var (start, end) in comments)
            sink.OnSkippedBytes(_content.AsSpan(start, end - start));
        comments.Clear();
    }

    private void RecordSkipped(int start, int end)
    {
        // A parser can step one past the end of a truncated stream.
        end = Math.Min(end, _content.Length);
        if (!_walkingNested && start >= 0 && end > start) (_pendingComments ??= []).Add((start, end));
    }

    #region Operator execution

    /// <summary>
    /// A window onto the tail of the accumulated operand list — the operands an
    /// operator actually takes.
    ///
    /// <para>§7.8.2: an operator's operands are the objects that IMMEDIATELY
    /// precede it. When a stream leaves extra objects on the list (malformed,
    /// but it happens), the operator's own operands are the LAST n, not the
    /// first n. Reading from the front instead silently mis-executes:
    /// <c>&lt;&lt;/K /V&gt;&gt; (Text) Tj</c> showed the DICTIONARY and dropped
    /// the string. That was a real divergence — ContentStreamParser lost the
    /// text and TextExtractor did not, because the extractor's tokenizer
    /// discarded dictionaries outright — and #980's gate documented it as
    /// untested rather than pinning it. Consolidating the walk forced the
    /// question; this answers it in the direction that keeps the text.</para>
    ///
    /// <para>The view is EXECUTION-only. The sink still receives the complete
    /// operand list, so <see cref="ContentStreamWriter"/> round-trips every
    /// token that was there — trimming what gets recorded would turn a
    /// mis-execution into data loss on rewrite, which for redaction output is
    /// the worse failure.</para>
    /// </summary>
    private readonly struct OperandView(List<PdfObject> items, int offset, int count)
    {
        public int Count => count;
        public PdfObject this[int index] => items[offset + index];
    }

    /// <summary>
    /// Operand counts for the operators whose arity ISO 32000-2 fixes. Absent =
    /// variable (<c>SC</c>/<c>SCN</c>/<c>sc</c>/<c>scn</c> take as many colour
    /// components as the space has) and left untrimmed.
    /// </summary>
    private static readonly Dictionary<string, int> OperatorArity = new()
    {
        ["q"] = 0,
        ["Q"] = 0,
        ["BT"] = 0,
        ["ET"] = 0,
        ["T*"] = 0,
        ["n"] = 0,
        ["h"] = 0,
        ["W"] = 0,
        ["W*"] = 0,
        ["S"] = 0,
        ["s"] = 0,
        ["f"] = 0,
        ["F"] = 0,
        ["f*"] = 0,
        ["B"] = 0,
        ["B*"] = 0,
        ["b"] = 0,
        ["b*"] = 0,
        ["EMC"] = 0,
        ["BX"] = 0,
        ["EX"] = 0,

        ["Tj"] = 1,
        ["TJ"] = 1,
        ["'"] = 1,
        ["Tc"] = 1,
        ["Tw"] = 1,
        ["Tz"] = 1,
        ["TL"] = 1,
        ["Ts"] = 1,
        ["Tr"] = 1,
        ["w"] = 1,
        ["J"] = 1,
        ["j"] = 1,
        ["M"] = 1,
        ["i"] = 1,
        ["ri"] = 1,
        ["gs"] = 1,
        ["Do"] = 1,
        ["sh"] = 1,
        ["CS"] = 1,
        ["cs"] = 1,
        ["G"] = 1,
        ["g"] = 1,
        ["BMC"] = 1,
        ["MP"] = 1,

        ["Td"] = 2,
        ["TD"] = 2,
        ["m"] = 2,
        ["l"] = 2,
        ["Tf"] = 2,
        ["d"] = 2,
        ["d0"] = 2,
        ["BDC"] = 2,
        ["DP"] = 2,

        ["\""] = 3,
        ["rg"] = 3,
        ["RG"] = 3,

        ["re"] = 4,
        ["v"] = 4,
        ["y"] = 4,
        ["k"] = 4,
        ["K"] = 4,

        ["c"] = 6,
        ["cm"] = 6,
        ["Tm"] = 6,
        ["d1"] = 6,
    };

    /// <summary>
    /// The operands <paramref name="name"/> executes with, as a window onto
    /// <paramref name="operands"/>: the last n, where n is the arity ISO 32000-2
    /// fixes, or every operand when the arity is variable. The one rule both
    /// this walk and <see cref="ContentOperator.ExecutedOperands"/> use, so what
    /// redaction rewrites is what was drawn and located (#2252).
    ///
    /// <para>A text show's window ends at its LAST operand of the type it draws:
    /// a string for <c>Tj</c>, <c>'</c> and <c>"</c>, an array for <c>TJ</c>.
    /// Objects of another type after it are skipped (#2254). MuPDF keeps the
    /// last string and the last array in slots of their own and draws
    /// <c>(Hello) 5 Tj</c>, <c>(Hello) /N Tj</c> and <c>[(Hello)] (x) TJ</c>.
    /// Poppler and Ghostscript reject the operand type and draw nothing.
    /// Redaction must see what any major reader draws, so the walk takes
    /// MuPDF's reading. With nothing of that type, the plain trailing
    /// window stands (and draws nothing). A <c>"</c> with fewer than three
    /// operands in its window gets 0 for the missing <c>aw</c>/<c>ac</c>,
    /// as MuPDF does.</para>
    /// </summary>
    internal static (int Start, int Count) ExecutedWindow(string name, IReadOnlyList<PdfObject> operands)
    {
        if (!OperatorArity.TryGetValue(name, out var arity)) return (0, operands.Count);
        var end = operands.Count;   // exclusive
        if (name is "Tj" or "'" or "\"" or "TJ")
        {
            for (var i = operands.Count - 1; i >= 0; i--)
            {
                if (name == "TJ" ? operands[i] is PdfArray : operands[i] is PdfString)
                {
                    end = i + 1;
                    break;
                }
            }
        }
        var start = Math.Max(0, end - arity);
        return (start, end - start);
    }

    private static OperandView Arguments(string name, List<PdfObject> operands)
    {
        var (start, count) = ExecutedWindow(name, operands);
        return new OperandView(operands, start, count);
    }

    private void ExecuteOperator<TSink>(string name, OperandView operands, ref TSink sink)
        where TSink : struct, IContentStreamSink
    {
        if (ExecuteGraphicsStateOperator(name, operands)) return;
        if (ExecuteTextObjectOperator(name)) return;
        if (ExecuteTextStateOperator(name, operands)) return;
        if (ExecuteTextPositioningOperator(name, operands)) return;
        if (ExecuteTextShowingOperator(name, operands, ref sink)) return;
        if (ExecuteClippingOperator(name)) return;
        if (IsPathConstruction(name))
        {
            RecordPathOperator(name, operands);
            return;
        }
        ExecuteColorOperator(name, operands);
    }

    private bool ExecuteGraphicsStateOperator(string name, OperandView operands)
    {
        switch (name)
        {
            case "q":
                {
                    // §8.4.1 Table 52 puts the TEXT state parameters (font +
                    // size, Tc, Tw, Tz, TL, Ts, Tr) in the GRAPHICS state, so
                    // `q` saves them and `Q` restores them. Neither content
                    // parser did until #983: a producer that brackets a
                    // differently-styled run in q/Q left the font size, spacing
                    // and leading of that run applied to everything after the
                    // `Q`. mutool corroborates the spec reading (its stext
                    // reports the pre-`q` size after `Q`).
                    ThrowIfTooManySavedStates(_stateStack.Count);
                    var saved = _state.Clone();
                    saved.SavedTextState = CaptureTextState();
                    _stateStack.Push(saved);
                }
                return true;

            case "Q":
                // #1901: never below the current stream's floor — popping the
                // invoker's entry put the rest of the form under the page's
                // outer state and left the page's own `Q` nothing to pop.
                if (_stateStack.Count > _stateStackFloor)
                {
                    _state = _stateStack.Pop();
                    if (_state.SavedTextState is { } restored)
                        RestoreTextState(restored);
                }
                return true;

            case "cm":
                if (operands.Count >= 6)
                {
                    var a = GetNumber(operands[0]);
                    var b = GetNumber(operands[1]);
                    var c = GetNumber(operands[2]);
                    var d = GetNumber(operands[3]);
                    var e = GetNumber(operands[4]);
                    var f = GetNumber(operands[5]);
                    _state.MultiplyCtm(a, b, c, d, e, f);
                }
                return true;

            case "w":
                if (operands.Count >= 1)
                    _state.LineWidth = GetNumber(operands[0]);
                return true;

            case "J":
                if (operands.Count >= 1)
                    _state.LineCap = (int)GetNumber(operands[0]);
                return true;

            case "j":
                if (operands.Count >= 1)
                    _state.LineJoin = (int)GetNumber(operands[0]);
                return true;

            case "M":
                if (operands.Count >= 1)
                    _state.MiterLimit = GetNumber(operands[0]);
                return true;

            case "d":
                if (operands.Count >= 1)
                    SetDash(operands[0] as PdfArray, operands.Count >= 2 ? GetNumber(operands[1]) : 0);
                return true;

            case "gs":
                if (operands.Count >= 1 && operands[0] is PdfName gsName && _page != null)
                    ApplyExtGState(gsName.Value);
                return true;

            case "ri":
                if (operands.Count >= 1 && operands[0] is PdfName intentName)
                    _state.RenderingIntent = ColorSpaces.PdfRenderingIntents.FromName(intentName.Value);
                return true;

            // Path PAINTING consumes the pending clip (§8.5.4). The path's own
            // bounds are a sink concern — the walker owns only what survives
            // q/Q.
            case "S":
            case "s":
            case "f":
            case "F":
            case "f*":
            case "B":
            case "B*":
            case "b":
            case "b*":
            case "n":
                // §8.5.4: W/W* intersect the clipping path with the current path after the
                // painting operator has painted it.
                if (_state.PendingClip != null && !_path.IsEmpty)
                    _state.Clip = _path.ToClip(_state.PendingClip == "W*", _state.CtmTransform, _state.Clip);
                _state.PendingClip = null;
                _path.Clear();
                return true;

            default:
                return false;
        }
    }

    /// <summary>
    /// The §8.4.1 Table 52 text-state parameters, plus the per-font state
    /// <c>Tf</c> derives from the font dictionary. Restoring the NAME and SIZE
    /// alone would leave a walker that reports "F1 @ 12" while decoding through
    /// the bracketed font's ToUnicode/CID maps, which is a worse failure than
    /// not restoring at all. The derived members are all
    /// immutable-per-font references, so this is a handful of pointer copies —
    /// no <see cref="LoadFont"/> re-parse on restore.
    ///
    /// The text matrix is deliberately ABSENT: Table 52 does not list it, it is
    /// reset by <c>BT</c>, and q/Q may not appear inside a text object (§8.2).
    /// #983.
    ///
    /// <para>A class, not a struct: <see cref="ContentStreamParser"/> stamps one
    /// on every text-showing operator it emits (<see cref="ContentOperator.TextState"/>),
    /// and a struct would widen every operator, not only those.</para>
    /// </summary>
    /// <param name="FontExtGState">The ExtGState whose <c>/Font</c> entry
    /// (§8.4.5 Table 58) selected the current font, or null when <c>Tf</c> did.
    /// Such a font has no resource name for <paramref name="FontName"/> to hold,
    /// so a consumer that re-emits text under this state re-applies the
    /// ExtGState instead (#1830).</param>
    internal sealed record TextStateSnapshot(
        double FontSize,
        string FontName,
        string? FontExtGState,
        PdfDictionary? CurrentFont,
        Fonts.GlyphUnicodeDecoder Decoder,
        bool Is2ByteFont,
        PdfDictionary? CidFontDict,
        Fonts.CidFontWidths? CidMetrics,
        bool IsVerticalWriting,
        Fonts.CidCMap? RegisteredEncodingCMap,
        IReadOnlyDictionary<int, string>? RegisteredCidToUnicode,
        double TextLeading,
        double CharSpacing,
        double WordSpacing,
        double HorizontalScaling,
        double TextRise,
        int TextRenderMode);

    internal TextStateSnapshot CaptureTextState() => new(
        _fontSize, _fontName, _fontExtGState, _currentFont, _decoder, _is2ByteFont,
        _cidFontDict, _cidMetrics, _isVerticalWriting, _registeredEncodingCMap,
        _registeredCidToUnicode, _textLeading, _charSpacing, _wordSpacing,
        _horizontalScaling, _textRise, _textRenderMode);

    private void RestoreTextState(TextStateSnapshot s)
    {
        _fontSize = s.FontSize;
        _fontName = s.FontName;
        _fontExtGState = s.FontExtGState;
        _currentFont = s.CurrentFont;
        _decoder = s.Decoder;
        _is2ByteFont = s.Is2ByteFont;
        _cidFontDict = s.CidFontDict;
        _cidMetrics = s.CidMetrics;
        _isVerticalWriting = s.IsVerticalWriting;
        _registeredEncodingCMap = s.RegisteredEncodingCMap;
        _registeredCidToUnicode = s.RegisteredCidToUnicode;
        _textLeading = s.TextLeading;
        _charSpacing = s.CharSpacing;
        _wordSpacing = s.WordSpacing;
        _horizontalScaling = s.HorizontalScaling;
        _textRise = s.TextRise;
        _textRenderMode = s.TextRenderMode;
    }

    private bool ExecuteTextObjectOperator(string name)
    {
        switch (name)
        {
            case "BT":
                _tm_a = 1; _tm_b = 0; _tm_c = 0; _tm_d = 1; _tm_e = 0; _tm_f = 0;
                _tlm_e = 0; _tlm_f = 0;
                return true;

            case "ET":
                return true;

            default:
                return false;
        }
    }

    private string ShareFontName(string fontName)
    {
        _fontNames ??= new Dictionary<string, string>(StringComparer.Ordinal);
        if (_fontNames.TryGetValue(fontName, out var shared))
            return shared;
        _fontNames[fontName] = fontName;
        return fontName;
    }

    private bool ExecuteTextStateOperator(string name, OperandView operands)
    {
        switch (name)
        {
            case "Tf":
                if (operands.Count >= 2)
                {
                    _fontName = operands[0] is PdfName n ? ShareFontName(n.Value) : "";
                    _fontExtGState = null;
                    _fontSize = GetNumber(operands[1]);
                    LoadFont();
                }
                return true;

            case "TL":
                if (operands.Count >= 1)
                    _textLeading = GetNumber(operands[0]);
                return true;

            case "Tc":
                if (operands.Count >= 1)
                    _charSpacing = GetNumber(operands[0]);
                return true;

            case "Tw":
                if (operands.Count >= 1)
                    _wordSpacing = GetNumber(operands[0]);
                return true;

            case "Tz":
                if (operands.Count >= 1)
                    _horizontalScaling = GetNumber(operands[0]);
                return true;

            case "Tr":
                // §9.3.6. Carried to the sinks since #1607 -- an invisible
                // glyph is extractable text that never appears on the page.
                if (operands.Count >= 1)
                    _textRenderMode = (int)GetNumber(operands[0]);
                return true;

            case "Ts":
                if (operands.Count >= 1)
                    _textRise = GetNumber(operands[0]);
                return true;

            default:
                return false;
        }
    }

    private bool ExecuteTextPositioningOperator(string name, OperandView operands)
    {
        switch (name)
        {
            case "Td":
                MoveTextPosition(operands, setLeading: false);
                return true;

            case "TD":
                MoveTextPosition(operands, setLeading: true);
                return true;

            case "Tm":
                if (operands.Count >= 6)
                {
                    _tm_a = GetNumber(operands[0]);
                    _tm_b = GetNumber(operands[1]);
                    _tm_c = GetNumber(operands[2]);
                    _tm_d = GetNumber(operands[3]);
                    _tm_e = GetNumber(operands[4]);
                    _tm_f = GetNumber(operands[5]);
                    _tlm_e = _tm_e;
                    _tlm_f = _tm_f;
                }
                return true;

            case "T*":
                MoveToNextTextLine();
                return true;

            default:
                return false;
        }
    }

    private bool ExecuteTextShowingOperator<TSink>(string name, OperandView operands, ref TSink sink)
        where TSink : struct, IContentStreamSink
    {
        switch (name)
        {
            case "Tj":
                if (operands.Count >= 1)
                {
                    sink.OnTextShowBegin();
                    ShowTextObject(operands[0], ref sink);
                    sink.OnTextShowEnd();
                }
                return true;

            case "TJ":
                if (operands.Count >= 1 && operands[0] is PdfArray arr)
                {
                    sink.OnTextShowBegin();
                    ShowTextArray(arr, ref sink);
                    sink.OnTextShowEnd();
                }
                return true;

            case "'":
                MoveToNextTextLine();
                if (operands.Count >= 1)
                {
                    sink.OnTextShowBegin();
                    ShowTextObject(operands[0], ref sink);
                    sink.OnTextShowEnd();
                }
                return true;

            case "\"":
                if (operands.Count >= 1)
                {
                    // aw ac string; a short window (#2254) reads 0 for what is
                    // missing, from the end: (s) is aw 0 ac 0, 5 (s) is aw 5 ac 0.
                    _wordSpacing = operands.Count >= 2 ? GetNumber(operands[0]) : 0;
                    _charSpacing = operands.Count >= 3 ? GetNumber(operands[1]) : 0;
                    MoveToNextTextLine();
                    sink.OnTextShowBegin();
                    ShowTextObject(operands[operands.Count - 1], ref sink);
                    sink.OnTextShowEnd();
                }
                return true;

            default:
                return false;
        }
    }

    private PathRecorder _path = new();

    /// <summary>The path under construction. In <see cref="IContentStreamSink.OnOperator"/> of a painting operator, the path it paints.</summary>
    internal PathRecorder CurrentPath => _path;

    private void RecordPathOperator(string name, OperandView operands)
    {
        double N(int i) => i < operands.Count ? GetNumber(operands[i]) : 0;
        switch (name)
        {
            case "m" when operands.Count >= 2: _path.MoveTo(N(0), N(1)); break;
            case "l" when operands.Count >= 2: _path.LineTo(N(0), N(1)); break;
            case "c" when operands.Count >= 6: _path.CurveTo(N(0), N(1), N(2), N(3), N(4), N(5)); break;
            case "v" when operands.Count >= 4: _path.CurveFromCurrent(N(0), N(1), N(2), N(3)); break;
            case "y" when operands.Count >= 4: _path.CurveToEnd(N(0), N(1), N(2), N(3)); break;
            case "h": _path.Close(); break;
            case "re" when operands.Count >= 4: _path.Rectangle(N(0), N(1), N(2), N(3)); break;
        }
    }

    private bool ExecuteClippingOperator(string name)
    {
        switch (name)
        {
            case "W":
                _state.PendingClip = "W";
                return true;

            case "W*":
                _state.PendingClip = "W*";
                return true;

            default:
                return false;
        }
    }

    private void ExecuteColorOperator(string name, OperandView operands)
    {
        if (name is "d1")
        {
            // §9.6.5: d1 declares an uncoloured glyph; its colour comes from
            // the show, and colour operators in the procedure are ignored.
            if (_state.InType3Glyph) _state.ColorLocked = true;
            return;
        }

        if (!IsColorOperator(name) || _state.ColorLocked)
            return;

        // Any colour operator replaces a pattern selection; scn/SCN with a
        // name operand makes one (§8.7.3.1), remembering the stream it was
        // selected in (§8.7.2).
        switch (name)
        {
            case "scn":
                if (operands.Count >= 1 && operands[operands.Count - 1] is PdfName fillPattern)
                {
                    _state.FillPatternName = fillPattern.Value;
                    _state.FillPatternEntry = _state.Entry;
                }
                else
                {
                    ClearFillPattern();
                }
                break;
            case "SCN":
                if (operands.Count >= 1 && operands[operands.Count - 1] is PdfName strokePattern)
                {
                    _state.StrokePatternName = strokePattern.Value;
                    _state.StrokePatternEntry = _state.Entry;
                }
                else
                {
                    ClearStrokePattern();
                }
                break;
            case "cs" or "sc" or "g" or "rg" or "k":
                ClearFillPattern();
                break;
            case "CS" or "SC" or "G" or "RG" or "K":
                ClearStrokePattern();
                break;
        }

        var stroking = name is "CS" or "SC" or "SCN" or "G" or "RG" or "K";
        var current = stroking ? _state.StrokeColor : _state.FillColor;
        var resources = CurrentResources;
        if (_executingOp is { } op && _colorSettings.TryGetValue(op, out var kept)
            && (kept.Setting.Kind == ColorSettingKind.Device
                || (ReferenceEquals(kept.Current, current) && ReferenceEquals(kept.Resources, resources))))
        {
            if (stroking) _state.StrokeColor = kept.Setting;
            else _state.FillColor = kept.Setting;
            return;
        }

        var next = name switch
        {
            "CS" or "cs" => operands.Count >= 1 && operands[0] is PdfName space
                ? new ColorSetting(ColorSettingKind.Space, space.Value, null, current, resources)
                : null,
            "G" or "g" => DeviceColor("DeviceGray", 1),
            "RG" or "rg" => DeviceColor("DeviceRGB", 3),
            "K" or "k" => DeviceColor("DeviceCMYK", 4),
            _ => new ColorSetting(ColorSettingKind.Components, current.Space, CopyOperands(operands), current, resources),
        };
        if (next == null)
            return;
        if (stroking) _state.StrokeColor = next;
        else _state.FillColor = next;
        // The same setting for the same operator under the same colour and resources, so
        // what the renderer derives from it is derived once (#2386 step 6h).
        if (_executingOp != null)
            _colorSettings[_executingOp] = (current, resources, next);

        // §8.6.8: too few operands leave the colour as it was.
        ColorSetting? DeviceColor(string space, int components) => operands.Count >= components
            ? new ColorSetting(ColorSettingKind.Device, space, CopyOperands(operands), null, null)
            : null;
    }

    private static PdfObject[] CopyOperands(OperandView operands)
    {
        var copy = new PdfObject[operands.Count];
        for (var i = 0; i < copy.Length; i++)
            copy[i] = operands[i];
        return copy;
    }

    private PdfDictionary? CurrentResources => _resourcesStack.Count > 0 ? _resourcesStack.Peek() : null;

    private readonly Dictionary<ContentOperator, (ColorSetting Current, PdfDictionary? Resources, ColorSetting Setting)> _colorSettings =
        new(ReferenceEqualityComparer.Instance);

    private void ClearFillPattern()
    {
        _state.FillPatternName = null;
        _state.FillPatternEntry = null;
    }

    private void ClearStrokePattern()
    {
        _state.StrokePatternName = null;
        _state.StrokePatternEntry = null;
    }

    private static bool IsColorOperator(string name) => name is
        "CS" or "cs" or "SC" or "SCN" or "sc" or "scn" or "G" or "g" or "RG" or "rg" or "K" or "k";

    private void MoveTextPosition(OperandView operands, bool setLeading)
    {
        if (operands.Count < 2)
            return;

        var tx = GetNumber(operands[0]);
        var ty = GetNumber(operands[1]);
        if (setLeading)
            _textLeading = -ty;

        // §9.4.2: Tlm' = [1 0 0 1 tx ty] × Tlm — text-space offset composed
        // through the matrix's linear part. The raw add stacked every line of
        // a `1 Tf` + scaled-`Tm` document onto the first, which both made
        // operator bboxes overlap lines they weren't on and marched extracted
        // letters off-page under flipped matrices (#942/#899).
        _tlm_e += tx * _tm_a + ty * _tm_c;
        _tlm_f += tx * _tm_b + ty * _tm_d;
        _tm_e = _tlm_e;
        _tm_f = _tlm_f;
    }

    private void MoveToNextTextLine()
    {
        // §9.4.2: T* ≡ `0 -TL Td` — composed like MoveTextPosition above.
        _tlm_e += -_textLeading * _tm_c;
        _tlm_f += -_textLeading * _tm_d;
        _tm_e = _tlm_e;
        _tm_f = _tlm_f;
    }

    #endregion

    #region Glyph walk

    private void ShowTextObject<TSink>(PdfObject obj, ref TSink sink)
        where TSink : struct, IContentStreamSink
    {
        // Use the RAW string bytes. Text-showing operands are font-encoded
        // byte codes, not PDFDoc/UTF-16 text — round-tripping through
        // PdfString.Value's document-string decode heuristics and Latin-1
        // mangles any byte the heuristic maps above U+00FF (Latin-1 clamps it
        // to '?'), which garbled every multi-byte CJK code (#515).
        if (obj is PdfString ps)
            ShowTextBytes(ps.Bytes, -1, ref sink);   // -1: a plain Tj, not a TJ array element
    }

    private void ShowTextArray<TSink>(PdfArray arr, ref TSink sink)
        where TSink : struct, IContentStreamSink
    {
        int elementIndex = 0;
        foreach (var item in arr)
        {
            if (item is PdfString ps)
            {
                // Raw font-encoded bytes — see ShowTextObject (#515).
                ShowTextBytes(ps.Bytes, elementIndex, ref sink);
            }
            else if (item is PdfInteger pi)
            {
                ApplyTjAdjustment(pi.Value, ref sink);
            }
            else if (item is PdfReal pr)
            {
                ApplyTjAdjustment(pr.Value, ref sink);
            }
            elementIndex++;   // #1092: every array item is an element, adjustments included
        }
    }

    private void ShowTextBytes<TSink>(byte[] bytes, int tjElementIndex, ref TSink sink)
        where TSink : struct, IContentStreamSink
    {
        sink.OnStringBegin();

        if (_registeredEncodingCMap != null)
        {
            // Registered CMap codespaces drive segmentation — mixed 1/2-byte
            // codes (90ms-RKSJ-H) would be garbled by a fixed stride (#515).
            int offset = 0;   // #1092: byte offset of this code within the operand
            foreach (var (code, cid, byteLength) in _registeredEncodingCMap.DecodeDetailed(bytes))
            {
                EmitGlyph(code, cid, byteLength, offset, tjElementIndex, ref sink);
                offset += byteLength;
            }
        }
        else
        {
            int stride = _is2ByteFont ? 2 : 1;
            for (int i = 0; i + stride <= bytes.Length; i += stride)
            {
                int charCode = _is2ByteFont
                    ? (bytes[i] << 8) | bytes[i + 1]
                    : bytes[i];
                EmitGlyph(charCode, charCode, stride, i, tjElementIndex, ref sink);  // #1092: i is the byte offset
            }
        }

        sink.OnStringEnd(bytes.Length);
    }

    /// <summary>
    /// Resolve one glyph for a decoded source code and advance the pen.
    /// <paramref name="cid"/> equals <paramref name="charCode"/> except under a
    /// registered encoding CMap (#515); widths are CID-keyed (§9.7.4.3).
    /// </summary>
    private void EmitGlyph<TSink>(
        int charCode, int cid, int byteLength, int operandByteOffset, int tjElementIndex, ref TSink sink)
        where TSink : struct, IContentStreamSink
    {
        var unicode = _decoder.Decode(charCode, cid, _registeredCidToUnicode);
        var charWidth = GetCharWidth(cid);

        // Transform position. §9.4.4 puts the rise in the text rendering
        // matrix as the translation (0, Ts) INSIDE Tm, so it is a text-space
        // offset and must be composed through the matrix's linear part —
        // the same §9.4.2 arithmetic MoveTextPosition does. Adding it raw to
        // _tm_f put a `6 Ts` under a `12 0 0 12 Tm` matrix 6 units up
        // instead of 72 (#980).
        var (x, y) = TransformTextPoint(
            _tm_e + _textRise * _tm_c,
            _tm_f + _textRise * _tm_d);

        // Glyph advance and ascent are TEXT-space DISPLACEMENTS. Th
        // (horizontal scaling) applies only in horizontal writing
        // (§9.2.4/§9.4.4).
        var advanceTextSpace = _isVerticalWriting
            ? charWidth * _fontSize / 1000.0
            : charWidth * _fontSize * (_horizontalScaling / 100.0) / 1000.0;
        // #1190: for a Type3 font the ascent, like the advance width (#1103),
        // must be scaled by the /FontMatrix — the vertical factor FontMatrix[3].
        // Without it a 299 Tf Type3 glyph (glyph-space units) built a 299-unit-tall
        // cell that pushed the centre off the page, so the #1101 visible-window
        // match tally rejected it and RedactText reported 0 while still removing it.
        // No-op (1.0) for non-Type3 and the ubiquitous [0.001 0 0 0.001] matrix.
        var ascentTextSpace = _fontSize * Type3HeightScale(_currentFont);

        // Map both displacements through the text-matrix × CTM linear parts
        // before they touch the user-space pen position — adding the raw
        // text-space scalars onto (x, y) drops the matrix scale, which under
        // the ubiquitous `1 Tf` + `s 0 0 s Tm` producer idiom yielded a box
        // s times too small in BOTH axes while the pen advance (which DOES
        // apply the matrix) kept positions correct (#833/#980).
        var (wx, wy) = TransformTextVector(advanceTextSpace, 0);
        var (hx, hy) = TransformTextVector(0, ascentTextSpace);
        var glyphWidth = Math.Sqrt(wx * wx + wy * wy);

        // Word spacing fires only on the SINGLE-BYTE code 32 (§9.3.3).
        var spacing = _charSpacing;
        if (byteLength == 1 && charCode == 32) spacing += _wordSpacing;

        PdfRectangle cell;
        double displacementThousandths;
        double ty = 0;

        if (_isVerticalWriting)
        {
            // Vertical writing (§9.7.4.3): the pen is the VERTICAL origin —
            // the cell is centered on it via the /W2 position vector (default
            // vx = w0/2) and spans DOWN by the vertical displacement w1y.
            var vm = GetVerticalMetrics(cid);
            var (vxx, _) = TransformTextVector(vm.Vx * _fontSize / 1000.0, 0);
            var (chx, chy) = TransformTextVector(0, Math.Abs(vm.W1Y) * _fontSize / 1000.0);
            var cellHeight = Math.Sqrt(chx * chx + chy * chy);
            if (cellHeight <= 0) cellHeight = Math.Abs(hy) > 0 ? Math.Abs(hy) : glyphWidth;
            cell = new PdfRectangle(x - vxx, y - cellHeight, x - vxx + glyphWidth, y);

            // ty = w1y·Tfs + Tc + Tw from /W2 (else /DW2, default −1000 → down
            // the page), no Th (§9.4.4).
            displacementThousandths = vm.W1Y;
            ty = (vm.W1Y / 1000.0) * _fontSize + spacing;
        }
        else
        {
            cell = AxisAlignedBox(x, y, wx, wy, hx, hy);
            displacementThousandths = charWidth;
        }

        // #2008: the advance direction, from the matrices alone so a zero-width
        // glyph has one too. A degenerate matrix has none; it reads as upright.
        // tx = (w0·Tfs + Tc + Tw)·Th (§9.4.4): a negative Tfs reverses the advance
        // like a negative Th does. A `-140 Tf` under a negative-scale Tm writes
        // upright text left to right; without the Tfs sign it read as turned by π,
        // and the join measured every gap from the wrong edge ("S im u ltaneously",
        // 0086649, #2242).
        var advanceSign = (_horizontalScaling < 0) != (_fontSize < 0) ? -1 : 1;
        var (bx, by) = TransformTextVector(advanceSign, 0);
        var baselineAngle = bx == 0 && by == 0 ? 0 : Math.Atan2(by, bx);

        // tx = (w0·Tfs + Tc + Tw)·Th: Tc runs with the glyph advance unless Tfs
        // reverses it. |(bx, by)| is the matrices' scale along the advance.
        var charSpacingAlongAdvance = _isVerticalWriting
            ? 0
            : _charSpacing * Math.Abs(_horizontalScaling) / 100.0 * Math.Sqrt(bx * bx + by * by)
              * (_fontSize < 0 ? -1 : 1);

        var glyph = new WalkedGlyph(
            charCode, cid, byteLength, unicode,
            x, y, cell, glyphWidth,
            _fontSize, _fontName,
            displacementThousandths, spacing, _isVerticalWriting, _isCidFont,
            operandByteOffset, tjElementIndex, _textRenderMode, baselineAngle,
            charSpacingAlongAdvance);
        sink.OnGlyph(in glyph);

        // Advance the text position (§9.4.4).
        if (_isVerticalWriting)
        {
            _tm_e += ty * _tm_c;
            _tm_f += ty * _tm_d;
        }
        else
        {
            // tx = (w0·Tfs + Tc + Tw)·Th — the spacing terms sit INSIDE
            // the horizontal-scaling factor (§9.4.4). #734
            var tx = ((charWidth / 1000.0) * _fontSize + spacing) * (_horizontalScaling / 100.0);
            _tm_e += tx * _tm_a;
            _tm_f += tx * _tm_b;
        }
    }

    /// <summary>
    /// TJ position adjustment, subtracted from the coordinate of the WRITING
    /// direction (§9.4.3): horizontal → tx (scaled by Th), vertical → ty
    /// (no Th). #515
    /// </summary>
    private void ApplyTjAdjustment<TSink>(double adj, ref TSink sink)
        where TSink : struct, IContentStreamSink
    {
        if (_isVerticalWriting)
        {
            var ty = -(adj / 1000.0) * _fontSize;
            _tm_e += ty * _tm_c;
            _tm_f += ty * _tm_d;
        }
        else
        {
            // tx is a TEXT-SPACE distance and must be composed through the
            // matrix's linear part exactly like the §9.4.4 glyph advance above
            // — `e -= tx` is correct only for an unscaled, unrotated Tm. #1391
            // is the §9.4.3 survivor of the same defect #942 fixed for §9.4.2:
            // under the ubiquitous `/F1 1 Tf` + scaled-`Tm` idiom every TJ
            // kern was applied at 1/scale of its true size, and under a
            // rotated matrix it moved the wrong AXIS entirely.
            var tx = -(adj / 1000.0) * _fontSize * (_horizontalScaling / 100.0);
            _tm_e += tx * _tm_a;
            _tm_f += tx * _tm_b;
        }

        sink.OnTjAdjustment(adj);
    }

    /// <summary>
    /// Vertical metrics for <paramref name="cid"/> — /W2, else the §9.7.4.3
    /// defaults (w1y from /DW2, v = (w0∕2, DW2[0])).
    /// </summary>
    private Fonts.CidVerticalMetrics GetVerticalMetrics(int cid)
        => _cidMetrics?.GetVerticalMetrics(cid)
            ?? new Fonts.CidVerticalMetrics(
                Fonts.CidFontWidths.SpecDefaultVerticalDisplacement,
                GetCharWidth(cid) / 2,
                Fonts.CidFontWidths.SpecDefaultVerticalOriginY);

    private (double x, double y) TransformTextPoint(double tx, double ty)
    {
        // Apply CTM to text position
        var x = tx * _state.Ctm_a + ty * _state.Ctm_c + _state.Ctm_e;
        var y = tx * _state.Ctm_b + ty * _state.Ctm_d + _state.Ctm_f;
        return (x, y);
    }

    /// <summary>
    /// Map a text-space DISPLACEMENT vector through the LINEAR parts of the
    /// text matrix and then the CTM (no translation). Glyph width/height are
    /// displacements, not points (#833, #980).
    /// </summary>
    private (double dx, double dy) TransformTextVector(double vx, double vy)
    {
        var tx = vx * _tm_a + vy * _tm_c;
        var ty = vx * _tm_b + vy * _tm_d;
        return (tx * _state.Ctm_a + ty * _state.Ctm_c,
                tx * _state.Ctm_b + ty * _state.Ctm_d);
    }

    /// <summary>
    /// Axis-aligned bounding box of the parallelogram spanned from origin
    /// (<paramref name="ox"/>, <paramref name="oy"/>) by the width vector
    /// (wx, wy) and height vector (hx, hy) (#833, #980).
    /// </summary>
    private static PdfRectangle AxisAlignedBox(
        double ox, double oy, double wx, double wy, double hx, double hy)
    {
        double x2 = ox + wx, x3 = ox + hx, x4 = ox + wx + hx;
        double y2 = oy + wy, y3 = oy + hy, y4 = oy + wy + hy;
        double left = Math.Min(Math.Min(ox, x2), Math.Min(x3, x4));
        double right = Math.Max(Math.Max(ox, x2), Math.Max(x3, x4));
        double bottom = Math.Min(Math.Min(oy, y2), Math.Min(y3, y4));
        double top = Math.Max(Math.Max(oy, y2), Math.Max(y3, y4));
        return new PdfRectangle(left, bottom, right, top);
    }

    #endregion

    #region Inline images

    /// <summary>
    /// PDF spec ISO 32000-2:2020, Table 91 — inline image dict
    /// abbreviations. PDF allows either spelling on every key, but when
    /// BOTH appear in the same inline-image dict the spec was silent
    /// from PDF 1.0 (1993) until 2020. The PDF Association resolved
    /// (pdf-association/pdf-issues#3) that <b>the abbreviated key shall
    /// take precedence</b>. Without this, parsers that pick the wrong
    /// key get out of sync with the content stream — most viewers
    /// (Acrobat, Firefox, Chrome/PDFium, mutool) all needed fixes;
    /// see the SafeDocs test fixture <c>issue14256.pdf</c> which is
    /// specifically designed to exercise the eight semantic
    /// collisions in Table 91.
    /// </summary>
    private static readonly Dictionary<string, string> InlineImageFullToAbbrev = new()
    {
        ["BitsPerComponent"] = "BPC",
        ["ColorSpace"] = "CS",
        ["Decode"] = "D",
        ["DecodeParms"] = "DP",
        ["Filter"] = "F",
        ["Height"] = "H",
        ["ImageMask"] = "IM",
        ["Interpolate"] = "I",
        ["Length"] = "L",
        ["Width"] = "W",
    };

    /// <summary>
    /// The set of abbreviated forms (RHS of <see cref="InlineImageFullToAbbrev"/>)
    /// for fast O(1) "is this an abbreviated key?" lookups during parse.
    /// </summary>
    private static readonly HashSet<string> InlineImageAbbreviatedKeys =
        new(InlineImageFullToAbbrev.Values);

    /// <summary>
    /// Parse an inline image (§8.9.7).
    /// Called immediately after the BI token is consumed.
    /// Reads the image-parameter key-value pairs, skips past ID, and
    /// consumes the binary image data up to (and including) EI.
    ///
    /// Key normalization: full-form keys (e.g. <c>/Width</c>) are
    /// stored under their abbreviated equivalent (<c>/W</c>) so
    /// downstream code only sees one spelling. When both forms appear
    /// in the same dict, the abbreviated wins regardless of source
    /// order — implements the PDF Association's pdf-issues#3 ruling.
    /// </summary>
    private void ParseInlineImage<TSink>(ref TSink sink)
        where TSink : struct, IContentStreamSink
    {
        // --- 1. Parse abbreviated image parameters until 'ID' ---
        var imageParams = new PdfDictionary();
        // Tracks which abbreviated keys were *explicitly* set by the
        // source (i.e. an entry like `/W 10`, not `/Width 10` mapped).
        // When an explicit abbreviated key is present, later full-form
        // entries for the same semantic are ignored — abbreviated wins.
        var explicitlyAbbreviated = new HashSet<string>();

        while (_pos < _content.Length)
        {
            SkipWhitespaceAndComments();
            if (_pos >= _content.Length) break;

            // Peek: is this 'ID'?
            if (_content[_pos] == 'I' && _pos + 1 < _content.Length && _content[_pos + 1] == 'D' &&
                (_pos + 2 >= _content.Length || IsWhitespaceByte(_content[_pos + 2])))
            {
                _pos += 2; // consume 'ID'
                // Consume exactly one whitespace char that separates ID from data (per spec)
                if (_pos < _content.Length && IsWhitespaceByte(_content[_pos]))
                    _pos++;
                break;
            }

            var keyStart = _pos;
            var keyToken = ParseToken();
            if (keyToken is not PdfName keyName)
            {
                RecordSkipped(keyStart, _pos);
                continue;
            }
            var rawKey = keyName.Value;

            // Determine the canonical (abbreviated) storage key and
            // whether this key would be ignored under the precedence
            // rule. A full-form key is ignored iff its abbreviated
            // counterpart was explicitly set earlier.
            string canonicalKey = rawKey;
            bool ignore = false;
            if (InlineImageFullToAbbrev.TryGetValue(rawKey, out var ab))
            {
                canonicalKey = ab;
                if (explicitlyAbbreviated.Contains(ab)) ignore = true;
            }
            else if (InlineImageAbbreviatedKeys.Contains(rawKey))
            {
                explicitlyAbbreviated.Add(rawKey);
            }

            SkipWhitespaceAndComments();
            var valToken = ParseToken();
            if (ignore) continue;                   // abbreviated already won

            // ParseToken returns a `string` for keywords (because that's
            // how operator names propagate back to the main loop). For
            // inline-image dict values the only legal keywords are
            // booleans — promote those into proper PdfBoolean so
            // dict.GetBool("IM") works downstream.
            PdfObject? valObj = valToken switch
            {
                PdfObject obj => obj,
                "true" => PdfBoolean.True,
                "false" => PdfBoolean.False,
                _ => null,
            };
            if (valObj != null)
                imageParams[canonicalKey] = valObj;
        }

        // --- 2. Locate the end of the image data (past 'EI') ---
        // dataStart is the first byte of binary image data (the byte after
        // the single whitespace following ID, already consumed above).
        // dataEnd is the exclusive end of that data; the slice in between is
        // captured verbatim so the round-trip (rewrite) is lossless. (#354)
        //
        // §8.9.7 says ID is followed by EXACTLY ONE whitespace byte, and the
        // byte after it is data. Producers write CRLF anyway. pdf.js
        // bug1065245.pdf ends every one of its three inline images' ID with
        // `0d 0a` before the JPEG SOI:
        //
        //     ... I D 0d 0a ff d8 ff e0 ...
        //
        // Consuming only the `\r` left the data starting on `\n`, so the JPEG
        // decoder never found ffd8 at offset 0, returned null, and the page
        // rendered blank — while mutool and pdftocairo both draw it. Treat a
        // CRLF PAIR as the single separator, which is what they do.
        //
        // Deliberately narrow: only the exact `\r\n` pair, never a general
        // "skip all whitespace". For unfiltered inline image data the first
        // real byte can legitimately BE 0x0A or 0x20, and skipping those would
        // shift every sample by one — corrupting the image instead of failing
        // to draw it, which is the worse outcome.
        if (_pos > 0 && _pos < _content.Length &&
            _content[_pos - 1] == (byte)'\r' && _content[_pos] == (byte)'\n')
        {
            _pos++;
        }

        int dataStart = _pos;
        int dataEnd;
        bool consumed = false;

        // 2a. Trust an explicit data length when present (/L — PDF 2.0 §8.9.7;
        // or full-form /Length mapped to the canonical "L" key). Skip exactly
        // that many bytes and confirm EI follows. This avoids false-positive
        // 'EI' matches inside binary image data, which the byte-scan below
        // cannot reliably distinguish. (Issue #347)
        dataEnd = _content.Length;
        if (imageParams.GetOptional("L") is PdfInteger lenObj &&
            lenObj.Value > 0 && lenObj.Value <= int.MaxValue)
        {
            int afterData = _pos + (int)lenObj.Value;
            if (afterData <= _content.Length)
            {
                int probe = afterData;
                while (probe < _content.Length && IsWhitespaceByte(_content[probe])) probe++;
                if (probe + 1 < _content.Length &&
                    _content[probe] == 'E' && _content[probe + 1] == 'I' &&
                    (probe + 2 >= _content.Length || IsWordBoundaryByte(_content[probe + 2])))
                {
                    dataEnd = afterData; // data is exactly /L bytes
                    _pos = probe + 2;    // consume 'EI'
                    consumed = true;
                }
                // length present but EI didn't line up → fall back to scanning
            }
        }

        // 2b. No usable length: scan for 'EI' at a word boundary, consuming raw
        // image data. Each iteration advances _pos by at least one byte and
        // does a constant-time boundary check, so this is O(n) in the data size
        // and always terminates. A safety bound bails on absurd input — an
        // inline image with no /L that exceeds MaxInlineImageScanBytes without a
        // boundary EI is treated as malformed rather than scanned to the end of
        // a huge stream. (#347)
        if (!consumed)
        {
            dataEnd = _content.Length;
            while (_pos < _content.Length)
            {
                if (_pos - dataStart > MaxInlineImageScanBytes)
                    throw new PdfParseException(
                        $"Inline image (no /L) exceeded {MaxInlineImageScanBytes} bytes without an EI marker");
                if (IsWhitespaceByte(_content[_pos]) || _pos == dataStart)
                {
                    // Consume the whitespace, then check for 'EI'
                    int wsPos = _pos;
                    if (_pos != dataStart) _pos++; // skip whitespace byte

                    if (_pos + 1 < _content.Length &&
                        _content[_pos] == 'E' && _content[_pos + 1] == 'I' &&
                        (_pos + 2 >= _content.Length || IsWordBoundaryByte(_content[_pos + 2])))
                    {
                        // Data ends at the delimiter whitespace before EI
                        // (wsPos); the empty-data case (_pos == dataStart on
                        // the first iteration) leaves dataEnd == dataStart.
                        dataEnd = wsPos;
                        _pos += 2; // consume 'EI'
                        break;
                    }
                    // Not EI — roll back to whitespace position and advance one
                    _pos = wsPos + 1;
                }
                else
                {
                    _pos++;
                }
            }
        }

        // Capture the raw image data verbatim so ContentStreamWriter can
        // re-emit BI…ID<data>EI on round-trip. Clamp defensively in case a
        // malformed stream left the indices crossed or out of range.
        byte[] imageData = Array.Empty<byte>();
        if (dataEnd > dataStart && dataStart >= 0 && dataEnd <= _content.Length)
        {
            imageData = new byte[dataEnd - dataStart];
            Array.Copy(_content, dataStart, imageData, 0, dataEnd - dataStart);
        }

        FlushComments(ref sink);
        sink.OnInlineImage(imageParams, imageData);
    }

    private static bool IsWhitespaceByte(byte b) =>
        b == 0x20 || b == 0x09 || b == 0x0A || b == 0x0D || b == 0x0C || b == 0x00;

    private static bool IsWordBoundaryByte(byte b) =>
        IsWhitespaceByte(b) || b == '/' || b == '(' || b == ')' || b == '[' || b == ']';

    #endregion

    #region Font resolution

    private void ApplyExtGState(string gsName)
    {
        // Through the resources in scope (§8.10.1), as Tf's font and Do's
        // XObject are: a form's own /ExtGState shadows the page's. Reading the
        // page's alone gave a form's `/GS1 gs` the page's /GS1, so its /Font
        // set the wrong font and glyph cells (#2292).
        if (ResolveResource("ExtGState", gsName) is not PdfDictionary gsDict) return;

        if (gsDict.ContainsKey("LW")) _state.LineWidth = gsDict.GetNumber("LW", _state.LineWidth);
        if (gsDict.ContainsKey("LC")) _state.LineCap = gsDict.GetInt("LC", _state.LineCap);
        if (gsDict.ContainsKey("LJ")) _state.LineJoin = gsDict.GetInt("LJ", _state.LineJoin);
        if (gsDict.ContainsKey("ML")) _state.MiterLimit = gsDict.GetNumber("ML", _state.MiterLimit);
        // §8.4.5 Table 58 /D: [dashArray dashPhase], as the d operator's operands.
        if (Resolve(gsDict.GetOptional("D")) is PdfArray { Count: >= 1 } dash)
            SetDash(Resolve(dash[0]) as PdfArray, dash.Count >= 2 && Resolve(dash[1]) is { } phase ? GetNumber(phase) : 0);
        // Transparency parameters (§11.6.4)
        if (gsDict.ContainsKey("ca")) _state.FillAlpha = gsDict.GetNumber("ca", _state.FillAlpha);
        if (gsDict.ContainsKey("CA")) _state.StrokeAlpha = gsDict.GetNumber("CA", _state.StrokeAlpha);
        // §11.3.5: a name or an array of names, first recognised one wins (#2230).
        if (gsDict.ContainsKey("BM"))
            _state.BlendMode = ColorSpaces.PdfBlendModes.FromObject(gsDict.GetOptional("BM"), _page?.Document);
        if (gsDict.ContainsKey("AIS")) _state.AlphaIsShape = gsDict.GetBool("AIS", _state.AlphaIsShape);
        // Table 58: /OP sets both flags when the same dictionary has no /op; /OPM persists.
        if (gsDict.ContainsKey("OP"))
        {
            _state.StrokeOverprint = gsDict.GetBool("OP");
            if (!gsDict.ContainsKey("op"))
                _state.FillOverprint = _state.StrokeOverprint;
        }
        if (gsDict.ContainsKey("op")) _state.FillOverprint = gsDict.GetBool("op");
        if (gsDict.ContainsKey("OPM")) _state.OverprintMode = (int)gsDict.GetNumber("OPM", 0);
        if (gsDict.ContainsKey("SA")) _state.StrokeAdjustment = gsDict.GetBool("SA", _state.StrokeAdjustment);
        // §8.4.5 Table 58 /RI: the same parameter the `ri` operator sets (#2224).
        if (gsDict.GetOptional("RI") is PdfName ri)
            _state.RenderingIntent = ColorSpaces.PdfRenderingIntents.FromName(ri.Value);

        // §8.4.5 Table 58: /Font [ <font-ref> <size> ] sets exactly the two text
        // state parameters `Tf` sets. SkiaRenderer implemented it and NEITHER
        // content parser did (#990), so for a producer that selects fonts
        // through `gs` the renderer drew one font while the text model measured
        // glyph widths and decoded codes through the previous one — wrong glyph
        // cells (the geometry redaction removes on) and the wrong /ToUnicode,
        // with no differential able to see it because both parsers were wrong
        // the same way. Implemented once, here, because there is now one place
        // for it to live.
        if (gsDict.ContainsKey("Font") && _page != null &&
            _page.Document.Resolve(gsDict.GetOptional("Font") ?? PdfNull.Instance)
                is PdfArray fontEntry && fontEntry.Count >= 2 &&
            _page.Document.Resolve(fontEntry[0]) is PdfDictionary gsFont)
        {
            // The resource NAME is deliberately left alone: this font was
            // reached through the ExtGState, not through the /Font resource
            // dictionary, so it has no name to report.
            _fontExtGState = gsName;
            _fontSize = GetNumber(_page.Document.Resolve(fontEntry[1]));
            SelectFont(gsFont);
        }

        // §11.6.5.1: the mask group is drawn in the CTM in force at this gs, and with this
        // text state (#2432: pdftocairo and Ghostscript; mutool also applies text parameters
        // set between the gs and the paint). Captured after /Font, which this gs may also set.
        if (gsDict.ContainsKey("SMask"))
        {
            var smaskObj = gsDict.GetOptional("SMask");
            _state.SoftMask = smaskObj == null || smaskObj is PdfName { Value: "None" }
                ? null
                : new SoftMaskSetting(smaskObj, _state.CtmTransform, CaptureTextState());
            _state.HasSoftMask = _state.SoftMask != null;
        }
    }

    /// <summary>
    /// Everything <c>Tf</c> derives from the resolved font dictionary. All of it
    /// is a pure function of that dictionary, but <c>Tf</c> recurs constantly —
    /// every text block re-issues it — so recomputing it per call (re-parsing
    /// the /ToUnicode and CMap streams and the /W width table) was a large share
    /// of extraction cost (#600). Cached by font-dict reference:
    /// <c>PdfDocument.Resolve</c> returns a stable instance per object number,
    /// so the same font hits.
    /// </summary>
    internal readonly record struct FontState(
        Fonts.GlyphUnicodeDecoder Decoder,
        bool Is2ByteFont,
        bool IsCidFont,
        PdfDictionary? CidFontDict,
        Fonts.CidFontWidths? CidMetrics,
        bool IsVerticalWriting,
        Fonts.CidCMap? RegisteredEncodingCMap,
        IReadOnlyDictionary<int, string>? RegisteredCidToUnicode);


    private FontState CaptureFontState() => new(
        _decoder, _is2ByteFont, _isCidFont, _cidFontDict, _cidMetrics,
        _isVerticalWriting, _registeredEncodingCMap, _registeredCidToUnicode);

    private void ApplyFontState(in FontState s)
    {
        _decoder = s.Decoder;
        _is2ByteFont = s.Is2ByteFont;
        _isCidFont = s.IsCidFont;
        _cidFontDict = s.CidFontDict;
        _cidMetrics = s.CidMetrics;
        _isVerticalWriting = s.IsVerticalWriting;
        _registeredEncodingCMap = s.RegisteredEncodingCMap;
        _registeredCidToUnicode = s.RegisteredCidToUnicode;
    }

    private void LoadFont()
    {
        if (_page == null) return;
        SelectFont(ResolveFont(_fontName));
    }

    /// <summary>
    /// Make <paramref name="font"/> the active font and derive everything that
    /// depends on it. Reached from <c>Tf</c> (by resource name) and from an
    /// ExtGState <c>/Font</c> entry (by direct reference, §8.4.5 Table 58) —
    /// two spellings of the same operation, sharing one implementation.
    /// </summary>
    private void SelectFont(PdfDictionary? font)
    {
        _currentFont = font;

        if (_currentFont != null && _fonts.FontStates.TryGetValue(_currentFont, out var cached))
        {
            ApplyFontState(cached);
            return;
        }

        LoadFontDerivedState();

        if (_currentFont != null)
            _fonts.FontStates[_currentFont] = CaptureFontState();
    }

    private void LoadFontDerivedState()
    {
        if (_page == null) return;

        _decoder = Fonts.GlyphUnicodeDecoder.None;
        _is2ByteFont = false;
        _isCidFont = false;
        _cidFontDict = null;
        _cidMetrics = null;
        _isVerticalWriting = false;
        _registeredEncodingCMap = null;
        _registeredCidToUnicode = null;

        if (_currentFont != null)
        {
            // Detect Type0 (composite) fonts
            var subtype = _currentFont.GetNameOrNull("Subtype");
            _is2ByteFont = subtype == "Type0";
            _isCidFont = _is2ByteFont;

            // Embedded /Encoding CMap streams and registered CMap names both
            // drive byte segmentation through the parsed CMap's codespace
            // ranges (mixed 1/2-byte widths, per-byte-range matched) and map
            // code→CID for width lookup and CID→Unicode decoding. The
            // renderer resolves /Encoding through the same helper (#515 #659
            // #2260).
            if (_is2ByteFont)
            {
                var encObj = _page.Document.Resolve(_currentFont.GetOptional("Encoding") ?? PdfNull.Instance);
                (_registeredEncodingCMap, _isVerticalWriting) = Fonts.Type0EncodingCMap.Resolve(encObj);

                // Type0 font: load descendant CID font. /DescendantFonts is an
                // INDIRECT REFERENCE in real producers' output, so it must be
                // resolved — the bare `is PdfArray` cast failed there, leaving
                // _cidMetrics null and every CID glyph on a default width
                // (#843/#980).
                var descendantFontsObj = _page.Document.Resolve(
                    _currentFont.GetOptional("DescendantFonts") ?? PdfNull.Instance);
                if (descendantFontsObj is PdfArray descendantFonts && descendantFonts.Count > 0)
                {
                    var descendantRef = descendantFonts[0];
                    var descendantResolved = _page.Document.Resolve(descendantRef);
                    if (descendantResolved is PdfDictionary cidFont)
                    {
                        _cidFontDict = cidFont;
                        ParseCidWidths();
                    }
                }
            }

            // The whole code→Unicode cascade (#981), cached per font
            // dictionary. It swallows a malformed /ToUnicode rather than
            // failing the content-stream parse (#345).
            _decoder = GetDecoder(_currentFont);

            // Registered CID→Unicode via the descendant's /CIDSystemInfo
            // ordering (#515): a /ToUnicode STREAM wins outright; /ToUnicode
            // /Identity-H|V means code == Unicode (which the WinAnsi fallback
            // reproduces for the codes CJK text uses); a registered-CMap-name
            // /ToUnicode (#715) contributes its ordering. First signal with a
            // shipped map wins.
            if (_is2ByteFont && !_decoder.HasToUnicodeStreamMap && !_decoder.ToUnicodeIsIdentityName)
            {
                _registeredCidToUnicode =
                    TryLoadOrderingMap(GetCidSystemInfoOrdering())
                    ?? TryLoadOrderingMap(GetEncodingNameOrdering())
                    ?? TryLoadOrderingMap(GetToUnicodeRegisteredOrdering());
            }
        }
    }

    /// <summary>
    /// The shared decode cascade for one font dictionary (#981), cached so a
    /// stream that re-selects the same /Font on every text block does not
    /// re-parse its CMaps and embedded program each time.
    /// </summary>
    private Fonts.GlyphUnicodeDecoder GetDecoder(PdfDictionary? font)
    {
        if (font == null || _page == null)
            return Fonts.GlyphUnicodeDecoder.None;
        if (_fonts.Decoders.TryGetValue(font, out var cached))
            return cached;
        var decoder = Fonts.GlyphUnicodeDecoder.Build(_page.Document.Resolve, font);
        _fonts.DecoderBuilds++;
        _fonts.Decoders[font] = decoder;
        return decoder;
    }

    /// <summary>The font's effective encoding (#2210), cached per /Font like the decoder.</summary>
    private Fonts.SimpleFontEncoding? GetSimpleEncoding(PdfDictionary font)
    {
        if (_fonts.SimpleEncodings.TryGetValue(font, out var cached))
            return cached;
        var encoding = Fonts.SimpleFontEncoding.Build(
            _page != null ? _page.Document.Resolve : static o => o, font);
        _fonts.SimpleEncodings[font] = encoding;
        return encoding;
    }

    private string? GetCidSystemInfoOrdering()
    {
        if (_cidFontDict == null || _page == null) return null;
        if (_page.Document.Resolve(_cidFontDict.GetOptional("CIDSystemInfo") ?? PdfNull.Instance)
            is not PdfDictionary systemInfo)
            return null;
        return _page.Document.Resolve(systemInfo.GetOptional("Ordering") ?? PdfNull.Instance)
            is PdfString ordering ? ordering.Value : null;
    }

    private string? GetEncodingNameOrdering()
    {
        if (_currentFont == null || _page == null) return null;
        return _page.Document.Resolve(_currentFont.GetOptional("Encoding") ?? PdfNull.Instance)
            is PdfName encName ? Fonts.PredefinedCMapProvider.GetOrderingForEncodingCMap(encName.Value) : null;
    }

    private string? GetToUnicodeRegisteredOrdering()
    {
        if (_currentFont == null || _page == null) return null;
        return _page.Document.Resolve(_currentFont.GetOptional("ToUnicode") ?? PdfNull.Instance)
            is PdfName name ? Fonts.PredefinedCMapProvider.GetOrderingForEncodingCMap(name.Value) : null;
    }

    private static IReadOnlyDictionary<int, string>? TryLoadOrderingMap(string? ordering)
        => ordering == null ? null : Fonts.PredefinedCMapProvider.TryGetCidToUnicodeMap(ordering);

    private void ParseCidWidths()
    {
        if (_cidFontDict == null) return;

        // /DW, /W, /DW2, /W2 via the shared hardened parser (§9.7.4.3, #515).
        if (_fonts.CidMetrics.TryGetValue(_cidFontDict, out var cached))
        {
            _cidMetrics = cached;
            return;
        }
        _cidMetrics = Fonts.CidFontWidths.Parse(
            _cidFontDict,
            _page != null ? _page.Document.Resolve : null);
        _fonts.CidMetrics[_cidFontDict] = _cidMetrics;
    }

    /// <summary>
    /// Glyph width in 1000ths of an em. Until #980 the parser copy of this
    /// stopped after /Widths, so a Type0 font with no metrics, a
    /// /MissingWidth, and every non-embedded standard-14 font fell to a flat
    /// 600 default while the extractor used real metrics.
    /// </summary>
    /// <summary>
    /// #1102 — advance width (1000ths of em) for <paramref name="charCode"/>
    /// from the embedded TrueType program in <paramref name="fontDescriptor"/>,
    /// or 0 when there is no /FontFile2, it will not parse, or the glyph is not
    /// found. Parsed program cached per descriptor.
    /// </summary>
    private double EmbeddedTrueTypeAdvance(PdfDictionary fontDescriptor, int charCode)
    {
        if (!_embeddedTtfCache.TryGetValue(fontDescriptor, out var ttf))
        {
            ttf = null;
            try
            {
                var ffObj = _page != null
                    ? _page.Document.Resolve(fontDescriptor.GetOptional("FontFile2") ?? PdfNull.Instance)
                    : fontDescriptor.GetOptional("FontFile2");
                if (ffObj is PdfStream ff)
                    ttf = Fonts.TrueTypeFontFile.Parse(ff.DecodedData);
            }
            // An unparseable program means no embedded advance, as the summary says.
            catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex)) { ttf = null; }
            _embeddedTtfCache[fontDescriptor] = ttf;
        }
        if (ttf == null || ttf.UnitsPerEm == 0) return 0;

        // Map the code to a glyph. Prefer the decoded Unicode (honours
        // /Encoding and /ToUnicode); fall back to the raw code, which is right
        // for symbolic (1,0)/(3,0) cmaps and for ASCII under WinAnsi.
        var gid = 0;
        var uni = _decoder.Decode(charCode, charCode, _registeredCidToUnicode);
        if (!string.IsNullOrEmpty(uni)) gid = ttf.GidForCodepoint(char.ConvertToUtf32(uni, 0));
        if (gid == 0) gid = ttf.GidForCodepoint(charCode);
        if (gid == 0) return 0;

        return ttf.AdvanceWidth(gid) * 1000.0 / ttf.UnitsPerEm;
    }

    /// <summary>
    /// #1148 — advance width (1000ths of em) for <paramref name="charCode"/>
    /// from the embedded CFF/OpenType-CFF program in
    /// <paramref name="fontDescriptor"/> (/FontFile3), or 0 when there is no
    /// /FontFile3, it will not parse, the CFF is CID-keyed, or the glyph is not
    /// found. Parsed program cached per descriptor. The TrueType twin
    /// (<see cref="EmbeddedTrueTypeAdvance"/>) maps a code to a glyph through the
    /// program's cmap; a CFF has none, so the code is decoded to Unicode and
    /// then to a glyph NAME (§9.6.6 / the Adobe Glyph List), which the CFF
    /// charset resolves to a gid.
    /// </summary>
    private double EmbeddedCffAdvance(PdfDictionary fontDescriptor, int charCode)
    {
        if (!_embeddedCffCache.TryGetValue(fontDescriptor, out var cff))
        {
            cff = null;
            try
            {
                var ffObj = _page != null
                    ? _page.Document.Resolve(fontDescriptor.GetOptional("FontFile3") ?? PdfNull.Instance)
                    : fontDescriptor.GetOptional("FontFile3");
                if (ffObj is PdfStream ff)
                    cff = Fonts.CffParser.Parse(ff.DecodedData);
            }
            // An unparseable program means no embedded advance, as the summary says.
            catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex)) { cff = null; }
            // A CID-keyed CFF has no glyph names to map a simple code through,
            // and its advances are unreachable on this path anyway (the 2-byte
            // /W+/DW branch of GetCharWidth returns first). Cache it as absent so
            // it is not re-parsed. Explicit intent, not the only guard —
            // GlyphNameToIndex is empty for CID-keyed fonts regardless.
            if (cff != null && cff.IsCidKeyed)
                cff = null;
            _embeddedCffCache[fontDescriptor] = cff;
        }
        if (cff == null || cff.UnitsPerEm <= 0) return 0;

        // Map the code to a glyph NAME. CFF has no cmap: decode the code to
        // Unicode (honours /Encoding and /ToUnicode), invert to an AGL glyph
        // name, else fall back to the algorithmic uniXXXX name — then let the
        // font's own charset (GlyphNameToIndex) resolve the gid. Any miss falls
        // to 0, never to a guessed width.
        var uni = _decoder.Decode(charCode, charCode, _registeredCidToUnicode);
        if (string.IsNullOrEmpty(uni)) return 0;
        var cp = char.ConvertToUtf32(uni, 0);
        // A code that decodes to more than one code point (a ligature like
        // "fi") names no single glyph — resolving the first code point would
        // return f's advance for the fi cell. Return 0 (no rung) rather than a
        // confidently-wrong width.
        if (uni.Length != (cp > 0xFFFF ? 2 : 1)) return 0;

        var gid = 0;
        var name = Fonts.AdobeGlyphList.ToGlyphName(cp);
        if (name != null) cff.GlyphNameToIndex.TryGetValue(name, out gid);
        if (gid == 0 && cp <= 0xFFFF) cff.GlyphNameToIndex.TryGetValue($"uni{cp:X4}", out gid);
        if (gid == 0) return 0; // gid 0 is .notdef — treat as a miss.

        return cff.AdvanceWidth(gid) * 1000.0 / cff.UnitsPerEm;
    }

    /// <summary>
    /// #1103 — the factor that turns a Type3 glyph-space /Widths value into the
    /// 1000ths-of-an-em convention the rest of <see cref="GetCharWidth"/> uses,
    /// i.e. <c>FontMatrix[0] * 1000</c>. Returns 1.0 (a no-op) for any non-Type3
    /// font, and for the ubiquitous <c>/FontMatrix [0.001 0 0 0.001 0 0]</c>
    /// where the factor is exactly 1. Any other matrix — Type3 fonts exist so a
    /// producer can pick its own glyph space — scaled the advance wrong before
    /// this, by the matrix's scale factor, in the letter model redaction trusts.
    /// The renderer already honoured it (SkiaRenderer.Text.cs
    /// MapType3GlyphSpaceAdvance); this closes the half that did not.
    /// </summary>
    private double Type3WidthScale(PdfDictionary font)
    {
        if (_type3WidthScaleCache.TryGetValue(font, out var cached))
            return cached;

        double scale = 1.0;
        if (font.GetNameOrNull("Subtype") == "Type3")
        {
            // /FontMatrix is a direct array on the font dictionary; default per
            // §9.6.5 is [0.001 0 0 0.001 0 0]. The x-advance of the glyph-space
            // vector (w, 0) mapped through the matrix is a*w, so the horizontal
            // scale is a = FontMatrix[0]. A degenerate all-zero matrix keeps the
            // 0.001 default rather than collapsing every advance to 0, matching
            // the renderer.
            var fmObj = _page != null
                ? _page.Document.Resolve(font.GetOptional("FontMatrix") ?? PdfNull.Instance)
                : font.GetOptional("FontMatrix");
            double a = 0.001;
            if (fmObj is PdfArray fm && fm.Count >= 6)
            {
                var a0 = fm.NumberAt(0, _page?.Document);
                bool allZero = true;
                for (int i = 0; i < 6 && allZero; i++)
                    if (fm.NumberAt(i, _page?.Document) != 0) allZero = false;
                if (!allZero) a = a0;
            }
            scale = a * 1000.0;
        }

        _type3WidthScaleCache[font] = scale;
        return scale;
    }

    /// <summary>
    /// #1190 — the vertical mirror of <see cref="Type3WidthScale"/>: the glyph
    /// cell's ascent is scaled by FontMatrix[3] (the y-scale, d term) * 1000, so a
    /// Type3 glyph's height is in the same 1000ths-of-an-em convention as a normal
    /// font. 1.0 (no-op) for non-Type3 and for [0.001 0 0 0.001 0 0].
    /// </summary>
    private double Type3HeightScale(PdfDictionary? font)
    {
        if (font == null) return 1.0;
        if (_type3HeightScaleCache.TryGetValue(font, out var cached)) return cached;
        double scale = 1.0;
        if (font.GetNameOrNull("Subtype") == "Type3")
        {
            var fmObj = _page != null
                ? _page.Document.Resolve(font.GetOptional("FontMatrix") ?? PdfNull.Instance)
                : font.GetOptional("FontMatrix");
            double d = 0.001;
            if (fmObj is PdfArray fm && fm.Count >= 6)
            {
                bool allZero = true;
                for (int i = 0; i < 6 && allZero; i++)
                    if (fm.NumberAt(i, _page?.Document) != 0) allZero = false;
                if (!allZero) d = fm.NumberAt(3, _page?.Document);
            }
            scale = d * 1000.0;
        }
        _type3HeightScaleCache[font] = scale;
        return scale;
    }

    /// <summary>
    /// The /BaseFont whose standard-14 metrics price a simple font with no
    /// /Widths: its own name when it is one of the 14 or carries a font
    /// program, else the face a reader substitutes for it
    /// (<see cref="Fonts.SubstituteStandardFace"/>). Cached per font dictionary.
    /// </summary>
    private string? MetricsBaseFont(PdfDictionary font, PdfDictionary? descriptor)
    {
        if (_metricsBaseFontCache.TryGetValue(font, out var cached))
            return cached;

        var baseFont = font.GetNameOrNull("BaseFont");
        var name = baseFont;
        if (baseFont != null
            && !Fonts.SimpleFontWidths.HasStandardMetrics(baseFont)
            && font.GetNameOrNull("Subtype") != "Type3"
            && (descriptor == null || !HasFontProgram(descriptor)))
        {
            name = Fonts.SubstituteStandardFace.For(
                baseFont, descriptor, _page != null ? _page.Document.Resolve : static o => o);
        }

        _metricsBaseFontCache[font] = name;
        return name;
    }

    private static bool HasFontProgram(PdfDictionary descriptor)
        => descriptor.GetOptional("FontFile") != null
           || descriptor.GetOptional("FontFile2") != null
           || descriptor.GetOptional("FontFile3") != null;

    /// <summary>
    /// Whether the current font fixes its own advances: a composite font (/W, /DW), a
    /// /Widths array, an embedded program, or one of the standard 14, whose AFM widths
    /// the metric-compatible substitutes share, also when it is missing from the
    /// resources but named as one (#2435). False for any other missing font, or for a
    /// non-embedded, non-standard font with no /Widths: the walker then prices glyphs by a guessed face (or 600), which a reader drawing a
    /// different substitute does not follow inside a string (#2386 step 4, #2417).
    /// </summary>
    internal bool FontFixesAdvances
    {
        get
        {
            if (_is2ByteFont) return true;
            if (_currentFont == null) return Fonts.SimpleFontWidths.HasStandardMetrics(_fontName);
            if (_currentFont.GetOptional("Widths") is not null and not PdfNull) return true;
            var descriptor = _page != null
                ? _currentFont.ResolveDictionary(_page.Document, "FontDescriptor")
                : _currentFont.GetDirectDictionaryOrNull("FontDescriptor");
            if (descriptor != null && HasFontProgram(descriptor)) return true;
            return Fonts.SimpleFontWidths.HasStandardMetrics(_currentFont.GetNameOrNull("BaseFont"));
        }
    }

    // Glyph procedure -> its leading wx, for this walk. Not shared across walks: a
    // redaction can rewrite a procedure's bytes between them.
    private Dictionary<PdfStream, double?>? _type3LeadingWx;

    /// <summary>
    /// The glyph-space advance of <paramref name="charCode"/> in a Type 3 font with no
    /// <c>/Widths</c>: its procedure's <c>d0</c>/<c>d1</c> wx, else <c>/MissingWidth</c>
    /// (default 0), as the renderer advances it.
    /// </summary>
    private double Type3ProcedureAdvance(int charCode)
    {
        if (TryGetType3CharProc(charCode, out var charProc))
        {
            _type3LeadingWx ??= new Dictionary<PdfStream, double?>(ReferenceEqualityComparer.Instance);
            if (!_type3LeadingWx.TryGetValue(charProc, out var wx))
                _type3LeadingWx[charProc] = wx = Fonts.Type3GlyphWidths.LeadingWx(charProc, _page, _cancellationToken);
            if (wx is { } advance)
                return advance;
        }

        var descriptor = _page != null
            ? _currentFont!.ResolveDictionary(_page.Document, "FontDescriptor")
            : _currentFont!.GetDirectDictionaryOrNull("FontDescriptor");
        return descriptor?.GetNumber("MissingWidth", 0) ?? 0;
    }

    private double GetCharWidth(int charCode)
    {
        // Type 0 / CIDFont: /W with the /DW fallback (§9.7.4.3).
        if (_is2ByteFont)
            return _cidMetrics?.GetWidth(charCode) ?? Fonts.CidFontWidths.SpecDefaultWidth;

        if (_currentFont != null)
        {
            // /Widths is an indirect reference in TeX/dvips PDFs — resolve it,
            // or the cast fails and glyph widths collapse to the 600 default
            // (#843).
            var widthsObj = _page is { } page
                ? page.Document.Resolve(_currentFont.GetOptional("Widths") ?? PdfNull.Instance)
                : _currentFont.GetOptional("Widths");
            if (widthsObj is PdfArray widths)
            {
                var firstChar = _currentFont.GetInt("FirstChar", 0);
                var lastChar = _currentFont.GetInt("LastChar", 255);

                if (charCode >= firstChar && charCode <= lastChar)
                {
                    var index = charCode - firstChar;
                    // An entry may be an indirect reference (legal); one that is
                    // not a number after resolving falls through to /MissingWidth
                    // below, the width §9.2.4 gives a code /Widths does not
                    // describe, instead of a raw InvalidCastException (#2299).
                    var entry = index < widths.Count ? widths[index] : null;
                    if (entry != null && _page != null)
                        entry = _page.Document.Resolve(entry);
                    if (entry.TryGetNumber(out var width))
                        // #1103: Type3 /Widths are glyph-space; scale through
                        // /FontMatrix. No-op (×1) for every other font type and
                        // for the default 0.001 matrix.
                        return width * Type3WidthScale(_currentFont);
                }

                // §9.2.4: a font WITH /Widths gives every code outside it the
                // descriptor's /MissingWidth, whose default is 0 (rule 7). The
                // program, standard-14 and 600 fallbacks below are for fonts
                // with no /Widths at all; reaching them here gave an undefined
                // code (pdf.js Type3WordSpacing's space) 600 units where every
                // reference advances 0 (#2184).
                var descriptor = _page != null
                    ? _currentFont.ResolveDictionary(_page.Document, "FontDescriptor")
                    : _currentFont.GetDirectDictionaryOrNull("FontDescriptor");
                return (descriptor?.GetNumber("MissingWidth", 0) ?? 0) * Type3WidthScale(_currentFont);
            }

            // A Type 3 font with no /Widths at all (Table 110 requires them) advances by the
            // glyph procedure's own d0/d1 wx, as the renderer draws it and Ghostscript does
            // (mutool and pdftocairo each guess differently). The fallbacks below are for
            // fonts with a program or a face; a Type 3 font has neither (#2434).
            if (_currentFont.GetNameOrNull("Subtype") == "Type3")
                return Type3ProcedureAdvance(charCode) * Type3WidthScale(_currentFont);

            // #1050: RESOLVE. /FontDescriptor is almost ALWAYS an indirect
            // reference in real files -- it is a shared object by design -- so
            // the non-resolving read returned null essentially always, and
            // /MissingWidth was never applied. Every undefined glyph advanced
            // by 0 instead of the font's stated default width, which shifts
            // every subsequent glyph on the line and therefore shifts the
            // geometry redaction matches against.
            var fontDescriptor = _page != null
                ? _currentFont.ResolveDictionary(_page.Document, "FontDescriptor")
                : _currentFont.GetDirectDictionaryOrNull("FontDescriptor");

            // #1102: the embedded font program is the authoritative width for a
            // font with no /Widths -- consulted BEFORE /MissingWidth (a blanket
            // default) and the standard-14 guess. #1102 covers simple TrueType
            // (/FontFile2); #1148 adds CFF/OpenType-CFF (/FontFile3).
            if (fontDescriptor != null)
            {
                var embedded = EmbeddedTrueTypeAdvance(fontDescriptor, charCode);
                if (embedded > 0) return embedded;

                // #1148: the /FontFile3 (CFF) rung. Placement AFTER the /Widths
                // and /FontFile2 reads keeps every already-resolved path
                // byte-identical -- a descriptor with no /FontFile3 caches null
                // and returns 0 here.
                var embeddedCff = EmbeddedCffAdvance(fontDescriptor, charCode);
                if (embeddedCff > 0) return embeddedCff;
            }

            // The standard-14 AFM width of the glyph the font's effective
            // encoding names (#2210; /MissingWidth only with no name, #2417): one rule, shared with
            // the renderer's width table (#2216). A non-embedded font that is
            // not one of the 14 is priced by the face readers substitute for
            // it, not a flat 600 (SubstituteStandardFace).
            return Fonts.SimpleFontWidths.WithoutWidthsArray(
                MetricsBaseFont(_currentFont, fontDescriptor),
                fontDescriptor?.GetNumber("MissingWidth", 0) ?? 0,
                GetSimpleEncoding(_currentFont),
                charCode);
        }

        // #2435: a Tf name in no /Resources (form-field appearances with an empty
        // /Resources often say /Helvetica 12 Tf). The renderer draws the named
        // standard-14 face for such a name, so price it by that face's metrics.
        if (Fonts.SimpleFontWidths.HasStandardMetrics(_fontName))
            return Fonts.SimpleFontWidths.WithoutWidthsArray(_fontName, 0, null, charCode);

        return 600; // Default width
    }

    #endregion

    #region Tokenization

    private void SkipWhitespaceAndComments()
    {
        while (_pos < _content.Length)
        {
            var c = _content[_pos];
            if (c == ' ' || c == '\t' || c == '\n' || c == '\r' || c == '\f' || c == 0)
            {
                _pos++;
            }
            else if (c == '%')
            {
                // Skip comment to end of line
                var start = _pos;
                while (_pos < _content.Length && _content[_pos] != '\n' && _content[_pos] != '\r')
                    _pos++;
                RecordSkipped(start, _pos);
            }
            else
            {
                break;
            }
        }
    }

    private object? ParseToken()
    {
        if (_pos >= _content.Length) return null;

        var c = _content[_pos];

        // String literal
        if (c == '(')
            return ParseStringLiteral();

        // Hex string
        if (c == '<')
        {
            if (_pos + 1 < _content.Length && _content[_pos + 1] == '<')
                return ParseDictionary();
            return ParseHexString();
        }

        // Array
        if (c == '[')
            return ParseArray();

        // Name
        if (c == '/')
            return ParseName();

        // Number or operator
        if (char.IsDigit((char)c) || c == '-' || c == '+' || c == '.')
            return ParseNumber();

        // Keyword/operator
        if (char.IsLetter((char)c) || c == '\'' || c == '"' || c == '*')
            return ParseKeyword();

        _pos++;
        return null;
    }

    private PdfString ParseStringLiteral()
    {
        // Accumulate BYTES, not chars. Building a .NET string and handing it to
        // PdfString(string) re-encoded the WHOLE operand as UTF-16BE-with-BOM
        // the moment any one char exceeded U+00FF — which a `\777` escape did,
        // because the octal value was not truncated to a byte. §7.3.4.2:
        // "high-order overflow shall be ignored". #980
        _stringScratchLen = 0; // reuse the scratch buffer across calls (#600)
        _pos++; // Skip '('
        int depth = 1;

        while (_pos < _content.Length && depth > 0)
        {
            var c = _content[_pos];

            if (c == '\\' && _pos + 1 < _content.Length)
            {
                _pos++;
                var escaped = _content[_pos];
                switch (escaped)
                {
                    case (byte)'n': ScratchAdd((byte)'\n'); break;
                    case (byte)'r': ScratchAdd((byte)'\r'); break;
                    case (byte)'t': ScratchAdd((byte)'\t'); break;
                    case (byte)'b': ScratchAdd((byte)'\b'); break;
                    case (byte)'f': ScratchAdd((byte)'\f'); break;
                    case (byte)'(': ScratchAdd((byte)'('); break;
                    case (byte)')': ScratchAdd((byte)')'); break;
                    case (byte)'\\': ScratchAdd((byte)'\\'); break;
                    // REVERSE SOLIDUS followed by an end-of-line marker is a
                    // line-continuation: it produces NO character (PDF32000-1
                    // §7.3.4.2 Table 3). CRLF is one marker, not two — consume
                    // both bytes. A mismatch here risks a matched-but-not-
                    // actually-excised redaction leak (#637).
                    case (byte)'\r':
                        if (_pos + 1 < _content.Length && _content[_pos + 1] == '\n') _pos++;
                        break;
                    case (byte)'\n':
                        break;
                    default:
                        if (escaped >= '0' && escaped <= '7')
                        {
                            int value = escaped - '0';
                            int digits = 1;
                            while (digits < 3 && _pos + 1 < _content.Length &&
                                   _content[_pos + 1] >= '0' && _content[_pos + 1] <= '7')
                            {
                                _pos++;
                                value = value * 8 + (_content[_pos] - '0');
                                digits++;
                            }
                            // Truncated to a byte (§7.3.4.2).
                            ScratchAdd(unchecked((byte)value));
                        }
                        else
                        {
                            ScratchAdd(escaped);
                        }
                        break;
                }
            }
            else if (c == '(')
            {
                depth++;
                ScratchAdd(c);
            }
            else if (c == ')')
            {
                depth--;
                if (depth > 0) ScratchAdd(c);
            }
            else
            {
                ScratchAdd(c);
            }
            _pos++;
        }

        return new PdfString(_stringScratch.AsSpan(0, _stringScratchLen).ToArray());
    }

    private PdfString ParseHexString()
    {
        _pos++; // Skip '<'
        _stringScratchLen = 0;
        int pendingNibble = -1;

        while (_pos < _content.Length && _content[_pos] != '>')
        {
            var c = (char)_content[_pos];
            // Per §7.3.4.3 a hex string holds only hex digits (whitespace is
            // ignored). Consume ONLY hex digits — letters G–Z would otherwise
            // reach a numeric conversion and throw FormatException on hostile
            // input. (#352)
            if (Uri.IsHexDigit(c))
            {
                int nibble = HexDigitValue(c);
                if (pendingNibble < 0)
                {
                    pendingNibble = nibble;
                }
                else
                {
                    ScratchAdd((byte)((pendingNibble << 4) | nibble));
                    pendingNibble = -1;
                }
            }
            _pos++;
        }
        _pos++; // Skip '>'

        // An odd digit count is padded with a trailing 0 (§7.3.4.3), which is
        // exactly a lone high nibble.
        if (pendingNibble >= 0)
            ScratchAdd((byte)(pendingNibble << 4));

        // Byte-identical to the previous build-a-string-then-PdfString(string)
        // form: every code is ≤ 0xFF, and that constructor Latin-1-encodes any
        // string with no char above U+00FF.
        return new PdfString(_stringScratch.AsSpan(0, _stringScratchLen).ToArray());
    }

    private static int HexDigitValue(char c) => c switch
    {
        >= '0' and <= '9' => c - '0',
        >= 'a' and <= 'f' => c - 'a' + 10,
        >= 'A' and <= 'F' => c - 'A' + 10,
        _ => -1
    };

    /// <summary>
    /// The most graphics states a page may have saved at once (<c>q</c> without its <c>Q</c>). Annex C
    /// asks readers for 28; real pages that never close theirs reach some thousands.
    /// </summary>
    internal const int MaxSavedStates = 100_000;

    /// <summary>
    /// Refuses a page that saves states without end: 20 million <c>q</c>, 39 KB in the file, took more
    /// than 4 GB. Leaving out the extra saves instead would put what follows in another place than other
    /// readers show it, and redaction would look for it there.
    /// </summary>
    internal static void ThrowIfTooManySavedStates(int saved)
    {
        if (saved < MaxSavedStates)
            return;
        throw new PdfParseException($"More than {MaxSavedStates:N0} graphics states are saved at once.")
        {
            IsResourceGuard = true,
        };
    }

    private PdfArray ParseArray()
    {
        // Bound recursion: ParseArray -> ParseToken -> ParseArray for nested
        // arrays. A deeply nested array in hostile input would otherwise drive
        // a StackOverflow, which .NET cannot catch. (#346/#971)
        if (++_nestingDepth > MaxNestingDepth)
        {
            _nestingDepth--;
            throw new PdfParseException(
                $"Maximum nesting depth ({MaxNestingDepth}) exceeded while parsing content-stream array");
        }
        try
        {
            var result = new PdfArray();
            _pos++; // Skip '['

            while (_pos < _content.Length)
            {
                _cancellationToken.ThrowIfCancellationRequested();
                SkipWhitespaceAndComments();
                if (_pos >= _content.Length || _content[_pos] == ']')
                {
                    _pos++;
                    break;
                }

                // §7.3.6: an array element may be any object, including the
                // `true`/`false`/`null` literals ParseToken returns as keywords.
                // Dropping them shifts every later element: an inline image's
                // `/DP [null <<…>>]` then handed its predictor to the first
                // filter instead of the second and drew noise (#2199).
                var itemStart = _pos;
                var item = ParseToken();
                var element = item switch
                {
                    PdfObject obj => obj,
                    "true" => PdfBoolean.True,
                    "false" => PdfBoolean.False,
                    "null" => PdfNull.Instance,
                    _ => null,
                };
                if (element != null)
                    result.Add(element);
                else
                    RecordSkipped(itemStart, _pos);
            }

            return result;
        }
        finally { _nestingDepth--; }
    }

    private PdfDictionary ParseDictionary()
    {
        if (++_nestingDepth > MaxNestingDepth)
        {
            _nestingDepth--;
            throw new PdfParseException(
                $"Maximum nesting depth ({MaxNestingDepth}) exceeded while parsing content-stream dictionary");
        }

        try
        {
            var result = new PdfDictionary();
            _pos += 2; // Skip '<<'

            while (_pos < _content.Length)
            {
                _cancellationToken.ThrowIfCancellationRequested();
                SkipWhitespaceAndComments();
                if (_pos + 1 < _content.Length && _content[_pos] == '>' && _content[_pos + 1] == '>')
                {
                    _pos += 2;
                    break;
                }

                var keyStart = _pos;
                var keyToken = ParseToken();
                if (keyToken is not PdfName key)
                {
                    RecordSkipped(keyStart, _pos);
                    continue;
                }

                SkipWhitespaceAndComments();
                if (_pos + 1 < _content.Length && _content[_pos] == '>' && _content[_pos + 1] == '>')
                {
                    result[key] = PdfNull.Instance;
                    _pos += 2;
                    break;
                }

                var valueStart = _pos;
                var valueToken = ParseToken();
                var value = valueToken switch
                {
                    PdfObject obj => obj,
                    "true" => PdfBoolean.True,
                    "false" => PdfBoolean.False,
                    "null" => PdfNull.Instance,
                    _ => null,
                };
                if (value != null)
                    result[key] = value;
                else
                    RecordSkipped(valueStart, _pos);
            }

            return result;
        }
        finally { _nestingDepth--; }
    }

    private PdfName ParseName()
    {
        _pos++; // Skip '/'
        int segStart = _pos;
        StringBuilder? sb = null; // only needed when a #XX escape occurs (rare)

        while (_pos < _content.Length)
        {
            var c = _content[_pos];
            // §7.2.3 Table 2: the delimiters are ()<>[]{}/% and every
            // whitespace byte. FORM FEED and the two BRACES were missing from
            // this copy and present in the extractor's, so `/Name{` parsed as
            // the name "Name{" in one machine and "Name" in the other — a
            // resource lookup that resolves in one and not the other (#980).
            if (IsWhitespaceByte(c) || c == '/' ||
                c == '[' || c == ']' || c == '<' || c == '>' ||
                c == '(' || c == ')' || c == '{' || c == '}')
                break;

            if (c == '#' && _pos + 2 < _content.Length)
            {
                var hex = Encoding.ASCII.GetString(_content, _pos + 1, 2);
                if (int.TryParse(hex, System.Globalization.NumberStyles.HexNumber, null, out var code))
                {
                    sb ??= new StringBuilder();
                    sb.Append(Latin1(segStart, _pos - segStart));
                    sb.Append((char)code);
                    _pos += 3;
                    segStart = _pos;
                    continue;
                }
            }

            _pos++;
        }

        // The overwhelmingly common name has no #XX escape and needs no builder
        // at all — one Latin-1 decode of the byte run, which is exactly what
        // appending `(char)b` per byte produced.
        if (sb == null)
            return new PdfName(Latin1(segStart, _pos - segStart));

        sb.Append(Latin1(segStart, _pos - segStart));
        return new PdfName(sb.ToString());
    }

    /// <summary>Latin-1 decode of a content byte run — the `(char)b` cast, in bulk.</summary>
    private string Latin1(int start, int length) =>
        length <= 0 ? string.Empty : Encoding.Latin1.GetString(_content, start, length);

    private PdfObject ParseNumber()
    {
        int start = _pos;
        bool hasDot = false;

        while (_pos < _content.Length)
        {
            var c = _content[_pos];
            if (char.IsDigit((char)c) || c == '-' || c == '+' || c == '.')
            {
                if (c == '.') hasDot = true;
                _pos++;
            }
            else
            {
                break;
            }
        }

        int length = _pos - start;

        // Numeric operands are the bulk of a content stream (TJ kerns, Td/Tm/cm
        // coordinates). A StringBuilder plus its char[] plus the finished string
        // PER NUMBER is what #600 measured and removed on the extraction side;
        // this tokenizer is now that hot path, so it parses off a stack span
        // instead. Bit-identical: the same TryParse overloads see the same
        // characters, and a parse failure still yields integer 0.
        if (length <= MaxStackNumberChars)
        {
            Span<char> buffer = stackalloc char[MaxStackNumberChars];
            for (int i = 0; i < length; i++)
                buffer[i] = (char)_content[start + i];
            return ParseNumber(buffer[..length], hasDot);
        }

        return ParseNumber(Latin1(start, length).AsSpan(), hasDot);
    }

    private const int MaxStackNumberChars = 64;

    private static PdfObject ParseNumber(ReadOnlySpan<char> text, bool hasDot)
    {
        if (hasDot)
        {
            if (double.TryParse(text, System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out var d))
                return new PdfReal(d) { FromFile = true };
        }
        else
        {
            if (int.TryParse(text, out var i))
                return IntegerFor(i);
        }

        return IntegerFor(0);
    }

    private string ParseKeyword()
    {
        int start = _pos;

        while (_pos < _content.Length)
        {
            var c = _content[_pos];
            if (char.IsLetterOrDigit((char)c) || c == '\'' || c == '"' || c == '*')
                _pos++;
            else
                break;
        }

        int length = _pos - start;

        // Return the cached instance for a known token (every operator, plus the
        // three literal keywords) — value-identical to the substring, and
        // allocation-free for the case that is essentially all of them (#600).
        if (length is > 0 and <= MaxKnownKeywordChars)
        {
            Span<char> buffer = stackalloc char[MaxKnownKeywordChars];
            for (int i = 0; i < length; i++)
                buffer[i] = (char)_content[start + i];
            if (KnownKeywordLookup.TryGetValue(buffer[..length], out var known))
                return known;
        }

        return Latin1(start, length);
    }

    private const int MaxKnownKeywordChars = 8;

    private static double GetNumber(PdfObject obj)
    {
        return obj switch
        {
            PdfInteger i => i.Value,
            PdfReal r => r.Value,
            _ => 0
        };
    }

    private static readonly HashSet<string> Operators = new()
    {
        // Graphics state
        "q", "Q", "cm", "w", "J", "j", "M", "d", "ri", "i", "gs",
        // Path construction
        "m", "l", "c", "v", "y", "h", "re",
        // Path painting
        "S", "s", "f", "F", "f*", "B", "B*", "b", "b*", "n",
        // Clipping
        "W", "W*",
        // Text
        "BT", "ET", "Tc", "Tw", "Tz", "TL", "Tf", "Tr", "Ts",
        "Td", "TD", "Tm", "T*", "Tj", "TJ", "'", "\"",
        // Color
        "CS", "cs", "SC", "SCN", "sc", "scn", "G", "g", "RG", "rg", "K", "k",
        // Shading
        "sh",
        // XObject/Images
        "Do", "BI", "ID", "EI",
        // Type 3 font character widths
        "d0", "d1",
        // Marked content + compatibility
        "MP", "DP", "BMC", "BDC", "EMC", "BX", "EX"
    };

    private static bool IsOperator(string token) => Operators.Contains(token);

    // Span-keyed lookup returning the cached string instance for a known
    // content-stream token, so ParseKeyword does not allocate a fresh string per
    // operator (#600). Covers every operator plus the non-operator keywords that
    // legally appear as operands.
    private static readonly HashSet<string> KnownKeywords =
        new(Operators.Concat(new[] { "true", "false", "null" }), StringComparer.Ordinal);

    private static readonly HashSet<string>.AlternateLookup<ReadOnlySpan<char>> KnownKeywordLookup =
        KnownKeywords.GetAlternateLookup<ReadOnlySpan<char>>();

    #endregion

    /// <summary>
    /// Graphics state (§8.4.1 Table 52), including the text parameters that
    /// <c>q</c>/<c>Q</c> save and restore (#983).
    /// </summary>
    internal sealed class GraphicsState
    {
        public double Ctm_a = 1, Ctm_b, Ctm_c, Ctm_d = 1, Ctm_e, Ctm_f;

        // Line state (§8.4.3 table 57)
        public double LineWidth = 1;
        public int LineCap;
        public int LineJoin;
        public double MiterLimit = 10;

        /// <summary>The dash array of <c>d</c> or ExtGState /D, null for a solid line (§8.4.3.6). Replaced whole, never changed in place.</summary>
        public double[]? DashArray;
        public double DashPhase;

        // Transparency (§11.3 table 128)
        public double FillAlpha = 1.0;
        public double StrokeAlpha = 1.0;
        public string BlendMode = "Normal";
        public bool HasSoftMask;
        public SoftMaskSetting? SoftMask;
        public bool AlphaIsShape;

        // Overprint (§8.6.7, Table 58 /OP /op /OPM).
        public bool StrokeOverprint;
        public bool FillOverprint;
        public int OverprintMode;
        public bool StrokeAdjustment;

        // Rendering intent (§8.6.5.8); the enum's zero value is the initial RelativeColorimetric.
        public ColorSpaces.PdfRenderingIntent RenderingIntent;

        // Colour as the stream set it (#2386 step 6e); converting it is the consumer's job.
        public ColorSetting FillColor = ColorSetting.Initial;
        public ColorSetting StrokeColor = ColorSetting.Initial;

        // Pending clipping operator queued by W / W*; consumed at the next path-painting op.
        public string? PendingClip;

        // The clipping path (§8.5.4), null for the whole page; #2386 step 6g.
        public ClipSetting? Clip;

        // The §8.4.1 Table 52 text-state parameters as of the `q` that pushed
        // this state; null on the live state, which never needs one. #983.
        public TextStateSnapshot? SavedTextState;

        // The state the content stream being walked began with: its CTM is the
        // stream's default coordinate space (§8.7.2), and a tiling cell drawn
        // from a pattern selected in this stream starts from it (§8.7.3.3).
        public StreamEntry? Entry;

        // §8.7.3.1: the pattern scn/SCN selected, and the Entry of the stream
        // that selected it. A colour operator that is not a pattern clears it.
        public string? FillPatternName;
        public string? StrokePatternName;
        public StreamEntry? FillPatternEntry;
        public StreamEntry? StrokePatternEntry;

        // Inside a Type 3 glyph procedure (§9.6.5), and whether colour
        // operators are ignored there: after d1, or anywhere inside an
        // uncoloured (PaintType 2) tiling cell (§8.7.3.3).
        public bool InType3Glyph;
        public bool ColorLocked;

        public void MultiplyCtm(double a, double b, double c, double d, double e, double f)
        {
            var na = a * Ctm_a + b * Ctm_c;
            var nb = a * Ctm_b + b * Ctm_d;
            var nc = c * Ctm_a + d * Ctm_c;
            var nd = c * Ctm_b + d * Ctm_d;
            var ne = e * Ctm_a + f * Ctm_c + Ctm_e;
            var nf = e * Ctm_b + f * Ctm_d + Ctm_f;

            Ctm_a = na; Ctm_b = nb; Ctm_c = nc;
            Ctm_d = nd; Ctm_e = ne; Ctm_f = nf;
        }

        public GraphicsState Clone()
        {
            var copy = new GraphicsState();
            copy.CopyFrom(this);
            return copy;
        }

        /// <summary>Become a copy of <paramref name="other"/>, as <see cref="Clone"/> makes one.</summary>
        public void CopyFrom(GraphicsState other)
        {
            Ctm_a = other.Ctm_a;
            Ctm_b = other.Ctm_b;
            Ctm_c = other.Ctm_c;
            Ctm_d = other.Ctm_d;
            Ctm_e = other.Ctm_e;
            Ctm_f = other.Ctm_f;
            LineWidth = other.LineWidth;
            LineCap = other.LineCap;
            LineJoin = other.LineJoin;
            MiterLimit = other.MiterLimit;
            DashArray = other.DashArray;
            DashPhase = other.DashPhase;
            FillAlpha = other.FillAlpha;
            StrokeAlpha = other.StrokeAlpha;
            BlendMode = other.BlendMode;
            HasSoftMask = other.HasSoftMask;
            SoftMask = other.SoftMask;
            AlphaIsShape = other.AlphaIsShape;
            StrokeOverprint = other.StrokeOverprint;
            FillOverprint = other.FillOverprint;
            OverprintMode = other.OverprintMode;
            StrokeAdjustment = other.StrokeAdjustment;
            RenderingIntent = other.RenderingIntent;
            FillColor = other.FillColor;
            StrokeColor = other.StrokeColor;
            PendingClip = other.PendingClip;
            Clip = other.Clip;
            Entry = other.Entry;
            FillPatternName = other.FillPatternName;
            StrokePatternName = other.StrokePatternName;
            FillPatternEntry = other.FillPatternEntry;
            StrokePatternEntry = other.StrokePatternEntry;
            InType3Glyph = other.InType3Glyph;
            ColorLocked = other.ColorLocked;
            SavedTextState = null;
        }

        public ContentTransform CtmTransform => new(Ctm_a, Ctm_b, Ctm_c, Ctm_d, Ctm_e, Ctm_f);

        public void SetCtm(ContentTransform m)
        {
            Ctm_a = m.A; Ctm_b = m.B; Ctm_c = m.C;
            Ctm_d = m.D; Ctm_e = m.E; Ctm_f = m.F;
        }
    }

    /// <summary>A frozen copy of the graphics and text state a content stream began with.</summary>
    internal sealed class StreamEntry
    {
        private GraphicsState? _state;
        private GraphicsState? _template;
        private ContentTransform _ctm;

        public StreamEntry(GraphicsState state, TextStateSnapshot text)
        {
            _state = state;
            Text = text;
        }

        /// <summary>
        /// An entry state that is <paramref name="template"/> under <paramref name="ctm"/>,
        /// copied on first read. The template must not change afterwards.
        /// </summary>
        public StreamEntry(GraphicsState template, ContentTransform ctm, TextStateSnapshot text) =>
            Rearm(template, ctm, text);

        /// <summary>
        /// Become the entry of another stream, as the lazy constructor makes one; for an entry
        /// reused by every cell at one nesting depth, once the previous cell has exited.
        /// </summary>
        public void Rearm(GraphicsState template, ContentTransform ctm, TextStateSnapshot text)
        {
            _state = null;
            _template = template;
            _ctm = ctm;
            Text = text;
        }

        public GraphicsState State => _state ??= Freeze();

        public TextStateSnapshot Text { get; private set; } = null!;

        private GraphicsState Freeze()
        {
            var frozen = _template!.Clone();
            frozen.SetCtm(_ctm);
            frozen.Entry = this;
            return frozen;
        }
    }
}
