using Excise.Core.Graphics;

namespace Excise.Core.Content;

/// <summary>A path verb as the walker records it (#2386 step 6g).</summary>
internal enum PathVerb : byte
{
    MoveTo,
    LineTo,
    CurveTo,
    Close,
}

/// <summary>
/// One <c>W</c>/<c>W*</c> intersection of the clipping path (§8.5.4): the path in the user
/// space of <see cref="Ctm"/>, its rule, and the intersections before it. Immutable; q/Q restore
/// the clip by restoring the reference. The clipping region is every setting in the chain,
/// intersected.
/// </summary>
internal sealed class ClipSetting(PathVerb[] verbs, double[] points, bool evenOdd, ContentTransform ctm, ClipSetting? previous)
{
    /// <summary>One verb per segment; <see cref="Points"/> holds 1, 1, 3 and 0 points for them.</summary>
    public PathVerb[] Verbs { get; } = verbs;

    /// <summary>x, y pairs in user space.</summary>
    public double[] Points { get; } = points;

    public bool EvenOdd { get; } = evenOdd;

    public ContentTransform Ctm { get; } = ctm;

    public ClipSetting? Previous { get; } = previous;
}

/// <summary>The current path as path construction operators build it (§8.5.2), reused per path.</summary>
internal sealed class PathRecorder
{
    // Allocated on first use: a nested frame (every Type 3 glyph among them) gets a recorder.
    private List<PathVerb>? _verbs;
    private List<double>? _points;
    private double _lastX, _lastY, _startX, _startY;

    public bool IsEmpty => _verbs is not { Count: > 0 };

    /// <summary>As <see cref="ClipSetting.Verbs"/> and <see cref="ClipSetting.Points"/>, valid until the path is painted.</summary>
    public IReadOnlyList<PathVerb> Verbs => _verbs ?? [];

    public IReadOnlyList<double> Points => _points ?? [];

    public void Clear()
    {
        _verbs?.Clear();
        _points?.Clear();
    }

    public void MoveTo(double x, double y)
    {
        Verb(PathVerb.MoveTo);
        Point(x, y);
        _startX = x;
        _startY = y;
    }

    public void LineTo(double x, double y)
    {
        // §8.5.2.1: a segment with no current point starts one (as MuPDF and pdftocairo do).
        if (IsEmpty)
        {
            MoveTo(x, y);
            return;
        }
        Verb(PathVerb.LineTo);
        Point(x, y);
    }

    public void CurveTo(double x1, double y1, double x2, double y2, double x3, double y3)
    {
        if (IsEmpty)
            MoveTo(x1, y1);
        Verb(PathVerb.CurveTo);
        Point(x1, y1);
        Point(x2, y2);
        Point(x3, y3);
    }

    /// <summary><c>v</c>: the first control point is the current point.</summary>
    public void CurveFromCurrent(double x2, double y2, double x3, double y3) => CurveTo(_lastX, _lastY, x2, y2, x3, y3);

    /// <summary><c>y</c>: the second control point is the end point.</summary>
    public void CurveToEnd(double x1, double y1, double x3, double y3) => CurveTo(x1, y1, x3, y3, x3, y3);

    public void Close()
    {
        if (IsEmpty)
            return;
        Verb(PathVerb.Close);
        _lastX = _startX;
        _lastY = _startY;
    }

    /// <summary><c>re</c> (§8.5.2.1): a closed subpath m, l, l, l, h.</summary>
    public void Rectangle(double x, double y, double w, double h)
    {
        MoveTo(x, y);
        LineTo(x + w, y);
        LineTo(x + w, y + h);
        LineTo(x, y + h);
        Close();
    }

    public ClipSetting ToClip(bool evenOdd, ContentTransform ctm, ClipSetting? previous) =>
        new([.. _verbs ?? []], [.. _points ?? []], evenOdd, ctm, previous);

    private void Verb(PathVerb verb) => (_verbs ??= []).Add(verb);

    private void Point(double x, double y)
    {
        _points ??= [];
        _points.Add(x);
        _points.Add(y);
        _lastX = x;
        _lastY = y;
    }
}
