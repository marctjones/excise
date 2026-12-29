using System.Xml.Linq;

namespace Excise.Core.Xfa;

/// <summary>
/// Something to draw, at a page position (top-left origin, points).
/// <see cref="DecorationOnly"/> marks a container: only its border and fill
/// are drawn, because its children are painted separately.
/// </summary>
internal readonly record struct XfaPaint(XfaBox Box, XfaRect Rect, bool DecorationOnly);

internal sealed class XfaPage
{
    public XfaPage(XfaPageArea area) => Area = area;

    public XfaPageArea Area { get; }

    /// <summary>The page area's own content on this page (<see cref="XfaPageArea.FixedOn"/>).</summary>
    public XfaBox? Fixed { get; set; }

    public List<XfaPaint> Paints { get; } = new();
}

/// <summary>A resolved <c>&lt;pageArea&gt;</c>.</summary>
internal sealed class XfaPageArea
{
    public required XElement Element { get; init; }

    public required double Width { get; init; }

    public required double Height { get; init; }

    public required IReadOnlyList<XfaRect> ContentAreas { get; init; }

    /// <summary>The <c>&lt;contentArea&gt;</c> elements of <see cref="ContentAreas"/>, for break targets.</summary>
    public IReadOnlyList<XElement> ContentAreaElements { get; init; } = Array.Empty<XElement>();

    /// <summary>The page's own fixed content, laid out at the page origin.</summary>
    public XfaBox? Fixed { get; init; }

    /// <summary>
    /// The fixed content of the page with this number, when the area's scripts make it differ from page to
    /// page (#2754); null when <see cref="Fixed"/> serves every page.
    /// </summary>
    public Func<int, XfaBox?>? FixedOn { get; init; }

    /// <summary><c>occur max</c>; -1 for unlimited.</summary>
    public int MaxOccur { get; init; } = -1;

    public int Used { get; set; }

    public bool Matches(string? target)
    {
        if (string.IsNullOrWhiteSpace(target))
            return false;
        var t = target.Trim().TrimStart('#');
        var dot = t.LastIndexOf('.');
        if (dot >= 0)
            t = t[(dot + 1)..];
        var bracket = t.IndexOf('[');
        if (bracket >= 0)
            t = t[..bracket];
        return Named(Element, t);
    }

    public static bool Named(XElement element, string name) => name == element.Attr("id") || name == element.Attr("name");
}

/// <summary>
/// Phase two of layout: pour the laid-out form into page areas (XFA 3.3,
/// "Layout for Growable Objects" and "Flowing Layout Across Pages").
/// </summary>
internal sealed class XfaPaginator
{
    private const double Epsilon = 0.01;

    /// <summary>
    /// pdf.js fits an object up to 2pt taller than its space (xfa/layout.js <c>checkDimensions</c>,
    /// <c>Math.round(h - space.height) &lt;= ERROR</c> with <c>ERROR = 2</c>) and draws the excess. HSBC's
    /// <c>page3</c> subform is 0.55pt taller than its content area and pdf.js shows it whole on one
    /// page (#1824). Used only for the clipping report, not for fit decisions.
    /// </summary>
    private const double FitTolerance = 2;

    private readonly XfaBudget _budget;
    private readonly XfaReport _report;
    private readonly IReadOnlyList<XfaPageArea> _pageAreas;
    private readonly List<XfaPage> _pages = new();
    private readonly List<Fragment> _open = new();

    private XfaPage _page = null!;
    private int _pageAreaIndex;
    private int _contentAreaIndex;
    private double _cursor;
    private bool _areaHasContent;

    /// <summary>Content areas of the current page already left with content in them.</summary>
    private readonly HashSet<int> _filledAreas = new();
    private XfaBreak? _pendingBreak;

    private sealed class Fragment
    {
        public required XfaBox Box { get; init; }
        /// <summary>Offset from the content area's left edge: a fragment can continue in an area with another one.</summary>
        public required double X { get; init; }
        public double Top { get; set; }
        public int PaintIndex { get; set; }
        public List<XfaPaint> Paints { get; set; } = null!;
    }

    public XfaPaginator(IReadOnlyList<XfaPageArea> pageAreas, XfaBudget budget, XfaReport report)
    {
        if (pageAreas.Count == 0)
            throw new XfaLayoutException("The XFA form has no page area.");
        _pageAreas = pageAreas;
        _budget = budget;
        _report = report;
    }

    private XfaRect Area => _page.Area.ContentAreas[_contentAreaIndex];

    private double AreaBottom => Area.Y + Area.H;

    public List<XfaPage> Paginate(XfaBox? root)
    {
        StartPage(0);
        if (root != null)
        {
            // A break before the very first content only chooses where it starts.
            if (root.BreakBefore is { } before && Resolve(before.Target) is { } first)
            {
                if (first.ContentArea is { } area && before.TargetType == "contentArea")
                    ReplacePage(first.PageArea, area);
                else if (before.TargetType is "pageArea" or "pageEven" or "pageOdd" && first.PageArea != _pageAreaIndex)
                    ReplacePage(first.PageArea);
            }
            Place(root, 0, isRoot: true);
        }
        return _pages;
    }

    private void Place(XfaBox box, double originX, bool isRoot = false)
    {
        _budget.Tick();
        ApplyPending();
        if (!isRoot && box.BreakBefore is { } before)
            Break(before);

        double remaining = AreaBottom - _cursor - OpenBottomMargins();
        bool split = box.Splittable && (box.H > remaining + Epsilon || box.ContainsBreak);
        if (!split)
        {
            if (box.H > remaining + Epsilon && _areaHasContent)
                Overflow(box);
            if (Math.Round(box.H - Area.H, MidpointRounding.AwayFromZero) > FitTolerance)
                _report.Note("content taller than its page area is clipped");

            EmitWhole(box, Area.X + originX + box.X, _cursor);
            _cursor += box.H;
            _areaHasContent = true;
        }
        else
        {
            Split(box, originX + box.X);
        }

        if (box.BreakAfter is { } after)
            _pendingBreak = after;
    }

    private void Split(XfaBox box, double x)
    {
        var fragment = new Fragment { Box = box, X = x };
        Open(fragment);
        _cursor += box.Margin.Top;
        double innerX = x + box.Margin.Left;

        foreach (var line in box.Lines)
        {
            _budget.Tick();
            if (line.Items.Count == 1)
            {
                // A single object per line (tb, table): the object places
                // itself, and may split further.
                var item = line.Items[0];
                Place(item, innerX);
                continue;
            }

            ApplyPending();
            double remaining = AreaBottom - _cursor - OpenBottomMargins();
            if (line.H > remaining + Epsilon && _areaHasContent)
                Overflow(line.Items[0]);

            double top = _cursor;
            foreach (var item in line.Items)
                EmitWhole(item, Area.X + innerX + item.X, top + (item.Y - line.Y));
            _cursor = top + line.H;
            _areaHasContent = true;
        }

        _cursor += box.Margin.Bottom;
        Close(fragment);
        _open.Remove(fragment);
    }

    private double OpenBottomMargins() => _open.Sum(f => f.Box.Margin.Bottom);

    private void Open(Fragment fragment)
    {
        fragment.Top = _cursor;
        fragment.Paints = _page.Paints;
        fragment.PaintIndex = _page.Paints.Count;
        _open.Add(fragment);
    }

    private void Close(Fragment fragment)
    {
        var height = Math.Max(0, _cursor - fragment.Top);
        if (!fragment.Box.Invisible && !IsInsideInvisible(fragment))
        {
            fragment.Paints.Insert(fragment.PaintIndex,
                new XfaPaint(fragment.Box, new XfaRect(Area.X + fragment.X, fragment.Top, fragment.Box.W, height), DecorationOnly: true));
            // Later fragments on the same page were opened after this index.
            foreach (var other in _open)
            {
                if (other != fragment && ReferenceEquals(other.Paints, fragment.Paints) && other.PaintIndex >= fragment.PaintIndex)
                    other.PaintIndex++;
            }
        }
    }

    private bool IsInsideInvisible(Fragment fragment)
    {
        foreach (var other in _open)
        {
            if (other == fragment)
                return false;
            if (other.Box.Invisible)
                return true;
        }
        return false;
    }

    private void EmitWhole(XfaBox box, double x, double y)
    {
        if (box.Invisible || _open.Any(f => f.Box.Invisible))
            return;
        EmitTree(box, x, y, depth: 0);
    }

    private void EmitTree(XfaBox box, double x, double y, int depth)
    {
        XfaBudget.CheckDepth(depth);
        _budget.Tick();
        if (box.Invisible)
            return;

        var rect = new XfaRect(x, y, box.W, box.H);
        if (box.Leaf != null)
        {
            _page.Paints.Add(new XfaPaint(box, rect, DecorationOnly: false));
            return;
        }

        _page.Paints.Add(new XfaPaint(box, rect, DecorationOnly: true));
        foreach (var line in box.Lines)
        {
            foreach (var item in line.Items)
                EmitTree(item, x + box.Margin.Left + item.X, y + box.Margin.Top + item.Y, depth + 1);
        }
    }

    private void ApplyPending()
    {
        if (_pendingBreak is not { } pending)
            return;
        _pendingBreak = null;
        Break(pending);
    }

    private void Break(XfaBreak request)
    {
        switch (request.TargetType)
        {
            case "pageArea":
            case "pageEven":
            case "pageOdd":
                {
                    var target = Resolve(request.Target)?.PageArea;
                    bool samePage = target == null || target == _pageAreaIndex;
                    // startNew="0": "do not start a new ... page area if the current one has the
                    // specified name" (XFA 3.3 p626).
                    if (target == _pageAreaIndex && !request.StartNew && request.TargetType == "pageArea")
                        return;
                    bool? wantEven = request.TargetType switch
                    {
                        "pageEven" => true,
                        "pageOdd" => false,
                        _ => null,
                    };
                    bool rightParity = wantEven == null || (_pages.Count % 2 == 0) == wantEven;
                    if (!PageHasContent() && !request.StartNew && rightParity)
                    {
                        // Nothing is on this page yet: it becomes the page asked for (#2624).
                        if (!samePage)
                            ReplacePage(target!.Value);
                        return;
                    }
                    NewPage(target ?? NextPageAreaIndex());
                    // An even/odd break skips a page to land on the right side,
                    // leaving a blank page as a printed form does.
                    if (wantEven != null && (_pages.Count % 2 == 0) != wantEven)
                        NewPage(target ?? NextPageAreaIndex());
                    break;
                }
            case "contentArea":
                {
                    if (Resolve(request.Target) is { ContentArea: { } area } target)
                    {
                        bool current = target.PageArea == _pageAreaIndex && area == _contentAreaIndex;
                        if (!current || request.StartNew)
                            GoTo(target.PageArea, area);
                        return;
                    }
                    if (!_areaHasContent && !request.StartNew)
                        return;
                    NextArea();
                    break;
                }
        }
    }

    /// <summary>
    /// The page area, and content area when it names one, a break or overflow target means: an XML ID
    /// after '#', else a SOM expression (XFA 3.3 p360), of which the last two names are read.
    /// Several page areas can hold content areas of one name; the current page's is preferred.
    /// </summary>
    private (int PageArea, int? ContentArea)? Resolve(string? target)
    {
        if (string.IsNullOrWhiteSpace(target))
            return null;

        var names = target.Trim().TrimStart('#').Split('.');
        for (int i = 0; i < names.Length; i++)
        {
            var bracket = names[i].IndexOf('[');
            if (bracket >= 0)
                names[i] = names[i][..bracket];
        }

        // A page area and its content area often share a name: the outer one is found first.
        if (names.Length == 1 && PageAreaNamed(target) is { } page)
            return (page, null);
        if (ContentAreaNamed(names[^1], names.Length > 1 ? names[^2] : null) is { } found)
            return found;
        if (names.Length > 1 && PageAreaNamed(target) is { } qualified)
            return (qualified, null);

        _report.Note("break target not found");
        return null;
    }

    private int? PageAreaNamed(string target)
    {
        for (int i = 0; i < _pageAreas.Count; i++)
        {
            if (_pageAreas[i].Matches(target))
                return i;
        }
        return null;
    }

    private (int PageArea, int? ContentArea)? ContentAreaNamed(string name, string? parent)
    {
        foreach (int i in Enumerable.Range(0, _pageAreas.Count).OrderBy(i => i == _pageAreaIndex ? 0 : 1))
        {
            if (parent != null && !XfaPageArea.Named(_pageAreas[i].Element, parent))
                continue;
            var elements = _pageAreas[i].ContentAreaElements;
            for (int k = 0; k < elements.Count; k++)
            {
                if (XfaPageArea.Named(elements[k], name))
                    return (i, k);
            }
        }
        return null;
    }

    private bool PageHasContent()
        => _areaHasContent || _filledAreas.Count > 0;

    /// <summary>
    /// Continue in one content area: on this page while it is still empty there, else on a new page.
    /// Areas are not filled in document order: HMRC C1800 breaks to the last, then to earlier ones (#2623).
    /// </summary>
    private void GoTo(int pageArea, int contentArea)
    {
        if (pageArea == _pageAreaIndex && contentArea != _contentAreaIndex && !_filledAreas.Contains(contentArea))
            MoveTo(contentArea);
        else if (!PageHasContent() && pageArea != _pageAreaIndex)
            ReplacePage(pageArea, contentArea);
        else
            NewPage(pageArea, contentArea);
    }

    /// <summary>
    /// Leave an area that <paramref name="box"/> does not fit: for the <c>overflow</c> target of the
    /// box or its nearest subform that names one (XFA 3.3 p366), else for the next area.
    /// </summary>
    private void Overflow(XfaBox box)
    {
        if (OverflowTarget(box) is { } target)
        {
            GoTo(target.PageArea, target.ContentArea ?? 0);
            return;
        }
        NextArea();
    }

    private (int PageArea, int? ContentArea)? OverflowTarget(XfaBox box)
    {
        for (int i = _open.Count; i >= 0; i--)
        {
            var e = (i == _open.Count ? box : _open[i].Box).Node.Element;
            var target = e.Child("overflow").Attr("target") ?? e.Child("break").Attr("overflowTarget");
            if (!string.IsNullOrWhiteSpace(target))
                return Resolve(target);
        }
        return null;
    }

    private void NextArea()
    {
        for (int i = _contentAreaIndex + 1; i < _page.Area.ContentAreas.Count; i++)
        {
            if (!_filledAreas.Contains(i))
            {
                MoveTo(i);
                return;
            }
        }
        NewPage(NextPageAreaIndex());
    }

    private void MoveTo(int contentArea)
    {
        CloseOpenFragments();
        if (_areaHasContent)
            _filledAreas.Add(_contentAreaIndex);
        EnterArea(contentArea);
        ReopenFragments();
    }

    private void EnterArea(int contentArea)
    {
        _contentAreaIndex = contentArea;
        _cursor = Area.Y;
        _areaHasContent = false;
    }

    private int NextPageAreaIndex()
    {
        var current = _pageAreas[_pageAreaIndex];
        if (current.Element.Parent is { } pageSet
            && pageSet.AttrOr("relation", "orderedOccurrence") is "simplexPaginated" or "duplexPaginated")
        {
            return PaginatedPageAreaIndex(pageSet);
        }
        if (current.MaxOccur >= 0 && current.Used >= current.MaxOccur && _pageAreaIndex + 1 < _pageAreas.Count)
            return _pageAreaIndex + 1;
        return _pageAreaIndex;
    }

    /// <summary>
    /// The page area for a page after the first in a <c>simplexPaginated</c> or <c>duplexPaginated</c>
    /// page set (XFA 3.3 "pagePosition", "oddOrEven"): a <c>rest</c> page of the right parity, then a
    /// <c>rest</c> page of any parity, then one with no position, then the set's first page area. This
    /// is pdf.js's order (xfa/template.js <c>PageSet[$getNextPage]</c>); like pdf.js, excise does not
    /// re-lay the final page into a <c>last</c> or <c>only</c> page area. Ohio's expense report gives
    /// its later pages a 900pt content area against the first page's 841pt (#1824).
    /// </summary>
    private int PaginatedPageAreaIndex(XElement pageSet)
    {
        var parity = (_pages.Count + 1) % 2 == 0 ? "even" : "odd";
        int? Find(string oddOrEven, string position)
        {
            for (int i = 0; i < _pageAreas.Count; i++)
            {
                var e = _pageAreas[i].Element;
                if (e.Parent == pageSet && e.AttrOr("oddOrEven", "any") == oddOrEven
                    && e.AttrOr("pagePosition", "any") == position)
                {
                    return i;
                }
            }
            return null;
        }

        if ((Find(parity, "rest") ?? Find("any", "rest") ?? Find("any", "any")) is { } found)
            return found;
        for (int i = 0; i < _pageAreas.Count; i++)
        {
            if (_pageAreas[i].Element.Parent == pageSet)
                return i;
        }
        return _pageAreaIndex;
    }

    private void NewPage(int pageAreaIndex, int contentArea = 0)
    {
        CloseOpenFragments();
        StartPage(pageAreaIndex, contentArea);
        ReopenFragments();
    }

    /// <summary>Drop the current page, which holds no content yet, for one on another page area.</summary>
    private void ReplacePage(int pageAreaIndex, int contentArea = 0)
    {
        _pages.RemoveAt(_pages.Count - 1);
        _page.Area.Used--;
        StartPage(pageAreaIndex, contentArea);
        ReopenFragments();
    }

    private void StartPage(int pageAreaIndex, int contentArea = 0)
    {
        if (_pages.Count >= XfaBudget.MaxPages)
            throw new XfaLayoutException($"The XFA layout needs more than {XfaBudget.MaxPages} pages.");

        _pageAreaIndex = pageAreaIndex;
        var area = _pageAreas[pageAreaIndex];
        area.Used++;
        _page = new XfaPage(area);
        _pages.Add(_page);
        _filledAreas.Clear();
        EnterArea(contentArea);

        _page.Fixed = area.FixedOn == null ? area.Fixed : area.FixedOn(_pages.Count);
        if (_page.Fixed != null)
            EmitTree(_page.Fixed, 0, 0, depth: 0);
    }

    private void CloseOpenFragments()
    {
        foreach (var fragment in _open)
        {
            // Close at the bottom of the area: the fragment continues.
            _cursor = Math.Max(_cursor, fragment.Top);
            Close(fragment);
        }
    }

    private void ReopenFragments()
    {
        foreach (var fragment in _open)
        {
            fragment.Top = _cursor;
            fragment.Paints = _page.Paints;
            fragment.PaintIndex = _page.Paints.Count;
            _cursor += fragment.Box.Margin.Top;
        }
    }
}
