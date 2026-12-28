using Excise.Core.Content;
using Excise.Core.Document;
using Excise.Core.Graphics;
using Excise.Core.Primitives;

namespace Excise.Core.Text;

/// <summary>
/// #2065: where on the page each nested text carrier can put its text, so an
/// area redaction reports the carriers its area reaches rather than every
/// carrier on the page. Every bound here may only be too LARGE: a carrier whose
/// reach cannot be bounded gets none (<see cref="NestedTextCarrier.Reach"/> is
/// null) and is reported for any area.
/// <list type="bullet">
/// <item>A soft-mask group is a form clipped to its <c>/BBox</c> (§8.10.1),
/// placed by its <c>/Matrix</c> and the CTM at the <c>gs</c> (§11.6.5.2).</item>
/// <item>A tiling pattern repeats its cell over whatever is painted while it is
/// the colour (§8.7.3.1), so its text can be anywhere in that painting: the
/// union of every path, glyph and image painted from the <c>scn</c> until the
/// graphics state that holds it is gone.</item>
/// <item>A Type3 glyph procedure is not clipped (§9.6.4): its text is placed
/// through <c>/FontMatrix</c> and the text rendering matrix of each glyph the
/// page shows in that font, so its own letters are mapped through each.</item>
/// </list>
/// Only the page walk is in page space. A carrier first met inside another
/// carrier's probe, or a Type3 font shown there, has no reach.
/// </summary>
internal sealed class NestedCarrierReach(PdfPage page)
{
    private readonly PdfPage _page = page;

    // More distinct glyph orientations than this in one Type3 font and its
    // procedures are given no reach rather than a list that grows with the page.
    private const int MaxType3Placements = 256;

    private readonly Dictionary<PdfStream, CarrierReach> _carrierReach = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<PdfStream, List<PdfDictionary>> _procedureFonts = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<PdfDictionary, Type3Placements> _type3Placements = new(ReferenceEqualityComparer.Instance);

    // Patterns the current graphics state, or one a `q` saved, may hold as a
    // colour: each with the save depth at its `scn`. Once a `Q` restores to a
    // shallower depth, no state left holds it.
    private readonly List<(PdfStream Pattern, int Depth)> _paintingPatterns = new();
    internal int PaintingPatternCount => _paintingPatterns.Count;
    internal bool InPageSpace
    {
        get => _reachInPageSpace;
        set => _reachInPageSpace = value;
    }
    internal bool ShowFontIsType3
    {
        get => _showFontIsType3;
        set => _showFontIsType3 = value;
    }

    internal void TrimPaintingPatterns(int count)
    {
        if (_paintingPatterns.Count > count)
            _paintingPatterns.RemoveRange(count, _paintingPatterns.Count - count);
    }

    private PdfRectangle? _pathBox;
    private bool _reachInPageSpace;
    private bool _showFontIsType3;

    private sealed class CarrierReach
    {
        public bool Unbounded;
        public PdfRectangle? Box;

        public void Add(PdfRectangle r)
        {
            if (!Unbounded) Box = Box is { } b ? Union(b, r) : r;
        }
    }

    private sealed class Type3Placements
    {
        public bool Unbounded;
        // Glyph space to user space without its translation, and the box of the translations.
        public readonly Dictionary<(double A, double B, double C, double D), PdfRectangle> Origins = new();
    }

    internal void Reset()
    {
        _carrierReach.Clear();
        _procedureFonts.Clear();
        _type3Placements.Clear();
        _paintingPatterns.Clear();
        _pathBox = null;
        _reachInPageSpace = false;
        _showFontIsType3 = false;
    }

    /// <summary>A widget or annotation appearance starts from the default state: no pattern colour.</summary>
    internal void EndPageWalk()
    {
        _paintingPatterns.Clear();
        _pathBox = null;
    }

    private CarrierReach ReachEntry(PdfStream stream)
    {
        if (!_carrierReach.TryGetValue(stream, out var reach))
            _carrierReach[stream] = reach = new CarrierReach();
        return reach;
    }

    internal void NotePatternColour(PdfStream pattern, ContentStreamWalker walker)
    {
        if (_reachInPageSpace)
            _paintingPatterns.Add((pattern, walker.GraphicsStateDepth));
        else
            ReachEntry(pattern).Unbounded = true;
    }

    internal void NoteSoftMaskGroup(PdfStream group, ContentStreamWalker walker)
    {
        var reach = ReachEntry(group);
        if (_reachInPageSpace && ReadBox(group.GetOptional("BBox")) is { } bbox)
        {
            var matrix = ContentTransform.FromArray(_page.Document.Resolve(group.GetOptional("Matrix") ?? PdfNull.Instance) as PdfArray, _page.Document);
            reach.Add(matrix.Multiply(walker.Ctm).TransformBounds(bbox));
        }
        else
        {
            reach.Unbounded = true;
        }
    }

    internal void NoteType3Procedure(PdfStream procedure, PdfDictionary font)
    {
        if (!_procedureFonts.TryGetValue(procedure, out var fonts))
            _procedureFonts[procedure] = fonts = new List<PdfDictionary>();
        if (!fonts.Contains(font)) fonts.Add(font);
        if (!_reachInPageSpace) ReachEntry(procedure).Unbounded = true;
    }

    /// <summary>
    /// Path construction and painting, for the patterns that may be the colour.
    /// Called for every operator BEFORE the walker executes it, so the save
    /// depth read here is the one the previous operator left.
    /// </summary>
    internal void NotePaintOperator(string name, List<PdfObject> operands, ContentStreamWalker walker)
    {
        if (_paintingPatterns.Count == 0) return;
        var depth = walker.GraphicsStateDepth;
        _paintingPatterns.RemoveAll(p => p.Depth > depth);
        if (_paintingPatterns.Count == 0)
        {
            _pathBox = null;
            return;
        }

        switch (name)
        {
            case "m":
            case "l":
                AddPathPoints(operands, 2, walker);
                break;
            case "c":
                AddPathPoints(operands, 6, walker);
                break;
            case "v":
            case "y":
                AddPathPoints(operands, 4, walker);
                break;
            case "re":
                if (operands.Count >= 4 && TryNumber(operands[^4], out var x) && TryNumber(operands[^3], out var y) &&
                    TryNumber(operands[^2], out var w) && TryNumber(operands[^1], out var h))
                    AddPathBox(walker.Ctm.TransformBounds(new PdfRectangle(x, y, x + w, y + h).Normalize()));
                else
                    NoteUnwalkedPaint();
                break;
            case "f":
            case "F":
            case "f*":
                PaintPath(stroke: false, walker);
                break;
            case "S":
            case "s":
            case "B":
            case "B*":
            case "b":
            case "b*":
                PaintPath(stroke: true, walker);
                break;
            case "n":
                _pathBox = null;
                break;
        }
    }

    private void AddPathPoints(List<PdfObject> operands, int count, ContentStreamWalker walker)
    {
        if (operands.Count < count)
        {
            NoteUnwalkedPaint();
            return;
        }
        for (var i = operands.Count - count; i < operands.Count; i += 2)
        {
            if (!TryNumber(operands[i], out var x) || !TryNumber(operands[i + 1], out var y))
            {
                NoteUnwalkedPaint();
                return;
            }
            // A Bézier curve lies within the hull of its control points.
            var (px, py) = walker.TransformPoint(x, y);
            AddPathBox(new PdfRectangle(px, py, px, py));
        }
    }

    private void AddPathBox(PdfRectangle box) => _pathBox = _pathBox is { } b ? Union(b, box) : box;

    private void PaintPath(bool stroke, ContentStreamWalker walker)
    {
        if (_pathBox is { } box)
        {
            if (stroke)
            {
                // Half the line width, past a miter join at most MiterLimit times
                // that (§8.4.3.5), scaled by the CTM's longest stretch. A zero
                // width is the thinnest line the device draws.
                var ctm = walker.Ctm;
                var scale = Math.Sqrt(ctm.A * ctm.A + ctm.B * ctm.B) + Math.Sqrt(ctm.C * ctm.C + ctm.D * ctm.D);
                var reach = Math.Max(walker.LineWidth, 1) / 2 * Math.Max(walker.MiterLimit, 2) * Math.Max(scale, 1);
                box = Expand(box, reach);
            }
            AddToPaintingPatterns(box);
        }
        _pathBox = null;
    }

    internal void NoteImagePaint(ContentStreamWalker walker)
    {
        if (_paintingPatterns.Count > 0)
            AddToPaintingPatterns(walker.Ctm.TransformBounds(new PdfRectangle(0, 0, 1, 1)));
    }

    /// <summary>Something may paint with the pattern colour where this walk cannot see.</summary>
    internal void NoteUnwalkedPaint()
    {
        foreach (var (pattern, _) in _paintingPatterns)
            ReachEntry(pattern).Unbounded = true;
    }

    private void AddToPaintingPatterns(PdfRectangle box)
    {
        foreach (var (pattern, _) in _paintingPatterns)
            ReachEntry(pattern).Add(box);
    }

    internal void NoteGlyphPaint(in WalkedGlyph glyph, ContentStreamWalker walker)
    {
        if (_showFontIsType3 && walker.CurrentFont is { } font)
            NoteType3Glyph(font, walker);

        if (_paintingPatterns.Count == 0 || glyph.TextRenderMode is 3 or 7)
            return;
        if (_showFontIsType3)
        {
            // A glyph procedure that paints in the current colour is not
            // clipped to its glyph cell.
            NoteUnwalkedPaint();
            return;
        }
        // A glyph's outline can leave its advance × ascent cell (descenders,
        // overhangs): allow its own size around it.
        var cell = glyph.Cell.Normalize();
        AddToPaintingPatterns(Expand(cell, Math.Max(cell.Width, cell.Height)));
    }

    private void NoteType3Glyph(PdfDictionary font, ContentStreamWalker walker)
    {
        if (!_type3Placements.TryGetValue(font, out var placements))
            _type3Placements[font] = placements = new Type3Placements();
        if (placements.Unbounded) return;
        if (!_reachInPageSpace)
        {
            placements.Unbounded = true;
            return;
        }

        var fontMatrix = ContentTransform.FromArray(_page.Document.Resolve(font.GetOptional("FontMatrix") ?? PdfNull.Instance) as PdfArray, _page.Document);
        var m = fontMatrix.Multiply(walker.TextRenderingMatrix);
        var key = (m.A, m.B, m.C, m.D);
        var origin = new PdfRectangle(m.E, m.F, m.E, m.F);
        if (placements.Origins.TryGetValue(key, out var seen))
            placements.Origins[key] = Union(seen, origin);
        else if (placements.Origins.Count >= MaxType3Placements)
            placements.Unbounded = true;
        else
            placements.Origins[key] = origin;
    }

    /// <summary>
    /// The page-space bound of a probed carrier's text. <paramref name="drawn"/>
    /// is what the probe read, in the carrier's own space; null when it read nothing.
    /// </summary>
    internal PdfRectangle? ReachOf(PdfStream stream, IReadOnlyList<Letter>? drawn) =>
        BoundOf(stream, drawn) is { } r && double.IsFinite(r.Left) && double.IsFinite(r.Bottom) &&
        double.IsFinite(r.Right) && double.IsFinite(r.Top)
            ? r
            : null;   // a hostile matrix's NaN would intersect nothing

    private PdfRectangle? BoundOf(PdfStream stream, IReadOnlyList<Letter>? drawn)
    {
        if (_carrierReach.TryGetValue(stream, out var reach) && reach.Unbounded)
            return null;
        if (!_procedureFonts.TryGetValue(stream, out var fonts))
            return reach?.Box;

        // A Type3 glyph procedure: its own letters, through every placement of every font that uses it.
        if (drawn is not { Count: > 0 })
            return null;
        PdfRectangle? glyphSpace = null;
        foreach (var letter in drawn)
        {
            var r = letter.GlyphRectangle.Normalize();
            r = Expand(r, Math.Max(r.Width, r.Height));
            glyphSpace = glyphSpace is { } g ? Union(g, r) : r;
        }

        PdfRectangle? result = null;
        foreach (var font in fonts)
        {
            if (!_type3Placements.TryGetValue(font, out var placements) || placements.Unbounded ||
                placements.Origins.Count == 0)
                return null;
            foreach (var ((a, b, c, d), origins) in placements.Origins)
            {
                var linear = new ContentTransform(a, b, c, d, 0, 0).TransformBounds(glyphSpace!.Value);
                var placed = new PdfRectangle(linear.Left + origins.Left, linear.Bottom + origins.Bottom,
                    linear.Right + origins.Right, linear.Top + origins.Top);
                result = result is { } u ? Union(u, placed) : placed;
            }
        }
        return result;
    }

    private PdfRectangle? ReadBox(PdfObject? value)
    {
        if (_page.Document.Resolve(value ?? PdfNull.Instance) is not PdfArray { Count: >= 4 } array)
            return null;
        if (!TryNumber(_page.Document.Resolve(array[0]), out var x0) || !TryNumber(_page.Document.Resolve(array[1]), out var y0) ||
            !TryNumber(_page.Document.Resolve(array[2]), out var x1) || !TryNumber(_page.Document.Resolve(array[3]), out var y1))
            return null;
        return new PdfRectangle(x0, y0, x1, y1).Normalize();
    }

    private static PdfRectangle Union(PdfRectangle a, PdfRectangle b) => new(
        Math.Min(a.Left, b.Left), Math.Min(a.Bottom, b.Bottom), Math.Max(a.Right, b.Right), Math.Max(a.Top, b.Top));

    private static PdfRectangle Expand(PdfRectangle r, double by) =>
        new(r.Left - by, r.Bottom - by, r.Right + by, r.Top + by);

    private static bool TryNumber(PdfObject? obj, out double v)
    {
        switch (obj)
        {
            case PdfInteger i: v = i.Value; return true;
            case PdfReal r: v = r.Value; return true;
            default: v = 0; return false;
        }
    }
}
