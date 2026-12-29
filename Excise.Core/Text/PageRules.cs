using Excise.Core.Content;
using Excise.Core.Document;
using Excise.Core.Graphics;
using Excise.Core.Primitives;

namespace Excise.Core.Text;

/// <summary>A straight line across or down the page: at one coordinate, from one place to another along it.</summary>
internal readonly record struct Rule(double At, double From, double To)
{
    public double Length => To - From;
}

/// <summary>
/// The straight lines that a page draws, as the borders of tables are. Producers draw them as lines, as thin
/// filled boxes, or cell by cell, so pieces that touch are put together.
/// </summary>
internal sealed class PageRules
{
    private const double MaxThickness = 3;
    private const double MinLength = 8;
    private const double MaxGap = 2;
    private const int MaxPieces = 50_000; // a map or a chart
    private const int MaxFormRuns = 1_000;
    private const int MaxFormDepth = 16;

    private readonly PdfDocument _document;
    private readonly ContentStreamWalker _walker;
    private readonly List<Rule> _across = [];
    private readonly List<Rule> _down = [];
    private int _formRuns;
    private int _depth;

    private PageRules(PdfPage page)
    {
        _document = page.Document;
        _walker = new ContentStreamWalker(page.GetContentStreamBytes(), page);
    }

    public IReadOnlyList<Rule> Across { get; private set; } = [];

    public IReadOnlyList<Rule> Down { get; private set; } = [];

    public static PageRules On(PdfPage page)
    {
        var rules = new PageRules(page);
        var sink = new Sink(rules);
        rules._walker.Walk(ref sink);
        if (rules.IsDrawing) return rules;
        rules.Across = Joined(rules._across);
        rules.Down = Joined(rules._down);
        return rules;
    }

    private bool IsDrawing => _across.Count + _down.Count > MaxPieces;

    private static List<Rule> Joined(List<Rule> pieces)
    {
        const double sameLine = 1;
        var joined = new List<Rule>();
        var line = new List<Rule>();
        foreach (var piece in pieces.OrderBy(p => p.At))
        {
            if (line.Count > 0 && piece.At - line[^1].At > sameLine) JoinLine();
            line.Add(piece);
        }
        JoinLine();
        return joined.Where(rule => rule.Length >= MinLength).ToList();

        void JoinLine()
        {
            Rule? open = null;
            foreach (var piece in line.OrderBy(p => p.From))
            {
                if (open is { } rule && piece.From - rule.To <= MaxGap)
                {
                    open = rule with { To = Math.Max(rule.To, piece.To) };
                    continue;
                }
                if (open != null) joined.Add(open.Value);
                open = piece with { At = line.Average(p => p.At) };
            }
            if (open != null) joined.Add(open.Value);
            line.Clear();
        }
    }

    private void OnOperator(string name, List<PdfObject> operands)
    {
        if (IsDrawing) return;
        switch (name)
        {
            case "S" or "s" or "B" or "B*" or "b" or "b*":
                AddStrokes(close: name is "s" or "b" or "b*");
                break;
            case "f" or "F" or "f*":
                AddThinBoxes();
                break;
            case "Do" when operands is [.., PdfName xobject]:
                RunForm(xobject.Value);
                break;
        }
    }

    private void AddStrokes(bool close)
    {
        foreach (var (points, isClosed) in Subpaths())
        {
            for (var i = 1; i < points.Count; i++) AddSegment(points[i - 1], points[i]);
            if ((isClosed || close) && points.Count > 2) AddSegment(points[^1], points[0]);
        }
    }

    private void AddSegment((double X, double Y) a, (double X, double Y) b)
    {
        const double straight = 0.5;
        var (width, height) = (Math.Abs(a.X - b.X), Math.Abs(a.Y - b.Y));
        if (height <= straight && width > height) _across.Add(new Rule((a.Y + b.Y) / 2, Math.Min(a.X, b.X), Math.Max(a.X, b.X)));
        else if (width <= straight && height > width) _down.Add(new Rule((a.X + b.X) / 2, Math.Min(a.Y, b.Y), Math.Max(a.Y, b.Y)));
    }

    private void AddThinBoxes()
    {
        foreach (var (points, _) in Subpaths())
        {
            if (points.Count is < 4 or > 5) continue;
            var (left, right) = (points.Min(p => p.X), points.Max(p => p.X));
            var (bottom, top) = (points.Min(p => p.Y), points.Max(p => p.Y));
            if (top - bottom <= MaxThickness && right - left > top - bottom) _across.Add(new Rule((top + bottom) / 2, left, right));
            else if (right - left <= MaxThickness && top - bottom > right - left) _down.Add(new Rule((left + right) / 2, bottom, top));
        }
    }

    /// <summary>The corners of each part of the current path, on the page. Parts with curves are left out.</summary>
    private IEnumerable<(List<(double X, double Y)> Points, bool IsClosed)> Subpaths()
    {
        var path = _walker.CurrentPath;
        var ctm = _walker.Ctm;
        var points = new List<(double X, double Y)>();
        var (at, hasCurve, isClosed) = (0, false, false);
        foreach (var verb in path.Verbs)
        {
            if (verb == PathVerb.Close)
            {
                isClosed = true;
                continue;
            }
            if (verb == PathVerb.MoveTo)
            {
                if (points.Count > 1 && !hasCurve) yield return (points, isClosed);
                (points, hasCurve, isClosed) = ([], false, false);
            }
            if (verb == PathVerb.CurveTo)
            {
                hasCurve = true;
                at += 4;
            }
            var (x, y) = (path.Points[at], path.Points[at + 1]);
            points.Add((x * ctm.A + y * ctm.C + ctm.E, x * ctm.B + y * ctm.D + ctm.F));
            at += 2;
        }
        if (points.Count > 1 && !hasCurve) yield return (points, isClosed);
    }

    private void RunForm(string name)
    {
        if (_walker.ResolveXObject(name) is not PdfStream form || form.GetNameOrNull("Subtype") != "Form"
            || _depth >= MaxFormDepth || ++_formRuns > MaxFormRuns || (form.IsFiltered && !form.TryEnsureDecoded())) return;
        var matrix = AppearanceMapping.TryGetNumbers(_document, form.ResolveArray(_document, "Matrix"), 6, out var numbers) ? numbers : null;
        _depth++;
        var sink = new Sink(this);
        _walker.RunNested(form.DecodedData, _document.Resolve(form.GetOptional("Resources") ?? PdfNull.Instance) as PdfDictionary,
            matrix, fromIdentityCtm: false, ref sink);
        _depth--;
    }

    private readonly struct Sink(PageRules owner) : IContentStreamSink
    {
        public static bool ObservesText => false;
        public void OnOperator(string name, List<PdfObject> operands) => owner.OnOperator(name, operands);
        public void OnInlineImage(PdfDictionary imageParams, byte[] imageData) { }
        public void OnGlyph(in WalkedGlyph glyph) { }
        public void OnTextShowBegin() { }
        public void OnStringBegin() { }
        public void OnStringEnd(int byteCount) { }
        public void OnTextShowEnd() { }
        public void OnTjAdjustment(double adjustment) { }
        public void OnUnexecutedOperands(string? keyword, List<PdfObject> operands) { }
        public void OnSkippedBytes(ReadOnlySpan<byte> skipped) { }
    }
}
