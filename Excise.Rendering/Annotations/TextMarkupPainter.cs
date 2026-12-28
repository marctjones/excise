using Excise.Core.Document;
using Excise.Rendering.Paper;
using SkiaSharp;
using static Excise.Rendering.Annotations.AnnotationPaints;

namespace Excise.Rendering.Annotations;

/// <summary>Draws highlights, underlines, strikeouts and squiggly lines over the text they mark.</summary>
internal sealed class TextMarkupPainter
{
    private readonly PageCanvas _canvas;
    private readonly RenderOptions _options;

    internal TextMarkupPainter(PageCanvas canvas, RenderOptions options)
    {
        _canvas = canvas;
        _options = options;
    }

    /// <summary>
    /// Render a text-markup annotation when the PDF omits /AP /N.
    /// This intentionally stays simple: exact quad geometry is already
    /// reduced to per-quad boxes by PdfAnnotationParser, which is enough
    /// for the common no-appearance highlight/comment fixtures.
    /// </summary>
    internal void RenderTextMarkupDefault(
        PdfAnnotation annot, SKRect fallbackRect)
    {
        var boxes = annot.QuadPoints is { Count: > 0 }
            ? annot.QuadPoints.Select(ToRect)
            : new[] { fallbackRect };

        var baseColor = AnnotationMarkupColor(annot);
        using var paint = new SKPaint
        {
            IsAntialias = _options.AntiAlias,
            StrokeCap = SKStrokeCap.Round,
            StrokeJoin = SKStrokeJoin.Round,
        };

        _canvas.Save();
        try
        {
            foreach (var box in boxes)
            {
                if (box.Width < 0.5f || box.Height < 0.5f)
                    continue;

                switch (annot.Subtype)
                {
                    case PdfAnnotationSubtype.Highlight:
                        paint.Style = SKPaintStyle.Fill;
                        paint.BlendMode = SKBlendMode.Multiply;
                        // NOT WithAlpha(..., AnnotationOpacityAlpha) any more:
                        // /CA is applied once, by the layer
                        // AnnotationPainter opens (#1072). Applying it here too multiplied it in
                        // twice, so a Highlight at /CA 0.5 drew at 0.25.
                        paint.Color = baseColor;
                        // The ends overshoot the quad, and by HOW MUCH is
                        // measured, not chosen (#1004). Every engine that draws
                        // a highlight rounds its ends past the /QuadPoints; the
                        // overshoot scales with the quad's HEIGHT and ignores
                        // its width. Measured at 72 dpi on a 100 pt quad, ink
                        // bbox px past each end:
                        //
                        //   quad height     8    10    20    40
                        //   mutool          2     2     4     8
                        //   pdftocairo      2     2     4     8
                        //   pdftoppm        2     2     4     8
                        //   ghostscript     1     2     3     5
                        //   pdfbox          2     2     5     8
                        //   pdfium          0     0     0     0
                        //   height/5      1.6     2     4     8
                        //
                        // So height/5 is what mutool, poppler and pdfbox draw
                        // and it sits inside the spread of every engine that
                        // draws anything. This used to be min(height,width)/2 —
                        // 10 px on the 20 px quad above, wider than any oracle
                        // on both sides, and on a narrow quad it shrank with
                        // the WIDTH, which no engine does (measured on a
                        // 10x40 quad: mutool/poppler/pdfbox still overshoot 8).
                        var overshoot = box.Height * 0.2f;
                        var highlightBox = box;
                        highlightBox.Inflate(overshoot, 0);
                        _canvas.DrawRoundRect(highlightBox, overshoot, overshoot, paint);
                        paint.BlendMode = SKBlendMode.SrcOver;
                        break;

                    case PdfAnnotationSubtype.Underline:
                        DrawMarkupLine(box, baseColor, box.Top + box.Height * 0.12f, paint);
                        break;

                    case PdfAnnotationSubtype.StrikeOut:
                        DrawMarkupLine(box, baseColor, box.MidY, paint);
                        break;

                    case PdfAnnotationSubtype.Squiggly:
                        DrawMarkupSquiggly(box, baseColor, paint);
                        break;
                }
            }
        }
        finally
        {
            _canvas.Restore();
        }
    }

    private void DrawMarkupLine(SKRect box, SKColor color, float y, SKPaint paint)
    {
        paint.Style = SKPaintStyle.Stroke;
        paint.BlendMode = SKBlendMode.SrcOver;
        paint.Color = WithAlpha(color, 230);
        paint.StrokeWidth = Math.Clamp(box.Height * 0.08f, 1.0f, 3.0f);
        paint.StrokeCap = SKStrokeCap.Round;
        paint.StrokeJoin = SKStrokeJoin.Round;
        _canvas.DrawLine(box.Left, y, box.Right, y, paint);
    }

    private void DrawMarkupSquiggly(SKRect box, SKColor color, SKPaint paint)
    {
        paint.Style = SKPaintStyle.Stroke;
        paint.BlendMode = SKBlendMode.SrcOver;
        paint.Color = WithAlpha(color, 230);
        paint.StrokeWidth = Math.Clamp(box.Height * 0.06f, 1.0f, 2.5f);
        paint.StrokeCap = SKStrokeCap.Round;
        paint.StrokeJoin = SKStrokeJoin.Round;

        float amplitude = Math.Clamp(box.Height * 0.08f, 1.0f, 3.0f);
        float step = Math.Max(2.0f, amplitude * 2.0f);
        float baseline = box.Top + box.Height * 0.16f;
        using var path = new SKPath();
        path.MoveTo(box.Left, baseline);

        bool up = true;
        for (float x = box.Left + step; x <= box.Right; x += step)
        {
            path.LineTo(x, baseline + (up ? amplitude : -amplitude));
            up = !up;
        }
        path.LineTo(box.Right, baseline);
        _canvas.DrawPath(path, paint);
    }

    private static SKColor AnnotationMarkupColor(PdfAnnotation annot)
    {
        if (annot.Color is { } color)
        {
            return ToColor(color);
        }

        // YELLOW for Highlight, black for the rest — and this is a DELIBERATE
        // divergence from mutool and pdftocairo, both of which paint an
        // uncoloured Highlight black.
        //
        // §12.5.6.10 defines Highlight as markup that "shall appear as
        // highlights" over text. §12.5.5 leaves the appearance unspecified when
        // there is no /AP, so nothing here is prescribed — but a BLACK
        // highlight is not an under-specified highlight, it is the opposite of
        // one: it hides the very text it exists to draw attention to.
        //
        // Rendered over three lines of body text, mutool's uncoloured Highlight
        // is indistinguishable from a redaction bar. For a tool whose entire
        // purpose is redaction, showing a reviewer a black bar over text that
        // has NOT been redacted is the most dangerous thing this renderer could
        // do — it invites exactly the wrong conclusion about what the document
        // still contains.
        //
        // An earlier version of this took mutool's black on the reasoning that
        // an unstated colour means the initial graphics state (§8.6.8,
        // DeviceGray 0). That was a description of what mutool does dressed up
        // as a rule; the spec does not say a Highlight defaults to black. Where
        // the spec is silent, excise picks the reading that serves the reader,
        // and #1015's "do not elect a renderer" cuts the same way: copying an
        // engine here would import a behaviour that is actively harmful in this
        // context.
        return annot.Subtype == PdfAnnotationSubtype.Highlight
            ? new SKColor(255, 255, 0)
            : SKColors.Black;
    }
}
