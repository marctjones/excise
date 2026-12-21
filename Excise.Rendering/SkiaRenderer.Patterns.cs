using Excise.Core.ColorSpaces;
using Excise.Core.Content;
using Excise.Core.Document;
using Excise.Core.Primitives;
using Excise.Rendering.Shadings;
using Excise.Rendering.Transparency;
using SkiaSharp;

namespace Excise.Rendering;

internal partial class RenderContext
{
    #region Shading (sh operator) - Issue #300

    private bool RenderFillPattern(SKPath path)
    {
        if (CurrentFillPatternName == null)
            return false;

        var pattern = ResolvePatternFromActiveResources(CurrentFillPatternName);
        if (pattern == null)
            return false;

        if (pattern.GetInt("PatternType", 0) == 1)
            return MarkDeviceCmykBackdropDirtyWhenRendered(RenderTilingPattern(path, pattern));

        if (pattern.GetInt("PatternType", 0) != 2)
            return false;

        var shadingObj = pattern.GetOptional("Shading");
        if (shadingObj == null)
            return false;
        var shading = _page.Document.Resolve(shadingObj) as Excise.Core.Primitives.PdfDictionary;
        if (shading == null)
            return false;

        var shadingType = shading.GetInt("ShadingType", 0);
        if (HasUnusableShadingFunction(shading))
            return true;   // handled: the references paint nothing, not a solid fallback

        var rendered = shadingType switch
        {
            1 or 2 or 3 => MarkDeviceCmykBackdropDirtyWhenRendered(RenderShadingPattern(path, pattern, shading)),
            4 or 5 or 6 or 7 => MarkDeviceCmykBackdropDirtyWhenRendered(RenderMeshPattern(path, pattern, shading, shadingType)),
            _ => false
        };

        // #633: an unrecognized/reserved ShadingType used to fall through to
        // `_ => false` with no signal at all — a page missing artwork and no
        // way to tell why. Every dispatch path below already returns false
        // for its own internal failures (missing stream, empty decode,
        // degenerate bbox); this only fires for a ShadingType PDF never
        // defines (not 1-7), which is the one case none of those paths can
        // explain on their own.
        if (!rendered && shadingType is < 1 or > 7)
            _options.Diagnostics?.Add($"Unsupported ShadingType {shadingType} in pattern fill; nothing drawn.");

        return rendered;
    }

    /// <summary>
    /// Paints the stroke of <paramref name="path"/> with the stroking pattern (#2229).
    /// §8.7.3.1 treats a pattern stroke like a pattern fill of the stroke's outline, so
    /// the outline (width, caps, joins, miter limit and dash applied) is filled through
    /// <see cref="RenderFillPattern"/> with the stroke's pattern, tint and alpha in the
    /// fill slots. Returns false when the pattern could not be painted, so the caller
    /// keeps its plain-colour stroke.
    /// </summary>
    private bool RenderStrokePattern(SKPath path)
    {
        if (CurrentStrokePatternName == null)
            return false;

        // A name that resolves to no pattern paints nothing, as the fill side does and as
        // mutool, pdftocairo and Ghostscript do (#2421). Only a pattern that exists but
        // cannot be painted falls back to the plain stroke.
        if (ResolvePatternFromActiveResources(CurrentStrokePatternName) == null)
            return true;

        using var outline = CreateStrokeOutline(path);
        if (outline == null)
            return false;

        var rendered = false;
        using var layerSource = new SKPaint
        {
            BlendMode = CurrentBlendMode,
            IsAntialias = _options.AntiAlias
        };
        // Same layer contract as `sh` (#2172): the pattern's draws carry /CA and /BM
        // themselves; the soft mask applies to the result.
        RenderWithCurrentSoftMask(() =>
        {
            var fillPattern = _state.FillPatternName;
            var fillColor = _state.FillColor;
            var fillAlpha = _state.FillAlpha;
            var fillBase = _state.FillPatternBase;
            var softMask = (_state.SoftMask, _state.SoftMaskDeviceMatrix, _state.SoftMaskUserTransform, _state.SoftMaskOwner);
            var outerStrokePaint = _strokePatternPaint;
            _strokePatternPaint = _state.Clone();
            // The mask is applied once, by this layer: a tiling cell clones the
            // state, and its own draws would otherwise apply it a second time.
            _state.ClearSoftMask();
            _state.FillPatternName = _state.StrokePatternName;
            _state.FillColor = _state.StrokeColor;
            _state.FillAlpha = CurrentStrokeAlpha;
            _state.FillPatternBase = _state.StrokePatternBase;
            try
            {
                rendered = RenderFillPattern(outline);
            }
            finally
            {
                // RenderTilingPattern replaces _state with its saved clone, so
                // restore on whatever _state is now.
                _state.FillPatternName = fillPattern;
                _state.FillColor = fillColor;
                _state.FillAlpha = fillAlpha;
                _state.FillPatternBase = fillBase;
                _strokePatternPaint = outerStrokePaint;
                (_state.SoftMask, _state.SoftMaskDeviceMatrix, _state.SoftMaskUserTransform, _state.SoftMaskOwner) = softMask;
            }
        }, layerSource);
        return rendered;
    }

    /// <summary>
    /// The map from the space a pattern's <c>/Matrix</c> lands in (the default space of the
    /// content stream that selected it, §8.7.2) to current user space: the inverse CTM, then
    /// <see cref="GraphicsState.FillPatternBase"/>. On the page the base is identity, so this
    /// is the inverse CTM alone (#2229).
    /// </summary>
    private SKMatrix? PatternSpaceBaseToUser()
    {
        var inverseCtm = InvertAffine(CurrentCtm);
        if (!inverseCtm.HasValue)
            return null;
        // A stroke pattern is painted through the fill slots (RenderStrokePattern), and
        // _strokePatternPaint marks it until the cell it paints is entered.
        var patternBase = _walker is { } w
            ? ToSkMatrix(_strokePatternPaint != null ? w.StrokePatternSpace : w.FillPatternSpace)
            : _state.FillPatternBase;
        return SKMatrix.Concat(inverseCtm.Value, patternBase);
    }

    private bool MarkDeviceCmykBackdropDirtyWhenRendered(bool rendered)
    {
        if (rendered)
            _deviceCmyk.MarkBackdropDirtyFromRgbPaint();

        return rendered;
    }

    /// <summary>
    /// The state at a pattern STROKE, before <see cref="RenderStrokePattern"/> moved the
    /// stroke's pattern into the fill slots; null while a pattern fill paints. The cell
    /// needs it to know which slot selected the pattern and what the real fill colour is.
    /// </summary>
    private GraphicsState? _strokePatternPaint;

    /// <summary>
    /// One tiling pattern being painted: its cell content and how a cell is entered.
    /// <paramref name="Walked"/> is false for a cell the walker would have nothing to do in
    /// (<see cref="CellNeedsTheWalker"/>), which then skips the per-cell walker frame.
    /// </summary>
    private sealed record TilingCell(byte[] Content, PdfDictionary Pattern, bool Stroking, SKRect BBox, bool Walked);

    /// <summary>
    /// Whether a cell's operators give the walker anything to do: text, or something that can
    /// reach text or change the text state (a form or image via <c>Do</c>, <c>gs</c>, an inner
    /// pattern selected by <c>scn</c>/<c>SCN</c>). A cell of paths alone is run on the renderer:
    /// entering the walker for each of the thousands of cells such a pattern stamps cost
    /// pdf.js issue2177 a third of its render time for nothing.
    /// </summary>
    private bool CellNeedsTheWalker(byte[] content)
    {
        foreach (var op in ParseContent(content).Operators)
        {
            if (ContentOperatorRoute.Resolve(op.Name).Family == ContentOperatorFamily.Text ||
                op.Name is "Do" or "gs" or "scn" or "SCN")
            {
                return true;
            }
        }

        return false;
    }

    private bool RenderTilingPattern(SKPath clipPath, Excise.Core.Primitives.PdfDictionary pattern)
    {
        if (pattern is not Excise.Core.Primitives.PdfStream stream)
            return false;

        var content = stream.DecodedData;
        if (content.Length == 0)
            return false;

        var bboxArray = pattern.GetOptional("BBox") as Excise.Core.Primitives.PdfArray;
        if (bboxArray == null || bboxArray.Count < 4)
            return false;

        var bbox = new SKRect(
            (float)Math.Min(ArrayNumberOrDefault(bboxArray, 0), ArrayNumberOrDefault(bboxArray, 2)),
            (float)Math.Min(ArrayNumberOrDefault(bboxArray, 1), ArrayNumberOrDefault(bboxArray, 3)),
            (float)Math.Max(ArrayNumberOrDefault(bboxArray, 0), ArrayNumberOrDefault(bboxArray, 2)),
            (float)Math.Max(ArrayNumberOrDefault(bboxArray, 1), ArrayNumberOrDefault(bboxArray, 3)));
        if (bbox.Width <= 0 || bbox.Height <= 0)
            return false;

        var xStep = (float)pattern.GetNumber("XStep", bbox.Width);
        var yStep = (float)pattern.GetNumber("YStep", bbox.Height);
        if (Math.Abs(xStep) < 0.001f || Math.Abs(yStep) < 0.001f)
            return false;

        var paintType = pattern.GetInt("PaintType", 1);
        var patternResources = pattern.GetOptional("Resources") is { } resObj
            ? _page.Document.Resolve(resObj) as Excise.Core.Primitives.PdfDictionary
            : null;
        var patternMatrix = GetMatrix(pattern.GetOptional("Matrix") as Excise.Core.Primitives.PdfArray);
        var inverseCtm = PatternSpaceBaseToUser();
        if (!inverseCtm.HasValue)
            return false;

        var strokePaint = _strokePatternPaint;
        var cell = new TilingCell(content, pattern, strokePaint != null, bbox, _walker != null && CellNeedsTheWalker(content));
        _canvas.Save();
        _resourcesStack.Push(patternResources);
        var savedState = _state.Clone();
        var savedTextState = _textState.Clone();
        var savedFont = _currentFont;
        try
        {
            _tilingPatternDepth++;
            // Patterns inside the cell are selected there; a stroke among them sets its own.
            _strokePatternPaint = null;
            _canvas.ClipPath(clipPath, SKClipOperation.Intersect, _options.AntiAlias);

            var inv = inverseCtm.Value;
            _canvas.Concat(in inv);
            _canvas.Concat(in patternMatrix);
            EnterTilingCellState(savedState, strokePaint, paintType);

            var clip = _canvas.LocalClipBounds;
            if (clip.Width <= 0 || clip.Height <= 0)
                return false;

            var xStepAbs = Math.Abs(xStep);
            var yStepAbs = Math.Abs(yStep);
            if (NeedsComposedTilingCell(bbox, xStepAbs, yStepAbs))
                return RenderComposedTilingPatternCells(cell, clip, xStepAbs, yStepAbs);

            var tileMinX = (float)(Math.Ceiling((clip.Left - bbox.Right) / xStepAbs) * xStepAbs);
            var tileMaxX = (float)(Math.Floor((clip.Right - bbox.Left) / xStepAbs) * xStepAbs);
            var tileMinY = (float)(Math.Ceiling((clip.Top - bbox.Bottom) / yStepAbs) * yStepAbs);
            var tileMaxY = (float)(Math.Floor((clip.Bottom - bbox.Top) / yStepAbs) * yStepAbs);
            if (tileMinX > tileMaxX || tileMinY > tileMaxY)
                return true;

            // Past the cap (cells much smaller than a pixel, #2420) the cell is recorded once
            // and repeated by a shader, as for overlapping cells, instead of being given up.
            const int maxTiles = 4096;
            var tilesX = Math.Round((tileMaxX - tileMinX) / xStepAbs) + 1;
            var tilesY = Math.Round((tileMaxY - tileMinY) / yStepAbs) + 1;
            if (tilesX * tilesY > maxTiles)
                return RenderRepeatedComposedTilingPatternCell(cell, clip, bbox, [SKPoint.Empty]);

            for (var ty = tileMinY; ty <= tileMaxY; ty += yStepAbs)
            {
                for (var tx = tileMinX; tx <= tileMaxX; tx += xStepAbs)
                    RenderTilingPatternContentInstance(cell, tx, ty);
            }

            return true;
        }
        finally
        {
            _tilingPatternDepth--;
            _strokePatternPaint = strokePaint;
            _state = savedState;
            _textState = savedTextState;
            _currentFont = savedFont;
            _resourcesStack.Pop();
            _canvas.Restore();
        }
    }

    /// <summary>
    /// Set up the state every cell of a tiling pattern starts from. §8.7.3.3: the cell
    /// is painted with the graphics state at the beginning of the content stream that
    /// selected the pattern, so line width, cap, join, miter limit, dash and the text
    /// parameters come from that stream's start, not from the paint (#2423). mutool,
    /// pdftocairo and Ghostscript agree on those. The colour of the slot that selected
    /// the pattern starts there too; alpha, blend mode, soft mask, overprint and the
    /// other slot's colour stay as at the paint, as mutool and pdftocairo paint them
    /// (Ghostscript resets the other slot as well). An uncoloured (PaintType 2) cell
    /// paints in the tint, in both slots.
    /// </summary>
    /// <param name="paint">The state at the paint, as <see cref="RenderTilingPattern"/> found it.</param>
    /// <param name="strokePaint">The state before a pattern stroke moved its pattern into the fill slots, or null for a fill.</param>
    /// <param name="paintType">The pattern's <c>/PaintType</c>.</param>
    private void EnterTilingCellState(GraphicsState paint, GraphicsState? strokePaint, int paintType)
    {
        var entry = strokePaint != null ? strokePaint.StrokePatternEntry : paint.FillPatternEntry;
        if (entry != null)
        {
            var start = entry.State;
            _state.LineWidth = start.LineWidth;
            _state.LineCap = start.LineCap;
            _state.LineJoin = start.LineJoin;
            _state.MiterLimit = start.MiterLimit;
            _state.DashArray = start.DashArray;
            _state.DashPhase = start.DashPhase;
            RestoreTextParameters(entry.Text);
        }

        if (paintType == 2)
        {
            _state.StrokeColor = paint.FillColor;
            _state.FillColor = paint.FillColor;
            _state.StrokeAlpha = paint.FillAlpha;
            _state.FillAlpha = paint.FillAlpha;
            // §8.7.3.3: an uncoloured pattern's cell carries no colour of
            // its own. Any colour operator inside it is a violation the
            // reference renderers ignore; honouring them paints the cell's
            // colour instead of the tint (#1373).
            _state.SuppressColorOperators = true;
        }
        else if (strokePaint != null)
        {
            // The fill slots hold the stroke's pattern while it paints; the cell's fill
            // is the real fill colour at the stroke. Its alpha stays the stroke's: the
            // stroke's /CA applies to everything the pattern paints.
            _state.FillColor = strokePaint.FillColor;
            _state.FillColorSpace = strokePaint.FillColorSpace;
            _state.FillDeviceCmyk = strokePaint.FillDeviceCmyk;
            _state.FillColorSource = strokePaint.FillColorSource;
            if (entry != null)
            {
                _state.StrokeColor = entry.State.StrokeColor;
                _state.StrokeColorSpace = entry.State.StrokeColorSpace;
                _state.StrokeDeviceCmyk = entry.State.StrokeDeviceCmyk;
                _state.StrokeColorSource = entry.State.StrokeColorSource;
            }
        }
        else if (entry != null)
        {
            _state.FillColor = entry.State.FillColor;
            _state.FillColorSpace = entry.State.FillColorSpace;
            _state.FillDeviceCmyk = entry.State.FillDeviceCmyk;
            _state.FillColorSource = entry.State.FillColorSource;
        }

        _state.FillPatternName = null;
        _state.StrokePatternName = null;
        _state.FillPatternEntry = null;
        _state.StrokePatternEntry = null;
        _state.SavedTextParameters = null;
        // §8.7.2 NOTE 1: a pattern used within another pattern maps to the
        // outer pattern's space. The cell's canvas now IS that space while
        // CurrentTransform stays at the painting CTM, so the base is that
        // CTM: inv(CTM) x base is the identity, and an inner pattern's
        // /Matrix lands in the cell (#2247). MuPDF and Ghostscript agree.
        _state.ContentStreamBase = _state.CurrentTransform;
        // The cell is a content stream: a pattern selected inside it starts from here.
        _state.StreamEntry = CaptureStreamEntry();
    }

    private bool RenderComposedTilingPatternCells(
        TilingCell cell,
        SKRect clip,
        float xStep,
        float yStep)
    {
        var bbox = cell.BBox;
        const float epsilon = 0.0001f;
        var cellMinX = (float)(Math.Floor(clip.Left / xStep) * xStep);
        var cellMaxX = (float)(Math.Floor((clip.Right - epsilon) / xStep) * xStep);
        var cellMinY = (float)(Math.Floor(clip.Top / yStep) * yStep);
        var cellMaxY = (float)(Math.Floor((clip.Bottom - epsilon) / yStep) * yStep);
        if (cellMinX > cellMaxX || cellMinY > cellMaxY)
            return true;

        var cellBounds = new SKRect(0, 0, xStep, yStep);

        var contributionMinX = (float)(Math.Ceiling((0 - bbox.Right + epsilon) / xStep) * xStep);
        var contributionMaxX = (float)(Math.Floor((xStep - bbox.Left - epsilon) / xStep) * xStep);
        var contributionMinY = (float)(Math.Ceiling((0 - bbox.Bottom + epsilon) / yStep) * yStep);
        var contributionMaxY = (float)(Math.Floor((yStep - bbox.Top - epsilon) / yStep) * yStep);
        if (contributionMinX > contributionMaxX || contributionMinY > contributionMaxY)
            return true;

        const int maxCellContentInstances = 4096;
        var origins = new List<SKPoint>();
        for (var relY = contributionMinY; relY <= contributionMaxY + epsilon; relY += yStep)
        {
            for (var relX = contributionMinX; relX <= contributionMaxX + epsilon; relX += xStep)
            {
                if (origins.Count >= maxCellContentInstances)
                    return false;

                var tileBounds = new SKRect(
                    relX + bbox.Left,
                    relY + bbox.Top,
                    relX + bbox.Right,
                    relY + bbox.Bottom);
                if (tileBounds.IntersectsWith(cellBounds))
                    origins.Add(new SKPoint(relX, relY));
            }
        }

        if (origins.Count == 0)
            return true;

        var cellCountX = 1 + (long)Math.Floor((cellMaxX - cellMinX) / xStep);
        var cellCountY = 1 + (long)Math.Floor((cellMaxY - cellMinY) / yStep);
        const long maxDirectContentInstances = 8192;
        if (cellCountX > 0 &&
            cellCountY > 0 &&
            cellCountX * cellCountY * origins.Count <= maxDirectContentInstances)
        {
            return RenderDirectComposedTilingPatternCells(
                cell,
                clip,
                xStep,
                yStep,
                origins,
                cellMinX,
                cellMaxX,
                cellMinY,
                cellMaxY);
        }

        return RenderRepeatedComposedTilingPatternCell(cell, clip, cellBounds, origins);
    }

    private bool RenderDirectComposedTilingPatternCells(
        TilingCell tilingCell,
        SKRect clip,
        float xStep,
        float yStep,
        IReadOnlyList<SKPoint> origins,
        float cellMinX,
        float cellMaxX,
        float cellMinY,
        float cellMaxY)
    {
        const float epsilon = 0.0001f;
        for (var cellY = cellMinY; cellY <= cellMaxY + epsilon; cellY += yStep)
        {
            for (var cellX = cellMinX; cellX <= cellMaxX + epsilon; cellX += xStep)
            {
                var cell = new SKRect(cellX, cellY, cellX + xStep, cellY + yStep);
                if (!cell.IntersectsWith(clip))
                    continue;

                _canvas.Save();
                try
                {
                    // Pattern cell and BBox clips are lattice boundaries, not painted edges.
                    // Antialiased clipping here creates repeat seams on thin pattern strokes.
                    _canvas.ClipRect(cell, SKClipOperation.Intersect, antialias: false);

                    foreach (var origin in origins)
                        RenderTilingPatternContentInstance(tilingCell, cellX + origin.X, cellY + origin.Y);
                }
                finally
                {
                    _canvas.Restore();
                }
            }
        }

        return true;
    }

    private bool RenderRepeatedComposedTilingPatternCell(
        TilingCell tilingCell,
        SKRect clip,
        SKRect cellBounds,
        IReadOnlyList<SKPoint> origins)
    {
        using var recorder = new SKPictureRecorder();
        var cellCanvas = recorder.BeginRecording(cellBounds);
        RenderContext? child = null;
        SKPicture? cellPicture = null;
        var recordingEnded = false;
        try
        {
            cellCanvas.Save();
            cellCanvas.ClipRect(cellBounds, SKClipOperation.Intersect, antialias: false);

#pragma warning disable CA2000 // #2363: released by child.DisposeOwnedResources() in the finally below
            child = new RenderContext(cellCanvas, _page, _options, _resourceScope, _cancellationToken);
#pragma warning restore CA2000
            CopyRenderScopeTo(child);
            child._state = _state.Clone();
            child.RestoreTextParameters(CaptureTextParameters());
            child._tilingPatternDepth = _tilingPatternDepth;
            // The recorded cell is walked content like any other: the render's walker brackets it.
            child._walker = _walker;

            foreach (var origin in origins)
                child.RenderTilingPatternContentInstance(tilingCell, origin.X, origin.Y);

            cellCanvas.Restore();
            cellPicture = recorder.EndRecording();
            recordingEnded = true;
            if (cellPicture == null)
                return false;

            using var shader = SKShader.CreatePicture(
                cellPicture,
                SKShaderTileMode.Repeat,
                SKShaderTileMode.Repeat,
                SKFilterMode.Nearest,
                cellBounds);
            using var paint = new SKPaint
            {
                Shader = shader,
                IsAntialias = _options.AntiAlias
            };

            _canvas.DrawRect(clip, paint);
            return true;
        }
        finally
        {
            if (!recordingEnded)
                recorder.EndRecording()?.Dispose();
            child?._resourcesStack.Clear();
            child?._optionalContentVisibilityStack.Clear();
            child?._unscopedVisibilityStack.Clear();
            child?.DisposeOwnedResources();
            cellPicture?.Dispose();
        }
    }

    private void CopyRenderScopeTo(RenderContext child)
    {
        foreach (var resources in _resourcesStack.Reverse())
            child._resourcesStack.Push(resources);
        foreach (var visible in _optionalContentVisibilityStack.Reverse())
            child._optionalContentVisibilityStack.Push(visible);
        child._hiddenOptionalContentDepth = _hiddenOptionalContentDepth;
        foreach (var visible in _unscopedVisibilityStack.Reverse())
            child._unscopedVisibilityStack.Push(visible);
        child._unscopedHiddenDepth = _unscopedHiddenDepth;
    }

    /// <summary>
    /// Paint one cell at (<paramref name="tx"/>, <paramref name="ty"/>) in pattern space. The
    /// cell runs as walked content (#2386 step 5): the walker enters it from the selecting
    /// stream's start with <see cref="ContentStreamWalker.EnterTilingPatternCell"/>, as the
    /// renderer's own state does in <see cref="EnterTilingCellState"/>.
    /// </summary>
    private void RenderTilingPatternContentInstance(TilingCell cell, float tx, float ty)
    {
        var savedCanvasCount = _canvas.SaveCount;
        var savedStateStack = SnapshotGraphicsStateStack();
        var savedStackFloor = EnterNestedStateStackFloor();
        var savedPath = _currentPath;
        var savedPendingClip = _pendingClipEvenOdd;
        var savedPendingTextClipPath = _pendingTextClipPath;
        var savedState = _state.Clone();
        var savedTextState = _textState.Clone();
        var savedFont = _currentFont;
        var savedInTextBlock = _inTextBlock;
        _currentPath = null;
        _pendingClipEvenOdd = null;
        _pendingTextClipPath = null;
        _canvas.Save();
        try
        {
            _canvas.Translate(tx, ty);
            // Keep BBox clipping hard for the same reason as the repeat-cell clip above.
            _canvas.ClipRect(cell.BBox, SKClipOperation.Intersect, antialias: false);
            if (cell.Walked)
                ExecuteWalkedNested(cell.Content, walker => walker.EnterTilingPatternCell(cell.Pattern, cell.Stroking, tx, ty));
            else
                ExecuteContentBytes(cell.Content);
        }
        finally
        {
            _currentPath?.Dispose();
            _pendingTextClipPath?.Dispose();
            RestoreGraphicsStateStack(savedStateStack);
            _stateStackFloor = savedStackFloor;
            _currentPath = savedPath;
            _pendingClipEvenOdd = savedPendingClip;
            _pendingTextClipPath = savedPendingTextClipPath;
            _state = savedState;
            _textState = savedTextState;
            _currentFont = savedFont;
            _inTextBlock = savedInTextBlock;
            _canvas.RestoreToCount(savedCanvasCount);
        }
    }

    private static bool NeedsComposedTilingCell(SKRect bbox, float xStep, float yStep)
    {
        const float epsilon = 0.0001f;
        return Math.Abs(bbox.Left) > epsilon
            || Math.Abs(bbox.Top) > epsilon
            || Math.Abs(bbox.Right - xStep) > epsilon
            || Math.Abs(bbox.Bottom - yStep) > epsilon;
    }

    private bool RenderShadingPattern(
        SKPath clipPath,
        Excise.Core.Primitives.PdfDictionary pattern,
        Excise.Core.Primitives.PdfDictionary shading)
    {
        _canvas.Save();
        try
        {
            _canvas.ClipPath(clipPath, SKClipOperation.Intersect, _options.AntiAlias);

            var inverseCtm = PatternSpaceBaseToUser();
            if (inverseCtm.HasValue)
            {
                var inv = inverseCtm.Value;
                _canvas.Concat(in inv);
            }

            var patternMatrix = GetMatrix(pattern.GetOptional("Matrix") as Excise.Core.Primitives.PdfArray);
            _canvas.Concat(in patternMatrix);

            // #1511 gave these three arms a bool ("reached the draw call"). It
            // is DELIBERATELY discarded here and not propagated: this method's
            // own bool means "this pattern was handled", and it feeds the
            // caller's fallbacks (RenderFillPattern -> SkiaRenderer.Paths.cs's
            // solid-fill fallback, SkiaRenderer.Images.cs's stencil path).
            // Returning the arm's answer instead would make an arm that bailed
            // on a degenerate clip fall back to painting a solid colour, which
            // is a behaviour change this lane does not measure.
            switch (shading.GetInt("ShadingType", 0))
            {
                case 1:
                    RenderFunctionShading(shading);
                    return true;
                case 2:
                    RenderAxialShading(shading);
                    return true;
                case 3:
                    RenderRadialShading(shading);
                    return true;
                default:
                    return false;
            }
        }
        finally
        {
            _canvas.Restore();
        }
    }

    // #633 wired types 5 and 7 into the PatternType 2 dispatch; the four
    // types were four copies of this method until #2358 routed them all through
    // PaintMeshShading. The answer is unchanged: false only when the mesh
    // decodes to nothing, true once it decoded (also when its bounds are
    // degenerate and nothing is drawn).
    private bool RenderMeshPattern(
        SKPath clipPath,
        Excise.Core.Primitives.PdfDictionary pattern,
        Excise.Core.Primitives.PdfDictionary shading,
        int shadingType)
    {
        if (shading is not Excise.Core.Primitives.PdfStream stream)
            return false;

        _canvas.Save();
        try
        {
            _canvas.ClipPath(clipPath, SKClipOperation.Intersect, _options.AntiAlias);

            var inverseCtm = PatternSpaceBaseToUser();
            if (inverseCtm.HasValue)
            {
                var inv = inverseCtm.Value;
                _canvas.Concat(in inv);
            }

            var patternMatrix = GetMatrix(pattern.GetOptional("Matrix") as Excise.Core.Primitives.PdfArray);
            _canvas.Concat(in patternMatrix);
            return PaintMeshShading(stream, shadingType) != MeshPaint.Empty;
        }
        finally
        {
            _canvas.Restore();
        }
    }

    private List<MeshTriangle> DecodeType4MeshTriangles(Excise.Core.Primitives.PdfStream stream)
    {
        var decode = stream.GetOptional("Decode") as Excise.Core.Primitives.PdfArray;
        var xMin = decode?.Count >= 2 ? decode.GetNumber(0) : 0;
        var xMax = decode?.Count >= 2 ? decode.GetNumber(1) : 1;
        var yMin = decode?.Count >= 4 ? decode.GetNumber(2) : 0;
        var yMax = decode?.Count >= 4 ? decode.GetNumber(3) : 1;
        var bitsPerCoordinate = stream.GetInt("BitsPerCoordinate", 16);
        var bitsPerComponent = stream.GetInt("BitsPerComponent", 8);
        var bitsPerFlag = stream.GetInt("BitsPerFlag", 2);
        var functionObj = stream.GetOptional("Function");
        var function = functionObj != null ? _page.Document.Resolve(functionObj) : null;
        var colorSpace = ResolveShadingColorSpace(stream);
        var componentCount = GetMeshComponentCount(stream, colorSpace, function);

        var reader = new MeshBitReader(stream.DecodedData);
        var triangles = new List<MeshTriangle>();
        var pending = new List<MeshVertex>(3);
        MeshTriangle? previous = null;

        while (reader.RemainingBits >= bitsPerFlag + (2 * bitsPerCoordinate) + (componentCount * bitsPerComponent))
        {
            MeshVertex vertex;
            try
            {
                var flag = (int)(reader.Read(bitsPerFlag) & 0x3);
                var x = Decode(reader.Read(bitsPerCoordinate), bitsPerCoordinate, xMin, xMax);
                var y = Decode(reader.Read(bitsPerCoordinate), bitsPerCoordinate, yMin, yMax);
                var components = new double[componentCount];
                for (int i = 0; i < componentCount; i++)
                {
                    var cMin = decode?.Count >= 6 + (2 * i) ? decode.GetNumber(4 + (2 * i)) : 0;
                    var cMax = decode?.Count >= 6 + (2 * i) ? decode.GetNumber(5 + (2 * i)) : 1;
                    components[i] = Decode(reader.Read(bitsPerComponent), bitsPerComponent, cMin, cMax);
                }

                var color = ComponentsToSkColor(
                    function != null
                        ? PdfFunctionEvaluator.Evaluate(function, components[0], _page.Document) ?? new[] { components[0] }
                        : components,
                    colorSpace);
                vertex = new MeshVertex(flag, new SKPoint((float)x, (float)y), color);
            }
            catch (Exception ex) when (Excise.Core.ExceptionPolicy.IsRecoverable(ex))
            {
                break;
            }

            if (vertex.Flag == 0 || previous == null)
            {
                pending.Add(vertex);
                if (pending.Count < 3)
                    continue;

                previous = new MeshTriangle(pending[0], pending[1], pending[2]);
                triangles.Add(previous);
                pending.Clear();
                continue;
            }

            pending.Clear();
            previous = vertex.Flag switch
            {
                1 => new MeshTriangle(previous.B, previous.C, vertex),
                2 => new MeshTriangle(previous.A, previous.C, vertex),
                _ => null
            };

            if (previous != null)
                triangles.Add(previous);
        }

        return triangles;
    }

    private List<MeshTriangle> DecodeType5MeshTriangles(Excise.Core.Primitives.PdfStream stream)
    {
        var decode = stream.GetOptional("Decode") as Excise.Core.Primitives.PdfArray;
        var xMin = decode?.Count >= 2 ? decode.GetNumber(0) : 0;
        var xMax = decode?.Count >= 2 ? decode.GetNumber(1) : 1;
        var yMin = decode?.Count >= 4 ? decode.GetNumber(2) : 0;
        var yMax = decode?.Count >= 4 ? decode.GetNumber(3) : 1;
        var bitsPerCoordinate = stream.GetInt("BitsPerCoordinate", 16);
        var bitsPerComponent = stream.GetInt("BitsPerComponent", 8);
        var verticesPerRow = stream.GetInt("VerticesPerRow", 0);
        if (verticesPerRow < 2)
            return new List<MeshTriangle>();

        var functionObj = stream.GetOptional("Function");
        var function = functionObj != null ? _page.Document.Resolve(functionObj) : null;
        var colorSpace = ResolveShadingColorSpace(stream);
        var componentCount = GetMeshComponentCount(stream, colorSpace, function);
        var bitsPerVertex = (2 * bitsPerCoordinate) + (componentCount * bitsPerComponent);

        var reader = new MeshBitReader(stream.DecodedData);
        var vertices = new List<MeshVertex>();
        while (reader.RemainingBits >= bitsPerVertex)
        {
            try
            {
                var x = Decode(reader.Read(bitsPerCoordinate), bitsPerCoordinate, xMin, xMax);
                var y = Decode(reader.Read(bitsPerCoordinate), bitsPerCoordinate, yMin, yMax);
                var components = ReadMeshComponents(reader, bitsPerComponent, componentCount, decode);
                var color = ComponentsToSkColor(
                    function != null
                        ? PdfFunctionEvaluator.Evaluate(function, components[0], _page.Document) ?? new[] { components[0] }
                        : components,
                    colorSpace);
                vertices.Add(new MeshVertex(0, new SKPoint((float)x, (float)y), color));
            }
            catch (Exception ex) when (Excise.Core.ExceptionPolicy.IsRecoverable(ex))
            {
                break;
            }
        }

        var rowCount = vertices.Count / verticesPerRow;
        var triangles = new List<MeshTriangle>();
        for (var row = 0; row < rowCount - 1; row++)
        {
            var rowOffset = row * verticesPerRow;
            var nextRowOffset = (row + 1) * verticesPerRow;
            for (var col = 0; col < verticesPerRow - 1; col++)
            {
                var v00 = vertices[rowOffset + col];
                var v10 = vertices[rowOffset + col + 1];
                var v01 = vertices[nextRowOffset + col];
                var v11 = vertices[nextRowOffset + col + 1];
                triangles.Add(new MeshTriangle(v00, v10, v01));
                triangles.Add(new MeshTriangle(v10, v11, v01));
            }
        }

        return triangles;
    }

    private List<MeshPatch> DecodeType6MeshPatches(Excise.Core.Primitives.PdfStream stream, bool tensorPatch)
    {
        var decode = stream.GetOptional("Decode") as Excise.Core.Primitives.PdfArray;
        var xMin = decode?.Count >= 2 ? decode.GetNumber(0) : 0;
        var xMax = decode?.Count >= 2 ? decode.GetNumber(1) : 1;
        var yMin = decode?.Count >= 4 ? decode.GetNumber(2) : 0;
        var yMax = decode?.Count >= 4 ? decode.GetNumber(3) : 1;
        var bitsPerCoordinate = stream.GetInt("BitsPerCoordinate", 16);
        var bitsPerComponent = stream.GetInt("BitsPerComponent", 8);
        var bitsPerFlag = stream.GetInt("BitsPerFlag", 2);
        var functionObj = stream.GetOptional("Function");
        var function = functionObj != null ? _page.Document.Resolve(functionObj) : null;
        var colorSpace = ResolveShadingColorSpace(stream);
        var componentCount = GetMeshComponentCount(stream, colorSpace, function);

        var reader = new MeshBitReader(stream.DecodedData);
        var patches = new List<MeshPatch>();
        MeshPatch? previous = null;

        while (reader.RemainingBits >= bitsPerFlag + (8 * bitsPerCoordinate))
        {
            int flag;
            try
            {
                flag = (int)(reader.Read(bitsPerFlag) & 0x3);
            }
            catch (Exception ex) when (Excise.Core.ExceptionPolicy.IsRecoverable(ex))
            {
                break;
            }

            var coordinateCount = tensorPatch
                ? flag == 0 ? 16 : 12
                : flag == 0 ? 12 : 8;
            var colorCount = flag == 0 ? 4 : 2;
            var points = new List<SKPoint>(coordinateCount);
            var colors = new List<SKColor>(colorCount);

            try
            {
                for (int i = 0; i < coordinateCount; i++)
                {
                    var x = Decode(reader.Read(bitsPerCoordinate), bitsPerCoordinate, xMin, xMax);
                    var y = Decode(reader.Read(bitsPerCoordinate), bitsPerCoordinate, yMin, yMax);
                    points.Add(new SKPoint((float)x, (float)y));
                }

                for (int i = 0; i < colorCount; i++)
                {
                    var components = ReadMeshComponents(reader, bitsPerComponent, componentCount, decode);
                    colors.Add(ComponentsToSkColor(
                        function != null
                            ? PdfFunctionEvaluator.Evaluate(function, components[0], _page.Document) ?? new[] { components[0] }
                            : components,
                        colorSpace));
                }
            }
            catch (Exception ex) when (Excise.Core.ExceptionPolicy.IsRecoverable(ex))
            {
                break;
            }

            var patchPoints = PdfMeshPatchBuilder.ResolveCanonicalPatchPoints(points, previous, flag, tensorPatch);
            var patch = MeshPatch.From(
                patchPoints,
                PdfMeshPatchBuilder.ResolveCanonicalPatchColors(colors, previous, flag));
            patches.Add(patch);
            previous = patch;
        }

        return patches;
    }

    private static double[] ReadMeshComponents(
        MeshBitReader reader,
        int bitsPerComponent,
        int componentCount,
        Excise.Core.Primitives.PdfArray? decode)
    {
        var components = new double[componentCount];
        for (var i = 0; i < componentCount; i++)
        {
            var cMin = decode?.Count >= 6 + (2 * i) ? decode.GetNumber(4 + (2 * i)) : 0;
            var cMax = decode?.Count >= 6 + (2 * i) ? decode.GetNumber(5 + (2 * i)) : 1;
            components[i] = Decode(reader.Read(bitsPerComponent), bitsPerComponent, cMin, cMax);
        }

        return components;
    }

    private static double Decode(uint encoded, int bits, double min, double max)
    {
        var denominator = Math.Pow(2, bits) - 1;
        return min + encoded * ((max - min) / denominator);
    }

    private static int GetMeshComponentCount(
        Excise.Core.Primitives.PdfStream stream,
        PdfColorSpace colorSpace,
        Excise.Core.Primitives.PdfObject? function)
    {
        if (function != null)
            return 1;

        if (stream.GetOptional("Decode") is Excise.Core.Primitives.PdfArray decode && decode.Count > 4)
            return Math.Max(1, (decode.Count - 4) / 2);

        return Math.Max(1, colorSpace.Components);
    }

    private enum MeshPaint
    {
        /// <summary>The mesh decoded to no patch or triangle.</summary>
        Empty,

        /// <summary>The mesh's bounds have no area; nothing was drawn.</summary>
        Degenerate,

        Drawn,
    }

    /// <summary>
    /// Decode, rasterize and draw a mesh shading (types 4–7), or draw the raster
    /// a previous render of the viewer kept (#2358,
    /// <see cref="MeshShadingRasterCache"/>).
    /// </summary>
    private MeshPaint PaintMeshShading(Excise.Core.Primitives.PdfStream stream, int shadingType)
    {
        var cacheKey = MeshRasterCacheKey(stream, shadingType, out var data);
        if (cacheKey is { } lookup && MeshShadingRasterCache.TryGet(stream, data!, lookup) is { } kept)
        {
            DrawMeshRaster(kept);
            return MeshPaint.Drawn;
        }

        MeshShadingRaster? raster;
        if (shadingType is 4 or 5)
        {
            var triangles = shadingType == 4 ? DecodeType4MeshTriangles(stream) : DecodeType5MeshTriangles(stream);
            if (triangles.Count == 0)
                return MeshPaint.Empty;
            raster = RasterizeMeshTriangles(triangles);
        }
        else
        {
            var tensorPatch = shadingType == 7;
            var patches = DecodeType6MeshPatches(stream, tensorPatch);
            if (patches.Count == 0)
                return MeshPaint.Empty;
            raster = RasterizeMeshPatches(patches, tensorPatch);
        }

        if (raster == null)
            return MeshPaint.Degenerate;

        if (cacheKey is { } key)
            MeshShadingRasterCache.Store(stream, data!, key, raster);

        DrawMeshRaster(raster);
        return MeshPaint.Drawn;
    }

    /// <summary>
    /// The key a mesh raster is kept under, or null when this render must not
    /// keep one: a render that releases samples (CLI, thumbnails, print), or a
    /// /ColorSpace name whose lookup fails (ResolveShadingColorSpace turns that
    /// into DeviceGray; not keeping it leaves that behaviour as it is). See
    /// <see cref="ResolveGradientColors"/> for why the resource object a NAME
    /// resolves through is part of the key.
    /// </summary>
    private MeshShadingRasterCache.Key? MeshRasterCacheKey(
        Excise.Core.Primitives.PdfStream stream,
        int shadingType,
        out byte[]? data)
    {
        data = null;
        if (_options.ReleaseDecodedImageSamples)
            return null;

        PdfObject? colorSpaceSource;
        try
        {
            colorSpaceSource = stream.GetOptional("ColorSpace") is PdfName colorSpaceName
                ? ResolveColorSpaceSource(colorSpaceName.Value, out _)
                : null;
        }
        catch (Exception ex) when (Excise.Core.ExceptionPolicy.IsRecoverable(ex))
        {
            return null;
        }

        data = stream.DecodedData;
        return new MeshShadingRasterCache.Key(shadingType, colorSpaceSource);
    }

    private static MeshShadingRaster? RasterizeMeshPatches(IReadOnlyList<MeshPatch> patches, bool tensorPatch)
    {
        var minX = patches.Min(p => p.MinX);
        var minY = patches.Min(p => p.MinY);
        var maxX = patches.Max(p => p.MaxX);
        var maxY = patches.Max(p => p.MaxY);
        if (maxX <= minX || maxY <= minY)
            return null;

        var width = Math.Clamp((int)Math.Ceiling(maxX - minX) * 2, 16, 768);
        var height = Math.Clamp((int)Math.Ceiling(maxY - minY) * 2, 16, 768);
        // A new array is all zero: transparent, as SKBitmap.Erase left it.
        var pixels = new byte[width * height * 4];

        // #1386: span stores instead of a SetPixel P/Invoke per pixel.
        var target = new MeshRasterTarget(pixels, width, height);
        foreach (var patch in patches)
        {
            if (tensorPatch && patch.Points.Count >= 16)
                RasterizeTensorPatch(target, patch, minX, minY, maxX, maxY);
            else if (!tensorPatch && patch.Points.Count >= 12)
                RasterizeCoonsPatch(target, patch, minX, minY, maxX, maxY);
            else
                MeshRasterizer.RasterizeBoundingBoxPatch(target, patch, minX, minY, maxX, maxY);
        }

        return new MeshShadingRaster(pixels, width, height, minX, minY, maxX, maxY);
    }

    private static MeshShadingRaster? RasterizeMeshTriangles(IReadOnlyList<MeshTriangle> triangles)
    {
        var minX = triangles.Min(t => t.MinX);
        var minY = triangles.Min(t => t.MinY);
        var maxX = triangles.Max(t => t.MaxX);
        var maxY = triangles.Max(t => t.MaxY);
        if (maxX <= minX || maxY <= minY)
            return null;

        var width = Math.Clamp((int)Math.Ceiling(maxX - minX) * 2, 16, 1024);
        var height = Math.Clamp((int)Math.Ceiling(maxY - minY) * 2, 16, 1024);
        var pixels = new byte[width * height * 4];

        // #1386: span stores instead of a SetPixel P/Invoke per pixel.
        var target = new MeshRasterTarget(pixels, width, height);
        foreach (var triangle in triangles)
            RasterizeMeshTriangle(target, triangle, minX, minY, maxX, maxY);

        return new MeshShadingRaster(pixels, width, height, minX, minY, maxX, maxY);
    }

    private void DrawMeshRaster(MeshShadingRaster raster)
    {
        var (minX, minY, maxX, maxY) = (raster.MinX, raster.MinY, raster.MaxX, raster.MaxY);
        using var image = raster.ToImage();
        using var shader = SKShader.CreateImage(
            image,
            SKShaderTileMode.Clamp,
            SKShaderTileMode.Clamp,
            SKMatrix.CreateScale(
                (float)((maxX - minX) / raster.Width),
                (float)((maxY - minY) / raster.Height)));

        using var paint = new SKPaint
        {
            Shader = shader,
            BlendMode = CurrentBlendMode,
            Color = SKColors.White.WithAlpha((byte)Math.Clamp(CurrentFillAlpha * 255, 0, 255)),
            IsAntialias = _options.AntiAlias
        };

        _canvas.Save();
        try
        {
            _canvas.Translate((float)minX, (float)minY);
            _canvas.DrawRect(
                new SKRect(0, 0, (float)(maxX - minX), (float)(maxY - minY)),
                paint);
        }
        finally
        {
            _canvas.Restore();
        }
    }

    private static void RasterizeTensorPatch(MeshRasterTarget target, MeshPatch patch, double minX, double minY, double maxX, double maxY)
    {
        var steps = CalculatePatchSubdivisionSteps(target, patch, minX, minY, maxX, maxY);
        var vertices = new MeshVertex[steps + 1, steps + 1];

        for (var row = 0; row <= steps; row++)
        {
            var v = row / (double)steps;
            for (var col = 0; col <= steps; col++)
            {
                var u = col / (double)steps;
                vertices[row, col] = new MeshVertex(
                    0,
                    EvaluateTensorPatchPoint(patch.Points, u, v),
                    MeshRasterizer.Bilinear(patch.Colors, u, v));
            }
        }

        for (var row = 0; row < steps; row++)
        {
            for (var col = 0; col < steps; col++)
            {
                RasterizeMeshTriangle(
                    target,
                    new MeshTriangle(vertices[row, col], vertices[row, col + 1], vertices[row + 1, col + 1]),
                    minX,
                    minY,
                    maxX,
                    maxY);
                RasterizeMeshTriangle(
                    target,
                    new MeshTriangle(vertices[row, col], vertices[row + 1, col + 1], vertices[row + 1, col]),
                    minX,
                    minY,
                    maxX,
                    maxY);
            }
        }
    }

    private static void RasterizeCoonsPatch(MeshRasterTarget target, MeshPatch patch, double minX, double minY, double maxX, double maxY)
    {
        var steps = CalculatePatchSubdivisionSteps(target, patch, minX, minY, maxX, maxY);
        var vertices = new MeshVertex[steps + 1, steps + 1];

        for (var row = 0; row <= steps; row++)
        {
            var v = row / (double)steps;
            for (var col = 0; col <= steps; col++)
            {
                var u = col / (double)steps;
                vertices[row, col] = new MeshVertex(
                    0,
                    EvaluateTensorPatchPoint(patch.Points, u, v),
                    MeshRasterizer.Bilinear(patch.Colors, u, v));
            }
        }

        for (var row = 0; row < steps; row++)
        {
            for (var col = 0; col < steps; col++)
            {
                RasterizeMeshTriangle(
                    target,
                    new MeshTriangle(vertices[row, col], vertices[row, col + 1], vertices[row + 1, col + 1]),
                    minX,
                    minY,
                    maxX,
                    maxY);
                RasterizeMeshTriangle(
                    target,
                    new MeshTriangle(vertices[row, col], vertices[row + 1, col + 1], vertices[row + 1, col]),
                    minX,
                    minY,
                    maxX,
                    maxY);
            }
        }
    }

    private static int CalculatePatchSubdivisionSteps(
        MeshRasterTarget target,
        MeshPatch patch,
        double minX,
        double minY,
        double maxX,
        double maxY)
    {
        var patchPixelWidth = (patch.MaxX - patch.MinX) / Math.Max(maxX - minX, 1e-9) * target.Width;
        var patchPixelHeight = (patch.MaxY - patch.MinY) / Math.Max(maxY - minY, 1e-9) * target.Height;
        var visiblePixels = Math.Max(patchPixelWidth, patchPixelHeight);
        return Math.Clamp((int)Math.Ceiling(visiblePixels / 3), 24, 96);
    }

    private static SKPoint EvaluateTensorPatchPoint(IReadOnlyList<SKPoint> points, double u, double v)
    {
        Span<double> bu = stackalloc double[4];
        Span<double> bv = stackalloc double[4];
        CubicBernstein(u, bu);
        CubicBernstein(v, bv);

        double x = 0;
        double y = 0;
        for (var row = 0; row < 4; row++)
        {
            for (var col = 0; col < 4; col++)
            {
                var point = GetTensorPatchPoint(points, row, col);
                var weight = bv[row] * bu[col];
                x += point.X * weight;
                y += point.Y * weight;
            }
        }

        return new SKPoint((float)x, (float)y);
    }

    private static void CubicBernstein(double t, Span<double> values)
    {
        var mt = 1 - t;
        values[0] = mt * mt * mt;
        values[1] = 3 * t * mt * mt;
        values[2] = 3 * t * t * mt;
        values[3] = t * t * t;
    }

    private static SKPoint GetTensorPatchPoint(IReadOnlyList<SKPoint> points, int row, int col)
        => points[(row * 4) + col];

    private static void RasterizeMeshTriangle(
        MeshRasterTarget target,
        MeshTriangle triangle,
        double minX,
        double minY,
        double maxX,
        double maxY)
        => MeshRasterizer.RasterizeTriangle(
            target,
            triangle.A.Point,
            triangle.B.Point,
            triangle.C.Point,
            triangle.A.Color,
            triangle.B.Color,
            triangle.C.Color,
            triangle.MinX,
            triangle.MaxX,
            triangle.MinY,
            triangle.MaxY,
            minX,
            minY,
            maxX,
            maxY);

    private static SKMatrix? InvertAffine(SKMatrix matrix)
    {
        var det = matrix.ScaleX * matrix.ScaleY - matrix.SkewX * matrix.SkewY;
        if (Math.Abs(det) < 1e-9)
            return null;

        var invA = matrix.ScaleY / det;
        var invB = -matrix.SkewY / det;
        var invC = -matrix.SkewX / det;
        var invD = matrix.ScaleX / det;
        var invE = -(invA * matrix.TransX + invC * matrix.TransY);
        var invF = -(invB * matrix.TransX + invD * matrix.TransY);
        return new SKMatrix(invA, invC, invE, invB, invD, invF, 0, 0, 1);
    }

    /// <summary>
    /// The <c>sh</c> operator (§8.7.4.3).
    ///
    /// <para><b>#1511.</b> Every arm goes through
    /// <see cref="MarkDeviceCmykBackdropDirtyWhenRendered"/>, the way
    /// <see cref="RenderFillPattern"/>'s shading arms already did. A shading is
    /// painted by Skia as RGB and never touches the retained CMYK backdrop, and
    /// that flag is the only signal
    /// <c>DeviceCmykExecutionState.CompleteChildGroup</c> has that a child group
    /// needs folding in before it is composited. Without the mark, an <c>sh</c>
    /// inside a pre-#1395 <c>/CS /DeviceCMYK</c> group was never folded in and
    /// the composite read that pixel's colour out of the backdrop instead — so
    /// the shading came out as whatever the backdrop held. Measured on a
    /// <c>/CS /DeviceCMYK</c> group over a CMYK wash: the shading's square came
    /// out BYTE-IDENTICAL to the wash — normalised dark fraction exactly 0.000
    /// where mutool and Ghostscript both read 1.000, i.e. the shading entirely
    /// invisible. With the mark it reads 1.017
    /// (<c>DeviceCmykExplicitGroupBackdropSyncTests</c>).</para>
    ///
    /// <para>The arms return "reached the draw call", not "was dispatched": a
    /// bail on a missing <c>/Coords</c> or a degenerate clip must not mark
    /// anything dirty, because the resulting sync is not free — it rewrites
    /// backdrop pixels. Inside #1395's CONTAINED entries the mark changes
    /// nothing (those sync unconditionally and hand
    /// <c>CompleteChildGroup</c> a no-op). On the PAGE the flag is not read: the
    /// page never completes, so its CMYK paths fold RGB paint in before they read
    /// the backdrop instead (<c>SyncPageDeviceCmykBackdropBeforeRead</c>, #2250).</para>
    /// </summary>
    private void RenderShading(string nameOperand)
    {
        // Remove leading / if present
        var name = nameOperand.TrimStart('/');

        var shading = ResolveShadingFromActiveResources(name);
        if (shading == null)
            return;

        var shadingType = shading.GetInt("ShadingType", 0);
        if (HasUnusableShadingFunction(shading))
            return;

        // §11.6.4.3: the graphics state's soft mask applies to `sh` as to any
        // other painting operator. It was never consulted here, so a masked
        // shading drew unmasked (#2172, pdf.js issue18956). Same layer contract
        // as paths: the shading draws carry /ca and /BM themselves.
        using var layerSource = new SKPaint
        {
            BlendMode = CurrentBlendMode,
            IsAntialias = _options.AntiAlias
        };
        RenderWithCurrentSoftMask(() => PaintShading(shading, shadingType), layerSource);
    }

    /// <summary>
    /// A shading whose /Function no reference renderer can evaluate (unknown
    /// /FunctionType, a Type 4 program that does not compile, ...) is not painted:
    /// mutool, Ghostscript and pdftoppm all leave it out (#2239 probes). Before this
    /// the gradient paths substituted component 0 for every colour, i.e. black.
    /// </summary>
    private bool HasUnusableShadingFunction(Excise.Core.Primitives.PdfDictionary shading)
    {
        var function = shading.GetOptional("Function");
        if (function == null || PdfFunctionEvaluator.IsUsable(function, _page.Document))
            return false;

        _options.Diagnostics?.Add("Shading /Function cannot be evaluated; shading not drawn.");
        return true;
    }

    private void PaintShading(Excise.Core.Primitives.PdfDictionary shading, int shadingType)
    {
        // Handle different shading types
        switch (shadingType)
        {
            case 1: // Function-based shading
                MarkDeviceCmykBackdropDirtyWhenRendered(RenderFunctionShading(shading));
                break;
            case 2: // Axial shading (linear gradient)
                MarkDeviceCmykBackdropDirtyWhenRendered(RenderAxialShading(shading));
                break;
            case 3: // Radial shading (radial gradient)
                MarkDeviceCmykBackdropDirtyWhenRendered(RenderRadialShading(shading));
                break;
            case 4: // Free-form Gouraud triangle mesh
            case 5: // Lattice-form Gouraud triangle mesh
            case 6: // Coons patch mesh
            case 7: // Tensor-product patch mesh
                MarkDeviceCmykBackdropDirtyWhenRendered(RenderMeshShading(shading, shadingType));
                break;
            default:
                // #633: ShadingType is only defined 1-7; anything else is
                // reserved/invalid. Previously silent — report it so a
                // missing-artwork page has a traceable cause.
                _options.Diagnostics?.Add($"Unsupported ShadingType {shadingType} in sh operator; nothing drawn.");
                break;
        }
    }

    private bool RenderMeshShading(Excise.Core.Primitives.PdfDictionary shading, int shadingType)
    {
        if (shading is not Excise.Core.Primitives.PdfStream stream)
            return false;

        _canvas.Save();
        try
        {
            ApplyShadingBoundingBoxClip(shading);
            return shadingType is >= 4 and <= 7
                && PaintMeshShading(stream, shadingType) == MeshPaint.Drawn;
        }
        finally
        {
            _canvas.Restore();
        }
    }

    private bool RenderAxialShading(Excise.Core.Primitives.PdfDictionary shading)
    {
        // Get the coordinate array [x0, y0, x1, y1]
        var coords = shading.GetOptional("Coords") as Excise.Core.Primitives.PdfArray;
        if (coords == null || coords.Count < 4)
            return false;

        var x0 = (float)coords.GetNumber(0);
        var y0 = (float)coords.GetNumber(1);
        var x1 = (float)coords.GetNumber(2);
        var y1 = (float)coords.GetNumber(3);

        var ramp = ResolveShadingRamp(shading);
        var (extendStart, extendEnd) = GetShadingExtend(shading);

        _canvas.Save();
        try
        {
            ApplyShadingBoundingBoxClip(shading);

            // The parameter range the clip needs: the projection of the clip
            // corners onto the axis, limited to [0, 1] on a side /Extend does
            // not enable (§8.7.4.5.3).
            var dx = (double)x1 - x0;
            var dy = (double)y1 - y0;
            var length2 = (dx * dx) + (dy * dy);
            // A zero-length axis defines no parameter, so no point has an s
            // to paint: MuPDF and Ghostscript draw nothing, with or without
            // /Extend.
            if (length2 < 1e-12)
                return false;

            if (extendStart && extendEnd)
            {
                // Both sides extended: Clamp is the whole rule.
                using var clamped = SKShader.CreateLinearGradient(
                    new SKPoint(x0, y0), new SKPoint(x1, y1), ramp.Colors, ramp.Positions, SKShaderTileMode.Clamp);
                return DrawShaderOverCurrentClip(clamped);
            }

            var bounds = _canvas.LocalClipBounds;
            double tMin = double.PositiveInfinity, tMax = double.NegativeInfinity;
            foreach (var corner in RectCorners(bounds))
            {
                var t = (((corner.X - x0) * dx) + ((corner.Y - y0) * dy)) / length2;
                tMin = Math.Min(tMin, t);
                tMax = Math.Max(tMax, t);
            }

            var range = new ShadingParameterRange(
                extendStart ? Math.Min(0, tMin) : 0,
                extendEnd ? Math.Max(1, tMax) : 1);
            var remapped = range.Remap(ramp);
            using var shader = SKShader.CreateLinearGradient(
                new SKPoint((float)(x0 + (range.Low * dx)), (float)(y0 + (range.Low * dy))),
                new SKPoint((float)(x0 + (range.High * dx)), (float)(y0 + (range.High * dy))),
                remapped.Colors,
                remapped.Positions,
                SKShaderTileMode.Decal);
            return DrawShaderOverCurrentClip(shader);
        }
        finally
        {
            _canvas.Restore();
        }
    }

    /// <summary>
    /// The colour ramp of an axial or radial shading over s in [0, 1]:
    /// the sampled stops when the function needs them, else its two ends.
    /// </summary>
    private ShadingRamp ResolveShadingRamp(Excise.Core.Primitives.PdfDictionary shading)
    {
        var (startColor, endColor, stops, positions) = ResolveGradientColors(shading);
        return stops != null && stops.Length > 2 && positions != null
            ? new ShadingRamp(stops, positions)
            : new ShadingRamp(new[] { startColor, endColor }, new[] { 0f, 1f });
    }

    private readonly record struct ShadingRamp(SKColor[] Colors, float[] Positions)
    {
        /// <summary>The same ramp read from s = 1 to s = 0.</summary>
        public ShadingRamp Reversed()
        {
            var colors = new SKColor[Colors.Length];
            var positions = new float[Positions.Length];
            for (var i = 0; i < Colors.Length; i++)
            {
                colors[i] = Colors[Colors.Length - 1 - i];
                positions[i] = 1f - Positions[Positions.Length - 1 - i];
            }

            return new ShadingRamp(colors, positions);
        }
    }

    /// <summary>
    /// ISO 32000-2 §8.7.4.5.3-4: an axial or radial shading paints its
    /// parameter s on [0, 1], plus s &lt; 0 when /Extend[0] is true and s &gt; 1
    /// when /Extend[1] is true, with the end colours held constant there.
    /// Nothing is painted for any other s. The renderer builds its gradient
    /// over the finite range [Low, High] that covers the clip, with the end
    /// colours held on the extended part, and tiles it with Decal so that s
    /// outside the range is transparent. One rule for every geometry and every
    /// /Extend combination (#2209, #2217).
    /// </summary>
    private readonly record struct ShadingParameterRange(double Low, double High)
    {
        public ShadingRamp Remap(ShadingRamp ramp)
        {
            var span = High - Low;
            var colors = new List<SKColor>(ramp.Colors.Length + 2);
            var positions = new List<float>(ramp.Colors.Length + 2);
            if (Low < 0)
            {
                colors.Add(ramp.Colors[0]);
                positions.Add(0f);
            }

            for (var i = 0; i < ramp.Colors.Length; i++)
            {
                colors.Add(ramp.Colors[i]);
                positions.Add((float)((ramp.Positions[i] - Low) / span));
            }

            if (High > 1)
            {
                colors.Add(ramp.Colors[^1]);
                positions.Add(1f);
            }

            return new ShadingRamp(colors.ToArray(), positions.ToArray());
        }
    }

    private static SKPoint[] RectCorners(SKRect rect) =>
    [
        new(rect.Left, rect.Top), new(rect.Right, rect.Top),
        new(rect.Left, rect.Bottom), new(rect.Right, rect.Bottom),
    ];

    private bool RenderRadialShading(Excise.Core.Primitives.PdfDictionary shading)
    {
        // Get the coordinate array [x0, y0, r0, x1, y1, r1]
        var coords = shading.GetOptional("Coords") as Excise.Core.Primitives.PdfArray;
        if (coords == null || coords.Count < 6)
            return false;

        var x0 = (float)coords.GetNumber(0);
        var y0 = (float)coords.GetNumber(1);
        var r0 = (float)coords.GetNumber(2);
        var x1 = (float)coords.GetNumber(3);
        var y1 = (float)coords.GetNumber(4);
        var r1 = (float)coords.GetNumber(5);

        var ramp = ResolveShadingRamp(shading);
        var (extendStart, extendEnd) = GetShadingExtend(shading);

        _canvas.Save();
        try
        {
            ApplyShadingBoundingBoxClip(shading);

            if (extendStart && extendEnd)
            {
                // Unbounded on both sides: Skia's conical gradient takes the
                // largest s with r(s) >= 0, which is §8.7.4.5.4 exactly.
                using var clamped = SKShader.CreateTwoPointConicalGradient(
                    new SKPoint(x0, y0), r0, new SKPoint(x1, y1), r1,
                    ramp.Colors, ramp.Positions, SKShaderTileMode.Clamp);
                return DrawShaderOverCurrentClip(clamped);
            }

            var range = RadialParameterRange(x0, y0, r0, x1, y1, r1, extendStart, extendEnd, _canvas.LocalClipBounds);
            var dx = (double)x1 - x0;
            var dy = (double)y1 - y0;
            var dr = (double)r1 - r0;
            var low = new SKPoint((float)(x0 + (range.Low * dx)), (float)(y0 + (range.Low * dy)));
            var lowRadius = (float)Math.Max(0, r0 + (range.Low * dr));
            var high = new SKPoint((float)(x0 + (range.High * dx)), (float)(y0 + (range.High * dy)));
            var highRadius = (float)Math.Max(0, r0 + (range.High * dr));
            var remapped = range.Remap(ramp);

            // A point lies on up to two blend circles, s_a <= s_b. The colour
            // is the larger s in range. Skia takes the larger root (with
            // r >= 0) BEFORE tiling, so where s_b is past High it would leave
            // the point transparent although s_a is in range: the cone's end
            // disk and the shrinking sphere's annulus (#2217). The same
            // gradient read backwards takes s_a; drawn under the forward one
            // it fills exactly those points. With the end extended, s_b is in
            // range whenever s_a is, so one pass is the whole rule.
            using var forward = SKShader.CreateTwoPointConicalGradient(
                low, lowRadius, high, highRadius,
                remapped.Colors, remapped.Positions, SKShaderTileMode.Decal);
            if (extendEnd)
                return DrawShaderOverCurrentClip(forward);

            var reversedRamp = remapped.Reversed();
            using var backward = SKShader.CreateTwoPointConicalGradient(
                high, highRadius, low, lowRadius,
                reversedRamp.Colors, reversedRamp.Positions, SKShaderTileMode.Decal);
            using var shader = SKShader.CreateCompose(backward, forward, SKBlendMode.SrcOver);
            return DrawShaderOverCurrentClip(shader);
        }
        finally
        {
            _canvas.Restore();
        }
    }

    /// <summary>
    /// The finite parameter range [Low, High] whose blend circles cover every
    /// point of <paramref name="clip"/> that the enabled range covers. A side
    /// that is not extended stops at 0 or 1. An extended side stops where
    /// r(s) reaches 0 (no circle beyond it is painted), or at a bound past
    /// which no blend circle passes through the clip: a point p on circle s
    /// satisfies |s| * ||c1 - c0| - |r1 - r0|| &lt;= |p - c0| + |r0|.
    /// </summary>
    private static ShadingParameterRange RadialParameterRange(
        float x0, float y0, float r0, float x1, float y1, float r1,
        bool extendStart, bool extendEnd, SKRect clip)
    {
        // Past this bound one unit of s is below float precision of the
        // remapped [0, 1] for 8-bit colour; only near-degenerate cones
        // (|c1 - c0| == |r1 - r0|) reach it.
        const double MaxParameter = 1e4;

        var centreDistance = Math.Sqrt(((double)x1 - x0) * (x1 - x0) + ((double)y1 - y0) * (y1 - y0));
        var dr = (double)r1 - r0;
        var farthest = 0.0;
        foreach (var corner in RectCorners(clip))
            farthest = Math.Max(farthest, Math.Sqrt(((double)corner.X - x0) * (corner.X - x0) + ((double)corner.Y - y0) * (corner.Y - y0)));

        var slope = Math.Abs(centreDistance - Math.Abs(dr));
        var bound = slope > 1e-9
            ? Math.Min(MaxParameter, ((farthest + Math.Abs(r0)) / slope) + 1)
            : MaxParameter;

        var low = 0.0;
        if (extendStart)
            low = dr > 0 ? Math.Max(-bound, -r0 / dr) : -bound;

        var high = 1.0;
        if (extendEnd)
            high = dr < 0 ? Math.Min(bound, -r0 / dr) : bound;

        return new ShadingParameterRange(Math.Min(0, low), Math.Max(1, high));
    }

    private static (bool Start, bool End) GetShadingExtend(Excise.Core.Primitives.PdfDictionary shading)
    {
        if (shading.GetOptional("Extend") is not Excise.Core.Primitives.PdfArray extend)
            return (false, false);

        return (
            extend.Count > 0 && extend[0] is Excise.Core.Primitives.PdfBoolean start && start.Value,
            extend.Count > 1 && extend[1] is Excise.Core.Primitives.PdfBoolean end && end.Value);
    }

    private void ApplyShadingBoundingBoxClip(Excise.Core.Primitives.PdfDictionary shading)
    {
        var bbox = GetShadingBoundingBox(shading);
        if (bbox.HasValue)
            _canvas.ClipRect(bbox.Value, SKClipOperation.Intersect, _options.AntiAlias);
    }

    private SKRect? GetShadingBoundingBox(Excise.Core.Primitives.PdfDictionary shading)
    {
        var bbox = GetNumberArray(shading.GetOptional("BBox") as Excise.Core.Primitives.PdfArray);
        if (bbox is not { Length: >= 4 })
            return null;

        var rect = new SKRect(
            (float)Math.Min(bbox[0], bbox[2]),
            (float)Math.Min(bbox[1], bbox[3]),
            (float)Math.Max(bbox[0], bbox[2]),
            (float)Math.Max(bbox[1], bbox[3]));
        return rect.Width > 0 && rect.Height > 0
            ? rect
            : null;
    }

    private bool DrawShaderOverCurrentClip(SKShader shader)
    {
        var clipBounds = _canvas.LocalClipBounds;
        if (clipBounds.Width <= 0 || clipBounds.Height <= 0)
            return false;

        var alpha = (byte)Math.Clamp(CurrentFillAlpha * 255, 0, 255);
        using var paint = new SKPaint
        {
            Shader = shader,
            BlendMode = alpha == 255 ? CurrentBlendMode : SKBlendMode.SrcOver,
            IsAntialias = _options.AntiAlias
        };

        if (alpha == 255)
        {
            _canvas.DrawRect(clipBounds, paint);
            return true;
        }

        using var layerPaint = new SKPaint
        {
            Color = SKColors.White.WithAlpha(alpha),
            BlendMode = CurrentBlendMode,
            IsAntialias = _options.AntiAlias
        };
        _canvas.SaveLayer(clipBounds, layerPaint);
        try
        {
            _canvas.DrawRect(clipBounds, paint);
        }
        finally
        {
            _canvas.Restore();
        }

        return true;
    }

    private bool RenderFunctionShading(Excise.Core.Primitives.PdfDictionary shading)
    {
        var funcRef = shading.GetOptional("Function");
        var funcObj = funcRef != null ? _page.Document.Resolve(funcRef) : null;
        var colorSpace = ResolveShadingColorSpace(shading);
        var domain = GetNumberArray(shading.GetOptional("Domain") as Excise.Core.Primitives.PdfArray)
                     ?? new[] { 0.0, 1.0, 0.0, 1.0 };
        if (domain.Length < 4)
            return false;

        var matrix = GetMatrix(shading.GetOptional("Matrix") as Excise.Core.Primitives.PdfArray);
        var inverseMatrix = InvertAffine(matrix);
        if (!inverseMatrix.HasValue)
            return false;

        var bounds = _canvas.LocalClipBounds;
        var bbox = GetNumberArray(shading.GetOptional("BBox") as Excise.Core.Primitives.PdfArray);
        if (bbox is { Length: >= 4 })
        {
            var bboxRect = new SKRect(
                (float)Math.Min(bbox[0], bbox[2]),
                (float)Math.Min(bbox[1], bbox[3]),
                (float)Math.Max(bbox[0], bbox[2]),
                (float)Math.Max(bbox[1], bbox[3]));
            bounds.Intersect(bboxRect);
            if (bounds.Width <= 0 || bounds.Height <= 0)
                return false;
        }

        if (bounds.Width <= 0 || bounds.Height <= 0)
            return false;

        // #2176: size the sample grid in device pixels, not user-space units.
        // A /BBox [0 0 1 1] under a 100x CTM is one user unit wide, which used
        // to give a 1x1 bitmap: one sample at the centre, one flat colour.
        var deviceBounds = MapRect(_canvas.TotalMatrix, bounds);
        var width = Math.Clamp((int)Math.Ceiling(deviceBounds.Width), 1, 1024);
        var height = Math.Clamp((int)Math.Ceiling(deviceBounds.Height), 1, 1024);
        using var bitmap = new SKBitmap(width, height, SKColorType.Rgba8888, SKAlphaType.Premul);
        bitmap.Erase(SKColors.Transparent);

        var inv = inverseMatrix.Value;
        var xMin = Math.Min(domain[0], domain[1]);
        var xMax = Math.Max(domain[0], domain[1]);
        var yMin = Math.Min(domain[2], domain[3]);
        var yMax = Math.Max(domain[2], domain[3]);
        var alpha = (byte)Math.Clamp(CurrentFillAlpha * 255, 0, 255);

        // #2358: span stores instead of a SetPixel P/Invoke per pixel, as #1386
        // did for meshes. This grid is sized in device pixels, so it is
        // rebuilt at every zoom; the store was most of its cost.
        var target = new MeshRasterTarget(bitmap);
        for (var y = 0; y < height; y++)
        {
            var targetY = bounds.Top + ((y + 0.5f) / height) * bounds.Height;
            for (var x = 0; x < width; x++)
            {
                var targetX = bounds.Left + ((x + 0.5f) / width) * bounds.Width;
                var sourceX = inv.ScaleX * targetX + inv.SkewX * targetY + inv.TransX;
                var sourceY = inv.SkewY * targetX + inv.ScaleY * targetY + inv.TransY;
                if (sourceX < xMin || sourceX > xMax || sourceY < yMin || sourceY > yMax)
                    continue;

                var comps = PdfFunctionEvaluator.Evaluate(funcObj, new[] { (double)sourceX, (double)sourceY }, _page.Document);
                if (comps == null)
                    continue;

                var color = ComponentsToSkColor(comps, colorSpace);
                target.Store(x, y, color.WithAlpha(alpha));
            }
        }

        bitmap.NotifyPixelsChanged();

        using var image = ShareAsImage(bitmap);
        using var paint = new SKPaint
        {
            BlendMode = CurrentBlendMode,
            IsAntialias = _options.AntiAlias
        };
        _canvas.DrawImage(image, bounds, paint);
        return true;
    }

    private PdfObject? ResolveFunctionValue(PdfObject? value)
        => value == null ? null : _page.Document.Resolve(value);

    private double[]? GetNumberArray(Excise.Core.Primitives.PdfArray? arr)
    {
        if (arr == null)
            return null;

        var values = new double[arr.Count];
        for (var i = 0; i < arr.Count; i++)
            values[i] = ArrayNumberOrDefault(arr, i);
        return values;
    }

    /// <summary>
    /// Memoised per render (#1404). Every `sh` used to re-evaluate the shading
    /// function at 2 + (ComplexGradientSampleCount + 1) points; bug1721218
    /// paints 3,523 `sh` over 41 shadings, i.e. ~1.36M evaluations for ~16K
    /// distinct ones.
    ///
    /// What the result depends on, checked against the uncached body below:
    /// the shading dictionary's /ColorSpace, /Function and /Domain entries;
    /// the document (Resolve, PdfFunctionEvaluator, and the per-document
    /// DeviceCMYK output-intent instance behind FromName); and nothing from the
    /// graphics state, canvas, alpha or blend mode — those are applied later in
    /// DrawShaderOverCurrentClip. The document is fixed for a
    /// RenderResourceScope (one per RenderPage). The one CONTEXT dependency is
    /// a /ColorSpace given as a NAME: ResolveColorSpace walks the current
    /// resource stack for /DefaultGray|RGB|CMYK and for a same-named
    /// /ColorSpace resource, so the same shading dictionary can resolve to
    /// different colours inside different form XObjects. That resource object
    /// is therefore part of the key (ResolveColorSpaceSource, shared with
    /// ResolveColorSpace so the key cannot drift from the lookup).
    /// </summary>
    private (SKColor start, SKColor end, SKColor[]? stops, float[]? positions) ResolveGradientColors(
        Excise.Core.Primitives.PdfDictionary shading)
    {
        PdfObject? colorSpaceSource;
        try
        {
            colorSpaceSource = shading.GetOptional("ColorSpace") is PdfName colorSpaceName
                ? ResolveColorSpaceSource(colorSpaceName.Value, out _)
                : null;
        }
        catch (Exception ex) when (Excise.Core.ExceptionPolicy.IsRecoverable(ex))
        {
            // ResolveShadingColorSpace swallows lookup failures into
            // DeviceGray; keep that behaviour exactly by not memoising a
            // shading whose key cannot be derived.
            var uncached = ResolveGradientColorsUncached(shading);
            return (uncached.Start, uncached.End, uncached.Stops, uncached.Positions);
        }

        if (!_resourceScope.TryGetGradientColors(shading, colorSpaceSource, out var colors) || colors is null)
        {
            colors = ResolveGradientColorsUncached(shading);
            _resourceScope.CacheGradientColors(shading, colorSpaceSource, colors);
        }

        return (colors.Start, colors.End, colors.Stops, colors.Positions);
    }

    private GradientColors ResolveGradientColorsUncached(Excise.Core.Primitives.PdfDictionary shading)
    {
        var colorSpace = ResolveShadingColorSpace(shading);
        var funcRef = shading.GetOptional("Function");
        var funcObj = funcRef != null ? _page.Document.Resolve(funcRef) : null;
        // #2238: either /Domain may be an indirect array.
        var domain = GetNumberArray(ResolveFunctionValue(shading.GetOptional("Domain")) as Excise.Core.Primitives.PdfArray)
                     ?? GetNumberArray(ResolveFunctionValue((funcObj as Excise.Core.Primitives.PdfDictionary)?.GetOptional("Domain")) as Excise.Core.Primitives.PdfArray)
                     ?? new[] { 0.0, 1.0 };
        var domainMin = domain.Length >= 2 ? domain[0] : 0.0;
        var domainMax = domain.Length >= 2 ? domain[1] : 1.0;
        if (Math.Abs(domainMax - domainMin) < 1e-9)
            domainMax = domainMin + 1.0;

        var c0 = PdfFunctionEvaluator.Evaluate(funcObj, domainMin, _page.Document) ?? new[] { 0.0 };
        var c1 = PdfFunctionEvaluator.Evaluate(funcObj, domainMax, _page.Document) ?? new[] { 1.0 };

        var startColor = ComponentsToSkColor(c0, colorSpace);
        var endColor = ComponentsToSkColor(c1, colorSpace);

        var (stops, positions) = ShouldSampleGradientFunction(funcObj)
            ? SampleGradientFunction(funcObj, colorSpace, domainMin, domainMax)
            : (null, null);

        return new GradientColors(startColor, endColor, stops, positions);
    }

    private (SKColor[] stops, float[] positions) SampleGradientFunction(
        PdfObject? funcObj,
        PdfColorSpace colorSpace,
        double domainMin,
        double domainMax)
    {
        var stops = new SKColor[ComplexGradientSampleCount + 1];
        var positions = new float[ComplexGradientSampleCount + 1];

        for (var i = 0; i <= ComplexGradientSampleCount; i++)
        {
            var position = (double)i / ComplexGradientSampleCount;
            var t = domainMin + ((domainMax - domainMin) * position);
            var comps = PdfFunctionEvaluator.Evaluate(funcObj, t, _page.Document) ?? new[] { 0.0 };
            stops[i] = ComponentsToSkColor(comps, colorSpace);
            positions[i] = (float)position;
        }

        return (stops, positions);
    }

    private PdfColorSpace ResolveShadingColorSpace(Excise.Core.Primitives.PdfDictionary shading)
    {
        var colorSpaceObj = shading.GetOptional("ColorSpace");
        if (colorSpaceObj == null)
            return PdfColorSpace.DeviceGray;

        try
        {
            if (colorSpaceObj is PdfName name)
                return ResolveColorSpace(name.Value) ?? PdfColorSpace.Parse(colorSpaceObj, _page.Document);

            return PdfColorSpace.Parse(colorSpaceObj, _page.Document);
        }
        catch (Exception ex) when (Excise.Core.ExceptionPolicy.IsRecoverable(ex))
        {
            return PdfColorSpace.DeviceGray;
        }
    }

    private bool ShouldSampleGradientFunction(PdfObject? funcObj)
    {
        if (funcObj == null)
            return false;

        var resolved = _page.Document.Resolve(funcObj);
        if (resolved is PdfArray array)
            return array.Any(ShouldSampleGradientFunction);

        if (resolved is not PdfDictionary function)
            return false;

        return function.GetInt("FunctionType", -1) switch
        {
            0 or 3 or 4 => true,
            2 => Math.Abs(function.GetNumber("N", 1.0) - 1.0) > 1e-9,
            _ => false
        };
    }

    private static SKColor ComponentsToSkColor(double[] comps, PdfColorSpace colorSpace)
    {
        if (comps.Length == 0)
            return SKColors.Black;

        var (r, g, b) = colorSpace.ToRgb(comps);
        return ToRGB(r, g, b);
    }

    private static SKColor ToRGB(double r, double g, double b) =>
        new SKColor(
            (byte)Math.Clamp(r * 255, 0, 255),
            (byte)Math.Clamp(g * 255, 0, 255),
            (byte)Math.Clamp(b * 255, 0, 255));

    #endregion

    #region Color Space Operators (SC, SCN, sc, scn)

    /// <summary>
    /// The pattern name a <c>/Pattern</c> colour space starts with. §8.6.8 (Table 73): the
    /// initial colour of a Pattern space is a pattern that paints nothing, so a fill or
    /// stroke before any <c>scn</c>/<c>SCN</c> paints nothing, as in mutool, pdftocairo
    /// and Ghostscript (#2428). §7.3.5 forbids the null character in a name, so no
    /// resource can be called this and it resolves to no pattern on both sides.
    /// </summary>
    private const string NoPattern = "\0";

    private bool IsPatternColorSpace(string name) =>
        ResolveColorSpace(name)?.Type == PdfColorSpaceType.Pattern;

    private void SetStrokingColor(IReadOnlyList<PdfObject> operands)
    {
        // §8.7.3.1: a pattern can be the stroking colour as well as the fill (#2229).
        // Mirrors SetNonStrokingColor: the name selects the pattern, any numeric
        // operands are an uncoloured pattern's tint.
        var strokeColorSpace = ResolveColorSpace(_state.StrokeColorSpace);
        if (strokeColorSpace?.Type == PdfColorSpaceType.Pattern)
        {
            _state.StrokePatternName = operands.OfType<PdfName>().FirstOrDefault()?.Value;
            _state.StrokePatternBase = _state.ContentStreamBase;
            _state.StrokePatternEntry = _state.StreamEntry;
            _state.StrokeDeviceCmyk = null;
            var tintColor = ParsePatternTintColor(operands, _state.StrokeColorSpace);
            if (tintColor.HasValue)
            {
                _state.StrokeColor = tintColor.Value;
                _state.StrokeColorSource = new ColorOperandSource(_state.StrokeColorSpace, operands.ToArray(), tintColor.Value);
            }
            return;
        }

        var color = ParseColorFromOperands(operands, _state.StrokeColorSpace);
        if (color.HasValue)
        {
            _state.StrokeColor = color.Value;
            _state.StrokePatternName = null;
            _state.StrokeDeviceCmyk = TryParseDeviceCmykOperands(operands, _state.StrokeColorSpace);
            _state.StrokeColorSource = new ColorOperandSource(_state.StrokeColorSpace, operands.ToArray(), color.Value);
        }
    }

    /// <summary>
    /// <c>ri</c> and ExtGState <c>/RI</c> (#2224). The current colours were converted
    /// with the previous intent when they were set; convert them again so a path
    /// painted after this point uses the new one, as §8.6.5.8 asks. A colour set by
    /// <c>g</c>/<c>rg</c>/<c>k</c> or reset by <c>cs</c> since is left alone.
    /// </summary>
    private void SetRenderingIntent(PdfRenderingIntent intent)
    {
        if (_state.RenderingIntent == intent)
            return;

        _state.RenderingIntent = intent;
        if (_state.FillColorSource is { } fill &&
            fill.ColorSpace == _state.FillColorSpace && fill.Produced == _state.FillColor)
        {
            SetNonStrokingColor(fill.Operands);
        }

        if (_state.StrokeColorSource is { } stroke &&
            stroke.ColorSpace == _state.StrokeColorSpace && stroke.Produced == _state.StrokeColor)
        {
            SetStrokingColor(stroke.Operands);
        }
    }

    private void SetNonStrokingColor(IReadOnlyList<PdfObject> operands)
    {
        var fillColorSpace = ResolveColorSpace(_state.FillColorSpace);
        if (fillColorSpace?.Type == PdfColorSpaceType.Pattern)
        {
            _state.FillPatternName = operands.OfType<PdfName>().FirstOrDefault()?.Value;
            _state.FillPatternBase = _state.ContentStreamBase;
            _state.FillPatternEntry = _state.StreamEntry;
            _state.FillDeviceCmyk = null;
            var tintColor = ParsePatternTintColor(operands, _state.FillColorSpace);
            if (tintColor.HasValue)
            {
                _state.FillColor = tintColor.Value;
                _state.FillColorSource = new ColorOperandSource(_state.FillColorSpace, operands.ToArray(), tintColor.Value);
            }
            return;
        }

        var color = ParseColorFromOperands(operands, _state.FillColorSpace);
        if (color.HasValue)
        {
            _state.FillColor = color.Value;
            _state.FillDeviceCmyk = TryParseDeviceCmykOperands(operands, _state.FillColorSpace);
            _state.FillPatternName = null;
            _state.FillColorSource = new ColorOperandSource(_state.FillColorSpace, operands.ToArray(), color.Value);
        }
    }

    private SKColor? ParseColorFromOperands(IReadOnlyList<PdfObject> operands, string colorSpace)
    {
        var values = operands
            .Where(o => o is not PdfName)
            .Select(o => o.GetNumber())
            .ToArray();

        if (values.Length == 0)
            return null;

        var cs = ResolveColorSpace(colorSpace);
        // #2239: a Separation/DeviceN whose tint transform no reference renderer
        // can evaluate selects no colour; the previous colour stays (Ghostscript,
        // pdftoppm), rather than painting whatever ToRgb would fall back to.
        if (cs is { IsUsable: false })
            return null;

        if (cs != null && cs.Type != PdfColorSpaceType.Pattern)
        {
            var (r, g, b) = cs.WithRenderingIntent(CurrentRenderingIntent).ToRgb(values);
            return RgbToColor(r, g, b);
        }

        return colorSpace switch
        {
            "Pattern" when operands.Any(o => o is PdfName) =>
                null,

            _ => null
        };
    }

    private DeviceCmykColor? TryParseDeviceCmykOperands(IReadOnlyList<PdfObject> operands, string colorSpace)
    {
        var values = operands
            .Where(o => o is not PdfName)
            .Select(o => o.GetNumber())
            .ToArray();

        var cs = ResolveColorSpace(colorSpace);
        // DeviceCMYK and an ICCBased space with N=4 both carry raw CMYK
        // component values in the operands. #803 treats ICCBased-CMYK as
        // DeviceCMYK for OVERPRINT purposes only — the four components drive
        // the zero-component knockout/merge exactly as DeviceCMYK does. This
        // is not a colour-managed CMM (rendered colour still goes through the
        // ICC preview conversion); it only lets the fill/stroke participate in
        // overprint. An unparseable N=4 ICCBased profile already resolves to
        // DeviceCMYK type upstream, so this branch matches the parseable case.
        if (cs?.Type == PdfColorSpaceType.DeviceCMYK ||
            (cs?.Type == PdfColorSpaceType.ICCBased && cs.Components == 4))
        {
            return values.Length >= 4
            ? new DeviceCmykColor(values[0], values[1], values[2], values[3])
            : null;
        }

        return TryEvaluateTintTransformToDeviceCmyk(colorSpace, values);
    }

    private DeviceCmykColor? TryEvaluateTintTransformToDeviceCmyk(string colorSpace, double[] values)
    {
        if (values.Length == 0)
            return null;

        var colorSpaceObj = ResolveColorSpaceObject(colorSpace);
        if (colorSpaceObj == null)
            return null;

        var resolved = _page.Document.Resolve(colorSpaceObj);
        if (resolved is not PdfArray arr || arr.Count < 4 || arr[0] is not PdfName typeName)
            return null;

        if (typeName.Value is not ("Separation" or "DeviceN"))
            return null;

        var alternateSpace = PdfColorSpace.Parse(arr[2], _page.Document);
        if (alternateSpace.Type != PdfColorSpaceType.DeviceCMYK)
            return null;

        var evaluated = PdfFunctionEvaluator.Evaluate(arr[3], values, _page.Document);
        return evaluated is { Length: >= 4 }
            ? new DeviceCmykColor(evaluated[0], evaluated[1], evaluated[2], evaluated[3])
            : null;
    }

    private SKColor? ParsePatternTintColor(IReadOnlyList<PdfObject> operands, string colorSpaceName)
    {
        var colorSpaceObj = ResolveColorSpaceObject(colorSpaceName);
        var resolved = colorSpaceObj != null ? _page.Document.Resolve(colorSpaceObj) : null;
        if (resolved is not PdfArray arr ||
            arr.Count < 2 ||
            arr[0] is not PdfName typeName ||
            typeName.Value != "Pattern")
        {
            return null;
        }

        var values = operands
            .Where(o => o is not PdfName)
            .Select(o => o.GetNumber())
            .ToArray();
        if (values.Length == 0)
            return null;

        var baseColorSpace = ResolvePatternBaseColorSpace(arr[1]);
        if (baseColorSpace == null || baseColorSpace.Type == PdfColorSpaceType.Pattern)
            return null;

        var (r, g, b) = baseColorSpace.WithRenderingIntent(CurrentRenderingIntent).ToRgb(values);
        return RgbToColor(r, g, b);
    }

    private PdfColorSpace? ResolvePatternBaseColorSpace(PdfObject colorSpaceObj)
    {
        if (colorSpaceObj is PdfName name)
        {
            var named = ResolveColorSpace(name.Value);
            if (named != null)
                return named;

            var resourceObj = ResolveColorSpaceObject(name.Value);
            return resourceObj != null
                ? PdfColorSpace.Parse(resourceObj, _page.Document)
                : null;
        }

        return PdfColorSpace.Parse(colorSpaceObj, _page.Document);
    }

    private PdfColorSpace? ResolveColorSpace(string name)
    {
        var source = ResolveColorSpaceSource(name, out var builtIn);
        if (builtIn != null)
            return builtIn;

        return source != null ? PdfColorSpace.Parse(source, _page.Document) : null;
    }

    /// <summary>
    /// The resource-stack object a colour-space NAME resolves through, in
    /// ResolveColorSpace's precedence order: a /DefaultGray|RGB|CMYK override
    /// first, then a built-in family name (returned via
    /// <paramref name="builtIn"/> with a null source — context-free), then a
    /// same-named /ColorSpace resource (null when absent). Split out so the
    /// #1404 gradient memo keys on exactly what ResolveColorSpace reads.
    /// </summary>
    private PdfObject? ResolveColorSpaceSource(string name, out PdfColorSpace? builtIn)
    {
        builtIn = null;
        var defaultCsObj = ResolveDefaultColorSpaceObject(name);
        if (defaultCsObj != null)
            return defaultCsObj;

        var cs = PdfColorSpace.FromName(name, _page.Document);
        if (cs.Type != PdfColorSpaceType.Unknown)
        {
            builtIn = cs;
            return null;
        }

        return ResolveColorSpaceObject(name);
    }

    private PdfObject? ResolveDefaultColorSpaceObject(string deviceColorSpaceName)
    {
        var defaultName = deviceColorSpaceName switch
        {
            "DeviceGray" or "G" => "DefaultGray",
            "DeviceRGB" or "RGB" => "DefaultRGB",
            "DeviceCMYK" or "CMYK" => "DefaultCMYK",
            _ => null
        };

        return defaultName != null ? ResolveColorSpaceObject(defaultName) : null;
    }

    private PdfObject? ResolveColorSpaceObject(string name)
    {
        foreach (var resources in _resourcesStack)
        {
            if (resources == null) continue;
            var colorSpacesObj = resources.GetOptional("ColorSpace");
            if (colorSpacesObj == null) continue;
            if (_page.Document.Resolve(colorSpacesObj) is not Excise.Core.Primitives.PdfDictionary colorSpaces)
                continue;

            var csObj = colorSpaces.GetOptional(name);
            if (csObj != null)
                return csObj;
        }

        return _page.GetColorSpaceObject(name);
    }

    /// <summary>
    /// Walk the resources stack top-down looking for a font definition.
    /// The innermost Form XObject's /Resources wins; we fall through to
    /// outer XObjects and finally the page when the name isn't defined
    /// locally — matches the "inherit if not found" rule from PDF 32000-2
    /// §7.8.3 for Form XObject resource resolution.
    /// </summary>
    private Excise.Core.Primitives.PdfDictionary? ResolveFontFromActiveResources(string fontName)
    {
        foreach (var resources in _resourcesStack)
        {
            if (resources == null) continue;
            var fontsObj = resources.GetOptional("Font");
            if (fontsObj == null) continue;
            if (_page.Document.Resolve(fontsObj) is not Excise.Core.Primitives.PdfDictionary fonts)
                continue;
            var fontObj = fonts.GetOptional(fontName);
            if (fontObj == null) continue;
            return _page.Document.Resolve(fontObj) as Excise.Core.Primitives.PdfDictionary;
        }
        return null;
    }

    /// <summary>
    /// Stack-aware XObject lookup, same fallback rule as
    /// <see cref="ResolveFontFromActiveResources"/>. Returns the resolved
    /// XObject (typically a stream); caller checks /Subtype.
    /// </summary>
    private Excise.Core.Primitives.PdfObject? ResolveXObjectFromActiveResources(string name)
    {
        foreach (var resources in _resourcesStack)
        {
            if (resources == null) continue;
            var xobjsObj = resources.GetOptional("XObject");
            if (xobjsObj == null) continue;
            if (_page.Document.Resolve(xobjsObj) is not Excise.Core.Primitives.PdfDictionary xobjs)
                continue;
            var x = xobjs.GetOptional(name);
            if (x == null) continue;
            return _page.Document.Resolve(x);
        }
        return null;
    }

    private Excise.Core.Primitives.PdfDictionary? ResolveExtGStateFromActiveResources(string name)
    {
        foreach (var resources in _resourcesStack)
        {
            if (resources == null) continue;
            var extGStatesObj = resources.GetOptional("ExtGState");
            if (extGStatesObj == null) continue;
            if (_page.Document.Resolve(extGStatesObj) is not Excise.Core.Primitives.PdfDictionary extGStates)
                continue;
            var extGState = extGStates.GetOptional(name);
            if (extGState == null) continue;
            return _page.Document.Resolve(extGState) as Excise.Core.Primitives.PdfDictionary;
        }

        return null;
    }

    private Excise.Core.Primitives.PdfObject? ResolvePropertyFromActiveResources(string name)
    {
        foreach (var resources in _resourcesStack)
        {
            if (resources == null) continue;
            var propertiesObj = resources.GetOptional("Properties");
            if (propertiesObj == null) continue;
            if (_page.Document.Resolve(propertiesObj) is not Excise.Core.Primitives.PdfDictionary properties)
                continue;
            var property = properties.GetOptional(name);
            if (property != null)
                return property;
        }

        return null;
    }

    private Excise.Core.Primitives.PdfDictionary? ResolvePatternFromActiveResources(string name)
    {
        foreach (var resources in _resourcesStack)
        {
            if (resources == null) continue;
            var patternsObj = resources.GetOptional("Pattern");
            if (patternsObj == null) continue;
            if (_page.Document.Resolve(patternsObj) is not Excise.Core.Primitives.PdfDictionary patterns)
                continue;
            var pattern = patterns.GetOptional(name);
            if (pattern == null) continue;
            return _page.Document.Resolve(pattern) as Excise.Core.Primitives.PdfDictionary;
        }

        return null;
    }

    private Excise.Core.Primitives.PdfDictionary? ResolveShadingFromActiveResources(string name)
    {
        foreach (var resources in _resourcesStack)
        {
            if (resources == null) continue;
            var shadingsObj = resources.GetOptional("Shading");
            if (shadingsObj == null) continue;
            if (_page.Document.Resolve(shadingsObj) is not Excise.Core.Primitives.PdfDictionary shadings)
                continue;
            var shadingObj = shadings.GetOptional(name);
            if (shadingObj == null) continue;
            return _page.Document.Resolve(shadingObj) as Excise.Core.Primitives.PdfDictionary;
        }

        return _page.GetShading(name);
    }

    #endregion
}
