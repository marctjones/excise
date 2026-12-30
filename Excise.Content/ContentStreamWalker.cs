using System;
using System.Diagnostics.CodeAnalysis;
using System.Text;
using System.Threading;
using Excise.Core.Content;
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

    /// <summary>
    /// Whether this sink needs the text. One that only reads what is drawn beside it returns false, and the
    /// walker then loads no fonts and shows no glyphs. Paths and the CTM don't depend on either.
    /// </summary>
    static virtual bool ObservesText => true;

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
internal sealed partial class ContentStreamWalker
{
    // Not readonly: RunNested swaps in a form XObject's bytes and swaps them
    // back, so one walker (one state machine) covers the whole nested walk.
    private byte[] _content;

    // #2257: comments and dropped tokens since the last operator, as (start,
    // end) in _content; not recorded while a nested walk has swapped in a
    // form's bytes.
    private List<(int Start, int End)>? _pendingComments;
    private bool _walkingNested;
    private readonly IPdfPageContent? _page;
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
    // Null before the first Tf; empty after a Tf whose first operand is no name.
    private string? _fontName;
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
    public ContentStreamWalker(byte[] content, IPdfPageContent? page = null)
        : this(content, page, fonts: null)
    {
    }

    /// <summary>
    /// Create a walker that shares <paramref name="fonts"/> with other walkers of the same
    /// document, so each font's decode tables and metrics are built once (#2386). Share a
    /// cache only while the document's font dictionaries cannot change, as within one render.
    /// </summary>
    internal ContentStreamWalker(byte[] content, IPdfPageContent? page, FontCache? fonts)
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
            if (resources.ResolveDictionary(_page.Document, category) is not { } entries)
                return null;
            var entry = entries.GetOptional(name);
            return entry == null ? null : _page.Document.Resolve(entry);
        }
    }

    /// <summary>The font dictionary the text state selects now (<c>Tf</c> or <c>gs /Font</c>).</summary>
    public PdfDictionary? CurrentFont => _currentFont;

    /// <summary>The resource name the last <c>Tf</c> gave, null before the first and empty when it was no name; a <c>gs /Font</c> leaves it.</summary>
    internal string? CurrentFontName => _fontName;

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
    /// The §9.3 text state parameters (Table 103) as the walk leaves them: font size (Tf, or an
    /// ExtGState /Font), Tc, Tw, Tz, TL, Ts and Tr. The renderer draws with these (#2386 step 6),
    /// so q/Q, gs and nested frames restore them for drawing as they do for extraction.
    /// </summary>
    internal TextParameterValues TextParameters =>
        new(_fontSize, _charSpacing, _wordSpacing, _horizontalScaling, _textLeading, _textRise, _textRenderMode);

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

    /// <summary>The transfer function or the array of them (ISO 32000-1 §10.4) the last <c>gs</c> set, or null.</summary>
    internal PdfObject? TransferFunction => _state.TransferFunction;

    /// <summary>Stroke adjustment, ExtGState <c>/SA</c> (ISO 32000-1 §10.6.5): thin lines are one pixel wide.</summary>
    internal bool StrokeAdjustment => _state.StrokeAdjustment;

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
    /// <see cref="Walk"/> for showing a damaged page: it ends where the content can't be read on, and the sink
    /// keeps what came before. Never for redaction, which has to know.
    /// </summary>
    internal void WalkUntilDamage<TSink>(ref TSink sink, CancellationToken cancellationToken)
        where TSink : struct, IContentStreamSink
    {
        try
        {
            Walk(ref sink, cancellationToken);
        }
        catch (PdfParseException)
        {
            // What the sink has is what can be read.
        }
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
}
