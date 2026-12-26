using Excise.Rendering.Fonts;
using Excise.Rendering.Paper;
using SkiaSharp;

namespace Excise.Rendering;

/// <summary>
/// Paint of a laid-out text run: fill, stroke, clip and pattern. Layout and
/// spacing are owned by <see cref="TextRunLayout"/>, <see cref="CidRunLayout"/>
/// and <see cref="TextRunSpacing"/>.
/// </summary>
internal static class TextRunPaint
{
    internal static void PaintSimple(RenderContext ctx, string text, byte[]? sourceBytes = null)
    {
        if (!ctx.InTextBlock || ctx.DrawFont?.Typeface == null)
            return;
        var currentFont = ctx.DrawFont!;

        // GLYPH FRAME from here down: everything below draws inside the matrix
        // CreateTextRenderingMatrix builds, and that matrix already carries the
        // sign of a negative Tf size as a basis flip (#970). So the magnitude
        // is what the SKFont and the local cursor want; sizeSign is multiplied
        // back in only where a value leaves for the TEXT-MATRIX frame.
        var run = TextRunSpacing.Capture(ctx);
        var sizeSign = run.SizeSign;
        var effectiveSize = run.EffectiveSize;
        var xyRatio = run.XYRatio;
        var mode = run.RenderMode;
        var fillText = RenderContext.TextRenderModeFills(mode);
        var strokeText = RenderContext.TextRenderModeStrokes(mode);
        var clipText = RenderContext.TextRenderModeAddsClip(mode);
        var fillWithPattern = fillText && ctx.DrawFillPatternName != null;
#pragma warning disable CA2000 // #2363: disposed at the end of the run
        SKPath? localFillPatternPath = fillWithPattern ? new SKPath() : null;
#pragma warning restore CA2000
        // #2229: a pattern stroke collects the glyph outlines and strokes them
        // through the pattern after the run, as a pattern fill does.
#pragma warning disable CA2000 // #2363: disposed at the end of the run
        SKPath? localStrokePatternPath = strokeText && ctx.DrawStrokePatternName != null ? new SKPath() : null;
#pragma warning restore CA2000

        // SkiaSharp 3 separated SKPaint and SKFont — draw calls now take
        // both arguments rather than a paint that wraps a font.
        using var font = RenderContext.CreateTextFont(currentFont.Typeface!, effectiveSize);
        using var fillPaint = ctx.CreateTextPaint(SKPaintStyle.Fill, ctx.DrawFillColor, ctx.DrawFillAlpha);
        using var strokePaint = ctx.CreateTextPaint(SKPaintStyle.Stroke, ctx.DrawStrokeColor, ctx.DrawStrokeAlpha);
        using var measurePaint = new SKPaint { IsAntialias = ctx.DrawOptions.AntiAlias };
        using var strokeDash = ctx.DrawDashEffect();
        if (strokeDash != null)
            strokePaint.PathEffect = strokeDash;

        // Calculate position in PDF coordinates
        var (x, y) = ctx.PenOriginWithRise();

        // The canvas has been transformed with Scale(scale, -scale) to flip
        // Y for paths. Un-flip for text. When the text matrix has non-uniform
        // X/Y scaling, squeeze glyphs horizontally to match the X-scale.
        //
        // For Y direction, follow the *sign* of Tm.d:
        //   d > 0 (typical PDF, Y-up text-space) → -1 cancels outer Y-flip
        //   d < 0 (browser-style Tm `1 0 0 -1`, e.g. WeasyPrint, Word, Word-derived
        //         and most CJK-producing toolchains) → +1 keeps Skia's natural
        //         Y-down glyph drawing, which the outer flip turns into Y-up
        //         on screen exactly as the PDF intends.
        // Without this, browser-flipped text (and most CJK) renders upside-down.
        //
        // Per PDF 32000-2 §9.4.4 the text rendering matrix multiplies the
        // X axis by Th (= Tz / 100). Tz=100 is the default and the no-op,
        // but conformance fixtures use Tz=300, Tz=30000 etc. to test wide
        // / condensed text. Without folding Th into this Scale the glyph
        // itself is drawn at native width while the cursor advances by
        // Th×width, leaving microscopic letters with huge gaps between
        // them (visible as excise rendering only ~5% of the expected pixel
        // count on TWG A001 / 6-1-12-t02 fixtures).
        float ySign = run.YSign;
        float th = run.HorizontalScaleFactor;
        // A clip-only Type 3 glyph pass (Tr 7, #514) executes the CharProc
        // for coverage only — nested text it shows must not mark the page.
        if (ctx.DrawTextMarksPage)
        {
            ctx.DrawCanvas.Save();
            var textMatrix = ctx.CreateTextRenderingMatrix(x, y, th, ySign);
            ctx.DrawCanvas.Concat(in textMatrix);

            bool drawWithPdfWidths =
                !currentFont.HasEmbeddedProgram &&
                currentFont.Widths != null &&
                sourceBytes != null &&
                text.Length == sourceBytes.Length;
            // Embedded and looked up by Unicode, with /Widths: glyph ids to place at /Widths (#2195).
            var unicodeGidsAtPdfWidths = drawWithPdfWidths || currentFont.ByteToGlyph != null
                ? null
                : RenderContext.TryGetGlyphIdsForPdfWidths(text, sourceBytes, currentFont, font);
            // A font with no /Widths drew the string at its own advances. When the walker laid
            // it out glyph for glyph, draw the glyphs at the walker's pens instead (#2386).
            if (!drawWithPdfWidths && unicodeGidsAtPdfWidths == null && currentFont.ByteToGlyph == null
                && sourceBytes != null && ctx.WalkedOffsets?.Length == text.Length
                && text.Length == sourceBytes.Length)
            {
                unicodeGidsAtPdfWidths = font.GetGlyphs(text);
            }

            if (drawWithPdfWidths)
            {
                // Walk the bytes in lock-step with the decoded characters,
                // drawing each glyph at the cumulative PDF-/Widths position
                // *plus* the character/word spacing the PDF asked for.
                // Visible layout matches what the PDF author authored
                // against Times/Helvetica, regardless of the system font we
                // substituted for the actual glyphs.
                //
                // Per PDF spec 9.4.3 (equation for horizontal displacement):
                //   tx = ((w0/1000) * Tfs + Tc + (b == 0x20 ? Tw : 0)) * Th
                // Tc and Tw are ALREADY in unscaled text-space units -- same
                // units as Tfs itself -- and are added AFTER the glyph-width
                // term is scaled by Tfs, never scaled by Tfs a second time.
                // (This file previously scaled the whole sum, including Tc/Tw,
                // by effectiveSize here -- a real bug caught by a mutool
                // differential test, since fixed. The ByteToGlyph branch
                // below already had this right; see its longer comment.)
                //
                // We're inside a canvas that's already been scaled by xyRatio
                // for the X axis, so cursor is in the pre-xyRatio frame, and
                // by Scale(xyRatio, -1) -- the outer Scale already folded Th
                // into the canvas X axis, so cursor advances in the *pre-Th*
                // frame. Tc/Tw are scaled by the text matrix's Y-axis scale
                // (yScale) rather than by effectiveSize, to land in that same
                // frame -- consistent with effectiveSize itself being
                // fontSize*yScale (GetEffectiveFontSize), and with how the
                // ByteToGlyph branch below computes it.
                float cursor = 0f;
#pragma warning disable CA2000 // #2363: disposed at the end of the run
                SKPath? localClipPath = clipText ? new SKPath() : null;
#pragma warning restore CA2000
                for (int i = 0; i < sourceBytes!.Length; i++)
                {
                    if (ctx.TryWalkedCursor(i, sourceBytes.Length, sizeSign, out var walkedCursor))
                        cursor = walkedCursor;
                    var glyphText = text[i].ToString();
                    var glyphIndex = i;
                    float w = TextRunLayout.PdfWidthThousandths(currentFont, sourceBytes[i]);
                    // #2208: a code that names no glyph decodes to a control
                    // character or U+FFFD. It is .notdef, and the substitute's
                    // .notdef (a box in macOS Times) is not the PDF's: mutool,
                    // Ghostscript and pdftocairo draw nothing. Advance only.
                    if (RenderContext.IsNotdefText(text[i]))
                    {
                        cursor = TextRunLayout.AdvancePdfWidthCursor(cursor, w, sourceBytes[i], run);
                        continue;
                    }
                    var pdfGlyphWidth = Math.Max(0f, (w / 1000f) * effectiveSize);
                    // #1502: the substitute glyph's ADVANCE width is a poor
                    // proxy for how wide it actually looks — a symbol-font
                    // substitute (e.g. ZapfDingbats -> a system "Symbols"
                    // face) can carry generous side bearings on some glyphs
                    // (♥, ♣) and tight ones on others (♠, ♦) that have
                    // nothing to do with the shape's visual size, so squeezing
                    // by advance alone compressed only the wide-sidebearing
                    // glyphs. The glyph's own INK bounds (the same outline
                    // FillTextUsingGlyphPath below actually draws) is the
                    // right measure of "how wide does this glyph look" — fall
                    // back to advance width only when there is no usable
                    // outline (e.g. a space).
                    var naturalAdvanceWidth = font.MeasureText(glyphText, measurePaint);
                    var glyphOutlineForWidth = ctx.GetCachedGlyphOutline(font, currentFont.Typeface!, glyphText);
                    // #2196: never the WIDER of the two. An italic text glyph's ink overhangs its
                    // advance on purpose (Times-Italic "f" descends left and swashes right), so
                    // squeezing by ink alone pressed it into a vertical bar. Taking the smaller
                    // keeps #1502's symbol case (ink narrower than a generous advance) and never
                    // squeezes a glyph more than its advance requires.
                    var naturalGlyphWidth = glyphOutlineForWidth is { IsEmpty: false } outline
                        ? Math.Min(outline.TightBounds.Width, naturalAdvanceWidth > 0f ? naturalAdvanceWidth : float.MaxValue)
                        : naturalAdvanceWidth;
                    var fallbackGlyphScale = RenderContext.SubstituteGlyphScale(
                        pdfGlyphWidth, naturalAdvanceWidth, naturalGlyphWidth, currentFont.FitGlyphsToWidths);

                    PlacedGlyph[] OneGlyph() => [new PlacedGlyph(
                        font.GetGlyphs(glyphText)[0], new SKPoint(cursor, 0), fallbackGlyphScale,
                        ctx.ShownGlyphText?.Count == sourceBytes.Length ? ctx.ShownGlyphText[glyphIndex] : glyphText)];

                    if (fillText)
                    {
                        if (fillWithPattern)
                        {
                            var glyphPath = ctx.GetCachedGlyphOutline(font, currentFont.Typeface!, glyphText);
                            RenderContext.AddScaledGlyphPath(localFillPatternPath, glyphPath, cursor, fallbackGlyphScale);
                        }
                        else
                        {
                            // #710: fill from the outline path, not the
                            // platform glyph mask (see FillTextUsingGlyphPath).
                            using var fillGlyphPath = ctx.BuildScaledGlyphPath(font, currentFont.Typeface!, glyphText, cursor, fallbackGlyphScale);
                            ctx.FillTextUsingGlyphPath(
                                fillGlyphPath, fillPaint,
                                () => ctx.DrawFallbackGlyph(glyphText, cursor, fallbackGlyphScale, font, fillPaint),
                                font, OneGlyph);
                        }
                    }
                    if (strokeText && localStrokePatternPath != null)
                        RenderContext.AddScaledGlyphPath(localStrokePatternPath, ctx.GetCachedGlyphOutline(font, currentFont.Typeface!, glyphText), cursor, fallbackGlyphScale);
                    else if (strokeText && ctx.DrawCanvas.IsCollecting)
                        ctx.StrokeGlyphsOnPaper(OneGlyph(), font, strokePaint);
                    else if (strokeText)
                        ctx.RenderWithCurrentSoftMask(
                            () => ctx.DrawFallbackGlyph(glyphText, cursor, fallbackGlyphScale, font, strokePaint),
                            strokePaint);
                    if (localClipPath != null)
                    {
                        var glyphPath = ctx.GetCachedGlyphOutline(font, currentFont.Typeface!, glyphText);
                        if (glyphPath != null && !glyphPath.IsEmpty)
                        {
                            using var transformedGlyphPath = new SKPath();
                            var glyphMatrix = new SKMatrix(
                                fallbackGlyphScale, 0, cursor,
                                0, 1, 0,
                                0, 0, 1);
                            glyphPath.Transform(glyphMatrix, transformedGlyphPath);
                            localClipPath.AddPath(transformedGlyphPath, SKPathAddMode.Append);
                        }
                    }

                    // sizeSign on the SPACING term only: the glyph-width term
                    // is already in the mirrored frame, while Tc/Tw are added
                    // after the Tfs multiply in §9.4.4 and so keep pushing in
                    // the text's nominal direction. No-op when Tf is positive.
                    // Tc/Tw are scaled by spacingYScale, NOT effectiveSize --
                    // see the comment above this block.
                    cursor = TextRunLayout.AdvancePdfWidthCursor(cursor, w, sourceBytes[i], run);
                }
                ctx.AddPendingTextClipPath(localClipPath, x, y, th, ySign);
                localClipPath?.Dispose();
            }
            else if ((currentFont.ByteToGlyph != null && sourceBytes != null) || unicodeGidsAtPdfWidths != null)
            {
                // The active typeface's cmap is byte-coded (Mac Roman / format-0)
                // and Skia's shaper can't read it. Look each PDF byte code up in
                // the parsed cmap and dispatch via SKTextBlob with explicit
                // glyph IDs (SkiaSharp 3 dropped the DrawText(byte[], …)
                // overload — SKTextBlob is the supported entry point).
                // Without this branch every glyph would render as .notdef and
                // the page would be blank.
                //
                // #2195/#2175: an embedded font found by Unicode takes this branch too
                // whenever the PDF gives /Widths, so its glyphs sit at the /Widths
                // positions the cursor advances by, not at the program's own advances.
                var gids = currentFont.ByteToGlyph != null && sourceBytes != null
                    ? RenderContext.BuildGlyphIds(sourceBytes, currentFont.ByteToGlyph)
                    : unicodeGidsAtPdfWidths!;

                var positions = ctx.BuildSimpleGlyphPositions(sourceBytes!, gids.Length, currentFont,
                    new RenderContext.SimpleTextLayoutFrame(effectiveSize, sizeSign, xyRatio));
                using var blob = positions != null
                    ? RenderContext.BuildPositionedGlyphBlob(gids, positions, font)
                    : RenderContext.BuildGlyphBlob(gids, font);
                if (blob != null)
                {
                    if (fillText && fillWithPattern)
                    {
                        using var localPath = positions != null
                            ? ctx.BuildGlyphIdTextPath(gids, positions, currentFont.Typeface!, font)
                            : ctx.BuildGlyphIdTextPath(gids, currentFont.Typeface!, font, measurePaint);
                        if (localPath != null && !localPath.IsEmpty)
                            localFillPatternPath!.AddPath(localPath, SKPathAddMode.Append);
                    }
                    else if (fillText)
                    {
                        // #710: fill from the outline path, not the platform
                        // glyph mask (see FillTextUsingGlyphPath).
                        using var fillGlyphPath = positions != null
                            ? ctx.BuildGlyphIdTextPath(gids, positions, currentFont.Typeface!, font)
                            : ctx.BuildGlyphIdTextPath(gids, currentFont.Typeface!, font, measurePaint);
                        var blobToFill = blob;
                        ctx.FillTextUsingGlyphPath(
                            fillGlyphPath, fillPaint,
                            () => ctx.DrawCanvas.DrawText(blobToFill, 0, 0, fillPaint),
                            font, () => ctx.Placed(gids, positions, null, font));
                    }
                    if (strokeText && localStrokePatternPath != null)
                    {
                        using var localPath = positions != null
                            ? ctx.BuildGlyphIdTextPath(gids, positions, currentFont.Typeface!, font)
                            : ctx.BuildGlyphIdTextPath(gids, currentFont.Typeface!, font, measurePaint);
                        if (localPath != null && !localPath.IsEmpty)
                            localStrokePatternPath.AddPath(localPath, SKPathAddMode.Append);
                    }
                    else if (strokeText && ctx.DrawCanvas.IsCollecting)
                        ctx.StrokeGlyphsOnPaper(ctx.Placed(gids, positions, null, font), font, strokePaint);
                    else if (strokeText)
                        ctx.RenderWithCurrentSoftMask(
                            () => ctx.DrawCanvas.DrawText(blob, 0, 0, strokePaint),
                            strokePaint);
                }

                if (clipText)
                {
                    using var localClipPath = positions != null
                        ? ctx.BuildGlyphIdTextPath(gids, positions, currentFont.Typeface!, font)
                        : ctx.BuildGlyphIdTextPath(gids, currentFont.Typeface!, font, measurePaint);
                    ctx.AddPendingTextClipPath(localClipPath, x, y, th, ySign);
                }
            }
            else
            {
                if (fillText && fillWithPattern)
                {
                    var localPath = ctx.GetCachedGlyphOutline(font, currentFont.Typeface!, text);
                    if (localPath != null && !localPath.IsEmpty)
                        localFillPatternPath!.AddPath(localPath, SKPathAddMode.Append);
                }
                else if (fillText)
                {
                    // #710: fill from the outline path, not the platform
                    // glyph mask (see FillTextUsingGlyphPath).
                    var fillGlyphPath = ctx.GetCachedGlyphOutline(font, currentFont.Typeface!, text);
                    ctx.FillTextUsingGlyphPath(
                        fillGlyphPath, fillPaint,
                        () => ctx.DrawCanvas.DrawText(text, 0, 0, font, fillPaint),
                        font, () => PageCanvas.Place(text, font));
                }
                if (strokeText && localStrokePatternPath != null)
                {
                    var localPath = ctx.GetCachedGlyphOutline(font, currentFont.Typeface!, text);
                    if (localPath != null && !localPath.IsEmpty)
                        localStrokePatternPath.AddPath(localPath, SKPathAddMode.Append);
                }
                else if (strokeText && ctx.DrawCanvas.IsCollecting)
                    ctx.StrokeGlyphsOnPaper(PageCanvas.Place(text, font), font, strokePaint);
                else if (strokeText)
                    ctx.RenderWithCurrentSoftMask(
                        () => ctx.DrawCanvas.DrawText(text, 0, 0, font, strokePaint),
                        strokePaint);
                if (clipText)
                {
                    var localClipPath = ctx.GetCachedGlyphOutline(font, currentFont.Typeface!, text);
                    ctx.AddPendingTextClipPath(localClipPath, x, y, th, ySign);
                }
            }

            ctx.DrawCanvas.Restore();
            ctx.RenderTextPatternFill(localFillPatternPath, x, y, th, ySign);
            ctx.RenderTextPatternStroke(localStrokePatternPath, x, y, th, ySign);
        }

        localFillPatternPath?.Dispose();
        localStrokePatternPath?.Dispose();

        ctx.AdvanceSimpleTextMatrix(text, sourceBytes, currentFont, font, measurePaint,
            new RenderContext.SimpleTextLayoutFrame(effectiveSize, sizeSign, xyRatio));
    }

    internal static void PaintCid(RenderContext ctx, byte[] bytes)
    {
        if (!ctx.InTextBlock || ctx.DrawFont?.Typeface == null || bytes.Length == 0)
            return;
        var currentFont = ctx.DrawFont!;

        var cids = RenderContext.DecodeCidRun(bytes, currentFont, out var decoded);
        if (cids.Length == 0)
            return;

        // Glyph frame, same rule as RenderText: the mirroring half of a
        // negative Tf size is already in CreateTextRenderingMatrix (#970), so
        // the magnitude is what the font and the cursor want here.
        var run = TextRunSpacing.Capture(ctx);
        var sizeSign = run.SizeSign;
        var effectiveSize = run.EffectiveSize;

        var isVertical = currentFont.CidIsVertical;
        using var font = RenderContext.CreateTextFont(currentFont.Typeface!, effectiveSize);
        // Two parallel arrays: CIDs (used for /W width lookup, which is
        // keyed by CID per spec) and GIDs (what Skia actually draws). The
        // CID → GID resolution depends on the descendant font subtype:
        //   - CIDFontType2, or CIDFontType0 with a non-CID-keyed CFF, with a
        //     /CIDToGIDMap stream → CidToGidMap is the array indexed by CID
        //     (Word / NotoSans / Office subsets, LibreOffice signatures #2232).
        //   - CIDFontType0 (CFF-keyed, Adobe-Japan1 etc.) → the mapping is
        //     inside the embedded CFF charset; CffCidToGlyph holds it.
        //   - CIDFontType2 with /CIDToGIDMap = /Identity (or absent) → CID
        //     equals GID and we draw straight through.
        var placed = CidRunLayout.Place(ctx, cids, decoded, currentFont, font, run);
        var gids = placed.GlyphIds;
        var positions = placed.Positions;
        var fallbackGlyphScales = placed.FallbackScales;
        var cursor = placed.Cursor;

        var xyRatio = run.XYRatio;
        var mode = run.RenderMode;
        var fillText = RenderContext.TextRenderModeFills(mode);
        var strokeText = RenderContext.TextRenderModeStrokes(mode);
        var clipText = RenderContext.TextRenderModeAddsClip(mode);
        var fillWithPattern = fillText && ctx.DrawFillPatternName != null;
#pragma warning disable CA2000 // #2363: disposed at the end of the run
        SKPath? localFillPatternPath = fillWithPattern ? new SKPath() : null;
#pragma warning restore CA2000
        // #2229: a pattern stroke collects the glyph outlines and strokes them
        // through the pattern after the run, as a pattern fill does.
#pragma warning disable CA2000 // #2363: disposed at the end of the run
        SKPath? localStrokePatternPath = strokeText && ctx.DrawStrokePatternName != null ? new SKPath() : null;
#pragma warning restore CA2000

        // SkiaSharp 3: SKPaint no longer carries the font or text encoding;
        // SKTextBlob (built below) embeds glyph IDs natively, so DrawText
        // doesn't need a paint-side encoding hint anymore.
        using var fillPaint = ctx.CreateTextPaint(SKPaintStyle.Fill, ctx.DrawFillColor, ctx.DrawFillAlpha);
        using var strokePaint = ctx.CreateTextPaint(SKPaintStyle.Stroke, ctx.DrawStrokeColor, ctx.DrawStrokeAlpha);
        using var strokeDash = ctx.DrawDashEffect();
        if (strokeDash != null)
            strokePaint.PathEffect = strokeDash;

        // Match RenderText's Tm.d-aware Y-flip — without this, all CJK text
        // and any other content authored with a browser-style flipped Tm
        // (`1 0 0 -1`) renders upside-down.
        float ySign = run.YSign;
        // Th (horizontal scaling) applies only in horizontal writing (§9.2.4).
        float drawHScale = isVertical ? 1f : run.HorizontalScaleFactor;
        var (x, y) = ctx.PenOriginWithRise();
        // Clip-only Type 3 glyph pass: coverage only, no page marks (#514).
        if (ctx.DrawTextMarksPage)
        {
            ctx.DrawCanvas.Save();
            var textMatrix = ctx.CreateTextRenderingMatrix(x, y, drawHScale, ySign);
            ctx.DrawCanvas.Concat(in textMatrix);

            // Build a glyph-id text blob — SkiaSharp 3 routes glyph IDs
            // through SKTextBlob (the v2 byte[] overload was removed). The
            // GID array was already remapped through /CIDToGIDMap (or
            // CFF charset) above, so we feed it straight in.
            if (fallbackGlyphScales != null)
            {
                if (fillText && fillWithPattern)
                {
                    using var localPath = ctx.BuildGlyphIdTextPath(gids, positions, fallbackGlyphScales, currentFont.Typeface!, font);
                    if (localPath != null && !localPath.IsEmpty)
                        localFillPatternPath!.AddPath(localPath, SKPathAddMode.Append);
                }
                else if (fillText)
                {
                    // #710: fill from the outline path, not the platform
                    // glyph mask (see FillTextUsingGlyphPath).
                    using var fillGlyphPath = ctx.BuildGlyphIdTextPath(gids, positions, fallbackGlyphScales, currentFont.Typeface!, font);
                    ctx.FillTextUsingGlyphPath(
                        fillGlyphPath, fillPaint,
                        () => ctx.DrawPositionedGlyphIds(gids, positions, fallbackGlyphScales, font, fillPaint),
                        font, () => ctx.Placed(gids, positions, fallbackGlyphScales, font));
                }
                if (strokeText && localStrokePatternPath != null)
                {
                    using var localPath = ctx.BuildGlyphIdTextPath(gids, positions, fallbackGlyphScales, currentFont.Typeface!, font);
                    if (localPath != null && !localPath.IsEmpty)
                        localStrokePatternPath.AddPath(localPath, SKPathAddMode.Append);
                }
                else if (strokeText && ctx.DrawCanvas.IsCollecting)
                    ctx.StrokeGlyphsOnPaper(ctx.Placed(gids, positions, fallbackGlyphScales, font), font, strokePaint);
                else if (strokeText)
                    ctx.RenderWithCurrentSoftMask(
                        () => ctx.DrawPositionedGlyphIds(gids, positions, fallbackGlyphScales, font, strokePaint),
                        strokePaint);
            }
            else
            {
                using var blob = RenderContext.BuildPositionedGlyphBlob(gids, positions, font);
                if (blob != null)
                {
                    if (fillText && fillWithPattern)
                    {
                        using var localPath = ctx.BuildGlyphIdTextPath(gids, positions, currentFont.Typeface!, font);
                        if (localPath != null && !localPath.IsEmpty)
                            localFillPatternPath!.AddPath(localPath, SKPathAddMode.Append);
                    }
                    else if (fillText)
                    {
                        // #710: fill from the outline path, not the platform
                        // glyph mask (see FillTextUsingGlyphPath).
                        using var fillGlyphPath = ctx.BuildGlyphIdTextPath(gids, positions, currentFont.Typeface!, font);
                        var blobToFill = blob;
                        ctx.FillTextUsingGlyphPath(
                            fillGlyphPath, fillPaint,
                            () => ctx.DrawCanvas.DrawText(blobToFill, 0, 0, fillPaint),
                            font, () => ctx.Placed(gids, positions, null, font));
                    }
                    if (strokeText && localStrokePatternPath != null)
                    {
                        using var localPath = ctx.BuildGlyphIdTextPath(gids, positions, currentFont.Typeface!, font);
                        if (localPath != null && !localPath.IsEmpty)
                            localStrokePatternPath.AddPath(localPath, SKPathAddMode.Append);
                    }
                    else if (strokeText && ctx.DrawCanvas.IsCollecting)
                        ctx.StrokeGlyphsOnPaper(ctx.Placed(gids, positions, null, font), font, strokePaint);
                    else if (strokeText)
                        ctx.RenderWithCurrentSoftMask(
                            () => ctx.DrawCanvas.DrawText(blob, 0, 0, strokePaint),
                            strokePaint);
                }
            }

            if (clipText)
            {
                using var localClipPath = fallbackGlyphScales != null
                    ? ctx.BuildGlyphIdTextPath(gids, positions, fallbackGlyphScales, currentFont.Typeface!, font)
                    : ctx.BuildGlyphIdTextPath(gids, positions, currentFont.Typeface!, font);
                ctx.AddPendingTextClipPath(localClipPath, x, y, drawHScale, ySign);
            }

            ctx.DrawCanvas.Restore();
            ctx.RenderTextPatternFill(
                localFillPatternPath,
                x,
                y,
                drawHScale,
                ySign);
            ctx.RenderTextPatternStroke(localStrokePatternPath, x, y, drawHScale, ySign);
        }

        localFillPatternPath?.Dispose();
        localStrokePatternPath?.Dispose();

        if (isVertical)
        {
            // Vertical: `cursor` accumulated the full downward displacement
            // (−Σ(w1y + Tc + Tw)) in device-scaled units — move the text
            // matrix down its Y basis by it. No Th in vertical mode (§9.4.4).
            ctx.AdvanceTextMatrixY(-cursor * sizeSign);
        }
        else
        {
            // Advance by the SAME cursor accumulated while positioning glyphs
            // above — Σ(/W width + Tc + single-byte-code-32 Tw) in the local
            // yScale-scaled frame — converted to the text matrix's X-basis via
            // xyRatio (X/Y aspect of a non-uniform Tm) and Th (§9.4.4:
            // tx = ((w0/1000)·Tfs + Tc + Tw)·Th). Reusing cursor instead of
            // re-summing /W widths keeps drawn glyph positions and the pen
            // advance provably in sync. #734
            // sizeSign returns the accumulated glyph-frame cursor to the text
            // matrix's frame (#970); +1 for every ordinary document.
            var width = cursor * xyRatio * sizeSign;
            width *= run.HorizontalScale;
            ctx.AdvanceTextMatrixX(width);
        }
    }
}
