using Excise.Rendering.Canvas;
using SkiaSharp;

namespace Excise.Rendering.PageContent;

/// <summary>
/// Glyphs to paint in one step, in the glyph frame of their run: a whole run, or one letter of it.
/// <see cref="TextRunPaint"/> decides what is painted; this says what the shapes are. The outline is
/// made when it is first asked for and then serves the fill, the stroke and the clip alike.
/// </summary>
internal abstract class TextRunGlyphs(TextRunPaint run) : IDisposable
{
    private SKPath? _outline;
    private bool _hasOutline;

    protected TextRunPaint Run { get; } = run;

    /// <summary>The outlines, placed. Null or empty for spaces and for faces that hold only bitmaps.</summary>
    internal SKPath? Outline
    {
        get
        {
            if (!_hasOutline)
            {
                _outline = CreateOutline();
                _hasOutline = true;
            }
            return _outline;
        }
    }

    protected abstract SKPath? CreateOutline();

    /// <summary>Draws the glyphs through the platform's scaler, where the outline does not serve.</summary>
    internal abstract void DrawText(SKPaint paint);

    /// <summary>The glyphs one by one, as printing collects them.</summary>
    internal abstract PlacedGlyph[] Placed();

    /// <summary>False when the outline belongs to the page's outline cache.</summary>
    protected virtual bool OwnsOutline => true;

    /// <summary>Lets go of the outline, because the glyphs change or are done.</summary>
    protected void ReleaseOutline()
    {
        if (OwnsOutline)
            _outline?.Dispose();
        _outline = null;
        _hasOutline = false;
    }

    public virtual void Dispose() => ReleaseOutline();
}

/// <summary>
/// A run of glyph ids. Without <paramref name="positions"/> each glyph follows the one before at the
/// font's own advance. <paramref name="scales"/> narrows the glyphs of a substitute font.
/// </summary>
internal sealed class GlyphIdRun(TextRunPaint run, ushort[] ids, SKPoint[]? positions, float[]? scales = null)
    : TextRunGlyphs(run)
{
    private SKTextBlob? _blob;

    protected override SKPath CreateOutline() =>
        Run.Context.BuildGlyphIdTextPath(ids, positions, scales, Run.PdfFont.Typeface!, Run.Font);

    internal override void DrawText(SKPaint paint)
    {
        if (scales != null)
        {
            Run.Context.DrawPositionedGlyphIds(ids, positions!, scales, Run.Font, paint);
            return;
        }

        _blob ??= positions != null
            ? RenderContext.BuildPositionedGlyphBlob(ids, positions, Run.Font)
            : RenderContext.BuildGlyphBlob(ids, Run.Font);
        if (_blob != null)
            Run.Context.DrawCanvas.DrawText(_blob, 0, 0, paint);
    }

    internal override PlacedGlyph[] Placed() => Run.Context.Placed(ids, positions, scales, Run.Font);

    public override void Dispose()
    {
        _blob?.Dispose();
        base.Dispose();
    }
}

/// <summary>
/// One letter of a substitute font at a time, scaled to the width the PDF gives it. The same object
/// moves along the run, so that a letter costs no objects of its own.
/// </summary>
internal sealed class SubstituteLetter(TextRunPaint run, int runLength) : TextRunGlyphs(run)
{
    private string _text = "";
    private int _index;
    private float _x;
    private float _scale;

    internal void MoveTo(string text, int index, float x, float scale)
    {
        ReleaseOutline();
        (_text, _index, _x, _scale) = (text, index, x, scale);
    }

    protected override SKPath? CreateOutline() =>
        Run.Context.BuildScaledGlyphPath(Run.Font, Run.PdfFont.Typeface!, _text, _x, _scale);

    internal override void DrawText(SKPaint paint) =>
        Run.Context.DrawFallbackGlyph(_text, _x, _scale, Run.Font, paint);

    internal override PlacedGlyph[] Placed()
    {
        var shown = Run.Context.ShownGlyphText;
        return [new PlacedGlyph(
            Run.Font.GetGlyphs(_text)[0], new SKPoint(_x, 0), _scale,
            shown?.Count == runLength ? shown[_index] : _text)];
    }
}

/// <summary>A string drawn at the font's own advances, when nothing in the PDF places its glyphs.</summary>
internal sealed class UnplacedString(TextRunPaint run, string text) : TextRunGlyphs(run)
{
    protected override SKPath? CreateOutline() =>
        Run.Context.GetCachedGlyphOutline(Run.Font, Run.PdfFont.Typeface!, text);

    protected override bool OwnsOutline => false;

    internal override void DrawText(SKPaint paint) =>
        Run.Context.DrawCanvas.DrawText(text, 0, 0, Run.Font, paint);

    internal override PlacedGlyph[] Placed() => PageCanvas.Place(text, Run.Font);
}
