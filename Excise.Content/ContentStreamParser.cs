using System;
using System.Text;
using System.Threading;
using Excise.Objects.Primitives;

namespace Excise.Content;

/// <summary>
/// Parses PDF content stream bytes into a sequence of operators.
/// ISO 32000-2:2020 Section 7.8.2.
///
/// <para>This class owns no state machine. It is a SINK over
/// <see cref="ContentStreamWalker"/> — the single tokenizer + graphics/text
/// state machine + glyph walk — and its whole job is to aggregate what the
/// walker reports into per-operator metadata: the glyph cells of a
/// text-showing operator into its <see cref="ContentOperator.BoundingBox"/>,
/// the decoded glyphs into its <see cref="ContentOperator.TextContent"/>, and
/// path/inline-image extents into the same box for everything else. #992.</para>
/// </summary>
public class ContentStreamParser
{
    private readonly ContentStreamWalker _walker;
    private readonly byte[] _content;

    // Where the next operator's source span starts — the end of the previous
    // one, so spans tile the stream with no gaps (#1093).
    private int _spanCursor;

    /// <summary>Max nesting depth for content-stream arrays before bailing.</summary>
    public int MaxNestingDepth
    {
        get => _walker.MaxNestingDepth;
        set => _walker.MaxNestingDepth = value;
    }

    /// <summary>
    /// When false, the parser skips the state-tracking pass that annotates
    /// each operator with <see cref="ContentOperator.BoundingBox"/> and the
    /// decoded <see cref="ContentOperator.TextContent"/> — the font
    /// resolution, ToUnicode CMap parsing, glyph-width advances, graphics
    /// state cloning and path-bounds accumulation that exist only to compute
    /// that metadata. Operator names, operands, and inline-image data are
    /// byte-for-byte identical either way. Intended for callers that only
    /// need the operators tokenized and never read the metadata. Excise.Rendering
    /// is a sink on <see cref="ContentStreamWalker"/> and still tokenizes with
    /// this pass off (#598).
    /// ⚠️ Redaction and text extraction rely on the metadata pass and MUST
    /// keep the default (true): LetterFinder/GlyphRemover match on the
    /// decoded operator text and bounds this pass produces.
    /// Internal — a parser tuning option, not a public SemVer commitment;
    /// Excise.Rendering reaches it via InternalsVisibleTo (see #598).
    /// </summary>
    internal bool ComputeOperatorMetadata
    {
        get => _walker.TrackState;
        set => _walker.TrackState = value;
    }

    /// <summary>
    /// When true, every operator records the CONTIGUOUS source span it
    /// occupied (<see cref="ContentOperator.SourceStart"/>) plus a fingerprint
    /// of its serialized form, and <see cref="ContentStream.SourceBytes"/>
    /// carries the bytes those offsets index. That is what
    /// <see cref="ContentStreamWriter.Write(ContentStream, byte[])"/> needs to
    /// re-emit untouched operators VERBATIM rather than re-serializing the
    /// whole stream — the round-trip risk #1093 exists to remove (inline-image
    /// syntax #354, float formatting #762, PDFDocEncoding octal escapes: each
    /// corrupted content the edit never intended to touch).
    ///
    /// <para>Off by default: it costs one extra serialization per operator at
    /// parse time, and a caller that only reads metadata (the renderer, the
    /// tagging scanner) never writes the stream back.</para>
    /// </summary>
    internal bool TrackSourceSpans { get; set; }

    /// <summary>
    /// For drawing only: content that can't be read on ends there, with <see cref="Damage"/> saying why, and
    /// what came before it is kept.
    /// </summary>
    internal bool StopsAtDamage { get; init; }

    internal string? Damage { get; private set; }

    /// <summary>All of them are kept until the page is drawn. Three million take 1 GB.</summary>
    private const int MostOperatorsDrawn = 3_000_000;

    /// <summary>
    /// The same for whoever has to have them all, such as redaction, which can only refuse the page. 1.4 KB in a
    /// file can hold 60 million, which took half a minute and then all memory.
    /// </summary>
    private const int MostOperators = 5_000_000;

    // Accumulators. All of this is per-operator metadata derived from what the
    // walker reports; none of it is state that survives q/Q, which is why none
    // of it lives here twice.
    private readonly List<ContentOperator> _operators = new();
    private ContentOperator? _current;

    // The marked-content sequences open at the current operator (§14.6). None
    // is open where a content stream starts; a /Contents array is one stream.
    private IReadOnlyList<ContentOperator> _openSpans = [];

    // Current path for bounds calculation
    private double _pathMinX, _pathMinY, _pathMaxX, _pathMaxY;
    private bool _pathStarted;

    // Text-showing accumulation: the decoded glyphs and the union of their
    // cells, per shown string and then per operator.
    private readonly StringBuilder _textContent = new();
    private double _strMinX, _strMinY, _strMaxX, _strMaxY;
    private double _opMinX, _opMinY, _opMaxX, _opMaxY;
    private bool _opHasBounds;

    // Per-text-showing-op pen advance in TJ-adjustment units (#758) —
    // reset before each Tj/TJ/'/" string is processed, accumulated per glyph,
    // then stored on the operator so redaction can replay a removed op's
    // advance as a numeric TJ adjustment.
    private double _opAdvanceThousandths;
    private bool _opAdvanceExpressible;

    /// <summary>
    /// Create a parser for the given content bytes.
    /// </summary>
    /// <param name="content">Raw content stream bytes.</param>
    /// <param name="page">Optional page reference for font resolution.</param>
    public ContentStreamParser(byte[] content, IPdfPageContent? page = null, PdfDictionary? resources = null)
    {
        _content = content ?? Array.Empty<byte>();
        _walker = new ContentStreamWalker(_content, page);
        // #1098: an appearance stream is a Form XObject whose fonts live in its
        // OWN /Resources, not the page's. Push them so glyphs decode when this
        // parses a stream no `Do` on the page points at.
        if (resources != null) _walker.PushResources(resources);
    }

    /// <summary>
    /// Parse the content stream into a ContentStream object.
    /// </summary>
    /// <param name="cancellationToken">Cooperatively cancels a runaway parse of
    /// hostile/huge input (#346).</param>
    public ContentStream Parse(CancellationToken cancellationToken = default)
    {
        _operators.Clear();
        _current = null;
        _spanCursor = 0;
        _openSpans = [];
        _savedStates = 0;
        _pendingUnexecuted = null;

        var sink = new OperatorSink(this);
        try
        {
            _walker.Walk(ref sink, cancellationToken);
        }
        catch (Excise.Objects.Parsing.PdfParseException ex) when (StopsAtDamage)
        {
            Damage = ex.Message;
        }

        var tail = _pendingUnexecuted;
        _pendingUnexecuted = null;
        return new ContentStream(new List<ContentOperator>(_operators))
        {
            SourceBytes = TrackSourceSpans ? _content : null,
            SourceArrayBoundaries = TrackSourceSpans ? ArrayBoundaries : null,
            UnexecutedTail = tail,
        };
    }

    /// <summary>
    /// Set by <c>PdfPage.GetContentStream(trackSourceSpans: true)</c> when
    /// <see cref="_content"/> was concatenated from a multi-stream
    /// <c>/Contents</c> array — see
    /// <see cref="ContentStream.SourceArrayBoundaries"/>. Carried through
    /// verbatim onto the parsed <see cref="ContentStream"/> so
    /// <c>PdfPage.SetContentStream</c> can try to split the rewritten bytes
    /// back at the same seams (#1449).
    /// </summary>
    internal IReadOnlyList<int>? ArrayBoundaries { get; set; }

    /// <summary>
    /// The walker's consumer. A STRUCT, dispatched through the walker's generic
    /// constraint, so the per-glyph callback allocates nothing and devirtualizes
    /// (#966) — it holds one reference and forwards; every accumulator lives on
    /// the parser.
    /// </summary>
    private readonly struct OperatorSink(ContentStreamParser owner) : IContentStreamSink
    {
        public void OnOperator(string name, List<PdfObject> operands) =>
            owner.BeginOperator(name, operands);

        public void OnInlineImage(PdfDictionary imageParams, byte[] imageData) =>
            owner.AddInlineImage(imageParams, imageData);

        public void OnTextShowBegin() => owner.BeginTextShow();

        public void OnStringBegin() => owner.BeginShownString();

        public void OnGlyph(in WalkedGlyph glyph) => owner.AddGlyph(in glyph);

        public void OnStringEnd(int byteCount) => owner.EndShownString(byteCount);

        public void OnTextShowEnd() => owner.EndTextShow();

        public void OnTjAdjustment(double adjustment) =>
            owner._opAdvanceThousandths -= adjustment;

        public void OnUnexecutedOperands(string? keyword, List<PdfObject> operands) =>
            (owner._pendingUnexecuted ??= []).Add(new UnexecutedOperands(keyword, operands.ToArray()));

        public void OnSkippedBytes(ReadOnlySpan<byte> skipped) =>
            (owner._pendingUnexecuted ??= []).Add(new UnexecutedOperands(null, [], skipped.ToArray()));
    }

    // #2256: operands no operator took, and (#2257) skipped bytes, waiting for the
    // next recorded operator, whose source span holds their bytes.
    private List<UnexecutedOperands>? _pendingUnexecuted;

    private int _savedStates;

    private void TakeUnexecuted(ContentOperator op)
    {
        if (_pendingUnexecuted == null) return;
        op.UnexecutedBefore = _pendingUnexecuted;
        _pendingUnexecuted = null;
    }

    #region Operator accumulation

    private void BeginOperator(string name, List<PdfObject> operands)
    {
        // Counted here too: without metadata the walker keeps no states.
        if (name == "q")
            ContentStreamWalker.ThrowIfTooManySavedStates(_savedStates++);
        else if (name == "Q" && _savedStates > 0)
            _savedStates--;

        var most = StopsAtDamage ? MostOperatorsDrawn : MostOperators;
        if (_operators.Count >= most)
            throw new Excise.Objects.Parsing.PdfParseException($"the page has more than {most:N0} drawing commands") { IsResourceGuard = true };

        if (StopsAtDamage && IsPaintingOfGarbledPath(name))
            (name, operands) = ("n", []);

        var op = new ContentOperator(name, operands.Count == 0 ? [] : operands.ToList());
        _operators.Add(op);
        _current = op;
        TakeUnexecuted(op);
        RecordSourceSpan(op);

        if (!ComputeOperatorMetadata)
            return;

        // CTM in effect when THIS operator executed (§8.3.4), for every
        // operator: a text-showing one pairs it with the TextTransform that
        // BeginTextShow takes, and no text-showing operator moves the CTM
        // before that. A caller wanting page-space coordinates for a
        // path-construction operator's raw Operands transforms them through
        // this, mirroring how redaction already cancels it to recover
        // page-space letter geometry (#1433). For a "cm" operator itself, this
        // is the CTM BEFORE that cm's own product is folded in -- the walker
        // applies cm's own state change only after this callback returns.
        op.GraphicsTransform = _walker.Ctm;

        // A BDC/BMC is stamped with the spans around it; an EMC returns to the
        // stamp of the span it closes, and a stray one closes nothing.
        op.EnclosingSpans = _openSpans;
        if (name is "BDC" or "BMC") _openSpans = [.. _openSpans, op];
        else if (name == "EMC" && _openSpans.Count > 0) _openSpans = _openSpans[^1].EnclosingSpans;

        if (AccumulatePathConstruction(name, operands)) return;
        if (AccumulatePathPainting(name, op)) return;
        AccumulateType3GlyphMetrics(name, operands, op);
    }

    // One slip can be a producer's habit; this many in one path is damaged data, and what it would paint
    // is a blot over the page. MuPDF and pdf.js leave such a path out too.
    private const int MalformedNumbersOfGarbledPath = 3;

    private int _malformedBeforePath;

    private bool IsPaintingOfGarbledPath(string name)
    {
        if (name is not ("S" or "s" or "f" or "F" or "f*" or "B" or "B*" or "b" or "b*" or "n" or "q" or "Q" or "BT"))
            return false;
        var malformed = _walker.MalformedNumbers - _malformedBeforePath;
        _malformedBeforePath = _walker.MalformedNumbers;
        return malformed >= MalformedNumbersOfGarbledPath && name is not ("n" or "q" or "Q" or "BT");
    }

    private void AddInlineImage(PdfDictionary imageParams, byte[] imageData)
    {
        // Inline image bounds: the unit square mapped through the CTM, i.e. the
        // four corners (0,0),(1,0),(1,1),(0,1). Skipped in metadata-free mode —
        // the CTM is not tracked there, so a computed box would be wrong rather
        // than merely absent.
        var op = new ContentOperator("BI", new PdfObject[] { imageParams });
        if (ComputeOperatorMetadata)
        {
            op.BoundingBox = _walker.TransformBounds(0, 0, 1, 1);
            op.GraphicsTransform = _walker.Ctm;
            op.EnclosingSpans = _openSpans;
        }
        op.InlineImageData = imageData;
        _operators.Add(op);
        _current = op;
        TakeUnexecuted(op);
        // Recorded AFTER InlineImageData is attached: the fingerprint has to
        // cover the pixel bytes, and the span has to reach past EI.
        RecordSourceSpan(op);
    }

    /// <summary>
    /// Give <paramref name="op"/> the source bytes it was parsed from: from
    /// where the previous operator ended (so leading whitespace and comments
    /// travel with it) to just past its own operator token, which is where the
    /// walker's tokenizer now stands (#1093).
    /// </summary>
    private void RecordSourceSpan(ContentOperator op)
    {
        if (!TrackSourceSpans) return;

        int end = _walker.SourcePosition;
        if (end < _spanCursor || end > _content.Length)
        {
            // Should not happen on a top-level walk; leaving the span unset is
            // the fail-safe — the writer re-serializes an operator it cannot
            // locate rather than copying the wrong bytes.
            return;
        }

        op.SourceArray = _content;
        op.SourceStart = _spanCursor;
        op.SourceEnd = end;
        op.SourceFingerprint = ContentStreamWriter.Fingerprint(op);
        _spanCursor = end;
    }

    private bool AccumulatePathConstruction(string name, List<PdfObject> operands)
    {
        switch (name)
        {
            case "m":
                if (operands.Count >= 2)
                    StartPath(GetNumber(operands[0]), GetNumber(operands[1]));
                return true;

            case "l":
                if (operands.Count >= 2)
                    ExtendPath(GetNumber(operands[0]), GetNumber(operands[1]));
                return true;

            case "c":
                if (operands.Count >= 6)
                {
                    ExtendPath(GetNumber(operands[0]), GetNumber(operands[1]));
                    ExtendPath(GetNumber(operands[2]), GetNumber(operands[3]));
                    ExtendPath(GetNumber(operands[4]), GetNumber(operands[5]));
                }
                return true;

            case "v":
            case "y":
                if (operands.Count >= 4)
                {
                    ExtendPath(GetNumber(operands[0]), GetNumber(operands[1]));
                    ExtendPath(GetNumber(operands[2]), GetNumber(operands[3]));
                }
                return true;

            case "re":
                if (operands.Count >= 4)
                {
                    var x = GetNumber(operands[0]);
                    var y = GetNumber(operands[1]);
                    var w = GetNumber(operands[2]);
                    var h = GetNumber(operands[3]);
                    StartPath(x, y);
                    ExtendPath(x + w, y);
                    ExtendPath(x + w, y + h);
                    ExtendPath(x, y + h);
                }
                return true;

            case "h":
                return true;

            default:
                return false;
        }
    }

    private bool AccumulatePathPainting(string name, ContentOperator op)
    {
        switch (name)
        {
            case "S":
            case "s":
            case "f":
            case "F":
            case "f*":
            case "B":
            case "B*":
            case "b":
            case "b*":
                if (_pathStarted)
                    op.BoundingBox = _walker.TransformBounds(_pathMinX, _pathMinY, _pathMaxX, _pathMaxY);

                EndPath();
                return true;

            case "n":
                EndPath();
                return true;

            default:
                return false;
        }
    }

    private static void AccumulateType3GlyphMetrics(string name, List<PdfObject> operands, ContentOperator op)
    {
        if (name == "d1" && operands.Count >= 6)
        {
            op.BoundingBox = new PdfRectangle(
                GetNumber(operands[2]),
                GetNumber(operands[3]),
                GetNumber(operands[4]),
                GetNumber(operands[5]));
        }
    }

    #endregion

    #region Text accumulation

    private void BeginTextShow()
    {
        if (_current is { } op)
        {
            op.TextTransform = _walker.Tm;
            op.TextState = _walker.CaptureTextState();
        }

        _textContent.Clear();
        _opMinX = double.MaxValue; _opMinY = double.MaxValue;
        _opMaxX = double.MinValue; _opMaxY = double.MinValue;
        _opHasBounds = false;

        // Start accumulating the pen advance of one text-showing operator
        // (#758). Reached after any implicit T*/Tw/Tc side effects of '/" have
        // been applied — those are line-matrix/state moves, not pen advance.
        _opAdvanceThousandths = 0;
        _opAdvanceExpressible = true;
    }

    private void BeginShownString()
    {
        _strMinX = double.MaxValue; _strMinY = double.MaxValue;
        _strMaxX = double.MinValue; _strMaxY = double.MinValue;
    }

    private void AddGlyph(in WalkedGlyph glyph)
    {
        var cell = glyph.Cell;
        _strMinX = Math.Min(_strMinX, cell.Left);
        _strMinY = Math.Min(_strMinY, cell.Bottom);
        _strMaxX = Math.Max(_strMaxX, cell.Right);
        _strMaxY = Math.Max(_strMaxY, cell.Top);

        _textContent.Append(glyph.Unicode);

        AccumulateOpAdvance(glyph.DisplacementThousandths, glyph.Spacing, glyph.FontSize);
    }

    private void EndShownString(int byteCount)
    {
        // An empty operand contributes no box at all — the distinction between
        // "no bounds" and "a degenerate box" is what tells a caller whether the
        // operator drew anything.
        if (byteCount == 0)
            return;

        _opMinX = Math.Min(_opMinX, _strMinX);
        _opMinY = Math.Min(_opMinY, _strMinY);
        _opMaxX = Math.Max(_opMaxX, _strMaxX);
        _opMaxY = Math.Max(_opMaxY, _strMaxY);
        _opHasBounds = true;
    }

    private void EndTextShow()
    {
        if (_current is not { } op)
            return;

        op.TextContent = _textContent.ToString();
        op.BoundingBox = _opHasBounds
            ? new PdfRectangle(_opMinX, _opMinY, _opMaxX, _opMaxY)
            : null;

        // Store the accumulated pen advance on the operator, in TJ-adjustment
        // units (see ContentOperator.TextAdvanceThousandths).
        op.TextAdvanceThousandths =
            _opAdvanceExpressible ? _opAdvanceThousandths : null;
    }

    /// <summary>
    /// Accumulate one glyph's pen displacement into the current op's advance
    /// (#758). <paramref name="displacementThousandths"/> is the glyph-space
    /// displacement along the writing direction (horizontal: w0; vertical:
    /// w1y) and <paramref name="spacing"/> the active Tc(+Tw) contribution in
    /// text-space units, converted here into the same thousandths-of-Tfs
    /// units a TJ number uses — mirroring exactly the §9.4.4 advance the
    /// walker applies to the text matrix, with the shared Th factor cancelled.
    /// </summary>
    private void AccumulateOpAdvance(double displacementThousandths, double spacing, double fontSize)
    {
        if (spacing != 0)
        {
            if (Math.Abs(fontSize) < 1e-9)
            {
                // tx = spacing·Th with Tfs = 0 — no TJ number can reproduce
                // it (the number is multiplied by Tfs). Mark inexpressible.
                _opAdvanceExpressible = false;
                return;
            }
            displacementThousandths += spacing * 1000.0 / fontSize;
        }
        _opAdvanceThousandths += displacementThousandths;
    }

    #endregion

    #region Path Tracking

    private void StartPath(double x, double y)
    {
        _pathStarted = true;
        _pathMinX = _pathMaxX = x;
        _pathMinY = _pathMaxY = y;
    }

    private void ExtendPath(double x, double y)
    {
        if (!_pathStarted)
        {
            StartPath(x, y);
            return;
        }

        _pathMinX = Math.Min(_pathMinX, x);
        _pathMinY = Math.Min(_pathMinY, y);
        _pathMaxX = Math.Max(_pathMaxX, x);
        _pathMaxY = Math.Max(_pathMaxY, y);
    }

    private void EndPath()
    {
        _pathStarted = false;
    }

    #endregion

    private static double GetNumber(PdfObject obj)
    {
        return obj switch
        {
            PdfInteger i => i.Value,
            PdfReal r => r.Value,
            _ => 0
        };
    }
}
