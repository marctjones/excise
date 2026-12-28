using System.Text;
using Excise.Core.Content;
using Excise.Core.Fonts;
using Excise.Core.Primitives;
using Excise.Core.Text;
using Excise.Rendering.Fonts;
using Excise.Rendering.Paper;
using SkiaSharp;

namespace Excise.Rendering;

internal partial class RenderContext
{
    #region Text Rendering

    private void BeginText()
    {
        ClearPendingTextClipPath();
        _inTextBlock = true;
    }

    /// <summary>
    /// A text object a positioning or showing operator opens outside BT/ET
    /// (#1382): BT's clip bookkeeping without its matrix reset (#2125).
    /// </summary>
    private void OpenImplicitTextObject()
    {
        ClearPendingTextClipPath();
        _inTextBlock = true;
    }

    private void EndText()
    {
        ApplyPendingTextClipPath();
        _inTextBlock = false;
    }

    private void SetFont(string fontName)
    {
        // Remove leading / if present
        if (fontName.StartsWith('/'))
            fontName = fontName.Substring(1);

        _textState.FontName = fontName;

        // Try to get the font from the active resources (innermost Form
        // XObject's /Resources, falling back to the page) to determine the
        // base font and encoding.
        var fontDict = ResolveFontFromActiveResources(fontName);
        _currentFont = ResolveKeptRenderFont(fontName, fontDict);
    }

    /// <summary>
    /// <see cref="ResolveRenderFont"/> through the fonts kept across renders
    /// (#2519): a font this document already resolved, unchanged since, is
    /// reused, with its typeface, instead of being built again for every page
    /// and every <c>Tf</c>. Its font-local notes are reported once per render,
    /// as a fresh resolution reports them.
    /// </summary>
    private Fonts.ResolvedRenderFont ResolveKeptRenderFont(string fontName, Excise.Core.Primitives.PdfDictionary? fontDict)
    {
        if (fontDict == null)
            return ResolveRenderFont(fontName, fontDict);
        if (_fontsThisRender.TryGetValue(fontDict, out var font))
            return font;

        var document = _page.Document;
        if (Fonts.RenderFontCache.TryGet(document, fontDict) is { } kept)
        {
            ReportFontDiagnostics(fontName, kept.Font.Pdf.BaseFont, kept.Reported);
            _fontsThisRender[fontDict] = kept.Font;
            return kept.Font;
        }

        font = ResolveRenderFont(fontName, fontDict, out var reported);
        if (Fonts.RenderFontCache.Keep(document, fontDict, font, reported) is { } entry)
        {
            // The cache owns the typeface now (or another render's, when that
            // render kept the same font first; ours is then disposed with this
            // render's other resources as before).
            if (ReferenceEquals(entry.Font, font))
                _embeddedFonts.Remove(fontDict);
            font = entry.Font;
        }

        _fontsThisRender[fontDict] = font;
        return font;
    }

    private void ReportFontDiagnostics(string fontName, string baseFont, IReadOnlyList<string> diagnostics)
    {
        // A font-local note must reach RenderOptions.Diagnostics, otherwise
        // CLI render/export silently substitutes visibly different glyphs (#1937).
        foreach (var diagnostic in diagnostics)
            AddDiagnostic($"Font /{fontName} ({baseFont}): {diagnostic}");
    }

    /// <summary>
    /// Builds the complete resolved font state for one <c>Tf</c> operator
    /// (#513) as one immutable <see cref="Fonts.ResolvedRenderFont"/>.
    ///
    /// The ORDER below is load-bearing, not incidental: the encoding maps and
    /// the glyph widths must be there before the embedded typeface is loaded,
    /// because Type1 byte-to-glyph mapping and the CFF→OpenType wrapper (hmtx
    /// and cmap) read them. Reordering this silently breaks glyph mapping for
    /// those font classes.
    /// </summary>
    private Fonts.ResolvedRenderFont ResolveRenderFont(string fontName, Excise.Core.Primitives.PdfDictionary? fontDict)
        => ResolveRenderFont(fontName, fontDict, out _);

    private Fonts.ResolvedRenderFont ResolveRenderFont(
        string fontName,
        Excise.Core.Primitives.PdfDictionary? fontDict,
        out IReadOnlyList<string> reported)
    {
        var document = _page.Document;
        var font = PdfFontResolver.Resolve(fontName, fontDict, document);
        var encoding = FontEncodingMaps.Build(document, font);

        // Prefer a typeface loaded from the PDF's own embedded font stream;
        // without one, RenderFontBuilder picks a substitute.
        var diagnostics = new List<string>();
        var embedded = LoadEmbeddedFont(font, encoding, diagnostics);
        var resolved = RenderFontBuilder.Build(document, font, encoding, embedded, diagnostics);

        // After the build, which adds notes of its own.
        reported = diagnostics.ToArray();
        ReportFontDiagnostics(fontName, font.BaseFont, reported);
        return resolved;
    }

    private EmbeddedFont? LoadEmbeddedFont(ResolvedPdfFont font, FontEncodingMaps encoding, List<string> diagnostics)
    {
        if (font.Dictionary == null)
            return null;
        if (_embeddedFonts.TryGetValue(font.Dictionary, out var loaded))
            return loaded;

        var embedded = EmbeddedFont.Load(_page.Document, font, encoding, diagnostics);
        if (embedded != null)
            _embeddedFonts[font.Dictionary] = embedded;
        return embedded;
    }

    internal static bool IsNotdefText(char c) => c < 0x20 || c is >= '\u007F' and <= '\u009F' or '\uFFFD';

    // Resolve `dict[key]` as a dictionary, following indirect references.
    // PdfDictionary.GetDictionaryOrNull does a direct type-check and misses the
    // common case where the value is a `N 0 R` reference — most FontDescriptor,
    // /Widths, and /Encoding entries in real PDFs are stored that way.
    private Excise.Core.Primitives.PdfDictionary? ResolveDict(
        Excise.Core.Primitives.PdfDictionary dict, string key)
    {
        var obj = dict.GetOptional(key);
        if (obj == null) return null;
        var resolved = _page.Document.Resolve(obj);
        return resolved as Excise.Core.Primitives.PdfDictionary;
    }

    private Excise.Core.Primitives.PdfArray? ResolveArray(
        Excise.Core.Primitives.PdfDictionary dict, string key)
    {
        var obj = dict.GetOptional(key);
        if (obj == null) return null;
        var resolved = _page.Document.Resolve(obj);
        return resolved as Excise.Core.Primitives.PdfArray;
    }

    private bool TryGetResolvedNumber(PdfObject? obj, out double value)
    {
        value = 0;
        if (obj == null)
            return false;

        try
        {
            var resolved = _page.Document.Resolve(obj);
            return resolved.TryGetNumber(out value);
        }
        catch (Exception ex) when (Excise.Core.ExceptionPolicy.IsRecoverable(ex))
        {
            value = 0;
            return false;
        }
    }

    private bool TryGetArrayNumber(PdfArray? array, int index, out double value)
    {
        value = 0;
        return array != null &&
               index >= 0 &&
               index < array.Count &&
               TryGetResolvedNumber(array[index], out value);
    }

    private double ArrayNumberOrDefault(PdfArray? array, int index, double defaultValue = 0)
        => TryGetArrayNumber(array, index, out var value) ? value : defaultValue;

    private SKMatrix GetMatrix(PdfArray? array)
    {
        if (array == null || array.Count < 6)
            return new SKMatrix(1, 0, 0, 0, 1, 0, 0, 0, 1);

        return new SKMatrix(
            (float)ArrayNumberOrDefault(array, 0, 1),
            (float)ArrayNumberOrDefault(array, 2),
            (float)ArrayNumberOrDefault(array, 4),
            (float)ArrayNumberOrDefault(array, 1),
            (float)ArrayNumberOrDefault(array, 3, 1),
            (float)ArrayNumberOrDefault(array, 5),
            0,
            0,
            1);
    }

    // Effective font size applied to glyph drawing: raw Tf size scaled by the
    // text matrix's Y-scale (handles the common `1 Tf` + `s 0 0 s ... Tm` idiom).
    //
    // KEEPS THE SIGN OF Tf. §9.3.1 permits a negative Tf size and §9.4.4 puts
    // it straight into the text rendering matrix's scale, so a negative size
    // mirrors the glyph through the text-space origin — the text comes out
    // rotated 180°, and the pen marches leftward. Callers must be explicit
    // about which frame they are in (#970):
    //
    //   * TEXT-MATRIX frame (pen advances, TJ adjustments) — use this value
    //     SIGNED. The leftward march is the effect the spec describes.
    //   * GLYPH frame (SKFont size, cursor offsets inside the concat'd text
    //     rendering matrix) — use Math.Abs, because
    //     CreateTextRenderingMatrix already carries the sign as a basis flip.
    //     An SKFont built at a negative size draws nothing at all, which is
    //     what made pdfium's text_form_negative_fontsize.pdf come out with no
    //     page text while mutool, pdftocairo, pdftoppm and Ghostscript all
    //     drew it mirrored.
    internal float GetEffectiveFontSize() => DrawingFontSize * ComputeTextMatrixYScale();

    /// <summary>
    /// −1 when <c>Tf</c> was given a negative size, +1 otherwise. The
    /// mirroring half of a negative font size lives in
    /// <see cref="CreateTextRenderingMatrix"/>; this is what the glyph-frame
    /// call sites multiply back in when they hand a value to the text matrix.
    /// </summary>
    internal float GetFontSizeSign() => DrawingFontSize < 0f ? -1f : 1f;

    /// <summary>
    /// The text matrix's Y-axis scale magnitude -- sqrt(Tm.c^2 + Tm.d^2).
    /// Tc/Tw (character/word spacing) are already in unscaled text-space
    /// units per PDF spec 9.4.3 and must NOT be scaled by font size; they
    /// are scaled by this instead, to land in the same pre-xyRatio canvas
    /// frame effectiveSize (= FontSize * this) puts the glyph-width term in.
    /// Shared by every per-glyph cursor-advance site in this file so they
    /// can't drift from each other the way two of them once did.
    /// </summary>
    internal float ComputeTextMatrixYScale()
    {
        var c = DrawingTextMatrixC;
        var d = DrawingTextMatrixD;
        var yScale = (float)Math.Sqrt(c * c + d * d);
        return yScale < 1e-6f ? 1f : yScale;
    }

    // Horizontal-to-vertical aspect ratio of the text matrix. Most PDFs use a
    // uniform Tm (X-scale == Y-scale) so this is 1. When they don't — e.g. a
    // condensed heading like SCOTUS's `14.2001 0 0 15 ... Tm` for SUPREME COURT
    // — glyphs must render horizontally squeezed by this ratio and advance
    // must scale by this ratio too, otherwise accumulated per-glyph error
    // shows up as mid-word gaps.
    internal float GetTextMatrixXYRatio()
    {
        var a = DrawingTextMatrixA;
        var b = DrawingTextMatrixB;
        var c = DrawingTextMatrixC;
        var d = DrawingTextMatrixD;
        var xScale = (float)Math.Sqrt(a * a + b * b);
        var yScale = (float)Math.Sqrt(c * c + d * d);
        if (xScale < 1e-6f || yScale < 1e-6f) return 1f;
        return xScale / yScale;
    }

    internal SKMatrix CreateTextRenderingMatrix(float x, float y, float horizontalScale, float ySign)
    {
        var a = DrawingTextMatrixA;
        var b = DrawingTextMatrixB;
        var c = DrawingTextMatrixC;
        var d = DrawingTextMatrixD;
        var yScale = (float)Math.Sqrt(c * c + d * d);
        if (yScale < 1e-6f)
            yScale = 1f;

        // The existing draw path handles the PDF-vs-Skia vertical glyph
        // direction through ySign. Preserve that behavior by removing only
        // the Tm.d sign from the normalized text-matrix Y basis here.
        var verticalSign = d >= 0 ? 1f : -1f;
        var basisA = a / yScale;
        var basisB = b / yScale;
        var basisC = c / (yScale * verticalSign);
        var basisD = d / (yScale * verticalSign);

        // A NEGATIVE Tf SIZE MIRRORS THE GLYPH THROUGH THE TEXT-SPACE ORIGIN
        // (§9.3.1, §9.4.4: the size scales the text rendering matrix, sign
        // included). Flipping BOTH basis vectors is that point reflection —
        // the text reads rotated 180°, which is what every reference renderer
        // draws for pdfium's text_form_negative_fontsize.pdf. Carrying it here
        // rather than at each draw call means the simple, byte-cmap and CID
        // paths all inherit it, and it keeps the SKFont size positive (a
        // negative SKFont size draws nothing). #970
        var sizeSign = GetFontSizeSign();

        return new SKMatrix(
            basisA * horizontalScale * sizeSign,
            basisC * ySign * sizeSign,
            x,
            basisB * horizontalScale * sizeSign,
            basisD * ySign * sizeSign,
            y,
            0,
            0,
            1);
    }

    /// <summary>
    /// The pen origin with the text rise applied. §9.4.4 puts Trise in the text
    /// rendering matrix, <c>[Tfs·Th 0 0 Tfs 0 Trise] × Tm</c>, so the rise is a
    /// text-space offset that Tm scales: <c>(e + Ts·c, f + Ts·d)</c>, the walker's
    /// formula. Adding Ts to f in user space raised a <c>4 Ts</c> run under a
    /// 10× Tm by 4 pt where mutool, poppler and the walker raise it 40 (#2125).
    /// </summary>
    internal (float X, float Y) PenOriginWithRise() => (
        DrawingTextMatrixE + DrawingTextRise * DrawingTextMatrixC,
        DrawingTextMatrixF + DrawingTextRise * DrawingTextMatrixD);

    internal void AdvanceTextMatrixX(float distance)
    {
        // The walker already laid this string out. Drawing used those pens; the
        // renderer does not step a second text machine (#2813).
        if (_walkedGlyphOffsets != null)
            return;
        var a = DrawingTextMatrixA;
        var b = DrawingTextMatrixB;
        var xScale = (float)Math.Sqrt(a * a + b * b);
        if (xScale < 1e-6f)
        {
            _textState.TextMatrixE += distance;
            return;
        }

        _textState.TextMatrixE += distance * (a / xScale);
        _textState.TextMatrixF += distance * (b / xScale);
    }

    // Vertical-writing counterpart of AdvanceTextMatrixX: moves the pen along
    // the text matrix's normalized Y basis (c, d). Distances are already
    // scaled by effectiveSize (which carries the Tm Y scale), matching how
    // AdvanceTextMatrixX receives X-basis distances. #515
    internal void AdvanceTextMatrixY(float distance)
    {
        if (_walkedGlyphOffsets != null)
            return;
        var c = DrawingTextMatrixC;
        var d = DrawingTextMatrixD;
        var yScale = (float)Math.Sqrt(c * c + d * d);
        if (yScale < 1e-6f)
        {
            _textState.TextMatrixF += distance;
            return;
        }

        _textState.TextMatrixE += distance * (c / yScale);
        _textState.TextMatrixF += distance * (d / yScale);
    }

    /// <summary>
    /// Fallback pen for <c>'</c> and <c>"</c> when the walker laid out no run.
    /// A matched run replaces this origin in <see cref="TakeWalkedRun"/>.
    /// </summary>
    private void TextMove(double tx, double ty)
    {
        var a = DrawingTextMatrixA;
        var b = DrawingTextMatrixB;
        var c = DrawingTextMatrixC;
        var d = DrawingTextMatrixD;
        var dx = a * tx + c * ty;
        var dy = b * tx + d * ty;
        _textState.TextMatrixE = _textState.LineMatrixE + (float)dx;
        _textState.TextMatrixF = _textState.LineMatrixF + (float)dy;
        _textState.LineMatrixE = DrawingTextMatrixE;
        _textState.LineMatrixF = DrawingTextMatrixF;
    }

    private void TextNewLine() => TextMove(0, -DrawingTextLeading);

    private void ShowText(PdfString? text)
    {
        if (text == null || text.Bytes.Length == 0) return;
        ShowTextBytes(text.Bytes);
    }

    private void ShowTextBytes(byte[] bytes)
    {
        if (bytes.Length == 0) return;
        MarkClipGlyphShown();
        var outerOffsets = _walkedGlyphOffsets;
        _walkedGlyphOffsets = TakeWalkedRun(bytes.Length);
        try
        {
            if (_currentFont?.IsType3 == true)
                RenderType3Bytes(bytes);
            else if (_currentFont?.IsType0 == true)
                RenderCidBytes(bytes);
            else
                RenderText(DecodeTextBytes(bytes), bytes);
        }
        finally
        {
            _walkedGlyphOffsets = outerOffsets;
        }
    }

    /// <summary>
    /// Glyph <paramref name="index"/>'s pen in the glyph frame, where the walker put it (#2386
    /// step 4): text space x through the rendering matrix's normalised basis,
    /// <c>u = tx · |Tm y| / (Th · sign Tfs)</c>. False when the walker laid out no run for this
    /// string or laid it out with another glyph count; the caller keeps its own advance.
    /// </summary>
    internal bool TryWalkedCursor(int index, int glyphCount, float sizeSign, out float cursor)
    {
        cursor = 0f;
        var offsets = _walkedGlyphOffsets;
        var th = DrawingHorizontalScale / 100f;
        if (offsets == null || offsets.Length != glyphCount || Math.Abs(th) < 1e-6f)
            return false;
        cursor = (float)(offsets[index] * ComputeTextMatrixYScale() / (th * sizeSign));
        return true;
    }

    private void ShowTextArray(PdfArray? array)
    {
        // TJ operator: array of strings and position adjustments.
        if (array == null)
            return;

        foreach (var operand in array)
        {
            if (operand is PdfString text)
            {
                ShowText(text);
            }
            else if (operand.TryGetNumber(out var adjustment))
            {
                var effectiveSize = GetEffectiveFontSize();
                if (_currentFont?.IsType0 == true && _currentFont.CidIsVertical)
                {
                    // Vertical writing: the TJ number is subtracted from the
                    // VERTICAL coordinate (§9.4.3), with no Th. effectiveSize
                    // already carries the Tm Y scale AdvanceTextMatrixY expects.
                    var yOffset = (float)(-adjustment * effectiveSize / 1000.0);
                    AdvanceTextMatrixY(yOffset);
                }
                else
                {
                    // TJ position adjustment is in thousandths of text-space units,
                    // which map to device-space X via the text matrix's X-scale
                    // (not Y-scale). For non-uniform Tm (e.g. SCOTUS "SUPREME COURT"
                    // with 14.2001/15 ratio), using yScale instead of xScale
                    // compounds a ~6% per-glyph error into visible mid-word gaps.
                    var xyRatio = GetTextMatrixXYRatio();
                    var xOffset = (float)(-adjustment * effectiveSize / 1000.0) * xyRatio;
                    AdvanceTextMatrixX(xOffset * DrawingHorizontalScale / 100.0f);
                }
            }
        }
    }

    private void RenderText(string text, byte[]? sourceBytes = null)
        => TextRunPaint.PaintSimple(this, text, sourceBytes);

    /// <summary>
    /// Glyph ids for a simple embedded font drawn by Unicode, one per source byte, so the run
    /// can be placed at the PDF's /Widths (#2195). Null when the PDF gives no /Widths, when the
    /// decoded text is not one character per byte: those keep the whole-string draw.
    /// </summary>
    internal static ushort[]? TryGetGlyphIdsForPdfWidths(
        string text, byte[]? sourceBytes, ResolvedRenderFont currentFont, SKFont font)
    {
        if (currentFont.Widths == null || sourceBytes == null || text.Length == 0
            || text.Length != sourceBytes.Length || !currentFont.HasEmbeddedProgram)
            return null;
        // A character the typeface lacks maps to glyph 0, exactly as the whole-string draw would
        // have drawn it; only its position changes.
        var gids = font.GetGlyphs(text);
        return gids.Length == text.Length ? gids : null;
    }

    internal static bool TextRenderModeFills(int mode) => mode is 0 or 2 or 4 or 6;

    internal static bool TextRenderModeStrokes(int mode) => mode is 1 or 2 or 5 or 6;

    internal static bool TextRenderModeAddsClip(int mode) => mode is 4 or 5 or 6 or 7;

    internal static SKFont CreateTextFont(SKTypeface typeface, float size)
    {
        return new SKFont(typeface, size)
        {
            Edging = SKFontEdging.Antialias,
            Hinting = SKFontHinting.Normal,
            LinearMetrics = true,
            Subpixel = true
        };
    }

    /// <summary>
    /// The horizontal scale that draws a substitute glyph in the space the PDF gives
    /// it. A text face (#2241) maps the glyph's advance onto its /Widths entry, wider
    /// or narrower: /Widths "shall be consistent with the actual widths given in the
    /// font program" (ISO 32000-2 §9.6.2.1), so the font the PDF names fills exactly
    /// that width, and a substitute must too or a wide face such as Verdana drawn in
    /// Helvetica shows gaps inside words. MuPDF and PDFium fit the same way. A symbol
    /// face is only narrowed, by the smaller of its ink and its advance (#1502).
    /// </summary>
    internal static float SubstituteGlyphScale(float pdfWidth, float advanceWidth, float inkOrAdvanceWidth, bool fitToWidth)
    {
        if (fitToWidth && pdfWidth > 0f && advanceWidth > 0f)
            return pdfWidth / advanceWidth;
        return pdfWidth > 0f && inkOrAdvanceWidth > 0f
            ? Math.Min(1f, pdfWidth / inkOrAdvanceWidth)
            : 1f;
    }

    internal void DrawFallbackGlyph(string glyphText, float cursor, float horizontalScale, SKFont font, SKPaint paint)
    {
        if (Math.Abs(horizontalScale - 1f) < 0.001f)
        {
            _canvas.DrawText(glyphText, cursor, 0, font, paint);
            return;
        }

        _canvas.Save();
        try
        {
            _canvas.Translate(cursor, 0);
            _canvas.Scale(horizontalScale, 1);
            _canvas.DrawText(glyphText, 0, 0, font, paint);
        }
        finally
        {
            _canvas.Restore();
        }
    }

    /// <summary>
    /// Fill a text run from its glyph <b>outline path</b> instead of
    /// <c>SKCanvas.DrawText</c>. DrawText rasterizes glyph masks through
    /// the platform scaler behind Skia's glyph cache (CoreText/CoreGraphics
    /// on macOS, hinted FreeType on Linux, DirectWrite on Windows); those
    /// coverage curves are platform-dependent and measurably different
    /// from the unhinted-FreeType coverage every PDF reference renderer
    /// (mutool / pdftocairo / Ghostscript) produces. Measured on an
    /// identical embedded Type 1C outline at 10–20pt/150dpi on macOS,
    /// CoreText masks carried ~17% more ink (~+0.45px of stem width, the
    /// #710/#584 "excise text renders heavier" root cause) with
    /// Hinting=Normal, and ~11% less with Hinting=None — neither matches.
    /// Filling the outline path uses Skia's own analytic scan converter:
    /// exact area coverage of the true outline, identical on every
    /// platform, and within ~0.1% ink of mutool on the same outline.
    ///
    /// <paramref name="fallbackDraw"/> runs when the run yields no outline
    /// geometry: bitmap-only faces (e.g. color emoji) have no outlines but
    /// do render via DrawText, and an all-whitespace run is a harmless
    /// no-op either way. See issue #710.
    ///
    /// <b>Scope (#710 regression fix):</b> the outline-path fill applies to
    /// the font programs where it measurably closes the gap to the
    /// references — embedded CFF/Type1C, TrueType, OpenType, and
    /// system-substituted faces. Embedded <b>raw Type 1 (/FontFile)</b>
    /// faces keep the DrawText glyph-mask path: for those faces the
    /// platform masks already match mutool almost exactly
    /// (highlights.pdf p5 @72dpi: DrawText diffFraction 0.00067 vs
    /// DrawPath 0.0152 against mutool, with pdftocairo agreeing), while
    /// the analytic outline fill of the very same outlines lands
    /// symmetrically darker AND lighter on nearly every small-size glyph
    /// edge — a per-edge coverage disagreement, not a weight or geometry
    /// error (glyph paths are scale-invariant and identical at 9.5pt and
    /// 100pt). The #710 CFF stem-darkening mismatch that motivated the
    /// outline fill does not occur on the platform's raw-Type1 raster
    /// path, so switching those faces to DrawPath only ADDED error.
    /// Verified both ways: PdfJsFontFallbackDifferentialTests (raw Type 1
    /// vs mutool) and TextRasterInkParityTests (embedded CFF ink parity).
    /// </summary>
    internal void FillTextUsingGlyphPath(
        SKPath? glyphRunPath, SKPaint fillPaint, Action fallbackDraw, SKFont font, Func<PlacedGlyph[]> glyphs)
    {
        if (_options.OmitText)
            return;
        if (_canvas.IsCollecting)
        {
            if (!GoesOnPaperAsPicture(glyphRunPath?.Bounds ?? SKRect.Empty, fillPaint.BlendMode, fillPaint.Color.Alpha / 255f))
                _canvas.DrawGlyphs(glyphs(), font, fillPaint);
            return;
        }

        if (_currentFont?.HasRawType1Program == true)
        {
            RenderWithCurrentSoftMask(fallbackDraw, fillPaint);
            return;
        }

        if (glyphRunPath != null && !glyphRunPath.IsEmpty)
        {
            RenderWithCurrentSoftMask(() => _canvas.DrawPath(glyphRunPath, fillPaint), fillPaint);
            return;
        }

        RenderWithCurrentSoftMask(fallbackDraw, fillPaint);
    }

    /// <summary>
    /// Outline-path equivalent of <see cref="DrawFallbackGlyph"/> for fill
    /// mode (see <see cref="FillTextUsingGlyphPath"/> for why fills avoid
    /// DrawText). Returns the glyph positioned at <paramref name="cursor"/>
    /// with the fallback horizontal squeeze applied, or null when the glyph
    /// has no outline (bitmap-only face) and the caller must fall back to
    /// <see cref="DrawFallbackGlyph"/>.
    /// </summary>
    internal SKPath? BuildScaledGlyphPath(SKFont font, SKTypeface typeface, string glyphText, float cursor, float horizontalScale)
    {
        var glyphPath = GetCachedGlyphOutline(font, typeface, glyphText);
        if (glyphPath == null || glyphPath.IsEmpty)
            return null;

        // Two-arg Transform reads the cached outline and writes a fresh path;
        // the cached path is never mutated (#598).
        var positioned = new SKPath();
        var glyphMatrix = new SKMatrix(
            horizontalScale, 0, cursor,
            0, 1, 0,
            0, 0, 1);
        glyphPath.Transform(glyphMatrix, positioned);
        return positioned;
    }

    /// <summary>
    /// Return the UNPOSITIONED glyph outline for <paramref name="glyphText"/>
    /// at the current font size, reusing a cached <see cref="SKPath"/> when the
    /// same (typeface, size, text) has been tessellated before on this page
    /// (#598). The returned path is owned by the per-page resource scope;
    /// callers must treat it as
    /// immutable and only ever use the two-arg <c>Transform(matrix, dest)</c>
    /// or <c>dest.AddPath(cached)</c> forms, never an in-place transform. May
    /// be null (whitespace / bitmap-only faces), matching SKFont.GetTextPath.
    /// </summary>
    internal SKPath? GetCachedGlyphOutline(SKFont font, SKTypeface typeface, string glyphText)
    {
        var sizeBits = BitConverter.SingleToInt32Bits(font.Size);
        if (_resourceScope.TryGetGlyphOutline(typeface, sizeBits, glyphText, out var cached))
        {
            GlyphOutlineCacheHits++;
            return cached;
        }

        GlyphOutlineCacheMisses++;
        var path = font.GetTextPath(glyphText, SKPoint.Empty);
        _resourceScope.CacheGlyphOutline(typeface, sizeBits, glyphText, path);
        return path;
    }

    internal SKPaint CreateTextPaint(SKPaintStyle style, SKColor color, float alpha)
    {
        var paint = new SKPaint
        {
            Style = style,
            Color = color.WithAlpha((byte)Math.Clamp(alpha * 255, 0, 255)),
            BlendMode = CurrentBlendMode,
            IsAntialias = _options.AntiAlias
        };

        if (style == SKPaintStyle.Stroke)
        {
            paint.StrokeWidth = (float)CurrentLineWidth;
            paint.StrokeCap = CurrentLineCap switch
            {
                1 => SKStrokeCap.Round,
                2 => SKStrokeCap.Square,
                _ => SKStrokeCap.Butt
            };
            paint.StrokeJoin = CurrentLineJoin switch
            {
                1 => SKStrokeJoin.Round,
                2 => SKStrokeJoin.Bevel,
                _ => SKStrokeJoin.Miter
            };
            paint.StrokeMiter = CurrentMiterLimit;
        }

        return paint;
    }

    internal void RenderTextPatternFill(SKPath? localTextPath, float x, float y, float horizontalScale, float ySign)
    {
        if (localTextPath == null || localTextPath.IsEmpty || CurrentFillPatternName == null)
            return;

        using var textPath = new SKPath();
        var textMatrix = CreateTextRenderingMatrix(x, y, horizontalScale, ySign);
        localTextPath.Transform(textMatrix, textPath);
        RenderFillPattern(textPath);
    }

    /// <summary>
    /// Text render modes 1, 2, 5 and 6 under a <c>/Pattern</c> stroking colour (#2229). The
    /// glyph outlines are taken to user space first, so the line width applies there as for
    /// any stroke (§9.3.6), then stroked through the pattern.
    /// </summary>
    internal void RenderTextPatternStroke(SKPath? localTextPath, float x, float y, float horizontalScale, float ySign)
    {
        if (localTextPath == null || localTextPath.IsEmpty || CurrentStrokePatternName == null)
            return;

        using var textPath = new SKPath();
        var textMatrix = CreateTextRenderingMatrix(x, y, horizontalScale, ySign);
        localTextPath.Transform(textMatrix, textPath);
        RenderStrokePattern(textPath);
    }

    internal static void AddScaledGlyphPath(SKPath? destination, SKPath? glyphPath, float cursor, float horizontalScale)
    {
        if (destination == null || glyphPath == null || glyphPath.IsEmpty)
            return;

        using var transformedGlyphPath = new SKPath();
        var glyphMatrix = new SKMatrix(
            horizontalScale, 0, cursor,
            0, 1, 0,
            0, 0, 1);
        glyphPath.Transform(glyphMatrix, transformedGlyphPath);
        destination.AddPath(transformedGlyphPath, SKPathAddMode.Append);
    }

    internal void AddPendingTextClipPath(SKPath? localPath, float x, float y, float horizontalScale, float scaleY)
    {
        if (localPath == null || localPath.IsEmpty)
            return;

        var matrix = CreateTextRenderingMatrix(x, y, horizontalScale, scaleY);
        using var transformed = new SKPath();
        localPath.Transform(matrix, transformed);
        if (transformed.IsEmpty)
            return;

        _pendingTextClipPath ??= new SKPath();
        _pendingTextClipPath.AddPath(transformed, SKPathAddMode.Append);
    }

    /// <summary>
    /// A clip-mode text object that showed a glyph clips to the union of its outlines, even when
    /// every outline is empty (a space), and that clips everything away (ISO 32000-2 §9.3.6, #2427).
    /// The pending path exists from the first shown glyph on, so an empty path at ET means "glyphs
    /// shown, no outline", while no path means "nothing shown", which leaves the clip alone.
    /// </summary>
    private void MarkClipGlyphShown()
    {
        if (_inTextBlock && TextRenderModeAddsClip(DrawingRenderMode)
            && !IsOptionalContentSuppressed && !_type3ClipOnlyPass)
            _pendingTextClipPath ??= new SKPath();
    }

    private void ApplyPendingTextClipPath()
    {
        if (_pendingTextClipPath == null)
            return;

        using var clipPath = _pendingTextClipPath;
        _pendingTextClipPath = null;
        if (clipPath.IsEmpty)
        {
            _canvas.ClipRect(SKRect.Empty);
            return;
        }

        clipPath.FillType = SKPathFillType.Winding;
        _canvas.ClipPath(clipPath, SKClipOperation.Intersect, _options.AntiAlias);
    }

    private void ClearPendingTextClipPath()
    {
        _pendingTextClipPath?.Dispose();
        _pendingTextClipPath = null;
    }

    /// <summary>
    /// Glyph-ID counterpart of <see cref="GetCachedGlyphOutline"/> (#598):
    /// returns the UNPOSITIONED outline for a single glyph ID at the current
    /// font size, reusing a cached <see cref="SKPath"/> across the page. The
    /// returned path is owned by the per-page resource scope and must
    /// be treated as immutable — callers only ever use the offset/scale
    /// <c>AddPath</c> or two-arg <c>Transform</c> forms. May be null for glyphs
    /// with no outline, matching SKFont.GetGlyphPath.
    /// </summary>
    internal SKPath? GetCachedGlyphOutlineById(SKFont font, SKTypeface typeface, ushort gid)
    {
        var sizeBits = BitConverter.SingleToInt32Bits(font.Size);
        if (_resourceScope.TryGetGlyphOutlineById(typeface, sizeBits, gid, out var cached))
        {
            GlyphOutlineCacheHits++;
            return cached;
        }

        GlyphOutlineCacheMisses++;
        var path = font.GetGlyphPath(gid);
        _resourceScope.CacheGlyphOutlineById(typeface, sizeBits, gid, path);
        return path;
    }

    internal SKPath BuildGlyphIdTextPath(ushort[] gids, SKTypeface typeface, SKFont font, SKPaint measurePaint)
    {
        var path = new SKPath();
        if (gids.Length == 0)
            return path;

        var widths = font.GetGlyphWidths(new ReadOnlySpan<ushort>(gids), measurePaint);
        float cursor = 0f;
        for (int i = 0; i < gids.Length; i++)
        {
            var glyphPath = GetCachedGlyphOutlineById(font, typeface, gids[i]);
            if (glyphPath != null && !glyphPath.IsEmpty)
                path.AddPath(glyphPath, cursor, 0, SKPathAddMode.Append);
            if (i < widths.Length)
                cursor += widths[i];
        }

        return path;
    }

    internal SKPath BuildGlyphIdTextPath(ushort[] gids, SKPoint[] positions, SKTypeface typeface, SKFont font)
    {
        var path = new SKPath();
        var count = Math.Min(gids.Length, positions.Length);
        for (int i = 0; i < count; i++)
        {
            var glyphPath = GetCachedGlyphOutlineById(font, typeface, gids[i]);
            if (glyphPath != null && !glyphPath.IsEmpty)
                path.AddPath(glyphPath, positions[i].X, positions[i].Y, SKPathAddMode.Append);
        }

        return path;
    }

    internal SKPath BuildGlyphIdTextPath(ushort[] gids, SKPoint[] positions, float[] horizontalScales, SKTypeface typeface, SKFont font)
    {
        var path = new SKPath();
        var count = Math.Min(Math.Min(gids.Length, positions.Length), horizontalScales.Length);
        for (int i = 0; i < count; i++)
        {
            var glyphPath = GetCachedGlyphOutlineById(font, typeface, gids[i]);
            if (glyphPath == null || glyphPath.IsEmpty)
                continue;

            var scale = horizontalScales[i];
            if (Math.Abs(scale - 1f) < 0.001f)
            {
                path.AddPath(glyphPath, positions[i].X, positions[i].Y, SKPathAddMode.Append);
                continue;
            }

            using var transformedGlyphPath = new SKPath();
            var glyphMatrix = new SKMatrix(
                scale, 0, positions[i].X,
                0, 1, positions[i].Y,
                0, 0, 1);
            glyphPath.Transform(glyphMatrix, transformedGlyphPath);
            path.AddPath(transformedGlyphPath, SKPathAddMode.Append);
        }

        return path;
    }

    internal void DrawPositionedGlyphIds(ushort[] gids, SKPoint[] positions, float[] horizontalScales, SKFont font, SKPaint paint)
    {
        var count = Math.Min(Math.Min(gids.Length, positions.Length), horizontalScales.Length);
        for (int i = 0; i < count; i++)
        {
            using var blob = BuildGlyphBlob(new[] { gids[i] }, font);
            if (blob == null)
                continue;

            var scale = horizontalScales[i];
            if (Math.Abs(scale - 1f) < 0.001f)
            {
                _canvas.DrawText(blob, positions[i].X, positions[i].Y, paint);
                continue;
            }

            _canvas.Save();
            try
            {
                _canvas.Translate(positions[i].X, positions[i].Y);
                _canvas.Scale(scale, 1);
                _canvas.DrawText(blob, 0, 0, paint);
            }
            finally
            {
                _canvas.Restore();
            }
        }
    }

    /// <summary>
    /// Total advance for <paramref name="bytes"/> in the current simple
    /// font, expressed as a fraction of the font's em (multiply by font
    /// size to get points). Indexes <c>_currentFont.Widths</c> by
    /// (byte − FirstChar); falls back to /MissingWidth or 0 for codes
    /// outside the table.
    /// </summary>
    internal float SumPdfWidths(byte[] bytes)
    {
        var widths = _currentFont?.Widths;
        if (widths == null || widths.Length == 0) return 0f;
        float total = 0f;
        int firstChar = _currentFont!.FirstChar;
        float missingWidth = _currentFont.MissingWidth;
        for (int i = 0; i < bytes.Length; i++)
        {
            int idx = bytes[i] - firstChar;
            float w = idx >= 0 && idx < widths.Length
                ? widths[idx]
                : missingWidth;
            // PDF /Widths are in 1/1000 of em.
            total += w / 1000f;
        }
        return total;
    }

    // Map PDF byte codes through the format-0 cmap into glyph IDs.
    // Used for simple fonts whose embedded typeface has only a
    // format-0 cmap; the byte→glyph map was parsed once at
    // typeface-load time. SkiaSharp 3 routes glyph IDs through
    // SKTextBlob (BuildGlyphBlob below) — the v2 byte-array
    // SKTextEncoding.GlyphId path was removed.
    internal static ushort[] BuildGlyphIds(byte[] sourceBytes, ushort[] byteToGlyph)
    {
        var gids = new ushort[sourceBytes.Length];
        for (int i = 0; i < sourceBytes.Length; i++)
            gids[i] = byteToGlyph[sourceBytes[i]];
        return gids;
    }

    /// <summary>
    /// Wrap a glyph-id array in an <see cref="SKTextBlob"/> for
    /// dispatch through <see cref="SKCanvas.DrawText(SKTextBlob,float,float,SKPaint)"/>.
    /// SkiaSharp 3 dropped <c>SKCanvas.DrawText(byte[], …)</c>, and
    /// <see cref="SKTextBlob.Create"/> has no <c>ReadOnlySpan&lt;ushort&gt;</c>
    /// overload — only <c>SKTextBlobBuilder.AddRun</c> takes glyph IDs.
    /// Origin (0, 0) since the caller has already concatenated the
    /// right Translate/Scale onto the canvas; per-glyph advance comes
    /// from the font's hmtx via the run's default positioning.
    /// </summary>
    internal static SKTextBlob? BuildGlyphBlob(ushort[] gids, SKFont font)
    {
        if (gids.Length == 0) return null;
        using var builder = new SKTextBlobBuilder();
        builder.AddRun(new ReadOnlySpan<ushort>(gids), font, SKPoint.Empty);
        return builder.Build();
    }

    internal static SKTextBlob? BuildPositionedGlyphBlob(ushort[] gids, SKPoint[] positions, SKFont font)
    {
        if (gids.Length == 0) return null;
        var count = Math.Min(gids.Length, positions.Length);
        if (count == 0) return null;
        using var builder = new SKTextBlobBuilder();
        builder.AddPositionedRun(
            new ReadOnlySpan<ushort>(gids, 0, count),
            font,
            new ReadOnlySpan<SKPoint>(positions, 0, count));
        return builder.Build();
    }

    private void RenderType3Bytes(byte[] bytes)
    {
        if (!_inTextBlock || _currentFont?.Dictionary == null || bytes.Length == 0)
            return;
        var fontDict = _currentFont.Dictionary;

        var charProcs = ResolveDict(fontDict, "CharProcs");
        var fontResources = ResolveDict(fontDict, "Resources");
        var fontMatrix = GetType3FontMatrix(fontDict);
        // A clip-only pass for an OUTER Type 3 glyph suppresses nested glyph
        // painting the same way hidden optional content does.
        var visible = !IsOptionalContentSuppressed && !_type3ClipOnlyPass;
        var canPaint = visible && DrawingRenderMode is not (3 or 7);
        // Clipping text render modes (Tr 4-7) add the glyph's painted shape
        // to the text object's accumulated clip (#514). Tr 7 collects the
        // clip without painting; Tr 4-6 paint AND collect in one execution.
        var collectClip = visible && TextRenderModeAddsClip(DrawingRenderMode);
        var cursorTextUnits = 0f;
        var glyphUnits = 0f;
        var spacingUnits = 0f;
        var th = DrawingHorizontalScale / 100.0f;

        foreach (var code in bytes)
        {
            // Resolve the CharProc even when not painting (Tr 3 invisible
            // text, hidden optional content): its leading d0/d1 operator is
            // the metrics fallback when /Widths does not cover the code, and
            // invisible text still advances the text matrix.
            PdfStream? charProc = null;
            if (charProcs != null && TryResolveType3CharProc(charProcs, code, out var resolved))
                charProc = resolved;

            if ((canPaint || collectClip) && charProc != null)
                RenderType3Glyph(charProc, fontResources, fontMatrix, cursorTextUnits, th,
                    paint: canPaint, collectClip: collectClip);

            // §9.4.4: tx = ((w0 - Tj/1000) * Tfs + Tc + Tw) * Th. The glyph
            // width scales with the font size; Tc and Tw are unscaled text
            // space units and must not be. cursorTextUnits is in the glyph
            // frame, which RenderType3Glyph scales by Tfs, so the spacing
            // enters it divided by Tfs (#2206).
            var spacing = DrawingCharSpacing;
            if (code == 0x20)
                spacing += DrawingWordSpacing;
            glyphUnits += GetType3TextSpaceAdvance(code, charProc, fontMatrix);
            spacingUnits += spacing;
            cursorTextUnits = Math.Abs(DrawingFontSize) > 1e-9f
                ? glyphUnits + spacingUnits / DrawingFontSize
                : glyphUnits;
        }

        var width = (glyphUnits * DrawingFontSize + spacingUnits)
            * ComputeTextMatrixYScale() * GetTextMatrixXYRatio() * th;
        AdvanceTextMatrixX(width);
    }

    private bool TryResolveType3CharProc(
        Excise.Core.Primitives.PdfDictionary charProcs,
        byte code,
        out Excise.Core.Primitives.PdfStream charProc)
    {
        charProc = null!;
        var glyphName = GetGlyphNameForCode(code);
        if (string.IsNullOrEmpty(glyphName))
            return false;

        var charProcObj = charProcs.GetOptional(glyphName);
        if (charProcObj == null)
            return false;

        if (_page.Document.Resolve(charProcObj) is not Excise.Core.Primitives.PdfStream stream)
            return false;

        charProc = stream;
        return true;
    }

    private string? GetGlyphNameForCode(byte code)
    {
        var glyphName = _currentFont?.CodeToGlyphName?[code];
        if (!string.IsNullOrEmpty(glyphName))
            return glyphName;

        var unicode = FontEncodingMaps.GetUnicodeForCode(code, _currentFont?.CodeToUnicode, _currentFont?.EncodingName ?? "WinAnsiEncoding");
        return unicode != '\0' && AdobeGlyphList.TryGetName(unicode, out var name)
            ? name
            : null;
    }

    // Applies the glyph bounding box declared by a d1 operator as a clip on
    // the glyph description (ISO 32000-1 §9.6.5, Table 113: wx wy llx lly urx
    // ury d1). The declared box must enclose the entire glyph — marks outside
    // it are undefined, and reference renderers (poppler, Ghostscript's glyph
    // cache) clip to it. An all-zero box declares no bounds, so no clip is
    // applied. Runs inside RenderType3Glyph's canvas save, so the clip cannot
    // outlive the glyph; applied before any q in the CharProc, so an interior
    // Q cannot pop it either.
    private void ApplyType3GlyphBBoxClip(ContentOperator op)
    {
        var operands = op.ExecutedOperands;
        if (operands.Count < 6)
            return;

        var llx = (float)Number(operands, 2);
        var lly = (float)Number(operands, 3);
        var urx = (float)Number(operands, 4);
        var ury = (float)Number(operands, 5);
        if (llx == 0f && lly == 0f && urx == 0f && ury == 0f)
            return;

        var rect = new SKRect(
            Math.Min(llx, urx),
            Math.Min(lly, ury),
            Math.Max(llx, urx),
            Math.Max(lly, ury));
        if (rect.Width <= 0f || rect.Height <= 0f)
            return;

        _canvas.ClipRect(rect);
    }

    private SKMatrix GetType3FontMatrix(Excise.Core.Primitives.PdfDictionary fontDict)
    {
        var matrixArray = ResolveArray(fontDict, "FontMatrix");
        return matrixArray != null && matrixArray.Count >= 6
            ? GetMatrix(matrixArray)
            : new SKMatrix(0.001f, 0, 0, 0, 0.001f, 0, 0, 0, 1);
    }

    // Advance width for one Type 3 glyph, in text-space units. The width
    // source follows ISO 32000-1 §9.6.5: the font dictionary's /Widths entry
    // shall be used when it covers the code (it overrides d0/d1 when the two
    // are inconsistent); otherwise the wx operand declared by the CharProc's
    // leading d0/d1 operator is the glyph's horizontal displacement. Both are
    // glyph-space values mapped to text space through /FontMatrix.
    private float GetType3TextSpaceAdvance(byte code, PdfStream? charProc, SKMatrix fontMatrix)
    {
        float rawWidth;
        var widths = _currentFont?.Widths;
        var index = code - (_currentFont?.FirstChar ?? 0);
        // §9.2.4: a font WITH /Widths gives a code outside it /MissingWidth (default 0), as
        // the walker does and as mutool and pdftocairo draw (Ghostscript takes the d0/d1 wx,
        // #2434). Only a font with no /Widths at all, where the references disagree, falls
        // back to the glyph's declared wx.
        if (widths is { Length: > 0 })
            rawWidth = index >= 0 && index < widths.Length ? widths[index] : _currentFont?.MissingWidth ?? 0f;
        else if (charProc != null && PeekType3CharProcWx(charProc) is { } wx)
            rawWidth = wx;
        else
            rawWidth = _currentFont?.MissingWidth ?? 0f;

        return MapType3GlyphSpaceAdvance(rawWidth, fontMatrix);
    }

    // Maps a glyph-space horizontal displacement to text space via the Type 3
    // /FontMatrix (ISO 32000-1 §9.2.4, §9.6.5). Horizontal writing advances
    // by the x-component of the mapped displacement vector — using ScaleX
    // alone substitutes a bogus 1/1000 scale when the matrix is rotated
    // (ScaleX == 0), separating glyphs that should stack. The 1/1000 default
    // is kept only for a fully degenerate (all-zero) matrix.
    private static float MapType3GlyphSpaceAdvance(float rawWidth, SKMatrix fontMatrix)
    {
        if (IsDegenerateFontMatrix(fontMatrix))
            return rawWidth * 0.001f;
        return fontMatrix.MapVector(rawWidth, 0f).X;
    }

    private static bool IsDegenerateFontMatrix(SKMatrix m) =>
        Math.Abs(m.ScaleX) < 1e-9f && Math.Abs(m.SkewY) < 1e-9f &&
        Math.Abs(m.SkewX) < 1e-9f && Math.Abs(m.ScaleY) < 1e-9f;

    // Peeks the wx metric declared by a CharProc's leading d0/d1 operator
    // (ISO 32000-1 §9.6.5 requires d0 or d1 to be the FIRST operator of a
    // glyph description). Used as the advance fallback when /Widths does not
    // cover a code; cached per stream so each CharProc is scanned once.
    private float? PeekType3CharProcWx(PdfStream charProc)
    {
        if (_type3CharProcWx.TryGetValue(charProc, out var cached))
            return cached;

        var leading = Excise.Core.Fonts.Type3GlyphWidths.LeadingWx(charProc, _page, _cancellationToken);
        float? wx = leading is { } value ? (float)value : null;

        _type3CharProcWx[charProc] = wx;
        return wx;
    }

    private void RenderType3Glyph(
        Excise.Core.Primitives.PdfStream charProc,
        Excise.Core.Primitives.PdfDictionary? fontResources,
        SKMatrix fontMatrix,
        float cursorTextUnits,
        float horizontalScale,
        bool paint = true,
        bool collectClip = false)
    {
        if (_options.OmitText && !collectClip)
            return;
        if (!_type3GlyphStack.Add(charProc))
            return;

        var savedCanvasCount = _canvas.SaveCount;
        var savedStateStack = SnapshotGraphicsStateStack();
        var savedStackFloor = EnterNestedStateStackFloor();
        var savedState = _state.Clone();
        var savedTextState = _textState.Clone();
        var savedFont = _currentFont;
        var savedInTextBlock = _inTextBlock;
        var savedCurrentPath = _currentPath;
        var savedPendingClipEvenOdd = _pendingClipEvenOdd;
        var savedPendingTextClipPath = _pendingTextClipPath;
        var savedColorLocked = _type3GlyphColorLocked;
        var savedClipCollector = _type3ClipCollector;
        var savedClipOnlyPass = _type3ClipOnlyPass;

        // Clipping text render modes (Tr 4-7, #514): collect the DEVICE-space
        // coverage the CharProc paints, then fold it into the text object's
        // pending clip after every piece of glyph state has been restored.
        // Device space is the one frame indifferent to the glyph's internal
        // q/Q/cm churn, and mapping it back through the post-restore CTM
        // lands the shape in exactly the space AddPendingTextClipPath uses
        // for simple-font glyphs.
        var ownClipCollector = collectClip ? new SKPath() : null;
        if (ownClipCollector != null)
        {
            _type3ClipCollector = ownClipCollector;
            _type3ClipOnlyPass = !paint;
        }

        _currentPath = null;
        _pendingClipEvenOdd = null;
        _pendingTextClipPath = null;
        _inTextBlock = false;
        // Each glyph starts colored; its own d1 operator (if present) re-locks.
        _type3GlyphColorLocked = false;
        _canvas.Save();
        _resourcesStack.Push(fontResources);

        try
        {
            var (riseX, riseY) = PenOriginWithRise();
            var textMatrix = new SKMatrix(
                DrawingTextMatrixA,
                DrawingTextMatrixC,
                riseX,
                DrawingTextMatrixB,
                DrawingTextMatrixD,
                riseY,
                0,
                0,
                1);
            _canvas.Concat(in textMatrix);
            _canvas.Scale(DrawingFontSize * horizontalScale, DrawingFontSize);
            _canvas.Translate(cursorTextUnits, 0);
            _canvas.Concat(in fontMatrix);

            AsGlyphMarks(() => ExecuteType3CharProc(
                charProc.DecodedDataOrEmpty, cursorTextUnits * DrawingFontSize * horizontalScale));
        }
        finally
        {
            _currentPath?.Dispose();
            _pendingTextClipPath?.Dispose();
            RestoreGraphicsStateStack(savedStateStack);
            _stateStackFloor = savedStackFloor;
            _state = savedState;
            _textState = savedTextState;
            _currentFont = savedFont;
            _inTextBlock = savedInTextBlock;
            _currentPath = savedCurrentPath;
            _pendingClipEvenOdd = savedPendingClipEvenOdd;
            _pendingTextClipPath = savedPendingTextClipPath;
            _type3GlyphColorLocked = savedColorLocked;
            _type3ClipCollector = savedClipCollector;
            _type3ClipOnlyPass = savedClipOnlyPass;
            _resourcesStack.Pop();
            _canvas.RestoreToCount(savedCanvasCount);
            _type3GlyphStack.Remove(charProc);

            if (ownClipCollector != null)
            {
                AppendType3ClipContribution(ownClipCollector);
                ownClipCollector.Dispose();
            }
        }
    }

    /// <summary>
    /// Run a glyph procedure as walked content (#2386 step 5): the walker enters it with
    /// <see cref="ContentStreamWalker.EnterType3Glyph"/> at the pen the renderer draws the
    /// glyph at, <paramref name="penTextX"/> text space units along the text matrix's x axis
    /// from its origin. The walker laid out the whole string before the renderer draws, so
    /// its text matrix stands past the last glyph: an outer frame keeps that state while
    /// <c>Tm</c> puts the walker back at this glyph's pen, and restores it afterwards.
    /// ExecuteWalkedNested keeps the show's walked runs and its place in them across text
    /// the glyph procedure shows.
    /// </summary>
    private void ExecuteType3CharProc(byte[] charProc, float penTextX)
    {
        var walker = RequireWalker();

        var afterString = walker.EnterNested(resources: null, matrix: null, fromIdentityCtm: false, startsStream: false);
        try
        {
            var a = DrawingTextMatrixA;
            var b = DrawingTextMatrixB;
            var sink = new PositionOnlySink();
            walker.Execute(new ContentOperator("Tm",
            [
                new PdfReal(a), new PdfReal(b),
                new PdfReal(DrawingTextMatrixC), new PdfReal(DrawingTextMatrixD),
                new PdfReal(DrawingTextMatrixE + penTextX * a),
                new PdfReal(DrawingTextMatrixF + penTextX * b),
            ]), ref sink);
            ExecuteWalkedNested(charProc, w => w.EnterType3Glyph());
        }
        finally
        {
            walker.ExitNested(afterString);
        }
    }

    // Folds one Type 3 glyph's collected device-space coverage into the text
    // object's pending clip. Runs AFTER the glyph's canvas save has been
    // restored, so _canvas.TotalMatrix is the same user space in which
    // AddPendingTextClipPath expresses simple-font clip glyphs — the space
    // ApplyPendingTextClipPath clips at ET.
    private void AppendType3ClipContribution(SKPath deviceSpaceCoverage)
    {
        if (deviceSpaceCoverage.IsEmpty || !_canvas.TotalMatrix.TryInvert(out var deviceToUser))
            return;

        using var userSpace = new SKPath();
        deviceSpaceCoverage.Transform(deviceToUser, userSpace);
        if (userSpace.IsEmpty)
            return;

        _pendingTextClipPath ??= new SKPath();
        _pendingTextClipPath.AddPath(userSpace, SKPathAddMode.Append);
    }

    // Type0 rendering path. Content-stream bytes are character codes; the
    // active Encoding CMap maps them to CIDs. Identity-H/Identity-V are the
    // common 2-byte no-op maps, while embedded CMap streams can remap retained
    // Unicode-ish codes onto the descendant font's CID/glyph space.
    private void RenderCidBytes(byte[] bytes)
        => TextRunPaint.PaintCid(this, bytes);

    private static int[] DecodeIdentityCidBytes(byte[] bytes)
    {
        var count = bytes.Length / 2;
        if (count == 0)
            return Array.Empty<int>();

        var cids = new int[count];
        for (var i = 0; i < count; i++)
            cids[i] = (bytes[i * 2] << 8) | bytes[i * 2 + 1];
        return cids;
    }

    private static IReadOnlyList<(int Code, int Cid, int ByteLength)> DecodeIdentityCidBytesDetailed(byte[] bytes)
    {
        var count = bytes.Length / 2;
        if (count == 0)
            return Array.Empty<(int, int, int)>();

        var decoded = new (int Code, int Cid, int ByteLength)[count];
        for (var i = 0; i < count; i++)
        {
            var code = (bytes[i * 2] << 8) | bytes[i * 2 + 1];
            decoded[i] = (code, code, 2);
        }
        return decoded;
    }

    private static ushort ToGlyphId(int cid)
        => cid is >= 0 and <= ushort.MaxValue ? (ushort)cid : (ushort)0;

    internal float GetCidWidthThousandths(int cid)
        => (float)(_currentFont?.CidMetrics?.GetWidth(cid)
            ?? Excise.Core.Fonts.CidFontWidths.SpecDefaultWidth);

    // Vertical metrics for a CID (§9.7.4.3): the /W2 entry, else the spec
    // defaults — w1y from /DW2 (default −1000, down the page) and position
    // vector v = (w0/2, DW2[0]). #515
    internal Excise.Core.Fonts.CidVerticalMetrics GetCidVerticalMetrics(int cid)
        => _currentFont?.CidMetrics?.GetVerticalMetrics(cid)
            ?? new Excise.Core.Fonts.CidVerticalMetrics(
                Excise.Core.Fonts.CidFontWidths.SpecDefaultVerticalDisplacement,
                GetCidWidthThousandths(cid) / 2.0,
                Excise.Core.Fonts.CidFontWidths.SpecDefaultVerticalOriginY);

    private string DecodeTextBytes(byte[] bytes)
    {
        // If the current font has an /Encoding dictionary, use the
        // /BaseEncoding + /Differences-derived map. Without this, embedded
        // subset fonts (which remap codes like 3 → "N", 4 → "A" via
        // /Differences) decode as control characters and render invisibly.
        // No font set yet (no Tf seen) defaults to WinAnsiEncoding.
        var codeToUnicode = _currentFont?.CodeToUnicode;
        var encodingName = _currentFont?.EncodingName ?? "WinAnsiEncoding";

        // A /Differences map and ZapfDingbats leave codes unmapped ('\0'), and
        // those are dropped; WinAnsi and MacRoman map every byte, 0 included.
        var dropUnmapped = codeToUnicode != null || encodingName == "ZapfDingbatsEncoding";
        var sb = new StringBuilder(bytes.Length);
        foreach (var b in bytes)
        {
            var c = FontEncodingMaps.GetUnicodeForCode(b, codeToUnicode, encodingName);
            if (c != '\0' || !dropUnmapped) sb.Append(c);
        }
        return sb.ToString();
    }

    #endregion
}
