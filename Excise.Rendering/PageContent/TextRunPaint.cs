using Excise.Rendering.Fonts;
using SkiaSharp;

namespace Excise.Rendering.PageContent;

/// <summary>
/// Paint of one text run: its font, paints and place on the page, and the one order of steps
/// (fill, stroke, clip, each plain or through a pattern) that every kind of text goes through.
/// <see cref="TextRunGlyphs"/> gives the shapes. Layout and spacing are owned by
/// <see cref="TextRunLayout"/>, <see cref="CidRunLayout"/> and <see cref="TextRunSpacing"/>;
/// <see cref="SimpleTextRun"/> chooses how a simple font's text becomes glyphs.
/// </summary>
internal sealed class TextRunPaint : IDisposable
{
    private readonly float _x;
    private readonly float _y;
    private readonly float _horizontalScale;

    // Null when the render mode or a pattern leaves nothing to paint in one colour.
    private readonly SKPaint? _fill;
    private readonly SKPaint? _stroke;
    private readonly SKPathEffect? _dash;

    // Outlines collected over the run: a pattern paints them all at once (#2229), and a clipping
    // render mode adds them to the text object's clip.
    private readonly SKPath? _fillPatternOutline;
    private readonly SKPath? _strokePatternOutline;
    private readonly SKPath? _clipOutline;

    private TextRunPaint(RenderContext context, ResolvedRenderFont pdfFont, bool isVertical = false)
    {
        Context = context;
        PdfFont = pdfFont;
        Spacing = TextRunSpacing.Capture(context);
        Font = RenderContext.CreateTextFont(pdfFont.Typeface!, Spacing.EffectiveSize);
        (_x, _y) = context.PenOriginWithRise();
        // Vertical writing has no horizontal scaling (§9.3.4).
        _horizontalScale = isVertical ? 1f : Spacing.HorizontalScaleFactor;

        if (Spacing.Fills)
        {
            if (context.DrawFillPatternName != null)
                _fillPatternOutline = new SKPath();
            else
                _fill = context.CreateTextPaint(SKPaintStyle.Fill, context.DrawFillColor, context.DrawFillAlpha);
        }

        if (Spacing.Strokes)
        {
            if (context.DrawStrokePatternName != null)
            {
                _strokePatternOutline = new SKPath();
            }
            else
            {
                _stroke = context.CreateTextPaint(SKPaintStyle.Stroke, context.DrawStrokeColor, context.DrawStrokeAlpha);
                _dash = context.DrawDashEffect();
                if (_dash != null)
                    _stroke.PathEffect = _dash;
            }
        }

        if (Spacing.Clips)
            _clipOutline = new SKPath();
    }

    internal RenderContext Context { get; }

    internal ResolvedRenderFont PdfFont { get; }

    internal SKFont Font { get; }

    internal TextRunSpacing Spacing { get; }

    private bool MarksPage => Spacing.Fills || Spacing.Strokes;

    internal static void PaintSimple(RenderContext context, string text, byte[]? sourceBytes = null)
    {
        if (!CanPaint(context))
            return;

        using var run = new TextRunPaint(context, context.DrawFont!);
        if (run.MarksPage)
            MissingGlyphs.Report(context.DrawOptions.MissingFontSink, context.Document, run.PdfFont, text, run.Font);
        run.Begin();
        SimpleTextRun.Paint(run, text, sourceBytes);
        run.End();
    }

    internal static void PaintCid(RenderContext context, byte[] bytes)
    {
        if (!CanPaint(context) || bytes.Length == 0)
            return;
        var pdfFont = context.DrawFont!;
        var cids = RenderContext.DecodeCidRun(bytes, pdfFont, out var decoded);
        if (cids.Length == 0)
            return;

        using var run = new TextRunPaint(context, pdfFont, pdfFont.CidIsVertical);
        var placed = CidRunLayout.Place(context, cids, decoded, pdfFont, run.Font, run.Spacing);
        if (run.MarksPage)
            MissingGlyphs.Report(context.DrawOptions.MissingFontSink, context.Document, pdfFont, cids, decoded, placed.GlyphIds);
        run.Begin();
        using (var glyphs = new GlyphIdRun(run, placed.GlyphIds, placed.Positions, placed.FallbackScales))
            run.Paint(glyphs);
        run.End();
    }

    // A clip-only Type 3 glyph pass (Tr 7, #514) executes the CharProc
    // for coverage only — nested text it shows must not mark the page.
    private static bool CanPaint(RenderContext context) =>
        context.InTextBlock && context.DrawFont?.Typeface != null && context.DrawTextMarksPage;

    /// <summary>
    /// Fills, strokes and clips as the text rendering mode says (§9.3.6). A paint through a pattern and
    /// a clip only collect the outline here; <see cref="End"/> uses them.
    /// </summary>
    internal void Paint(TextRunGlyphs glyphs)
    {
        if (_fill != null)
            Context.FillText(glyphs, Font, _fill);
        else
            Collect(glyphs, _fillPatternOutline);

        if (_stroke != null)
            Context.StrokeText(glyphs, Font, _stroke);
        else
            Collect(glyphs, _strokePatternOutline);

        Collect(glyphs, _clipOutline);
    }

    private static void Collect(TextRunGlyphs glyphs, SKPath? collected)
    {
        if (collected != null && glyphs.Outline is { IsEmpty: false } outline)
            collected.AddPath(outline, SKPathAddMode.Append);
    }

    // GLYPH FRAME between Begin and End: everything draws inside the matrix
    // CreateTextRenderingMatrix builds, and that matrix already carries the
    // sign of a negative Tf size as a basis flip (#970).
    private void Begin()
    {
        Context.DrawCanvas.Save();
        var textMatrix = Context.CreateTextRenderingMatrix(_x, _y, _horizontalScale, Spacing.YSign);
        Context.DrawCanvas.Concat(in textMatrix);
    }

    private void End()
    {
        Context.AddPendingTextClipPath(_clipOutline, _x, _y, _horizontalScale, Spacing.YSign);
        Context.DrawCanvas.Restore();
        Context.RenderTextPatternFill(_fillPatternOutline, _x, _y, _horizontalScale, Spacing.YSign);
        Context.RenderTextPatternStroke(_strokePatternOutline, _x, _y, _horizontalScale, Spacing.YSign);
    }

    public void Dispose()
    {
        _fill?.Dispose();
        _stroke?.Dispose();
        _dash?.Dispose();
        _fillPatternOutline?.Dispose();
        _strokePatternOutline?.Dispose();
        _clipOutline?.Dispose();
        Font.Dispose();
    }
}
