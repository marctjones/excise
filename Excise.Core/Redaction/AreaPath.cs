using Excise.Core.Content;
using Excise.Core.Graphics;
using Excise.Core.Primitives;

namespace Excise.Core.Redaction;

/// <summary>
/// One path of a content stream, from its first construction operator to the one that paints or ends it, and what
/// is left of it once the part inside an area is cut out.
/// </summary>
/// <remarks>
/// <para>A segment is cut where it meets the area's edges, in the path's own coordinates, so what stays outside keeps
/// its numbers and no matrix has to be inverted.</para>
/// <para><b>Filled</b> (and clipping) outlines: each stretch inside the area becomes the straight line between the
/// points where the outline enters and leaves. An area is convex, so the winding of every point outside it stays the
/// same, for both fill rules. <b>Stroked</b> outlines get a gap instead.</para>
/// </remarks>
internal sealed class AreaPath
{
    /// <summary>How far, in points, something must reach into the area to count: a border that only touches it stays.</summary>
    private const double Touch = 1e-3;

    /// <summary>Two points for a line, four for a curve, in the path's own coordinates.</summary>
    private readonly record struct Segment((double X, double Y)[] Points, ContentTransform Matrix)
    {
        public (double X, double Y) Start => Points[0];
        public (double X, double Y) End => Points[^1];
        public bool IsLine => Points.Length == 2;
    }

    private sealed class Subpath(bool isRectangle, (double X, double Y) start, ContentTransform matrix)
    {
        public bool IsRectangle { get; } = isRectangle;
        public (double X, double Y) Start { get; } = start;
        public ContentTransform Matrix { get; } = matrix;
        public List<Segment> Segments { get; } = [];
        public bool Closed { get; set; }
        public (double X, double Y) End => Segments.Count > 0 ? Segments[^1].End : Start;
    }

    private readonly List<Subpath> _subpaths = [];
    private readonly HashSet<Subpath> _letters = [];
    private Subpath? _open;
    private (double X, double Y)? _current;
    private ContentTransform? _matrix;

    private double _left = double.MaxValue, _bottom = double.MaxValue, _right = double.MinValue, _top = double.MinValue;

    public bool IsEmpty => _subpaths.Count == 0;

    /// <summary>The matrix changed inside the path, which no file should do; such a path can't be written again.</summary>
    public bool HasSeveralMatrices { get; private set; }

    /// <summary>On the page, with the control points of curves.</summary>
    public PdfRectangle Bounds => new(_left, _bottom, _right, _top);

    /// <summary>Add a path construction operator.</summary>
    public void Add(ContentOperator op)
    {
        var matrix = op.GraphicsTransform ?? ContentTransform.Identity;
        if (_matrix is { } earlier && earlier != matrix) HasSeveralMatrices = true;
        _matrix = matrix;
        var n = op.ExecutedOperands.Select(o => o.TryGetNumber(out var value) ? value : 0).ToArray();
        switch (op.Name)
        {
            case "m" when n.Length >= 2:
                Begin((n[0], n[1]), matrix);
                break;
            case "l" when n.Length >= 2:
                Extend(matrix, (n[0], n[1]));
                break;
            case "c" when n.Length >= 6:
                Extend(matrix, (n[0], n[1]), (n[2], n[3]), (n[4], n[5]));
                break;
            case "v" when n.Length >= 4 && _current is { } from:
                Extend(matrix, from, (n[0], n[1]), (n[2], n[3]));
                break;
            case "y" when n.Length >= 4:
                Extend(matrix, (n[0], n[1]), (n[2], n[3]), (n[2], n[3]));
                break;
            case "re" when n.Length >= 4:
                Begin((n[0], n[1]), matrix, isRectangle: true);
                Extend(matrix, (n[0] + n[2], n[1]));
                Extend(matrix, (n[0] + n[2], n[1] + n[3]));
                Extend(matrix, (n[0], n[1] + n[3]));
                Close();
                break;
            case "h":
                Close();
                break;
        }
    }

    /// <summary>What <c>h</c> does, and <c>s</c>, <c>b</c> and <c>b*</c> before they paint.</summary>
    public void Close()
    {
        if (_open == null) return;
        _open.Closed = true;
        _current = _open.Start;
        _open = null;   // what follows without an m starts a new one at the same point
    }

    private void Begin((double X, double Y) at, ContentTransform matrix, bool isRectangle = false)
    {
        _subpaths.Add(_open = new Subpath(isRectangle, at, matrix));
        _current = at;
        Grow(matrix, at);
    }

    private void Extend(ContentTransform matrix, params (double X, double Y)[] points)
    {
        if (_current is not { } from) return;   // nothing to draw from: no reader draws it
        if (_open == null) Begin(from, matrix);
        _open!.Segments.Add(new Segment([from, .. points], matrix));
        _current = points[^1];
        foreach (var point in points) Grow(matrix, point);
    }

    private void Grow(ContentTransform matrix, (double X, double Y) point)
    {
        var (x, y) = matrix.TransformPoint(point.X, point.Y);
        _left = Math.Min(_left, x);
        _right = Math.Max(_right, x);
        _bottom = Math.Min(_bottom, y);
        _top = Math.Max(_top, y);
    }

    /// <summary>
    /// The construction operators of the outline as a fill sees it, without what lies inside <paramref name="area"/>;
    /// none when nothing is left, null when nothing has to change.
    /// </summary>
    /// <param name="keepCutRectangles">
    /// Leave a rectangle that is only partly inside as it is. For clips: one says no more than where a line or a cell
    /// ends, and text that moves up to a closed gap must not be cut off by it.
    /// </param>
    public List<ContentOperator>? Filled(PdfRectangle area, bool keepCutRectangles = false) => Cut(area, (subpath, output) =>
    {
        var pieces = Pieces(subpath, area, closed: true);
        if (!pieces.Exists(p => p.Inside))
            return subpath.Segments.Count == 0 && IsInside(subpath.Matrix, subpath.Start, area);
        if (pieces.TrueForAll(p => p.Inside)) return true;
        if (keepCutRectangles && subpath.IsRectangle) return false;
        pieces = StartOutside(pieces);
        // A side that runs straight through the area is already the line between where it enters and leaves.
        var changed = false;
        output.Add(ContentOperator.MoveTo(pieces[0].Segment.Start.X, pieces[0].Segment.Start.Y));
        for (var i = 0; i < pieces.Count; i++)
        {
            if (!pieces[i].Inside)
            {
                output.Add(Draw(pieces[i].Segment));
                continue;
            }
            var first = i;
            while (i + 1 < pieces.Count && pieces[i + 1].Inside) i++;
            changed |= i > first || !pieces[i].Segment.IsLine;
            output.Add(ContentOperator.LineTo(pieces[i].Segment.End.X, pieces[i].Segment.End.Y));
        }
        output.Add(ContentOperator.ClosePath());
        return changed;
    });

    /// <summary>As <see cref="Filled"/>, for a stroke: the parts inside the area become gaps.</summary>
    public List<ContentOperator>? Stroked(PdfRectangle area) => Cut(area, (subpath, output) =>
    {
        var pieces = Pieces(subpath, area, subpath.Closed);
        if (!pieces.Exists(p => p.Inside))
            return subpath.Segments.Count == 0 && IsInside(subpath.Matrix, subpath.Start, area);
        if (subpath.Closed && pieces.Exists(p => !p.Inside)) pieces = StartOutside(pieces);
        var drawing = false;
        foreach (var (segment, inside) in pieces)
        {
            if (!inside && !drawing) output.Add(ContentOperator.MoveTo(segment.Start.X, segment.Start.Y));
            if (!inside) output.Add(Draw(segment));
            drawing = !inside;
        }
        return true;
    });

    /// <summary>
    /// Whether all that the path has in the area of a word is straight lines and bars that pass it on both sides, such as
    /// the underline or the highlight of a whole sentence. An outline of letters is neither.
    /// </summary>
    public bool OnlyPassesAlong(PdfRectangle word) => _subpaths.TrueForAll(subpath =>
    {
        var bounds = BoundsOf(subpath);
        if (!(bounds.Left < word.Right && bounds.Right > word.Left && bounds.Bottom < word.Top && bounds.Top > word.Bottom)) return true;
        var passes = word.Width >= word.Height
            ? bounds.Left < word.Left && bounds.Right > word.Right
            : bounds.Bottom < word.Bottom && bounds.Top > word.Top;
        return passes && (subpath.Segments.Count == 1 || subpath.Segments.TrueForAll(IsLevelOrUpright));

        static bool IsLevelOrUpright(Segment s) =>
            s.IsLine && (s.Matrix.TransformPoint(s.Start.X, s.Start.Y), s.Matrix.TransformPoint(s.End.X, s.End.Y)) is var (a, b)
            && (Math.Abs(a.X - b.X) < Touch || Math.Abs(a.Y - b.Y) < Touch);
    });

    /// <summary>
    /// Take the outlined letters of a word out whole. The word's box comes from the text on the page, which need not
    /// fit the drawing exactly, and the tail of a g below it would still tell the letter.
    /// </summary>
    public void DropLettersOf(PdfRectangle word)
    {
        var level = word.Width >= word.Height;
        var size = Math.Min(word.Width, word.Height);
        var letters = _subpaths.Where(s => !s.IsRectangle).Select(BoundsOf).Where(b => level
            ? IsLetter(b.Left, b.Right, b.Bottom, b.Top, word.Left, word.Right, word.Bottom, word.Top)
            : IsLetter(b.Bottom, b.Top, b.Left, b.Right, word.Bottom, word.Top, word.Left, word.Right)).ToList();
        // Its middle within the word, and a quarter of its height at least in the line.
        bool IsLetter(double from, double to, double low, double high, double start, double end, double bottom, double top) =>
            (from + to) / 2 > start && (from + to) / 2 < end && to - from <= 1.5 * size && high - low <= 1.5 * size
            && Math.Min(high, top) - Math.Max(low, bottom) > (high - low) / 4;

        // With the holes in them, which would be filled without the outline around them.
        foreach (var subpath in _subpaths)
        {
            var bounds = BoundsOf(subpath);
            if (letters.Exists(letter => letter.Contains(bounds))) _letters.Add(subpath);
        }
    }

    private static PdfRectangle BoundsOf(Subpath subpath)
    {
        var points = subpath.Segments.SelectMany(s => s.Points).Append(subpath.Start)
            .Select(p => subpath.Matrix.TransformPoint(p.X, p.Y)).ToList();
        return new PdfRectangle(points.Min(p => p.X), points.Min(p => p.Y), points.Max(p => p.X), points.Max(p => p.Y));
    }

    /// <param name="cut">Writes what is left of a subpath, and says whether that differs from the subpath.</param>
    private List<ContentOperator>? Cut(PdfRectangle area, Func<Subpath, List<ContentOperator>, bool> cut)
    {
        var output = new List<ContentOperator>();
        var changed = false;
        foreach (var subpath in _subpaths)
        {
            if (_letters.Contains(subpath))
            {
                changed = true;
                continue;
            }
            var left = new List<ContentOperator>();
            if (cut(subpath, left))
            {
                changed = true;
                output.AddRange(left);
            }
            else output.AddRange(Whole(subpath));
        }
        return changed ? output : null;
    }

    /// <summary>The whole outline again, for a path that has to be written twice.</summary>
    public List<ContentOperator> Whole() => _subpaths.SelectMany(Whole).ToList();

    private static IEnumerable<ContentOperator> Whole(Subpath subpath)
    {
        if (subpath.IsRectangle)
        {
            var (from, opposite) = (subpath.Start, subpath.Segments[1].End);
            yield return ContentOperator.Rectangle(from.X, from.Y, opposite.X - from.X, opposite.Y - from.Y);
            yield break;
        }
        yield return ContentOperator.MoveTo(subpath.Start.X, subpath.Start.Y);
        foreach (var segment in subpath.Segments) yield return Draw(segment);
        if (subpath.Closed) yield return ContentOperator.ClosePath();
    }

    private static ContentOperator Draw(Segment segment)
    {
        var p = segment.Points;
        return segment.IsLine
            ? ContentOperator.LineTo(p[1].X, p[1].Y)
            : ContentOperator.CurveTo(p[1].X, p[1].Y, p[2].X, p[2].Y, p[3].X, p[3].Y);
    }

    /// <summary>A closed outline from the first piece outside the area that follows one inside it.</summary>
    private static List<(Segment Segment, bool Inside)> StartOutside(List<(Segment Segment, bool Inside)> pieces)
    {
        var at = Enumerable.Range(0, pieces.Count)
            .First(i => !pieces[i].Inside && pieces[(i + pieces.Count - 1) % pieces.Count].Inside);
        return [.. pieces.Skip(at), .. pieces.Take(at)];
    }

    /// <summary>The segments, divided where they cross the area's edges.</summary>
    private static List<(Segment Segment, bool Inside)> Pieces(Subpath subpath, PdfRectangle area, bool closed)
    {
        // Up to the very edge counts as inside for a whole outline, such as one the area was drawn around exactly.
        var all = subpath.Segments.SelectMany(s => s.Points.Select(p => s.Matrix.TransformPoint(p.X, p.Y))).ToList();
        if (all.TrueForAll(p => p.X >= area.Left - Touch && p.X <= area.Right + Touch
                                && p.Y >= area.Bottom - Touch && p.Y <= area.Top + Touch))
            return subpath.Segments.Select(s => (s, true)).ToList();

        var pieces = new List<(Segment, bool)>();
        foreach (var segment in subpath.Segments) Divide(segment, area, pieces);
        if (closed && subpath.Segments.Count > 0 && subpath.End != subpath.Start)
            Divide(new Segment([subpath.End, subpath.Start], subpath.Matrix), area, pieces);
        return pieces;
    }

    private static void Divide(Segment segment, PdfRectangle area, List<(Segment, bool)> pieces)
    {
        var x = segment.Points.Select(p => segment.Matrix.TransformPoint(p.X, p.Y).X).ToArray();
        var y = segment.Points.Select(p => segment.Matrix.TransformPoint(p.X, p.Y).Y).ToArray();
        var (left, bottom, right, top) = (area.Left + Touch, area.Bottom + Touch, area.Right - Touch, area.Top - Touch);
        if (x.Max() <= left || x.Min() >= right || y.Max() <= bottom || y.Min() >= top)
        {
            pieces.Add((segment, false));
            return;
        }
        if (x.Min() > left && x.Max() < right && y.Min() > bottom && y.Max() < top)
        {
            pieces.Add((segment, true));
            return;
        }

        List<double> cuts = [0, .. Crossings(x, left), .. Crossings(x, right), .. Crossings(y, bottom), .. Crossings(y, top), 1];
        cuts.Sort();
        var runs = new List<(double From, double To, bool Inside)>();
        for (var i = 1; i < cuts.Count; i++)
        {
            var (from, to) = (cuts[i - 1], cuts[i]);
            if (to <= from) continue;
            var (px, py) = (At(x, (from + to) / 2), At(y, (from + to) / 2));
            var inside = px > left && px < right && py > bottom && py < top
                         // Where an earlier cut ended, rounding can leave a sliver.
                         && (from == 0 && to == 1 || Math.Abs(At(x, to) - At(x, from)) + Math.Abs(At(y, to) - At(y, from)) > Touch
                             || Math.Abs(px - At(x, from)) + Math.Abs(py - At(y, from)) > Touch);
            if (runs.Count > 0 && runs[^1].Inside == inside) runs[^1] = (runs[^1].From, to, inside);
            else runs.Add((from, to, inside));
        }
        foreach (var (from, to, inside) in runs)
            pieces.Add((from == 0 && to == 1 ? segment : segment with { Points = Part(segment.Points, from, to) }, inside));
    }

    private static bool IsInside(ContentTransform matrix, (double X, double Y) point, PdfRectangle area)
    {
        var (x, y) = matrix.TransformPoint(point.X, point.Y);
        return x > area.Left + Touch && x < area.Right - Touch && y > area.Bottom + Touch && y < area.Top - Touch;
    }

    /// <summary>One coordinate of a line or curve at <paramref name="t"/>.</summary>
    private static double At(double[] p, double t)
    {
        var u = 1 - t;
        return p.Length == 2
            ? u * p[0] + t * p[1]
            : u * u * u * p[0] + 3 * u * u * t * p[1] + 3 * u * t * t * p[2] + t * t * t * p[3];
    }

    /// <summary>Where between 0 and 1 a coordinate takes <paramref name="value"/>.</summary>
    private static List<double> Crossings(double[] p, double value)
    {
        var found = new List<double>();
        List<double> turns = [0, .. Turns(p), 1];   // between two of them the coordinate only rises or only falls
        for (var i = 1; i < turns.Count; i++)
        {
            var (low, high) = (turns[i - 1], turns[i]);
            var rises = At(p, low) < value;
            if (rises == At(p, high) < value) continue;
            for (var step = 0; step < 60; step++)
            {
                var middle = (low + high) / 2;
                if (At(p, middle) < value == rises) low = middle;
                else high = middle;
            }
            found.Add((low + high) / 2);
        }
        return found;
    }

    /// <summary>Where a curve's coordinate turns back, in order.</summary>
    private static List<double> Turns(double[] p)
    {
        if (p.Length == 2) return [];
        var a = -p[0] + 3 * p[1] - 3 * p[2] + p[3];
        var b = 2 * (p[0] - 2 * p[1] + p[2]);
        var c = p[1] - p[0];
        List<double> turns = [];
        if (Math.Abs(a) < 1e-12)
        {
            if (Math.Abs(b) > 1e-12) turns.Add(-c / b);
        }
        else if (b * b - 4 * a * c is >= 0 and var d)
        {
            turns.Add((-b - Math.Sqrt(d)) / (2 * a));
            turns.Add((-b + Math.Sqrt(d)) / (2 * a));
        }
        turns.RemoveAll(t => !(t > 0 && t < 1));
        turns.Sort();
        return turns;
    }

    /// <summary>The points of the part of a line or curve between two places on it.</summary>
    private static (double X, double Y)[] Part((double X, double Y)[] p, double from, double to)
    {
        if (p.Length == 2) return [from == 0 ? p[0] : Between(p[0], p[1], from), to == 1 ? p[1] : Between(p[0], p[1], to)];
        if (to < 1) p = Halves(p, to).First;
        return from > 0 ? Halves(p, from / to).Second : p;

        static (double X, double Y) Between((double X, double Y) a, (double X, double Y) b, double t) =>
            (a.X + (b.X - a.X) * t, a.Y + (b.Y - a.Y) * t);

        // De Casteljau.
        static ((double X, double Y)[] First, (double X, double Y)[] Second) Halves((double X, double Y)[] p, double t)
        {
            var (a, b, c) = (Between(p[0], p[1], t), Between(p[1], p[2], t), Between(p[2], p[3], t));
            var (d, e) = (Between(a, b, t), Between(b, c, t));
            var middle = Between(d, e, t);
            return ([p[0], a, d, middle], [middle, e, c, p[3]]);
        }
    }
}
