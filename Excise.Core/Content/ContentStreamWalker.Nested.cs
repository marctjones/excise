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

partial class ContentStreamWalker
{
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
            ? ContentTransform.FromArray(Resolve(fm) as PdfArray, _page?.Document)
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
        if (font == null || font.ResolveName(_page?.Document, "Subtype") != "Type3") return false;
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
        var patternMatrix = ContentTransform.FromArray(Resolve(pattern.GetOptional("Matrix")) as PdfArray, _page?.Document);
        var resources = Resolve(pattern.GetOptional("Resources")) as PdfDictionary;

        var state = entry.State.Clone();
        var patternSpace = patternMatrix.Multiply(entry.State.CtmTransform);
        state.SetCtm(patternSpace);
        state.PendingClip = null;
        state.InType3Glyph = _state.InType3Glyph;
        var uncoloured = Resolve(pattern.GetOptional("PaintType")) is { } paintType
            && paintType.TryGetNumber(out var pt) && pt == 2;
        // Not the lock at the paint: an uncoloured glyph can be painted with a coloured pattern the
        // page selected, and the cell keeps its colours. An uncoloured cell adds a lock of its own.
        state.ColorLocked |= uncoloured;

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
        state.TransferFunction = _state.TransferFunction;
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
            _pendingComments?.Clear(); // of content whose reading stopped at damage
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

}
