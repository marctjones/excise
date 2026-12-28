using Excise.Core.Document;
using Excise.Rendering.Paper;
using SkiaSharp;
using static Excise.Rendering.Annotations.AnnotationPaints;

namespace Excise.Rendering.Annotations;

/// <summary>
/// Draws the annotations and form fields that bring no appearance stream. Which ones, and what they
/// look like, is measured in <c>tests/annotation-synthesis-policy.json</c>. The renderer decides
/// whether an annotation is drawn; text comes back to it through <see cref="IAnnotationText"/>.
/// </summary>
internal sealed class AnnotationPainter
{
    private readonly PageCanvas _canvas;
    private readonly RenderOptions _options;
    private readonly IAnnotationText _text;
    private readonly ShapePainter _shapes;
    private readonly TextMarkupPainter _markup;
    private readonly NotePainter _notes;
    private readonly WidgetPainter _widgets;

    internal AnnotationPainter(PageCanvas canvas, PdfDocument document, RenderOptions options, IAnnotationText text)
    {
        _canvas = canvas;
        _options = options;
        _text = text;
        _shapes = new ShapePainter(canvas, options);
        _markup = new TextMarkupPainter(canvas, options);
        _notes = new NotePainter(canvas, document, options, text);
        _widgets = new WidgetPainter(canvas, document, options, text);
    }

    /// <inheritdoc cref="WidgetPainter.DrawFieldHighlight"/>
    internal void DrawFieldHighlight(PdfAnnotation annot) => _widgets.DrawFieldHighlight(annot);

    /// <inheritdoc cref="NotePainter.RenderOpenPopupWindow"/>
    internal void DrawOpenPopupWindow(PdfAnnotation popup) => _notes.RenderOpenPopupWindow(popup);

    /// <summary>
    /// Draw an appearance excise synthesizes, inside the §12.5.2 <c>/CA</c>
    /// layer. A layer rather than per-paint alpha, deliberately: multiplying
    /// alpha into each paint composites stroke over fill INSIDE the group, so
    /// where a border overlaps its own interior the overlap reads darker than
    /// either. Measured on the annotation-property-probe (#1072), mutool and
    /// pdftocairo composite the finished annotation once (§11.6.6).
    /// </summary>
    internal void Draw(PdfAnnotation annot)
    {
        var opacityLayer = BeginAnnotationOpacityLayer(annot);
        try
        {
            RenderDefaultAppearance(annot);
        }
        finally
        {
            if (opacityLayer != null)
            {
                _canvas.Restore();
                opacityLayer.Dispose();
            }
        }
    }

    /// <summary>
    /// Start a transparency layer for §12.5.2 <c>/CA</c>, or return null when
    /// the annotation is fully opaque and no layer is needed. The caller must
    /// Restore and dispose what it returns.
    /// </summary>
    private SKPaint? BeginAnnotationOpacityLayer(PdfAnnotation annot)
    {
        var alpha = AnnotationOpacityAlpha(annot);
        if (alpha >= 255) return null;

        // The paint must outlive the SaveLayer: Skia composites the layer with
        // it at RESTORE time, not at save time, so disposing it early would
        // composite with a dead object.
        var paint = new SKPaint { Color = new SKColor(0, 0, 0, alpha) };
        _canvas.SaveLayer(paint);
        return paint;
    }

    private static byte AnnotationOpacityAlpha(PdfAnnotation annot)
    {
        var opacity = annot.RawDictionary.GetNumber("CA", 1.0);
        if (double.IsNaN(opacity) || double.IsInfinity(opacity))
            opacity = 1.0;
        opacity = Math.Clamp(opacity, 0.0, 1.0);
        return (byte)Math.Round(opacity * 255.0);
    }

    /// <summary>
    /// Picks what to draw by <c>/Subtype</c>: what the annotation itself states, as other readers show
    /// it. A subtype whose look the file leaves to the reader (a stamp, a file icon) draws nothing.
    /// </summary>
    private void RenderDefaultAppearance(PdfAnnotation annot)
    {
        // §12.5.6.4: a /Text draws its icon at a fixed size, whatever its /Rect, and never a
        // card (#2455): the note's text is read in the card the icon opens.
        if (annot.Subtype == PdfAnnotationSubtype.Text)
        {
            _notes.RenderStickyNoteDefault(annot);
            return;
        }

        var rect = ToRect(annot.Rect);
        if (rect.Width < 0.5f || rect.Height < 0.5f) return;

        switch (AnnotationAppearancePolicy.SelectSynthesis(annot.Subtype))
        {
            case AnnotationSynthesisKind.Widget:
                _widgets.RenderWidgetDefault(annot, rect);
                break;
            case AnnotationSynthesisKind.Link:
                _shapes.RenderLinkDefault(annot, rect);
                break;
            case AnnotationSynthesisKind.StickyNote:
                _notes.RenderStickyNoteDefault(annot);
                break;
            case AnnotationSynthesisKind.Square:
                _shapes.RenderShapeDefault(annot, rect, isEllipse: false);
                break;
            case AnnotationSynthesisKind.Circle:
                _shapes.RenderShapeDefault(annot, rect, isEllipse: true);
                break;
            case AnnotationSynthesisKind.FreeText:
                RenderFreeTextDefault(annot, rect);
                break;
            case AnnotationSynthesisKind.TextMarkup:
                _markup.RenderTextMarkupDefault(annot, rect);
                break;

            // Geometry annotations (#885). These declare their shape
            // explicitly — /L, /Vertices, /InkList — and PdfAnnotationParser
            // already extracts all three into LineEndpoints, Vertices and
            // InkStrokes. The geometry was sitting there unused: the renderer
            // simply had no case for these subtypes, so the page came out
            // blank while mutool and pdftocairo drew the shape.
            //
            // Nothing is being invented here. Unlike FreeText (which needs text
            // layout) or Stamp/Text (which need viewer-specific icon art), the
            // annotation states exactly what to draw, so synthesising it is
            // reading the file rather than guessing at it.
            case AnnotationSynthesisKind.Line:
                _shapes.RenderLineDefault(annot);
                break;
            case AnnotationSynthesisKind.Polygon:
                _shapes.RenderVertexShapeDefault(annot, close: true);
                break;
            case AnnotationSynthesisKind.PolyLine:
                _shapes.RenderVertexShapeDefault(annot, close: false);
                break;
            case AnnotationSynthesisKind.Ink:
                _shapes.RenderInkDefault(annot);
                break;
            case AnnotationSynthesisKind.None:
                break;
        }
    }

    /// <summary>
    /// Appearance for a /FreeText note that ships no /AP (§12.5.6.6).
    ///
    /// <para>⚠️ This method used to draw the BOX ONLY and deliberately skip the
    /// note's text, on the reasoning that "the oracles disagree sharply about
    /// it ... so there is no agreed answer to copy". That measurement was real
    /// but OVER-GENERALISED from two fixtures. Re-measured across three cases,
    /// the oracles agree in two of them and only diverge in the third:</para>
    ///
    /// <list type="number">
    ///   <item><b>No /DA</b> — pdfium <c>freetext_annotation_without_da.pdf</c>
    ///     (/C present, /Rect 50x25): mutool 1250 px, pdftocairo 1250 px, i.e.
    ///     exactly the whole rectangle. Both FILL with /C and draw neither
    ///     border nor text. Unchanged here.</item>
    ///   <item><b>Simple /DA + single-line /Contents</b> — the checked-in
    ///     <c>annotation-property-probe</c> / <c>visible-annotation-demo</c>
    ///     fixtures: both oracles fill with /C, STROKE A BORDER IN THE /DA
    ///     COLOUR, and draw the text. Sampled at 200 dpi, the border is exactly
    ///     (0,0,255) for <c>/DA (0 0 1 rg ...)</c> and the interior exactly
    ///     (242,242,204) for <c>/C [0.95 0.95 0.8]</c> in BOTH. That is an
    ///     agreement, and this method now follows it.</item>
    ///   <item><b>Multi-line / complex script</b> — pdf.js
    ///     <c>freetext_no_appearance.pdf</c> (multi-line RTL Arabic in a
    ///     UTF-16BE /Contents). At 150 dpi mutool inks 20,152 px and pdfium
    ///     4,926, both clipped to /Rect; Ghostscript inks 21,318 and overflows
    ///     it; poppler inks 63. That is 3 of 4 engines drawing. Since #1363 such
    ///     /Contents are shaped and typeset over every line
    ///     (<see cref="IAnnotationText.DrawShapedNote"/>). Contents that need no shaping
    ///     still draw only their first line.</item>
    /// </list>
    ///
    /// <para>Why it matters that the text appears at all: a FreeText is the one
    /// markup subtype whose content is meant to be legible on the page without
    /// opening a popup. Drawing the box and not the text renders it as an empty
    /// coloured rectangle — the reader can see something is there and cannot
    /// read it, which is worse than not drawing it (#1070).</para>
    ///
    /// <para>The text goes through <see cref="IAnnotationText.DrawNoteLine"/> — the same
    /// /DA execution, font resolution, §12.7.4.3 auto-size, /Q alignment and
    /// /Rect clipping the widget path already uses — with the AcroForm /DA
    /// fallback turned OFF, because a FreeText's /DA is its own (§12.5.6.6).</para>
    /// </summary>
    private void RenderFreeTextDefault(PdfAnnotation annot, SKRect rect)
    {
        // A STATED width of 0 means no border (§12.5.4: /Border is [h v w], and
        // w is the width). Forcing it to 1 drew a box the file explicitly
        // declined — measured on pdf.js bug1871353.pdf, whose FreeText carries
        // /Border [0 0 0] and no /C: the oracle majority inks 6 tiles (its two
        // glyphs and nothing else) where excise inked 34, 31 of them extra.
        // Only an ABSENT width defaults to 1.
        var statedWidth = annot.BorderWidth;
        var drawBorder = statedWidth is null || statedWidth.Value > 0;
        float borderWidth = drawBorder ? (float)(statedWidth ?? 1.0) : 0f;
        if (borderWidth <= 0) borderWidth = 1.0f;

        // For a FreeText, /C is the BACKGROUND (§12.5.6.6) — unlike most
        // subtypes, where it is the border colour.
        using var paint = new SKPaint { IsAntialias = _options.AntiAlias };
        if (annot.Color is { } color)
        {
            paint.Style = SKPaintStyle.Fill;
            paint.Color = ToColor(color);
            _canvas.DrawRect(rect, paint);
        }

        var da = annot.RawDictionary.GetStringOrNull("DA");
        if (string.IsNullOrWhiteSpace(da))
        {
            // Case 1. With no /DA there is nothing to style text with and both
            // oracles draw neither border nor text — so a /C-only annotation
            // stays a plain filled rectangle, and one with no /C at all still
            // gets an outline so it is not invisible.
            if (annot.Color is null && drawBorder)
            {
                paint.Style = SKPaintStyle.Stroke;
                paint.StrokeWidth = borderWidth;
                paint.Color = SKColors.Black;
                _canvas.DrawRect(rect, paint);
            }
            return;
        }

        // Border, in the /DA colour — measured, see the table above.
        if (drawBorder)
        {
            paint.Style = SKPaintStyle.Stroke;
            paint.StrokeWidth = borderWidth;
            paint.Color = _text.DefaultAppearanceColor(da) ?? SKColors.Black;
            _canvas.DrawRect(rect, paint);
        }

        var contents = annot.RawDictionary.GetStringOrNull("Contents");
        if (string.IsNullOrEmpty(contents)) return;

        // #1363: a /Contents that needs complex-script shaping (Arabic joining,
        // Hebrew and Arabic RTL, Indic reordering) goes through the typesetter.
        // Every line is shaped with HarfBuzz, with font fallback per run, then
        // wrapped to /Rect and clipped to it (policy row
        // freetext.complex-script-contents).
        //
        // The test runs on the WHOLE string, not only the first line, so a
        // Latin first line over an Arabic second line is typeset as one block
        // instead of silently dropping the Arabic.
        //
        // Why this branch used to draw nothing. Measured on pdf.js
        // freetext_no_appearance.pdf (/Border [0 0 0], no /C, 14 lines of RTL
        // Arabic) at 150 dpi: mutool 20,152 inked px clipped to /Rect,
        // Ghostscript 21,318 overflowing /Rect by 133 px, pdfium 4,926 inside
        // /Rect, poppler 63, excise 0. An early cut drew a row of tofu, which is
        // worse than the empty box it replaced: an empty box reads as "an
        // annotation is here", tofu reads as "this document is corrupt". So
        // the typesetter still FAILS CLOSED. With no covering font, a .notdef
        // from the shaper, or no native HarfBuzz, nothing is drawn.
        //
        // ⚠️ #1381 is why this guard no longer tests `ch > 0xFF`. With
        // /Border [0 0 0] the border is legitimately suppressed above, so
        // suppressing the text too made the annotation vanish ENTIRELY. On
        // pdf.js bug1865341.pdf ("Załącznik") one Polish ł removed the whole
        // annotation. Latin Extended, Greek, Cyrillic and CJK need no shaping
        // and stay on the single-line path below, whose layout is unchanged.
        if (AnnotationTextLayout.RequiresComplexShaping(contents))
        {
            _text.DrawShapedNote(annot, rect, contents);
            return;
        }

        // Single-line path. Only the first line is drawn: multi-line layout
        // for scripts that need no shaping has not been measured against the
        // oracles, and #1363 changed only the complex-script branch.
        var firstLine = contents.Split('\r', '\n')[0];
        if (firstLine.Length == 0) return;

        _text.DrawNoteLine(annot, rect, firstLine);
    }
}
