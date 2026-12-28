using System.Text;
using Excise.Core;
using Excise.Core.Content;
using Excise.Core.Document;
using Excise.Core.Primitives;
using Excise.Rendering.Annotations;
using SkiaSharp;
using static Excise.Rendering.Annotations.AnnotationTextLayout;

namespace Excise.Rendering;

internal partial class RenderContext : IAnnotationText
{
    private AnnotationPainter? _annotationPainter;

    private AnnotationPainter AnnotationPainter
        => _annotationPainter ??= new AnnotationPainter(_canvas, _page.Document, _options, text: this);

    private AcroFormAppearanceDefaults? _acroFormDefaults;

    private AcroFormAppearanceDefaults AcroFormDefaults
        => _acroFormDefaults ??= new AcroFormAppearanceDefaults(_page.Document);

    // The walker every supplied appearance stream on the page runs through (#2386 step 5),
    // as TextExtractor walks them. Nothing executes in its base frame, so its CTM stays the
    // identity and each appearance enters from it, unrelated to whatever CTM the page's
    // content left: the walker's fromIdentityCtm.
    private ContentStreamWalker? _annotationWalker;

    /// <summary>
    /// Render every visible annotation on the page on top of the main
    /// content. Each annotation's <c>/AP /N</c> stream is a Form XObject
    /// in the appearance's own coordinate space; we compute the matrix
    /// that maps its <c>/BBox</c> (transformed by /Matrix) onto the
    /// annotation's <c>/Rect</c> per ISO 32000-2 §12.5.5, then dispatch
    /// the appearance through the existing Form XObject pipeline.
    /// Annotations without an /AP entry are skipped — synthesizing a
    /// default appearance from /Subtype-specific properties (sticky-note
    /// icon, link rectangles, etc.) is handled separately, if at all.
    /// </summary>
    private void RenderAnnotations()
    {
        IReadOnlyList<PdfAnnotation> annots;
        try { annots = _page.GetAnnotations(); }
        catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex)) { return; }
        var selections = AnnotationAppearancePolicy.SelectVisibleAnnotations(
            annots,
            _options,
            _options.Diagnostics);
        foreach (var selection in selections)
        {
            var annot = selection.Annotation;
            // §12.5.3 NoZoom/NoRotate (always for a Text note, §12.5.6.4, #2505): the appearance
            // keeps its on-screen size and stays upright, pivoting on the /Rect's upper-left corner.
            var pinned = PinToUpperLeftCorner(annot);
            try
            {
                RenderAnnotation(selection, annot);
            }
            finally
            {
                if (pinned)
                    _canvas.Restore();
            }
        }
    }

    /// <summary>
    /// Undo the page's rotation and the viewer's magnification about the annotation's
    /// /Rect upper-left corner, for a NoRotate or NoZoom appearance (§12.5.3 Table 167). The
    /// canvas here is default user space with /Rotate already applied. Returns whether the
    /// canvas was saved, so the caller restores it.
    /// </summary>
    private bool PinToUpperLeftCorner(PdfAnnotation annot)
    {
        var rotation = annot.IsNoRotate ? ((_page.Rotation % 360) + 360) % 360 : 0;
        var scale = annot.IsNoZoom && _options.AnnotationMagnification is > 0
            ? (float)(1 / _options.AnnotationMagnification.Value)
            : 1f;
        if (rotation == 0 && scale == 1f)
            return false;

        var r = annot.Rect.Normalize();
        float left = (float)r.Left, top = (float)r.Top;
        _canvas.Save();
        if (rotation != 0)
            _canvas.RotateDegrees(rotation, left, top);
        if (scale != 1f)
            _canvas.Scale(scale, scale, left, top);
        return true;
    }

    private void RenderAnnotation(
        AnnotationRenderSelection selection, PdfAnnotation annot)
    {
        // §12.5.6.14: a /Popup with no /AP is a window the reader draws: nothing while closed,
        // and at its own /Rect with its parent's text while open (#2507). One that brings its
        // own /AP is drawn from it like any other annotation.
        if (annot.Subtype == PdfAnnotationSubtype.Popup &&
            annot.RawDictionary.GetOptional("AP") == null)
        {
            if (annot.IsOpen)
                AnnotationPainter.DrawOpenPopupWindow(annot);
            return;
        }

        // §12.5.2 /CA is applied ONLY where excise draws the appearance
        // itself (AnnotationPainter.Draw). A supplied /AP /N stream is
        // drawn as written: Table 166 says /CA "shall not be used if the
        // annotation has an appearance stream; in that case, the appearance
        // stream shall specify any transparency". §12.5.5 says otherwise
        // (composite the group "using the values of the BM, ca and CA
        // entries"), so the references broke the tie: mutool, Ghostscript
        // and pdftocairo all ignore /CA over a supplied /AP, both a plain
        // one and one that sets its own /ca (#2218). Applying it there drew
        // Acrobat highlights at /CA squared.

        // #1021: the fillable-field tint, Acrobat's "Highlight Existing
        // Fields". Drawn UNDER the field's own appearance so it never
        // obscures a value, and only when asked — see the warning on
        // RenderOptions.HighlightFormFields about export paths.
        if (selection.IsFieldOrLink && _options.HighlightFormFields &&
            annot.Subtype == PdfAnnotationSubtype.Widget)
        {
            AnnotationPainter.DrawFieldHighlight(annot);
        }

        var appearance = AnnotationAppearancePolicy.ResolveNormalAppearance(
            annot,
            _page.Document,
            _options.Diagnostics);
        if (appearance == null)
        {
            // No baked /AP /N stream — synthesize a minimal default
            // appearance for the subtypes a majority of independent
            // renderers draw. WHICH subtypes, under WHICH conditions, and
            // on what measured evidence is not decided here or in prose:
            // it is one row per (subtype, state, condition) in
            // tests/annotation-synthesis-policy.json, re-measured by
            // AnnotationSynthesisPolicyGateTests (#993).
            // Without this, signature widgets
            // and unfilled form fields are invisible and PDFs look
            // visibly less complete than in Acrobat / Preview /
            // Chrome.
            AnnotationPainter.Draw(annot);
            return;
        }

        var plan = AnnotationAppearanceExecution.Plan(
            annot,
            appearance,
            _page.Document,
            _options.AntiAlias);
        if (plan.Diagnostic != null)
            _options.Diagnostics?.Add(plan.Diagnostic);

        if (plan.Disposition == AnnotationAppearanceDisposition.Synthesize)
        {
            // An /AP exists but excise draws its own appearance in its
            // place, so this is a regenerated appearance and /CA applies.
            AnnotationPainter.Draw(annot);
            return;
        }

        if (plan.Disposition == AnnotationAppearanceDisposition.Skip)
            return;

        ExecuteAnnotationAppearance(plan.Request);
    }

    /// <summary>
    /// Applies the already-reviewed appearance geometry and executes the Form
    /// XObject through the same operator pipeline used by page content.
    /// </summary>
    private void ExecuteAnnotationAppearance(AnnotationAppearanceExecutionRequest request)
    {
        _canvas.Save();
        try
        {
            _canvas.ClipRect(
                request.ClipRect,
                SKClipOperation.Intersect,
                request.AntiAlias);
            var fitMatrix = request.FitMatrix;
            _canvas.Concat(in fitMatrix);
            // §12.5.5: "If the appearance's stream dictionary does not contain a
            // Group entry, it shall be treated as a non-isolated, non-knockout
            // transparency group. Otherwise, the isolated and knockout values
            // specified in the group dictionary ... shall be used." So the
            // appearance goes through the same group entry as a `Do` (#2234).
            // MuPDF honours an appearance's /I true; Ghostscript and pdftocairo
            // do not. It is invoked at Normal, alpha 1, no mask: a supplied
            // appearance carries its own transparency and /CA is not applied to
            // it (#2218).
            var savedState = _state;
            try
            {
                // The appearance is walked content, as a form in the page is: the walker
                // owns its text layout and brackets it with EnterNested (§8.10.1).
                WithAnnotationWalker(() => RenderFormXObjectAtInvocation(request.Appearance));
            }
            finally
            {
                _state = savedState;
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex))
        {
            // One malformed overlay must not discard already-rendered page content.
        }
        finally
        {
            _canvas.Restore();
        }
    }

    SKTypeface? IAnnotationText.PlainTypeface => ResolveRenderFont("Helvetica", null).Typeface;

    SKColor? IAnnotationText.DefaultAppearanceColor(string da) => DefaultAppearanceColor(da);

    void IAnnotationText.DrawFieldValue(PdfAnnotation widget, SKRect rect, string value)
        => RenderTextFieldValue(widget, rect, value);

    void IAnnotationText.DrawListBox(SKRect rect, ListBoxRows rows) => RenderListBoxDefault(rect, rows);

    void IAnnotationText.DrawNoteLine(PdfAnnotation note, SKRect rect, string line)
        => RenderTextFieldValue(note, rect, line, useAcroFormDaFallback: false, topAlign: true);

    void IAnnotationText.DrawShapedNote(PdfAnnotation note, SKRect rect, string contents)
        => TypesetFreeTextContents(note, rect, contents);

    /// <summary>
    /// Draws a list box that has no appearance stream: the options from
    /// <c>/Opt</c>, starting at <c>/TI</c>, with the chosen rows highlighted (#2801).
    /// </summary>
    private void RenderListBoxDefault(SKRect rect, ListBoxRows rows)
    {
        var options = rows.Options;
        var da = rows.DefaultAppearance ?? AcroFormDefaults.DefaultAppearance ?? "/Helv 12 Tf 0 g";
        _resourcesStack.Push(AcroFormDefaults.Resources);
        _canvas.Save();
        try
        {
            _canvas.ClipRect(rect, SKClipOperation.Intersect, _options.AntiAlias);
            var savedTextState = _textState.Clone();
            var savedFont = _currentFont;
            try
            {
                _textState = new TextState();
                // The options are drawn in the /DA colour, as mutool, Poppler and Ghostscript do.
                var textColor = ExecuteDefaultAppearanceString(da, AcroFormDefaults.Resources).Fill.Color;
                if (_currentFont?.Typeface == null)
                    _currentFont = ResolveRenderFont("Helvetica", null);
                var typeface = _currentFont?.Typeface;
                if (typeface == null)
                    return;

                float fontSize = Math.Abs(DrawingFontSize) > 0.001f ? Math.Abs(DrawingFontSize) : 12f;
                float lineHeight = fontSize * 1.2f;
                using var font = new SKFont(typeface, fontSize) { Subpixel = true };
                using var paint = new SKPaint { IsAntialias = _options.AntiAlias };

                // rect.Bottom is the visual top in this Y-up space.
                float rowTop = rect.Bottom;
                for (int i = rows.First; i < options.Count && rowTop > rect.Top; i++)
                {
                    float rowBottom = Math.Max(rect.Top, rowTop - lineHeight);
                    bool on = rows.Selected.Contains(i);
                    if (on)
                    {
                        paint.Style = SKPaintStyle.Fill;
                        paint.Color = SKColors.Black;
                        _canvas.DrawRect(new SKRect(rect.Left, rowBottom, rect.Right, rowTop), paint);
                    }

                    paint.Style = SKPaintStyle.Fill;
                    paint.Color = on ? SKColors.White : textColor;
                    float baseline = rowTop - fontSize;
                    _canvas.Save();
                    _canvas.Translate(rect.Left + 2f, baseline);
                    _canvas.Scale(1f, -1f);
                    if (!_options.OmitText)
                        _canvas.DrawText(options[i], 0, 0, font, paint);
                    _canvas.Restore();
                    rowTop = rowBottom;
                }
            }
            finally
            {
                _textState = savedTextState;
                _currentFont = savedFont;
            }
        }
        finally
        {
            _canvas.Restore();
            _resourcesStack.Pop();
        }
    }

    /// <summary>
    /// Leading for the complex-script FreeText path. mutool's trace of
    /// freetext_no_appearance.pdf steps baselines 12 units for
    /// <c>/DA (/Helv 10 Tf)</c>.
    /// </summary>
    private const float ComplexScriptLeading = 1.2f;

    /// <summary>
    /// Size used for <c>0 Tf</c> on the complex-script path. §12.7.4.3's
    /// auto-size fits ONE line to the field, which has no defined meaning for
    /// a wrapped block, so this is a fixed default rather than a fit.
    /// </summary>
    private const float ComplexScriptAutoSize = 12f;

    /// <summary>
    /// Draws a FreeText <c>/Contents</c> that needs complex-script shaping
    /// (#1363), using <see cref="Fonts.AnnotationTypesetter"/>.
    /// </summary>
    /// <remarks>
    /// <para>The setup matches <see cref="RenderTextFieldValue"/>. The AcroForm
    /// <c>/DR</c> is pushed so a <c>/DA</c> font name resolves. <c>/DA</c> runs
    /// against a fresh text state, and the text state, colours and font are
    /// restored afterwards. Everything is clipped to <c>/Rect</c>. The glyphs do
    /// NOT go through <c>RenderText</c>: it lays out one code point per glyph,
    /// and shaped glyph IDs from a fallback face have no PDF encoding behind
    /// them.</para>
    ///
    /// <para>Placement follows mutool's trace of the same fixture. Leading is
    /// <see cref="ComplexScriptLeading"/>. Lines honour <c>/Q</c> as written, so
    /// an RTL paragraph under <c>/Q 0</c> is LEFT-aligned (ragged right), which
    /// is how mutool draws it. The first baseline uses the single-line path's
    /// top-aligned rule.</para>
    ///
    /// <para>A negative <c>/DA</c> size (a mirrored block) is not handled on
    /// this path and draws nothing, with a diagnostic.</para>
    ///
    /// <para>Render-only. Nothing is written back to the annotation, so no
    /// synthesised <c>/AP</c> can reach a saved file as a new text
    /// carrier.</para>
    /// </remarks>
    private void TypesetFreeTextContents(PdfAnnotation annot, SKRect rect, string contents)
    {
        if (IsOptionalContentSuppressed || _type3ClipOnlyPass)
            return;

        var da = annot.RawDictionary.GetStringOrNull("DA") ?? "";
        _resourcesStack.Push(AcroFormDefaults.Resources);
        _canvas.Save();
        var savedTextState = _textState.Clone();
        var savedFont = _currentFont;
        try
        {
            _canvas.ClipRect(rect, SKClipOperation.Intersect, _options.AntiAlias);

            _textState = new TextState();
            var daColors = ExecuteDefaultAppearanceString(da, AcroFormDefaults.Resources);
            if (_currentFont?.Typeface == null)
                _currentFont = ResolveRenderFont("Helvetica", null);
            var primary = _currentFont?.Typeface;
            if (primary == null)
                return;

            float statedSize = DrawingFontSize;
            if (statedSize < 0f)
            {
                AddDiagnostic("FreeText /Contents not drawn: a negative /DA font size is not " +
                              "supported on the complex-script path (#1363).");
                return;
            }

            float fontSize = statedSize > 0.001f ? statedSize : ComplexScriptAutoSize;
            var mode = DrawingRenderMode;
            bool fill = TextRenderModeFills(mode);
            bool stroke = TextRenderModeStrokes(mode);
            if (!fill && !stroke)
                return;

            const float pad = 2f;
            IReadOnlyList<Fonts.AnnotationTypesetter.TypesetLine>? lines;
            string? failure;

            // The whole typeset runs under the process-wide typeface lock:
            // SKShaper opens the typeface's font data and the fallback asks the
            // font manager, and neither is safe under concurrent typeface work.
            lock (Fonts.FontManagerLock.Instance)
            {
                Func<int, SKTypeface?> fallback;
                if (_options.DisableSystemFontFallback)
                {
                    fallback = static _ => null;
                }
                else
                {
                    var family = primary.FamilyName;
                    fallback = codepoint => SKFontManager.Default.MatchCharacter(family, codepoint);
                }

                lines = Fonts.AnnotationTypesetter.Typeset(
                    contents, primary, fontSize, Math.Max(rect.Width - 2f * pad, 1f), fallback, out failure);
            }

            if (lines == null)
            {
                AddDiagnostic($"FreeText /Contents not drawn: {failure} (#1363).");
                return;
            }

            using var fillPaint = fill ? CreateTextPaint(SKPaintStyle.Fill, daColors.Fill.Color, 1f) : null;
            using var strokePaint = stroke ? CreateTextPaint(SKPaintStyle.Stroke, daColors.Stroke.Color, 1f) : null;

            int q = annot.RawDictionary.GetInt("Q", 0);
            float baseline = BaselineForTopAlignedLineBox(rect, primary, fontSize, pad);
            float leading = fontSize * ComplexScriptLeading;
            foreach (var line in lines)
            {
                // rect.Top is the LOW edge in this Y-up space. Once a line's em
                // box is wholly below it, it and every later line are clipped.
                if (baseline + fontSize < rect.Top)
                    break;

                if (line.Runs.Count > 0)
                {
                    float x = q switch
                    {
                        1 => rect.Left + (rect.Width - line.Width) * 0.5f,
                        2 => rect.Right - pad - line.Width,
                        _ => rect.Left + pad,
                    };
                    DrawTypesetLine(line, x, baseline, fontSize, fillPaint, strokePaint);
                }

                baseline -= leading;
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex))
        {
            // A malformed /DA or a shaping failure must not kill the page.
            AddDiagnostic($"FreeText /Contents not drawn: {ex.GetType().Name}: {ex.Message} (#1363).");
        }
        finally
        {
            _textState = savedTextState;
            _currentFont = savedFont;
            _canvas.Restore();
            _resourcesStack.Pop();
        }
    }

    /// <summary>
    /// Fills (and strokes) one typeset line from its glyph OUTLINES, through
    /// the current soft mask, as <see cref="FillTextUsingGlyphPath"/> does for
    /// page text (#710). A run whose face has no outlines (bitmap-only) is drawn
    /// as a positioned glyph blob instead.
    /// </summary>
    private void DrawTypesetLine(
        Fonts.AnnotationTypesetter.TypesetLine line, float x, float baseline, float fontSize,
        SKPaint? fillPaint, SKPaint? strokePaint)
    {
        _canvas.Save();
        try
        {
            // The canvas is PDF space with Y up. Glyph outlines and HarfBuzz
            // offsets are Y down, so flip about the baseline.
            _canvas.Translate(x, baseline);
            _canvas.Scale(1f, -1f);

            if (_options.OmitText)
                return;
            foreach (var run in line.Runs)
            {
#pragma warning disable CA2000 // #2363: declared with using; the analyzer misreads the loop
                using var font = CreateTextFont(run.Typeface, fontSize);
#pragma warning restore CA2000
#pragma warning disable CA2000 // #2363: declared with using; the analyzer misreads the loop
                using var path = new SKPath();
#pragma warning restore CA2000
                for (int g = 0; g < run.Glyphs.Length; g++)
                {
                    using var glyphPath = font.GetGlyphPath(run.Glyphs[g]);
                    if (glyphPath != null && !glyphPath.IsEmpty)
                        path.AddPath(glyphPath, run.Positions[g].X, run.Positions[g].Y, SKPathAddMode.Append);
                }

                if (!path.IsEmpty)
                {
                    if (fillPaint != null)
                        RenderWithCurrentSoftMask(() => AsGlyphMarks(() => _canvas.DrawPath(path, fillPaint)), fillPaint);
                    if (strokePaint != null)
                        RenderWithCurrentSoftMask(() => AsGlyphMarks(() => _canvas.DrawPath(path, strokePaint)), strokePaint);
                    continue;
                }

                using var blob = BuildPositionedGlyphBlob(run.Glyphs, run.Positions, font);
                if (blob == null)
                    continue;
                if (fillPaint != null)
                    RenderWithCurrentSoftMask(() => _canvas.DrawText(blob, 0, 0, fillPaint), fillPaint);
                if (strokePaint != null)
                    RenderWithCurrentSoftMask(() => _canvas.DrawText(blob, 0, 0, strokePaint), strokePaint);
            }
        }
        finally
        {
            _canvas.Restore();
        }
    }

    /// <summary>
    /// Run a <c>/DA</c> string (§12.7.4.3) as walked content: a content-stream fragment in a
    /// nested frame of the annotation walker, with <paramref name="resources"/> (the form's
    /// /DR) in scope for its <c>Tf</c> and colour space names.
    /// </summary>
    /// <returns>The colours the string set, read before its frame exits.</returns>
    private AppearanceColors ExecuteDefaultAppearanceString(string da, PdfDictionary? resources)
    {
        var colors = new AppearanceColors(InitialColor, InitialColor);
        WithAnnotationWalker(() => ExecuteWalkedNested(
            Encoding.Latin1.GetBytes(da),
            walker => walker.EnterNested(resources, matrix: null, fromIdentityCtm: false),
            beforeExit: () => colors = new AppearanceColors(CurrentFill, CurrentStroke)));
        return colors;
    }

    /// <summary>
    /// Run <paramref name="walked"/> with the annotation pass's walker, which starts every
    /// appearance and <c>/DA</c> string from the page's default state (§12.5.5). What excise
    /// draws itself for a synthesized appearance is not content and runs without one.
    /// </summary>
    private void WithAnnotationWalker(Action walked)
    {
        var outerWalker = _walker;
        _walker = _annotationWalker ??= new ContentStreamWalker([], _page, _resourceScope.WalkerFonts);
        try
        {
            walked();
        }
        finally
        {
            _walker = outerWalker;
        }
    }

    /// <summary>
    /// The fill colour a <c>/DA</c> string sets, by RUNNING it through the
    /// real content-stream executor rather than pattern-matching it. A /DA is
    /// a content-stream fragment, so <c>g</c>, <c>rg</c>, <c>k</c> and an
    /// <c>/CS cs</c> + <c>sc</c> pair are all legal ways to say "blue", and a
    /// regex would understand exactly one of them.
    /// </summary>
    private SKColor? DefaultAppearanceColor(string da)
    {
        var savedTextState = _textState.Clone();
        try
        {
            _textState = new TextState();
            return ExecuteDefaultAppearanceString(da, resources: null).Fill.Color;
        }
        catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex))
        {
            return null;   // Malformed /DA: fall back to black, never throw.
        }
        finally
        {
            _textState = savedTextState;
        }
    }

    /// <summary>
    /// Render the <c>/V</c> value of a text field widget that has no
    /// <c>/AP /N</c> to fall back on. Mirrors the variable-text
    /// algorithm from PDF 32000-2 §12.7.4.3:
    ///
    /// <list type="number">
    /// <item>Pick a default-appearance string — widget's <c>/DA</c> if
    ///   set, else the AcroForm-level <c>/DA</c>.</item>
    /// <item>Push the AcroForm <c>/DR</c> resources so font names in
    ///   <c>/DA</c> resolve (the widget's own /Resources are usually
    ///   empty for unfilled fields).</item>
    /// <item>Tokenize <c>/DA</c> and execute its operators against a
    ///   fresh text state — sets the active font, size, fill colour.</item>
    /// <item>Position the value text inside the rect with horizontal
    ///   alignment from <c>/Q</c> (0=left, 1=center, 2=right) and
    ///   vertical centering.</item>
    /// <item>Draw the string via the regular RenderText path so font
    ///   substitution / cmap / CID handling all share the same code.</item>
    /// </list>
    /// </summary>
    /// <param name="useAcroFormDaFallback">
    /// Widgets inherit the AcroForm-level <c>/DA</c> when they state none
    /// (§12.7.3.3). A FreeText does NOT — §12.5.6.6 puts <c>/DA</c> on the
    /// annotation, and borrowing the form's would invent styling from an
    /// unrelated dictionary. So the fallback is a parameter, not a constant.
    /// </param>
    private void RenderTextFieldValue(
        PdfAnnotation annot, SKRect rect, string value,
        bool useAcroFormDaFallback = true, bool topAlign = false)
    {
        var acroFormDefaults = AcroFormDefaults;

        // An ABSENT /DA is not a reason to drop the value (#889).
        //
        // §12.7.3.3 makes /DA required in the AcroForm dictionary, so a file
        // with none is malformed — but the thing to be drawn is still fully
        // defined by /V, and this method already knows how to cope: twenty
        // lines below, a /DA that parses to no font falls back to Helvetica.
        // Returning early here meant "no /DA at all" was handled WORSE than
        // "/DA present but useless", which is backwards.
        //
        // Measured on pdfium calculate.pdf (two /FT /Tx widgets, /V (5) and
        // /V (2), no /AP, no /MK, and no /DA anywhere in the file):
        //
        //     mutool 61, ghostscript 46, excise 0, pdftocairo 0
        //
        // Two of the three independent engines draw the value. That majority
        // is what settles it — see #889, where a 1-1 split between mutool and
        // pdftocairo was explicitly NOT treated as grounds to change anything.
        //
        // Empty string rather than null: running it as /DA is a no-op,
        // so the auto-size and Helvetica fallback paths run exactly as they do
        // for a /DA that sets no font.
        var da = annot.RawDictionary.GetStringOrNull("DA")
                 ?? (useAcroFormDaFallback ? acroFormDefaults.DefaultAppearance : null)
                 ?? "";

        _resourcesStack.Push(acroFormDefaults.Resources);
        _canvas.Save();
        try
        {
            // A synthesized value is CLIPPED to the widget's /Rect (#991).
            //
            // Measured at 72 dpi on a /V that overflows its field
            // (row widget.tx.value-wider-than-the-rect):
            //
            //     mutool      513 px, bbox right edge 149  \ clip to /Rect
            //     pdftocairo  515 px, bbox right edge 150  /
            //     ghostscript 751 px, bbox right edge 199  -> runs off the field
            //     excise      775 px, bbox right edge 200  -> ran off the PAGE
            //
            // Two engines of three clip. Without this the negative-size fix
            // below would paint a mirrored string clean across the page, which
            // is the one output nobody produces.
            _canvas.ClipRect(rect, SKClipOperation.Intersect, _options.AntiAlias);
            // Save and reset the text state so /DA's Tf / g / rg etc.
            // don't leak back into the page-level text state we've been
            // accumulating.
            var savedTextState = _textState.Clone();
            var savedAppearanceColors = _appearanceColors;
            var savedFont = _currentFont;
            try
            {
                _textState = new TextState();

                // Run /DA — sets _textState.FontName/FontSize, fill colour, etc.
                // The value is drawn in the /DA colours; it is not content, so it has no walker.
                _appearanceColors = ExecuteDefaultAppearanceString(da!, acroFormDefaults.Resources);

                // ZERO means auto-size (§12.7.4.3). NEGATIVE does not — it is a
                // real size that mirrors the glyphs through the text-space
                // origin, exactly as in a page content stream (#970), and
                // treating it as "no size given" silently rendered the value
                // upright at an unrelated size (#991).
                //
                // Measured at 72 dpi on /DA (0 0 0 rg /Helv -12 Tf) over
                // /Rect [50 60 150 90], /Q 1 (rows widget.tx.value-*-size*):
                // every engine draws the value MIRRORED — mutool, pdftocairo
                // and pdftoppm land it in the same band as the upright value
                // with the column profile reversed and the row profile
                // flipped, Ghostscript mirrors it 8 px lower. Nobody draws
                // what excise drew.
                //
                // The font has to be resolved BEFORE the size is decided,
                // because auto-size is a fit against this typeface's own
                // metrics and this string's own advance.
                //
                // A malformed/empty /DA (no Tf) leaves _currentFont exactly
                // as it was before this method ran — possibly null (first
                // text ever on the page). Resolve a plain Helvetica fallback
                // the same way any other font resolves, rather than patching
                // a single field on an immutable ResolvedRenderFont. Note that
                // no Tf at all leaves DrawingFontSize at its default 12,
                // NOT at 0, so a field with no /DA anywhere takes the branch
                // below rather than the auto-size one — which is what the
                // oracles do with it (row widget.tx.value-no-da-anywhere:
                // mutool and Ghostscript draw it at exactly the size they draw
                // an explicit /Helv 12 Tf).
                if (_currentFont?.Typeface == null)
                    _currentFont = ResolveRenderFont("Helvetica", null);

                const float padX = 2f;
                float fontSize = Math.Abs(DrawingFontSize) > 0.001f
                    ? DrawingFontSize
                    : AutoFitFontSize(value, rect, _currentFont?.Typeface, padX);

                // Measure text to compute alignment. Use the active
                // typeface so the width matches what we're about to draw.
                //
                // SIGNED width, measured at |size|: a negative size advances
                // LEFTWARDS, so the run occupies [x - w, x] rather than
                // [x, x + w], and the alignment arithmetic below only lands
                // where the oracles land if the width carries that sign. All
                // three /Q cases were checked against mutool and pdftocairo at
                // 72 dpi and reproduce their placement to the pixel: /Q 0 puts
                // the mirrored run left of the field (clipped to a sliver),
                // /Q 1 centres it over the same box as the upright value,
                // /Q 2 pushes it right of the field (a sliver at the far edge).
                // SKFont itself is given the absolute size — a negative one is
                // not a valid Skia text size.
                using var measureFont = new SKFont(_currentFont!.Typeface!, Math.Abs(fontSize));
                using var measurePaint = new SKPaint();
                float textWidth = measureFont.MeasureText(value, measurePaint)
                                  * (fontSize < 0 ? -1f : 1f);

                int q = annot.RawDictionary.GetInt("Q", 0);
                float textX;
                if (q == 1) textX = rect.Left + (rect.Width - textWidth) * 0.5f;
                // Keep a negative-size, right-aligned run one padding unit
                // inside its clip.  Its glyphs advance leftward, and rounding
                // the substituted platform font's measured advance to the
                // clip boundary otherwise made the required visible remnant
                // disappear on FreeType while CoreText happened to retain one
                // antialiased pixel.  This is placement/clip geometry, not a
                // platform-font rendering decision (#970, #991).
                else if (q == 2) textX = rect.Right - textWidth - padX - (fontSize < 0 ? padX : 0f);
                else textX = rect.Left + padX;

                // Vertical baseline: centre the font's OWN line box inside the
                // rect, read from the resolved typeface — the same metrics
                // AutoFitFontSize uses to pick the size. The previous rule
                // approximated the cap height at a flat fontSize * 0.7, which
                // is not any real font's, and drew the value 2-5 px above
                // every engine with the error scaling by size (#1016).
                float textY = topAlign
                    ? BaselineForTopAlignedLineBox(rect, _currentFont?.Typeface, fontSize, padX)
                    : BaselineForCentredLineBox(rect, _currentFont?.Typeface, fontSize);

                // Drive RenderText through the standard text-block path.
                _inTextBlock = true;
                _textState.TextMatrixA = 1; _textState.TextMatrixB = 0;
                _textState.TextMatrixC = 0; _textState.TextMatrixD = 1;
                _textState.TextMatrixE = textX;
                _textState.TextMatrixF = textY;
                _textState.LineMatrixE = textX;
                _textState.LineMatrixF = textY;
                _textState.FontSize = fontSize;

                // Latin-1 round-trip into bytes — same shape as a Tj operand.
                // RenderText then handles cmap / encoding for the resolved
                // typeface, and uses the bytes for the PDF-/Widths and
                // byte→glyph-ID layout branches.
                //
                // ⚠️ Only while the value SURVIVES that round-trip (#1381).
                // Encoding.Latin1 substitutes '?' for anything above U+00FF, so
                // a Polish "Załącznik" reached RenderText as "Za?a?cznik" —
                // the byte-indexed branches then laid out the substitutes, not
                // the text. There is no PDF font encoding to honour here: this
                // is a SYNTHESISED appearance and excise picked the typeface
                // itself, so the string is the authority and the bytes are a
                // lossy detour. Passing null makes RenderText take its Unicode
                // branch, which draws the string and measures it with the same
                // typeface.
                //
                // Restricted to values that actually need it so no widget whose
                // value is Latin-1 changes layout at all — those keep the
                // /Widths-driven positioning that was measured against mutool
                // and pdftocairo in #584 and #1003.
                var representable = true;
                foreach (var ch in value)
                {
                    if (ch > 0xFF) { representable = false; break; }
                }

                RenderText(value, representable ? Encoding.Latin1.GetBytes(value) : null);
                EndText();
            }
            finally
            {
                _textState = savedTextState;
                _appearanceColors = savedAppearanceColors;
                _currentFont = savedFont;
            }
        }
        catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex))
        {
            // A malformed /DA shouldn't kill the rest of the page; the
            // widget just stays unrendered.
        }
        finally
        {
            _canvas.Restore();
            _resourcesStack.Pop();
        }
    }
}
