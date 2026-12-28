using Excise.Core.ColorSpaces;
using Excise.Core.Content;
using Excise.Core.Document;
using Excise.Core.Primitives;
using Excise.Rendering.Shadings;
using Excise.Rendering.Transparency;
using Excise.Rendering.Paper;
using SkiaSharp;

namespace Excise.Rendering;

internal partial class RenderContext
{
    #region Shading (sh operator) - Issue #300

    private bool RenderFillPattern(SKPath path)
    {
        if (CurrentFillPatternName == null)
            return false;

        var pattern = _resources.Pattern(CurrentFillPatternName);
        if (pattern == null)
            return false;

        if (_canvas.IsCollecting)
            return FillPatternOnPaper(path, pattern.GetInt("PatternType", 0) == 1, area => FillWithPattern(area, pattern));
        return FillWithPattern(path, pattern);
    }

    private bool FillWithPattern(SKPath path, Excise.Core.Primitives.PdfDictionary pattern)
    {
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
        if (_shadings.HasUnusableFunction(shading))
            return true;   // handled: the references paint nothing, not a solid fallback

        var rendered = false;
        using var layerSource = new SKPaint { BlendMode = CurrentBlendMode, IsAntialias = _options.AntiAlias };
        // The soft mask applies to the result, as for a pattern stroke below. Without one this
        // draws straight to the page. A tiling's marks meet the mask as they are drawn.
        RenderWithCurrentSoftMask(
            () => rendered = _shadings.PaintPattern(
                path, pattern, shading, shadingType, PatternSpaceBaseToUser(), CurrentShadingPaintState),
            layerSource,
            path.Bounds);
        return MarkDeviceCmykBackdropDirtyWhenRendered(rendered);
    }

    private ShadingPaintState CurrentShadingPaintState => new(CurrentBlendMode, CurrentFillAlpha);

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
        if (_resources.Pattern(CurrentStrokePatternName) == null)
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
            // The fill reads take the stroke's side while _strokePatternPaint is set, and the
            // mask is applied once, by this layer (CurrentSoftMask is null meanwhile).
            var outerStrokePaint = _strokePatternPaint;
            _strokePatternPaint = _state.Clone();
            try
            {
                rendered = RenderFillPattern(outline);
            }
            finally
            {
                _strokePatternPaint = outerStrokePaint;
            }
        }, layerSource, _canvas.IsCollecting ? outline.Bounds : null);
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
        var inverseCtm = PdfMatrix.Invert(CurrentCtm);
        if (!inverseCtm.HasValue)
            return null;
        // A stroke pattern is painted through the fill slots (RenderStrokePattern), and
        // _strokePatternPaint marks it until the cell it paints is entered.
        var patternBase = _walker is { } w
            ? ToSkMatrix(_strokePatternPaint != null ? w.StrokePatternSpace : w.FillPatternSpace)
            : SKMatrix.Identity;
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
    /// One tiling pattern being painted: its cell content, its /BBox, and the walker's state
    /// every cell starts from (<see cref="ContentStreamWalker.PrepareTilingPatternCells"/>).
    /// </summary>
    private sealed record TilingCell(byte[] Content, SKRect BBox, ContentStreamWalker.TilingCells Walked);

    private bool RenderTilingPattern(SKPath clipPath, Excise.Core.Primitives.PdfDictionary pattern)
    {
        if (pattern is not Excise.Core.Primitives.PdfStream stream)
            return false;

        var content = stream.DecodedDataOrEmpty;
        if (content.Length == 0)
            return false;

        var bboxArray = ResolveArray(pattern, "BBox");
        if (bboxArray == null || bboxArray.Count < 4)
            return false;

        var bbox = new SKRect(
            (float)Math.Min(ArrayNumberOrDefault(bboxArray, 0), ArrayNumberOrDefault(bboxArray, 2)),
            (float)Math.Min(ArrayNumberOrDefault(bboxArray, 1), ArrayNumberOrDefault(bboxArray, 3)),
            (float)Math.Max(ArrayNumberOrDefault(bboxArray, 0), ArrayNumberOrDefault(bboxArray, 2)),
            (float)Math.Max(ArrayNumberOrDefault(bboxArray, 1), ArrayNumberOrDefault(bboxArray, 3)));
        if (bbox.Width <= 0 || bbox.Height <= 0)
            return false;

        var xStep = TryGetResolvedNumber(pattern.GetOptional("XStep"), out var x) ? (float)x : bbox.Width;
        var yStep = TryGetResolvedNumber(pattern.GetOptional("YStep"), out var y) ? (float)y : bbox.Height;
        if (Math.Abs(xStep) < 0.001f || Math.Abs(yStep) < 0.001f)
            return false;

        var paintType = pattern.GetInt("PaintType", 1);
        var patternResources = pattern.GetOptional("Resources") is { } resObj
            ? _page.Document.Resolve(resObj) as Excise.Core.Primitives.PdfDictionary
            : null;
        var patternMatrix = GetMatrix(ResolveArray(pattern, "Matrix"));
        var inverseCtm = PatternSpaceBaseToUser();
        if (!inverseCtm.HasValue)
            return false;

        // A cell painted with its own pattern, directly or through a form, would never end.
        if (_tilingPatternDepth >= MaxTilingPatternDepth || _resourceScope.ActiveContent.Contains(stream))
            return false;

        var strokePaint = _strokePatternPaint;
        var cell = new TilingCell(content, bbox, RequireWalker().PrepareTilingPatternCells(pattern, strokePaint != null));
        _canvas.Save();
        _resourcesStack.Push(patternResources);
        var savedState = _state.Clone();
        var savedTextState = _textState.Clone();
        var savedFont = _currentFont;
        try
        {
            _tilingPatternDepth++;
            _resourceScope.ActiveContent.Add(stream);
            // Patterns inside the cell are selected there; a stroke among them sets its own.
            _strokePatternPaint = null;
            _canvas.ClipPath(clipPath, SKClipOperation.Intersect, _options.AntiAlias);

            var inv = inverseCtm.Value;
            _canvas.Concat(in inv);
            _canvas.Concat(in patternMatrix);
            // The cell's state is the walker's (EnterTilingPatternCell, §8.7.3.3).
            _state.SavedTextParameters = null;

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
            _resourceScope.ActiveContent.Remove(stream);
            _strokePatternPaint = strokePaint;
            _state = savedState;
            _textState = savedTextState;
            _currentFont = savedFont;
            _resourcesStack.Pop();
            _canvas.Restore();
        }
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
            ExecuteWalkedNested(cell.Content, walker => walker.EnterTilingPatternCell(cell.Walked, tx, ty));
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

        var shading = _resources.Shading(name);
        if (shading == null)
            return;

        var shadingType = shading.GetInt("ShadingType", 0);
        if (_shadings.HasUnusableFunction(shading))
            return;

        void PaintShading() => MarkDeviceCmykBackdropDirtyWhenRendered(
            _shadings.Paint(shading, shadingType, CurrentShadingPaintState));

        // §11.6.4.3: the graphics state's soft mask applies to `sh` as to any
        // other painting operator. It was never consulted here, so a masked
        // shading drew unmasked (#2172, pdf.js issue18956). Same layer contract
        // as paths: the shading draws carry /ca and /BM themselves.
        using var layerSource = new SKPaint
        {
            BlendMode = CurrentBlendMode,
            IsAntialias = _options.AntiAlias
        };
        if (_canvas.IsCollecting)
        {
            if (!GoesOnPaperAsPicture(_canvas.LocalClipBounds, CurrentBlendMode, CurrentFillAlpha))
            {
                _canvas.DrawAsPicture(_canvas.LocalClipBounds, PaperPage.SmoothDpi, () =>
                {
                    PaintShading();
                    return true;
                });
            }
            return;
        }
        RenderWithCurrentSoftMask(PaintShading, layerSource);
    }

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

    private SKColor? ParseColorFromOperands(IReadOnlyList<PdfObject> operands, string colorSpace)
    {
        var values = operands
            .Where(o => o is not PdfName)
            .Select(o => o.TryGetNumber(out var n) ? n : 0)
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
            .Select(o => o.TryGetNumber(out var n) ? n : 0)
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
            .Select(o => o.TryGetNumber(out var n) ? n : 0)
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

    private PdfColorSpace? ResolveColorSpace(string name) => _resources.ColorSpace(name);

    private PdfObject? ResolveColorSpaceObject(string name) => _resources.ColorSpaceObject(name);

    private PdfObject? ResolvePropertyFromActiveResources(string name) => _resources.Property(name);

    #endregion
}
