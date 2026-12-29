using Excise.Core.Content;
using Excise.Core.Document;
using Excise.Core.Graphics;
using Excise.Core.Primitives;

namespace Excise.Core.Redaction;

/// <summary>
/// Takes the drawings out of an area: lines, shapes, outlined letters and shadings. What lies inside goes, what only
/// reaches into the area is cut at its edge (<see cref="AreaPath"/>), and a shape the area lies in, such as a page
/// background, stays, because it says nothing about what was there.
/// </summary>
/// <remarks>
/// What can't be cut is a refusal, never silence: a pattern or a mesh shading that also paints outside the area, and a
/// soft mask with a drawing in it, which shows as the shape of what is painted through it. A shading along a line or
/// between circles (types 2 and 3) that reaches beyond the area stays without one: it is the same color ramp everywhere.
/// </remarks>
/// <param name="page">The page the operators are of, for its resources.</param>
internal sealed class AreaDrawingRemover(PdfPage page)
{
    private readonly PdfDocument _document = page.Document;

    /// <summary>The patterns and shadings some removed drawing was painted with.</summary>
    private readonly HashSet<(string Category, string Name)> _released = [];

    private readonly SortedSet<string> _kept = new(StringComparer.Ordinal);

    /// <summary>How many drawings were removed or cut.</summary>
    public int Count { get; private set; }

    /// <summary>What stayed under an area although it may show something of what was there.</summary>
    public IReadOnlyList<CarrierResult> Refusals => _kept
        .Select(what => new CarrierResult($"{what} on page {page.PageNumber}", false,
            "it also paints outside the marked area, so it was not cut, and what it draws under the mark is still in the file"))
        .ToList();

    /// <summary>The state a <c>q</c> saves, as far as it matters here.</summary>
    /// <param name="Clip">Bounds of the clip on the page; null before the first.</param>
    private readonly record struct State(PdfRectangle? Clip, string? FillPattern, string? StrokePattern);

    /// <param name="operations">The page's operators, as the parser stamped them.</param>
    /// <param name="area">On the page.</param>
    /// <param name="keepWhatSpans">
    /// Leave a drawing that passes the area on both sides, such as the underline of a whole sentence: the text around
    /// a selected word closes up, and the line follows it.
    /// </param>
    public IReadOnlyList<ContentOperator> Remove(
        IReadOnlyList<ContentOperator> operations, PdfRectangle area, bool keepWhatSpans = false)
    {
        area = area.Normalize();
        var output = new List<ContentOperator>(operations.Count);
        var state = default(State);
        var saved = new Stack<State>();
        var pending = new PendingPath();
        foreach (var op in operations)
        {
            if (op.Name is "m" or "l" or "c" or "v" or "y" or "h" or "re" or "W" or "W*")
            {
                pending.Add(op);
                continue;
            }
            if (op.Category == OperatorCategory.PathPainting && op.Name != "sh")
            {
                Finish(pending, op, area, keepWhatSpans, state, output);
                if (pending.ClipRule != null && !pending.Path.IsEmpty)
                    state = state with { Clip = Common(state.Clip, pending.Path.Bounds) };
                pending = new PendingPath();
                continue;
            }

            switch (op.Name)
            {
                case "q":
                    saved.Push(state);
                    break;
                case "Q" when saved.Count > 0:
                    state = saved.Pop();
                    break;
                case "scn":
                    state = state with { FillPattern = NameOf(op) };
                    break;
                case "SCN":
                    state = state with { StrokePattern = NameOf(op) };
                    break;
                case "cs" or "sc" or "g" or "rg" or "k":
                    state = state with { FillPattern = null };
                    break;
                case "CS" or "SC" or "G" or "RG" or "K":
                    state = state with { StrokePattern = null };
                    break;
                case "gs":
                    CheckSoftMask(op, area);
                    break;
                case "sh" when !KeepsShading(op, state.Clip, area):
                    continue;
            }
            if (pending.IsStarted) pending.Add(op);
            else output.Add(op);
        }
        if (pending.IsStarted) Finish(pending, null, area, keepWhatSpans, state, output);
        return output;
    }

    /// <summary>A path being read, with whatever stands between its operators.</summary>
    private sealed class PendingPath
    {
        public AreaPath Path { get; } = new();
        public List<ContentOperator> All { get; } = [];
        public List<ContentOperator> Others { get; } = [];
        public string? ClipRule { get; private set; }
        public bool IsStarted => All.Count > 0;

        public void Add(ContentOperator op)
        {
            All.Add(op);
            if (op.Name is "W" or "W*") ClipRule = op.Name;
            else if (op.Category == OperatorCategory.PathConstruction) Path.Add(op);
            else Others.Add(op);
        }
    }

    /// <summary>Write a path that is complete: as it was, or without what lies in the area.</summary>
    /// <param name="paint">Null for a path that the content ends without painting.</param>
    private void Finish(PendingPath pending, ContentOperator? paint, PdfRectangle area, bool keepWhatSpans, State state,
        List<ContentOperator> output)
    {
        var path = pending.Path;
        if (paint?.Name is "s" or "b" or "b*") path.Close();
        var fillRule = paint?.Name switch { "f" or "F" or "B" or "b" => "f", "f*" or "B*" or "b*" => "f*", _ => null };
        var strokes = paint?.Name is "S" or "s" or "B" or "B*" or "b" or "b*";
        var bounds = path.Bounds;
        var reaches = !path.IsEmpty && Overlaps(bounds, area)
            && !(keepWhatSpans && (bounds.Left < area.Left && bounds.Right > area.Right
                                   || bounds.Bottom < area.Bottom && bounds.Top > area.Top));

        // An outline nothing paints is still in the file.
        var filled = reaches && (fillRule != null || !strokes && pending.ClipRule == null) ? path.Filled(area) : null;
        var stroked = reaches && strokes ? path.Stroked(area) : null;
        var clip = reaches && pending.ClipRule != null ? path.Filled(area, keepCutRectangles: true) : null;
        if (filled == null && stroked == null && clip == null)
        {
            output.AddRange(pending.All);
            if (paint != null) output.Add(paint);
            if (reaches && paint != null) CheckPatterns(state, fillRule != null, strokes, bounds, area);
            return;
        }

        if (filled != null || stroked != null) Count++;
        output.AddRange(pending.Others);
        if (path.HasSeveralMatrices) (filled, stroked, clip) = ([], [], []);
        var model = paint ?? pending.All[^1];
        if (fillRule != null) Paint(filled ?? path.Whole(), fillRule, state.FillPattern);
        if (strokes) Paint(stroked ?? path.Whole(), "S", state.StrokePattern);
        if (fillRule == null && !strokes && pending.ClipRule == null && filled is { Count: > 0 })
        {
            output.AddRange(Stamped(filled, model));
            if (paint != null) output.Add(paint);
        }
        if (pending.ClipRule != null)
        {
            // Nothing left of a clip means that nothing shows, which takes a clip of no size.
            clip ??= path.Whole();
            if (clip.Count == 0) clip.Add(ContentOperator.Rectangle(0, 0, 0, 0));
            output.AddRange(Stamped([.. clip, new ContentOperator(pending.ClipRule), ContentOperator.EndPath()], model));
        }

        void Paint(List<ContentOperator> outline, string with, string? pattern)
        {
            if (outline.Count == 0)
            {
                if (pattern != null) _released.Add(("Pattern", pattern));
                return;
            }
            var painted = new ContentOperator(with);
            output.AddRange(Stamped([.. outline, painted], model));
            var left = new AreaPath();
            foreach (var op in outline) left.Add(op);
            painted.BoundingBox = left.Bounds;
            if (pattern != null) CheckPattern(pattern, Common(state.Clip, left.Bounds), area);
        }
    }

    /// <summary>What the parser would have noted on operators that take the place of <paramref name="model"/>'s.</summary>
    private static List<ContentOperator> Stamped(List<ContentOperator> operations, ContentOperator model)
    {
        foreach (var op in operations)
        {
            op.GraphicsTransform = model.GraphicsTransform;
            if (model.HasEnclosingSpans) op.EnclosingSpans = model.EnclosingSpans;
        }
        return operations;
    }

    private void CheckPatterns(State state, bool fills, bool strokes, PdfRectangle bounds, PdfRectangle area)
    {
        bounds = Common(state.Clip, bounds);
        if (fills && state.FillPattern is { } fill) CheckPattern(fill, bounds, area);
        if (strokes && state.StrokePattern is { } stroke) CheckPattern(stroke, bounds, area);
    }

    private void CheckPattern(string name, PdfRectangle painted, PdfRectangle area)
    {
        if (!Overlaps(painted, area) || Resource("Pattern", name) is not { } pattern) return;
        if (pattern.ResolveInt(_document, "PatternType", 0) == 1)
        {
            if (!ShowsWholeCellOutside(pattern, Common(page.CropBox.Normalize(), painted), area)) _kept.Add("pattern");
        }
        else if (pattern.ResolveDictionary(_document, "Shading") is { } shading && !IsRamp(shading)) _kept.Add("shading");
    }

    /// <summary>
    /// A hatching, or any pattern whose whole cell also shows beside the area: a reader sees there what it draws under
    /// the mark, so it is no secret.
    /// </summary>
    private bool ShowsWholeCellOutside(PdfDictionary pattern, PdfRectangle painted, PdfRectangle area)
    {
        var step = ContentTransform.FromArray(pattern.ResolveArray(_document, "Matrix"), _document) with { E = 0, F = 0 };
        var (x, y) = (Math.Abs(pattern.ResolveNumber(_document, "XStep", 0)), Math.Abs(pattern.ResolveNumber(_document, "YStep", 0)));
        var cell = step.TransformBounds(new PdfRectangle(0, 0, x, y));
        if (cell.Width <= 0 || cell.Height <= 0) return false;
        return Holds(painted with { Right = Math.Min(painted.Right, area.Left) })
            || Holds(painted with { Left = Math.Max(painted.Left, area.Right) })
            || Holds(painted with { Top = Math.Min(painted.Top, area.Bottom) })
            || Holds(painted with { Bottom = Math.Max(painted.Bottom, area.Top) });

        bool Holds(PdfRectangle beside) =>
            beside.Right - beside.Left >= cell.Width && beside.Top - beside.Bottom >= cell.Height;
    }

    /// <returns>False when the shading paints only inside the area.</returns>
    private bool KeepsShading(ContentOperator op, PdfRectangle? clip, PdfRectangle area)
    {
        if (NameOf(op) is not { } name) return true;
        if (clip is { } c)
        {
            if (!Overlaps(c, area)) return true;
            if (area.Contains(c))
            {
                Count++;
                _released.Add(("Shading", name));
                return false;
            }
        }
        if (Resource("Shading", name) is { } shading && !IsRamp(shading)) _kept.Add("shading");
        return true;
    }

    private bool IsRamp(PdfDictionary shading) => shading.ResolveInt(_document, "ShadingType", 0) is 2 or 3;

    /// <summary>A mask made of ramps and rectangles only, as shadows and fades are, shows no more than they do.</summary>
    private void CheckSoftMask(ContentOperator op, PdfRectangle area)
    {
        if (NameOf(op) is not { } name
            || Resource("ExtGState", name)?.ResolveDictionary(_document, "SMask")?.ResolveStream(_document, "G") is not { } group)
            return;
        var matrix = ContentTransform.FromArray(group.ResolveArray(_document, "Matrix"), _document)
            .Multiply(op.GraphicsTransform ?? ContentTransform.Identity);
        if (group.ResolveArray(_document, "BBox") is { Count: >= 4 } box
            && !Overlaps(matrix.TransformBounds(new PdfRectangle(box.NumberAt(0, _document), box.NumberAt(1, _document),
                box.NumberAt(2, _document), box.NumberAt(3, _document))), area))
            return;
        if (group.IsFiltered && !group.TryEnsureDecoded())
        {
            _kept.Add("soft mask");
            return;
        }
        var shadings = group.ResolveDictionary(_document, "Resources")?.ResolveDictionary(_document, "Shading");
        if (new ContentStreamParser(group.DecodedData, null).Parse().Operators.Any(o => o.Name switch
            {
                "l" or "c" or "v" or "y" or "Do" or "BI" => true,
                "sh" => NameOf(o) is not { } n || shadings?.ResolveDictionary(_document, n) is not { } shading || !IsRamp(shading),
                _ => false,
            }))
            _kept.Add("soft mask");
    }

    /// <summary>
    /// Take the patterns and shadings that only removed drawings used out of the page and the file, and return their
    /// streams: one that something else still uses has to be reported.
    /// </summary>
    /// <param name="operations">What the page draws now. The colors set for drawings that are gone leave it.</param>
    public List<PdfStream> ReleaseResources(ref IReadOnlyList<ContentOperator> operations)
    {
        var painted = operations;
        var unused = _released.Where(r => r.Category == "Shading"
            ? !painted.Any(op => op.Name == "sh" && NameOf(op) == r.Name)
            : !PaintsWith(painted, r.Name)).ToList();
        if (unused.Count == 0) return [];
        operations = operations.Where(op => op.Name is not ("scn" or "SCN") || NameOf(op) is not { } name
            || !unused.Contains(("Pattern", name))).ToList();
        var streams = new List<PdfStream>();
        var numbers = new HashSet<int>();
        foreach (var (category, name) in unused)
        {
            if (Resource(category, name) is not { } resource) continue;
            var entries = page.Resources!.ResolveDictionary(_document, category)!;
            Collect(entries.GetOptional(name)!, streams, numbers);
            if (resource is PdfStream stream && !streams.Contains(stream)) streams.Add(stream);

            // Copies of this page's own: others may share the dictionaries.
            var resources = Copy(page.Resources!);
            var own = Copy(entries);
            own.Remove(name);
            resources[category] = own;
            page.Dictionary["Resources"] = resources;
        }
        FormXObjectFlattener.FreeUnreachable(_document, numbers);
        return streams;

        static PdfDictionary Copy(PdfDictionary from)
        {
            var copy = new PdfDictionary();
            foreach (var (key, value) in from) copy[key] = value;
            return copy;
        }
    }

    /// <summary>Whether anything is still painted while the pattern is the color, text included.</summary>
    private static bool PaintsWith(IReadOnlyList<ContentOperator> operations, string pattern)
    {
        var (fill, stroke) = (false, false);
        var saved = new Stack<(bool, bool)>();
        foreach (var op in operations)
            switch (op.Name)
            {
                case "q": saved.Push((fill, stroke)); break;
                case "Q" when saved.Count > 0: (fill, stroke) = saved.Pop(); break;
                case "scn": fill = NameOf(op) == pattern; break;
                case "SCN": stroke = NameOf(op) == pattern; break;
                case "cs" or "sc" or "g" or "rg" or "k": fill = false; break;
                case "CS" or "SC" or "G" or "RG" or "K": stroke = false; break;
                case "n": break;
                default:
                    if ((fill || stroke) && (op.Category is OperatorCategory.PathPainting or OperatorCategory.TextShowing
                                             || op.Name is "Do" or "BI"))
                        return true;
                    break;
            }
        return false;
    }

    /// <summary>The streams and object numbers a resource leads to. What else uses them stays in the file anyway.</summary>
    private void Collect(PdfObject value, List<PdfStream> streams, HashSet<int> numbers)
    {
        var pending = new Stack<PdfObject>([value]);
        var seen = new HashSet<PdfObject>(ReferenceEqualityComparer.Instance);
        while (pending.Count > 0)
        {
            var next = pending.Pop();
            if (next is PdfReference reference) numbers.Add(reference.ObjectNum);
            next = _document.Resolve(next);
            if (next is PdfArray or PdfDictionary && !seen.Add(next)) continue;
            // Not a font or a color profile, which holds nothing of the drawing.
            if (next is PdfStream stream && (stream.ContainsKey("PatternType") || stream.ContainsKey("ShadingType"))) streams.Add(stream);
            if (next is PdfArray array) foreach (var item in array) pending.Push(item);
            else if (next is PdfDictionary dictionary)
                foreach (var (key, item) in dictionary)
                    if (key.Value is not ("Parent" or "P" or "Pg" or "StructParent")) pending.Push(item);
        }
    }

    private PdfDictionary? Resource(string category, string name) =>
        page.Resources?.ResolveDictionary(_document, category)?.ResolveDictionary(_document, name);

    private static string? NameOf(ContentOperator op) => op.Operands.Count > 0 ? (op.Operands[^1] as PdfName)?.Value : null;

    /// <summary>Unlike <see cref="PdfRectangle.IntersectsWith"/> also for a level or upright line, which has no height or width.</summary>
    private static bool Overlaps(PdfRectangle a, PdfRectangle area) =>
        a.Left < area.Right && a.Right > area.Left && a.Bottom < area.Top && a.Top > area.Bottom;

    private static PdfRectangle Common(PdfRectangle? a, PdfRectangle b) => a is not { } first ? b : new(
        Math.Max(first.Left, b.Left), Math.Max(first.Bottom, b.Bottom),
        Math.Min(first.Right, b.Right), Math.Min(first.Top, b.Top));
}
