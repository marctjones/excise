using Excise.Core.Document;
using Excise.Objects.Primitives;
using Excise.Rendering.Canvas;
using SkiaSharp;
using static Excise.Rendering.Annotations.AnnotationPaints;

namespace Excise.Rendering.Annotations;

/// <summary>Draws the border of a link.</summary>
internal sealed class LinkPainter
{
    private readonly PageCanvas _canvas;
    private readonly RenderOptions _options;

    internal LinkPainter(PageCanvas canvas, RenderOptions options)
    {
        _canvas = canvas;
        _options = options;
    }

    /// <summary>
    /// Border for a /Link that ships no /AP (§12.5.6.5). The width comes from
    /// <see cref="EffectiveLinkBorderWidth"/>, which resolves the §12.5.6.5 /
    /// Table 168 defaults rather than requiring the file to state one.
    /// </summary>
    /// <remarks>
    /// Link previously had an empty case, justified as "links without /C are
    /// intentionally invisible in print, matching every commercial viewer",
    /// with the concern that synthesising borders would obscure page content
    /// when a producer writes a large /Border width.
    ///
    /// The first half is measurably wrong. On isartor-6-6-1-t01-fail-a.pdf —
    /// a /Link with /BS &lt;&lt; /W 2 &gt;&gt;, /Border [0 0 2] and NO /C —
    /// at the scan's own 150 dpi:
    ///
    ///     pdftocairo  5973 inked px, black, bbox x81..626 y231..297
    ///     ghostscript 5950 inked px, black, bbox x83..624 y233..295
    ///     mutool         0
    ///     excise         0
    ///
    /// Both drawing renderers stroke a black 2pt rectangle on the annotation
    /// /Rect, matching /BS /W exactly. Two of three is a basis; the earlier
    /// two-oracle reading that called Link a mere renderer split was taken at
    /// 72 dpi WITHOUT Ghostscript, and adding the third opinion flipped it.
    ///
    /// The measured per-condition table is
    /// <c>tests/annotation-synthesis-policy.json</c> (rows <c>link.*</c>), and
    /// it is re-measured by AnnotationSynthesisPolicyGateTests — not restated
    /// here, because a free-text comment nothing re-measures is exactly what
    /// #993 removes.
    /// </remarks>
    internal void RenderLinkDefault(PdfAnnotation annot, SKRect rect)
    {
        var width = EffectiveLinkBorderWidth(annot);
        if (width <= 0)
            return;

        // The border must FIT the rectangle it borders — a stroke wider than
        // half the smaller side has already swallowed the annotation it is
        // supposed to outline.
        //
        // This is the one link rung where excise draws LESS than the majority,
        // and it is a deliberate deviation rather than a reading of the
        // evidence. Re-measured on a printable /Border [0 0 112] over a 100x100
        // /Rect (row link.width-exceeds-half-the-rect):
        //
        //     pdftocairo  40000 px, bbox (0,0)-(200,200)   the WHOLE PAGE
        //     ghostscript 11926 px, bbox (38,38)-(163,163) a bounded frame
        //     mutool          0
        //
        // Two of three draw something, so a bare majority rule would have
        // excise draw too — but they disagree by 3.4x on how much ink and do
        // not agree on the geometry at all: one covers the page, the other
        // clamps to a frame of its own choosing. There is no agreed picture to
        // copy, only a choice of which renderer to imitate, and the page
        // content underneath loses either way. Recorded as a deviation in
        // tests/annotation-synthesis-policy.json (with #885's original hazard
        // note) rather than silently obeyed or silently ignored.
        //
        // An earlier version of this comment cited pdf.js bug1552113 with
        // "ghostscript 0" as proof that Ghostscript refuses absurd borders.
        // That file's link carries no /F, so Ghostscript skipped the
        // annotation entirely — an abstention, not a refusal.
        float limit = Math.Min(rect.Width, rect.Height) / 2f;
        if (limit <= 0 || width > limit)
        {
            _options.Diagnostics?.Add(
                $"Link border width {width} exceeds half the annotation's smaller side " +
                $"({limit:0.#}); not drawn — it would cover the page rather than outline the link.");
            return;
        }

        using var paint = new SKPaint
        {
            IsAntialias = _options.AntiAlias,
            Style = SKPaintStyle.Stroke,
            StrokeWidth = (float)width,
        };

        if (annot.Color is { } color)
        {
            paint.Color = ToColor(color);
        }
        else
        {
            // Both oracles draw black when /C is absent.
            paint.Color = SKColors.Black;
        }

        _canvas.DrawRect(rect, paint);
    }

    /// <summary>
    /// The border width a /Link with no /AP is stroked with, resolving the
    /// spec's defaults instead of requiring the file to state one (#987).
    ///
    /// The ladder, and the measured verdict for each rung (72 dpi, one
    /// synthesized /Link per condition, /F 4 so Ghostscript does not abstain —
    /// see tests/annotation-synthesis-policy.json rows <c>link.*</c>):
    ///
    ///   /BS or /Border states a width  -> that width          poppler+gs draw
    ///   /BS present, no /W             -> 1 (Table 168)       poppler+gs draw
    ///   /Border present but unusable   -> 0, nothing drawn     nobody draws
    ///   neither key present            -> 1 (§12.5.6.5)       poppler+gs draw
    ///
    /// The last rung is the one #885 got wrong, and the correction matters
    /// because it is the COMMON case: it keyed on PdfAnnotation.BorderWidth
    /// being non-null ("only a file that explicitly asks for a visible border
    /// gets one"), decided on isartor-6-6-1-t01-fail-a.pdf, which does state
    /// /BS &lt;&lt; /W 2 &gt;&gt;. The no-key-at-all case was never measured.
    ///
    /// The apparent counter-evidence — pdfium bug_821454.pdf, where Ghostscript
    /// draws nothing on links with no /Border and no /BS — is not about borders
    /// at all: those annotations carry no /F, and Ghostscript renders only
    /// PRINTABLE annotations. Reading that zero as a "draws nothing" vote is
    /// the same class of error as reading a check mark's pixel count as a box.
    ///
    /// The third rung is not pedantry: /Border [0 0] (fewer than the three
    /// required entries) leaves BorderWidth null exactly as an absent /Border
    /// does, and poppler and Ghostscript BOTH draw nothing for it. A file that
    /// wrote a broken /Border has not asked for the default.
    /// </summary>
    private static double EffectiveLinkBorderWidth(PdfAnnotation annot)
    {
        if (annot.BorderWidth is { } stated) return stated;

        var raw = annot.RawDictionary;
        if (raw.GetOptional("BS") != null) return 1.0;
        if (raw.GetOptional("Border") != null) return 0.0;
        return 1.0;
    }
}
