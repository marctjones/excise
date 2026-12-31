using Excise.Annotations;
using Excise.Core.Document;
using Excise.Objects.Primitives;
using Excise.Rendering.Canvas;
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
    private readonly PdfDocument _document;
    private readonly IAnnotationText _text;
    private readonly LinkPainter _links;
    private readonly NotePainter _notes;
    private readonly WidgetPainter _widgets;

    internal AnnotationPainter(PageCanvas canvas, PdfDocument document, RenderOptions options, IAnnotationText text)
    {
        _canvas = canvas;
        _document = document;
        _text = text;
        _links = new LinkPainter(canvas, options);
        _notes = new NotePainter(canvas, document, options, text);
        _widgets = new WidgetPainter(canvas, document, options, text);
    }

    /// <inheritdoc cref="WidgetPainter.DrawFieldHighlight"/>
    internal void DrawFieldHighlight(PdfAnnotation annot) => _widgets.DrawFieldHighlight(annot);

    /// <inheritdoc cref="WidgetPainter.DrawRowsLeftToReader"/>
    internal void DrawRowsLeftToReader(PdfAnnotation annot, Excise.Objects.Primitives.PdfStream drawing)
        => _widgets.DrawRowsLeftToReader(annot, drawing);

    /// <inheritdoc cref="NotePainter.RenderOpenPopupWindow"/>
    internal void DrawOpenPopupWindow(PdfAnnotation popup) => _notes.RenderOpenPopupWindow(popup);

    /// <summary>
    /// Picks what to draw by <c>/Subtype</c>: what the annotation itself states, as other readers show it. A
    /// subtype whose look the file leaves to the reader (a stamp, a file icon) draws nothing. A comment is
    /// drawn from the same form an imported one is saved with (#2876).
    /// </summary>
    internal void Draw(PdfAnnotation annot)
    {
        var rect = ToRect(annot.Rect);
        // §12.5.6.4: a /Text draws its icon at a fixed size, whatever its /Rect.
        if (annot.Subtype != PdfAnnotationSubtype.Text && (rect.Width < 0.5f || rect.Height < 0.5f)) return;

        switch (AnnotationAppearancePolicy.SelectSynthesis(annot.Subtype))
        {
            case AnnotationSynthesisKind.None:
                break;
            case AnnotationSynthesisKind.Widget:
                InOpacityLayer(annot, () => _widgets.RenderWidgetDefault(annot, rect));
                break;
            case AnnotationSynthesisKind.Link:
                InOpacityLayer(annot, () => _links.RenderLinkDefault(annot, rect));
                break;
            default:
                if (AnnotationLook.Of(_document, annot) is not { } look)
                    break;
                _text.DrawForm(look);
                if (look.TextLeftOut is { } text)
                    InOpacityLayer(annot, () => _notes.RenderTextLeftOut(annot, rect, text));
                break;
        }
    }

    /// <summary>
    /// Draw inside the §12.5.2 <c>/CA</c> layer. A layer rather than per-paint
    /// alpha, deliberately: multiplying alpha into each paint composites
    /// stroke over fill INSIDE the group, so where a border overlaps its own
    /// interior the overlap reads darker than either. Measured on the
    /// annotation-property-probe (#1072), mutool and pdftocairo composite the
    /// finished annotation once (§11.6.6).
    /// </summary>
    private void InOpacityLayer(PdfAnnotation annot, Action draw)
    {
        var opacityLayer = BeginAnnotationOpacityLayer(annot);
        try
        {
            draw();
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

    private byte AnnotationOpacityAlpha(PdfAnnotation annot)
    {
        var opacity = annot.RawDictionary.ResolveNumber(_document, "CA", 1.0);
        if (double.IsNaN(opacity) || double.IsInfinity(opacity))
            opacity = 1.0;
        opacity = Math.Clamp(opacity, 0.0, 1.0);
        return (byte)Math.Round(opacity * 255.0);
    }
}
