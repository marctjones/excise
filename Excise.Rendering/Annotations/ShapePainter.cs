using Excise.Core.Document;
using Excise.Rendering.Paper;
using SkiaSharp;
using static Excise.Rendering.Annotations.AnnotationPaints;

namespace Excise.Rendering.Annotations;

/// <summary>Draws the annotations that state their own geometry: shapes, lines, ink and the border of a link.</summary>
internal sealed class ShapePainter
{
    private readonly PageCanvas _canvas;
    private readonly RenderOptions _options;

    internal ShapePainter(PageCanvas canvas, RenderOptions options)
    {
        _canvas = canvas;
        _options = options;
    }

    /// <summary>
    /// Stroke a Square or Circle annotation outline using its /C color
    /// and /BS width. These annotations are rare without /AP — most
    /// authoring tools bake an appearance — but the few that don't
    /// fall back here.
    /// </summary>
    internal void RenderShapeDefault(
        PdfAnnotation annot, SKRect rect, bool isEllipse)
    {
        // /IC FIRST — the interior is painted, then the border stroked over it
        // (§12.5.6.8 Table 178). excise ignored /IC entirely until #1055: on
        // Okular's annotation-square-circle-without-appearance.pdf both mutool
        // and pdftocairo fill the interior grey and excise left it white, so a
        // shape that OBSCURES page content in every other viewer showed the
        // text underneath here. That matters for a redaction reviewer, who is
        // deciding from the rendered page.
        if (annot.InteriorColor is { } interior)
        {
            using var fill = new SKPaint
            {
                IsAntialias = _options.AntiAlias,
                Style = SKPaintStyle.Fill,
                Color = ToColor(interior),
            };
            if (isEllipse) _canvas.DrawOval(rect, fill);
            else _canvas.DrawRect(rect, fill);
        }

        // The border needs /C; an annotation may legitimately carry /IC alone,
        // in which case the fill above is the whole appearance.
        if (annot.Color is not { } color) return;
        float borderWidth = (float)(annot.BorderWidth ?? 1.0);

        // §12.5.6.8: "the rectangle or ellipse shall be inset from the
        // annotation's Rect by the border width" — so the OUTER edge of the
        // stroke lands on /Rect. Skia strokes CENTRED on the path, so the path
        // has to move in by half the width for the ink to land there (#1073).
        //
        // excise stroked centred on /Rect, putting half the border outside it.
        // Measured, and it scaled exactly with the width:
        //
        //     border   /Rect px    mutool     pdftocairo   excise (before)
        //     1 pt     194 x 138   194 x 138  194 x 138    197 x 142
        //     3 pt     312 x 125   313 x 124  313 x 125    319 x 131
        //
        // Not cosmetic: /Rect is the geometry the redaction scrubber uses to
        // decide which annotations a redaction covers, so ink outside it was
        // ink the removal path did not know about. With the inset the drawn
        // ink lands inside /Rect and /Rect-based intersection is sufficient.
        //
        // Square and Circle ONLY. §12.5.6.8's inset language is specific to
        // these two; Polygon, PolyLine, Line and Ink draw on their own declared
        // geometry, not on /Rect, and insetting those would move ink the file
        // positions explicitly.
        var half = borderWidth / 2f;
        var stroked = new SKRect(
            rect.Left + half, rect.Top + half, rect.Right - half, rect.Bottom - half);
        // A border thicker than the annotation collapses the inset rect; fall
        // back to /Rect rather than drawing an inverted one.
        if (stroked.Width <= 0 || stroked.Height <= 0) stroked = rect;

        using var paint = new SKPaint
        {
            IsAntialias = _options.AntiAlias,
            Style = SKPaintStyle.Stroke,
            StrokeWidth = borderWidth,
            StrokeCap = SKStrokeCap.Butt,
            Color = ToColor(color),
            PathEffect = BorderDash(annot),
        };
        if (isEllipse) _canvas.DrawOval(stroked, paint);
        else _canvas.DrawRect(stroked, paint);
    }

    /// <summary>Line annotation (§12.5.6.7): draw /L as a segment.</summary>
    internal void RenderLineDefault(PdfAnnotation annot)
    {
        if (annot.LineEndpoints is not { } l) return;
        using var paint = StrokePaint(annot, _options.AntiAlias);
        if (paint == null) return;
        _canvas.DrawLine((float)l.X1, (float)l.Y1, (float)l.X2, (float)l.Y2, paint);
    }

    /// <summary>
    /// Polygon (<paramref name="close"/> true) and PolyLine (false), §12.5.6.9.
    ///
    /// <para>#1069: only a Polygon has an INTERIOR, and only a Polygon fills it
    /// with <c>/IC</c>. excise stroked and never filled, so a Polygon over page
    /// content showed the content through — a shape that obscures in every
    /// other viewer was transparent here. Same defect shape as #1055 for
    /// Square/Circle, and the same fix order: interior first, stroke over it
    /// (§12.5.6.8 Table 178).</para>
    ///
    /// <para><b>An /IC with no /C still draws.</b> Measured at 150 dpi on a
    /// Polygon carrying /IC and no /C: mutool 42,777 inked px, pdftocairo
    /// 44,102, excise 0. Both fill it. This does NOT contradict #889 and
    /// <c>ShapeAnnotationSynthesisTests.ShapeWithoutColor_DrawsNothing</c>,
    /// which pins the case where there is NO colour of any kind — with neither
    /// /C nor /IC there is genuinely nothing to draw with, and mutool agrees.
    /// Here the file states an interior colour and excise was ignoring it.</para>
    ///
    /// <para>⚠️ The issue also claimed the path was not closed. It was:
    /// <c>path.Close()</c> was already here and the stroked outline matches both
    /// oracles edge for edge. That half of #1069 was my misreading of a
    /// low-resolution render, re-measured before implementing rather than
    /// "fixed".</para>
    /// </summary>
    internal void RenderVertexShapeDefault(PdfAnnotation annot, bool close)
    {
        if (annot.Vertices is not { Count: >= 2 } verts) return;

        using var path = new SKPath();
        path.MoveTo((float)verts[0].X, (float)verts[0].Y);
        for (int i = 1; i < verts.Count; i++)
            path.LineTo((float)verts[i].X, (float)verts[i].Y);
        if (close) path.Close();

        // A PolyLine is an open path and has no interior to fill; /IC is a
        // Polygon entry (§12.5.6.9 Table 179).
        if (close && annot.InteriorColor is { } interior)
        {
            using var fill = new SKPaint
            {
                IsAntialias = _options.AntiAlias,
                Style = SKPaintStyle.Fill,
                Color = ToColor(interior),
            };
            _canvas.DrawPath(path, fill);
        }

        using var paint = StrokePaint(annot, _options.AntiAlias);
        if (paint == null) return;
        _canvas.DrawPath(path, paint);
    }

    /// <summary>
    /// Ink annotation (§12.5.6.13): /InkList is a list of strokes, each a flat
    /// list of points. Drawn as polylines rather than smoothed curves — the
    /// spec describes interpolation as producer-defined, and a polyline through
    /// the declared points is the reading that invents least.
    /// </summary>
    internal void RenderInkDefault(PdfAnnotation annot)
    {
        if (annot.InkStrokes is not { Count: > 0 } strokes) return;
        using var paint = StrokePaint(annot, _options.AntiAlias);
        if (paint == null) return;

        foreach (var stroke in strokes)
        {
            if (stroke.Count == 0) continue;
            if (stroke.Count == 1)
            {
                // A single point still marks the page in every viewer that
                // renders Ink at all; a zero-length polyline would not.
                _canvas.DrawPoint((float)stroke[0].X, (float)stroke[0].Y, paint);
                continue;
            }
#pragma warning disable CA2000 // #2363: declared with using; the analyzer misreads the loop
            using var path = new SKPath();
#pragma warning restore CA2000
            path.MoveTo((float)stroke[0].X, (float)stroke[0].Y);
            for (int i = 1; i < stroke.Count; i++)
                path.LineTo((float)stroke[i].X, (float)stroke[i].Y);
            _canvas.DrawPath(path, paint);
        }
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
