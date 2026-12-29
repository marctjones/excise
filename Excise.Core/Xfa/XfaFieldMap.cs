using System.Globalization;
using System.Xml.Linq;
using Excise.Core.Document;

namespace Excise.Core.Xfa;

/// <summary><c>access</c> of a field, exclusion group or subform (XFA 3.3 p727, p842), least restrictive first.</summary>
internal enum XfaAccess
{
    Open,
    ReadOnly,
    Protected,
    NonInteractive,
}

/// <summary><c>bind match</c> (XFA 3.3 p176), as the merge applies it.</summary>
internal enum XfaBindingKind
{
    /// <summary>No data node: <c>match="none"</c>, or a nameless object, which never binds by name (p95).</summary>
    None,

    /// <summary><c>match="once"</c> (the default): the standard matching rules.</summary>
    Normal,

    /// <summary><c>match="global"</c>: one data node may feed many fields.</summary>
    Global,

    /// <summary><c>match="dataRef"</c>: the node the <c>ref</c> SOM expression names.</summary>
    DataRef,
}

/// <summary><c>calculate override</c> (XFA 3.3 p641-642).</summary>
internal enum XfaCalculateOverride
{
    /// <summary>No calculation; the default when the object has no <c>calculate</c> element.</summary>
    Disabled,

    /// <summary>The default when a <c>calculate</c> element is present: user values are refused.</summary>
    Error,

    /// <summary>The calculated value is mandatory; user values are ignored.</summary>
    Ignore,

    /// <summary>The user may override the calculated value after a warning.</summary>
    Warning,
}

/// <summary>
/// One field or exclusion group of the merged form as laid out (#2027, XFA Phase 3 S0): where it is,
/// what it holds and whether a user may change it. Read-only; nothing consumes it yet (S1 makes widgets
/// from it, S2 writes values through it).
/// </summary>
internal sealed record XfaFieldInfo
{
    /// <summary>The merged form node.</summary>
    public required XfaFormNode Node { get; init; }

    /// <summary>
    /// Full SOM name (the rule is on <see cref="XfaFormSom"/>, #2035), resolvable by
    /// <see cref="XfaFormSom.ResolveChain"/> for fields of the form body: named objects indexed among
    /// same-named SOM siblings, transparent objects (nameless subforms and exclusion groups, areas,
    /// <c>scope="none"</c>) not written, nameless or dotted objects by class (<c>#field[n]</c>), no
    /// leading <c>form.</c>. Page-area content is named <c>root[0].#pageSet[0].PageArea[k]...</c> with
    /// k the page area's occurrence. It is also the generated AcroForm field's full name (#2028).
    /// </summary>
    public required string SomPath { get; init; }

    /// <summary>The template <c>name</c>; null when unnamed.</summary>
    public string? Name { get; init; }

    /// <summary>The SOM name of the exclusion group a member field belongs to; null otherwise.</summary>
    public string? GroupSomPath { get; init; }

    /// <summary>0-based page index, or -1 when the object is not drawn (hidden, inactive, invisible).</summary>
    public int PageIndex { get; init; } = -1;

    /// <summary>The layout box in content-stream points (bottom-left origin); null when not drawn.</summary>
    public PdfPageRect? Rect { get; init; }

    /// <summary>
    /// The widget region of <see cref="Rect"/>: the box the value is typed in, without the caption
    /// and the field's margins (<see cref="XfaLeaf.Regions"/>), in content-stream points; null for an
    /// exclusion group, a field not drawn, or a caption that leaves the widget no room (#2275).
    /// </summary>
    public PdfPageRect? UiRect { get; init; }

    /// <summary>The <c>ui</c> widget (<c>textEdit</c>, <c>choiceList</c>, <c>checkButton</c>...); <c>exclGroup</c> for a group.</summary>
    public required string UiKind { get; init; }

    /// <summary><c>presence</c>: visible, hidden, invisible or inactive.</summary>
    public required string Presence { get; init; }

    /// <summary>The raw value (bound data, else the template's); for a group, the selected member's on value or "".</summary>
    public string? Value { get; init; }

    /// <summary>
    /// The most restrictive <c>access</c> of the object and every enclosing subform and exclusion group:
    /// since XFA 2.8 a subform's access is the default for its content, and content may only restrict it
    /// further (p727, p842).
    /// </summary>
    public XfaAccess Access { get; init; }

    /// <summary>The object has its own <c>calculate</c> element.</summary>
    public bool HasCalculate { get; init; }

    public XfaCalculateOverride CalculateOverride { get; init; }

    /// <summary><c>error</c> and <c>ignore</c> refuse a user value (p641-642).</summary>
    public bool CalculateBlocksUserValue => HasCalculate && CalculateOverride is XfaCalculateOverride.Error or XfaCalculateOverride.Ignore;

    /// <summary>Choice lists: (display, save) pairs from <c>bindItems</c> or the template (p758-760).</summary>
    public IReadOnlyList<XfaItem> Items { get; init; } = Array.Empty<XfaItem>();

    /// <summary>The items came from <c>bindItems</c> in the datasets (p212, p624).</summary>
    public bool ItemsFromData { get; init; }

    /// <summary>Check buttons: the on, off and neutral values (p759: a missing one is the null string).</summary>
    public string? OnValue { get; init; }

    public string? OffValue { get; init; }

    public string? NeutralValue { get; init; }

    /// <summary>Exclusion groups: short or long data format (p196-197).</summary>
    public XfaExclGroupFormat GroupFormat { get; init; }

    /// <summary>A <c>multiSelect</c> choice list, bound to a data group with one child per value (p198).</summary>
    public bool MultiSelect { get; init; }

    /// <summary><c>value/text maxChars</c>; null when absent.</summary>
    public int? MaxChars { get; init; }

    public bool Multiline { get; init; }

    /// <summary>Comb cell count; 0 when the text edit is not a comb.</summary>
    public int CombCells { get; init; }

    public XfaBindingKind Binding { get; init; }

    /// <summary>The data node the merge bound (for a long-format group, null; its members carry theirs).</summary>
    public XElement? BoundData { get; init; }

    /// <summary>
    /// When nothing is bound but the object binds: where a data node would be created, as a SOM
    /// expression from <c>$record</c> (normal), the <c>ref</c> (dataRef), or the bare name (global).
    /// </summary>
    public string? CreatablePath { get; init; }

    /// <summary>A <c>bind picture</c> (p176-177).</summary>
    public bool HasBindPicture { get; init; }

    /// <summary>
    /// The bind picture a user value is written through (#2019, #2029); null when there is none or excise
    /// cannot apply it (<see cref="BindPictureProblem"/> says why).
    /// </summary>
    public XfaBindPicture? BindPicture { get; init; }

    /// <summary>Why the bind picture cannot be applied; null when it can or there is none.</summary>
    public string? BindPictureProblem { get; init; }

    /// <summary>The form carries an XML signature (p559-562); its signed data must not change.</summary>
    public bool XmlSignature { get; init; }

    /// <summary>Content of a page area (page furniture). The merge never binds it to data.</summary>
    public bool InPageArea { get; init; }

    /// <summary>
    /// A user may set this value: access open, no calculation that refuses user values, a binding, no
    /// bind picture excise cannot apply, no XML signature, not page-area content (which excise's
    /// merge never binds), and a widget that takes a value from the user: buttons, barcodes,
    /// signatures and image fields never do here (#2035).
    /// </summary>
    public bool Editable => ReadOnlyReasons.Count == 0;

    /// <summary>Why a user may not set this value, one phrase per reason; empty when <see cref="Editable"/>.</summary>
    public IReadOnlyList<string> ReadOnlyReasons
    {
        get
        {
            var reasons = new List<string>();
            if (XmlSignature)
                reasons.Add("the form carries an XML signature, whose signed data must not change (XFA 3.3 p559)");
            if (Access != XfaAccess.Open)
                reasons.Add($"its access is {Access switch { XfaAccess.ReadOnly => "readOnly", XfaAccess.Protected => "protected", _ => "nonInteractive" }} (on the field or an enclosing subform, p727)");
            if (UiKind is "button" or "barcode" or "signature" or "imageEdit")
                reasons.Add($"a {UiKind} takes no value from the user");
            if (CalculateBlocksUserValue)
                reasons.Add($"its value is calculated (calculate override=\"{(CalculateOverride == XfaCalculateOverride.Ignore ? "ignore" : "error")}\", p641)");
            if (InPageArea)
                reasons.Add("it is page-area content, which is never bound to data");
            else if (Binding == XfaBindingKind.None)
                reasons.Add("it is not bound to data (bind match=\"none\" or a nameless field), so its value cannot be saved");
            if (HasBindPicture && BindPicture == null)
                reasons.Add($"its bind picture cannot be applied: {BindPictureProblem} (#2019)");
            return reasons;
        }
    }

    /// <summary><see cref="ReadOnlyReasons"/> in a reader's words, for the field's tooltip (#2641).</summary>
    public IReadOnlyList<string> ShownReadOnlyReasons
    {
        get
        {
            var reasons = new List<string>();
            if (XmlSignature)
                reasons.Add("the form is digitally signed");
            if (Access != XfaAccess.Open)
                reasons.Add("the form keeps this field locked");
            if (UiKind is "button" or "barcode" or "signature" or "imageEdit")
                return [.. reasons, "this field takes no typed value"];
            if (CalculateBlocksUserValue)
                reasons.Add("the form works this value out itself");
            if (InPageArea)
                reasons.Add("it is part of the page's header or footer");
            else if (Binding == XfaBindingKind.None)
                reasons.Add("the form has no place to save a value for it");
            if (HasBindPicture && BindPicture == null)
                reasons.Add("excise doesn't know the format the form saves it in");
            return reasons;
        }
    }

    /// <summary>Why pressing this button does nothing here, in a reader's words; null when it runs a script (#2878).</summary>
    public string? WhyNoPress
    {
        get
        {
            var clicks = Node.Element.ChildrenNamed("event")
                .Where(e => e.AttrOr("activity", "") == "click" && e.AttrOr("ref", "$") is "" or "$").ToList();
            return this switch
            {
                { UiKind: not "button" } => "it is not a button",
                { XmlSignature: true } => "the form is digitally signed",
                { Access: XfaAccess.Protected or XfaAccess.NonInteractive } => "the form keeps this button locked",
                _ when clicks.Exists(e => e.Child("submit") != null) => "it sends the form, which excise never does",
                _ when clicks.Exists(e => e.Child("execute") != null) => "it goes online, which a form can't do in excise",
                { InPageArea: true } => "excise doesn't run buttons in a page's header or footer",
                _ when !clicks.Exists(e => XfaScripts.ClientSource(e.Child("script")) != null) => "it has no script that excise runs",
                _ => null,
            };
        }
    }

    /// <summary>What the form calls the field: its caption, else its tooltip, on one line; null when it has neither (#2641).</summary>
    public string? Label
    {
        get
        {
            var text = OneLine(Node.Element.Child("caption") is { } caption && caption.AttrOr("presence", "visible") == "visible"
                ? Node.CaptionOverride ?? caption.Child("value")?.Value : null) ?? OneLine(Node.ToolTipOverride ?? Node.Element.Child("assist")?.Child("toolTip")?.Value);
            return text is { Length: > 80 } ? text[..79].TrimEnd() + "…" : text;

            static string? OneLine(string? raw)
            {
                var words = string.Join(' ', (raw ?? string.Empty).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)).Trim('*', ':', ' ');   // "*Name:"
                return words.Any(char.IsLetterOrDigit) ? words : null;   // a caption can be just a full stop
            }
        }
    }
}

/// <summary>Builds <see cref="XfaLayoutResult.Fields"/> from the merged form and its pages.</summary>
internal static class XfaFieldMap
{
    public static List<XfaFieldInfo> Build(
        XfaFormNode root,
        IReadOnlyList<XfaPage> pages,
        IReadOnlyList<PdfPage> documentPages,
        bool xmlSignature,
        XfaBudget budget)
    {
        // Where each object was drawn: page index, top-left page rectangle and (a field) its widget
        // region, the box the value goes in without the caption (#2275), every occurrence.
        var placements = new Dictionary<XfaFormNode, List<(int Page, XfaRect Rect, XfaRect? Ui)>>(ReferenceEqualityComparer.Instance);
        for (int i = 0; i < pages.Count; i++)
        {
            foreach (var paint in pages[i].Paints)
            {
                budget.Tick();
                var node = paint.Box.Node;
                bool isField = node.Kind == XfaNodeKind.Field && !paint.DecorationOnly;
                bool isGroup = node.Kind == XfaNodeKind.ExclGroup && paint.DecorationOnly;
                if (!isField && !isGroup)
                    continue;
                if (!placements.TryGetValue(node, out var list))
                    placements[node] = list = new List<(int, XfaRect, XfaRect?)>();
                list.Add((i, paint.Rect, isField ? paint.Box.Leaf?.UiOnPage(paint.Rect, budget) : null));
            }
        }

        var result = new List<XfaFieldInfo>();
        var context = new Context(placements, documentPages, xmlSignature, budget, result);

        var paths = XfaFormSom.Paths(root, budget);
        context.Walk(root, paths, AccessOf(root), new List<XfaFormNode> { root }, groupPath: null,
            pageArea: false, onPage: -1, depth: 0);

        // Page-area content is laid out on every page that uses the area: one entry per page.
        var rootPath = paths[root];
        var occurrences = new Dictionary<XfaPageArea, int>(ReferenceEqualityComparer.Instance);
        for (int i = 0; i < pages.Count; i++)
        {
            var area = pages[i].Area;
            occurrences.TryGetValue(area, out var k);
            occurrences[area] = k + 1;
            if (pages[i].Fixed?.Node is not { } areaNode)
                continue;

            var areaPaths = XfaFormSom.Paths(areaNode, budget, rootIsEntered: true);
            var areaRoot = areaPaths[areaNode];
            // A nameless or dotted page area is written by class, as XfaFormSom writes any object the
            // normal syntax cannot reach (#2035); the page set is always written by class.
            var areaKey = area.Element.Attr("name") is { Length: > 0 } n && !n.Contains('.', StringComparison.Ordinal) ? n : "#pageArea";
            var prefix = (rootPath.Length == 0 ? string.Empty : rootPath + ".")
                + $"#pageSet[0].{areaKey}[{k.ToString(CultureInfo.InvariantCulture)}]";
            var rebased = new Dictionary<XfaFormNode, string>(ReferenceEqualityComparer.Instance);
            foreach (var (node, path) in areaPaths)
                rebased[node] = prefix + path[areaRoot.Length..];
            context.Walk(areaNode, rebased, AccessOf(root), new List<XfaFormNode> { root, areaNode },
                groupPath: null, pageArea: true, onPage: i, depth: 0);
        }

        return result;
    }

    private sealed class Context
    {
        private readonly Dictionary<XfaFormNode, List<(int Page, XfaRect Rect, XfaRect? Ui)>> _placements;
        private readonly IReadOnlyList<PdfPage> _documentPages;
        private readonly bool _xmlSignature;
        private readonly XfaBudget _budget;
        private readonly List<XfaFieldInfo> _result;

        public Context(
            Dictionary<XfaFormNode, List<(int Page, XfaRect Rect, XfaRect? Ui)>> placements,
            IReadOnlyList<PdfPage> documentPages,
            bool xmlSignature,
            XfaBudget budget,
            List<XfaFieldInfo> result)
        {
            _placements = placements;
            _documentPages = documentPages;
            _xmlSignature = xmlSignature;
            _budget = budget;
            _result = result;
        }

        public void Walk(
            XfaFormNode node,
            IReadOnlyDictionary<XfaFormNode, string> paths,
            XfaAccess inherited,
            List<XfaFormNode> chain,
            string? groupPath,
            bool pageArea,
            int onPage,
            int depth)
        {
            XfaBudget.CheckDepth(depth);
            foreach (var child in node.Children)
            {
                _budget.Tick();
                var access = Restrict(inherited, AccessOf(child));
                chain.Add(child);
                if (child.Kind is XfaNodeKind.Field or XfaNodeKind.ExclGroup && paths.TryGetValue(child, out var path))
                    _result.Add(Describe(child, path, access, chain, groupPath, pageArea, onPage));

                if (child.IsContainer)
                {
                    var innerGroup = child.Kind == XfaNodeKind.ExclGroup && paths.TryGetValue(child, out var gp) ? gp : groupPath;
                    Walk(child, paths, access, chain, innerGroup, pageArea, onPage, depth + 1);
                }
                chain.RemoveAt(chain.Count - 1);
            }
        }

        private XfaFieldInfo Describe(
            XfaFormNode node, string path, XfaAccess access, List<XfaFormNode> chain, string? groupPath, bool pageArea, int onPage)
        {
            var e = node.Element;
            bool isGroup = node.Kind == XfaNodeKind.ExclGroup;
            var widget = isGroup ? null : Widget(e);
            var ui = isGroup ? "exclGroup" : widget?.Name.LocalName ?? "textEdit";

            int pageIndex = -1;
            PdfPageRect? rect = null;
            PdfPageRect? uiRect = null;
            if (_placements.TryGetValue(node, out var drawn))
            {
                // A body object is drawn once (an exclusion group split over pages: its first
                // fragment); page-area content once per page that uses the area.
                int at = pageArea ? drawn.FindIndex(d => d.Page == onPage) : 0;
                if (at >= 0)
                {
                    pageIndex = drawn[at].Page;
                    rect = ToContentPoints(pageIndex, drawn[at].Rect);
                    if (drawn[at].Ui is { W: > 0, H: > 0 } widgetBox)
                        uiRect = ToContentPoints(pageIndex, widgetBox);
                }
            }

            var calculate = e.Child("calculate");
            var overrideValue = calculate == null
                ? XfaCalculateOverride.Disabled
                : calculate.AttrOr("override", "error") switch
                {
                    "disabled" => XfaCalculateOverride.Disabled,
                    "ignore" => XfaCalculateOverride.Ignore,
                    "warning" => XfaCalculateOverride.Warning,
                    _ => XfaCalculateOverride.Error,
                };

            var binding = BindingOf(e);
            var bound = node.BoundData;
            bool isCheck = ui == "checkButton";
            bool inGroup = groupPath != null;
            var items = ui == "choiceList" ? XfaValues.ChoiceItems(node) : Array.Empty<XfaItem>();
            var checkItems = isCheck ? XfaValues.CheckItems(node) ?? Array.Empty<string>() : null;

            return new XfaFieldInfo
            {
                Node = node,
                SomPath = path,
                Name = e.Attr("name") is { Length: > 0 } name ? name : null,
                GroupSomPath = isGroup ? null : groupPath,
                PageIndex = pageIndex,
                Rect = rect,
                UiRect = uiRect,
                UiKind = ui,
                Presence = node.Presence,
                Value = isGroup ? GroupValue(node) : node.Value,
                Access = access,
                HasCalculate = calculate != null,
                CalculateOverride = overrideValue,
                Items = items,
                ItemsFromData = ui is "choiceList" or "checkButton" && node.BoundItems != null && node.ItemsOverride == null,
                OnValue = isCheck ? XfaValues.OnValue(node) : null,
                OffValue = isCheck ? XfaValues.OffValue(node) : null,
                // p759: the third value is the neutral one, ignored for a radio button.
                NeutralValue = isCheck && !inGroup ? checkItems!.Skip(2).FirstOrDefault() ?? string.Empty : null,
                GroupFormat = isGroup ? node.Format : XfaExclGroupFormat.Unbound,
                MultiSelect = ui == "choiceList" && widget.AttrOr("open", "userControl") == "multiSelect",
                MaxChars = MaxChars(e),
                Multiline = ui == "textEdit" && widget.AttrOr("multiLine", "0") == "1",
                CombCells = CombCells(e, widget, ui),
                Binding = binding,
                BoundData = bound,
                // #2035 item 4: a member whose selection its group's data value holds has no node to create.
                CreatablePath = bound == null && binding != XfaBindingKind.None && !(isGroup && node.Format == XfaExclGroupFormat.Long)
                                && !(inGroup && chain.Count > 1 && SelectsThroughGroup(chain[^2]))
                    ? CreatablePath(node, chain, binding)
                    : null,
                HasBindPicture = !string.IsNullOrWhiteSpace(e.Child("bind")?.Child("picture")?.Value),
                BindPicture = XfaBindPicture.TryCreate(e),
                BindPictureProblem = XfaBindPicture.Problem(e),
                XmlSignature = _xmlSignature,
                InPageArea = pageArea,
            };
        }

        private PdfPageRect ToContentPoints(int pageIndex, XfaRect rect)
        {
            // Layout boxes are top-left page points (the visual space of an unrotated page that
            // XfaPdfWriter created); convert once, at this boundary.
            var page = _documentPages[pageIndex];
            var visual = PdfPageRect.VisualPoints(page.PageNumber, rect.X, rect.Y, Math.Max(0, rect.W), Math.Max(0, rect.H));
            return PdfCoordinateMapper.ToContentPoints(page, visual);
        }
    }

    private static XElement? Widget(XElement field)
        => field.Child("ui")?.Elements().FirstOrDefault(w => w.Name.LocalName is not ("extras" or "picture"));

    /// <summary>The kind of input a field has, such as <c>textEdit</c>.</summary>
    internal static string UiKind(XElement field) => Widget(field)?.Name.LocalName ?? "textEdit";

    /// <summary>Whether the form data has a place for the object's value.</summary>
    internal static bool IsBound(XElement element) => BindingOf(element) != XfaBindingKind.None;

    /// <summary>The object's own access: what a script set, else the template's.</summary>
    public static XfaAccess AccessOf(XfaFormNode node) => AccessOf(node.AccessOverride ?? node.Element.Attr("access"));

    public static XfaAccess AccessOf(string? access) => access?.Trim() switch
    {
        "readOnly" => XfaAccess.ReadOnly,
        "protected" => XfaAccess.Protected,
        "nonInteractive" => XfaAccess.NonInteractive,
        _ => XfaAccess.Open,
    };

    /// <summary>p727: precedence nonInteractive, protected, readOnly, open; the more restrictive wins.</summary>
    private static XfaAccess Restrict(XfaAccess inherited, XfaAccess own) => own > inherited ? own : inherited;

    private static XfaBindingKind BindingOf(XElement element)
    {
        bool named = !string.IsNullOrEmpty(element.Attr("name"));
        return element.Child("bind").AttrOr("match", "once") switch
        {
            "none" => XfaBindingKind.None,
            "dataRef" => XfaBindingKind.DataRef,
            "global" => named ? XfaBindingKind.Global : XfaBindingKind.None,
            _ => named ? XfaBindingKind.Normal : XfaBindingKind.None,
        };
    }

    /// <summary>
    /// An exclusion group whose selection lives in the group's own data value (XFA 3.3 p196): the short
    /// format, or a group that binds data but found none yet (it would be created in the short format).
    /// Its members' selection is written through it (#2035 item 4), never into a member data node.
    /// </summary>
    internal static bool SelectsThroughGroup(XfaFormNode? group)
        => group is { Kind: XfaNodeKind.ExclGroup }
           && (group.Format == XfaExclGroupFormat.Short
               || (group.Format == XfaExclGroupFormat.Unbound && BindingOf(group.Element) != XfaBindingKind.None));

    private static string GroupValue(XfaFormNode group)
    {
        foreach (var member in group.Children)
        {
            if (member.Kind == XfaNodeKind.Field && member.Value != null && member.Value == XfaValues.OnValue(member))
                return member.Value;
        }
        return string.Empty;
    }

    private static int? MaxChars(XElement field)
    {
        var text = field.Child("value")?.Child("text");
        if (text?.Attr("maxChars") is not { } raw)
            return null;
        return int.TryParse(raw.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : null;
    }

    private static int CombCells(XElement field, XElement? widget, string ui)
    {
        if (ui != "textEdit" || widget?.Child("comb") is not { } comb)
            return 0;
        var cells = comb.IntAttr("numberOfCells", 0);
        return cells > 0 ? cells : MaxChars(field) ?? 0;
    }

    /// <summary>
    /// Where the data node of an unbound object would go: the named, binding containers from the
    /// record down (nameless and <c>match="none"</c> or global subforms are transparent to binding, as
    /// in the merge), each indexed among its same-named siblings. A dataRef ancestor restarts the path
    /// at its <c>ref</c>. S2 creates nodes along it (XFA 3.3 p199, p209).
    /// </summary>
    private static string CreatablePath(XfaFormNode node, List<XfaFormNode> chain, XfaBindingKind binding)
    {
        var e = node.Element;
        if (binding == XfaBindingKind.DataRef)
            return e.Child("bind").Attr("ref") ?? string.Empty;
        if (binding == XfaBindingKind.Global)
            return e.Attr("name") ?? string.Empty;

        var path = "$record";
        for (int i = 1; i < chain.Count; i++)
        {
            var current = chain[i];
            var name = current.Element.Attr("name");
            var match = current.Element.Child("bind").AttrOr("match", "once");
            bool last = i == chain.Count - 1;
            if (!last && current.Kind == XfaNodeKind.Subform)
            {
                if (match == "dataRef")
                {
                    path = current.Element.Child("bind").Attr("ref") ?? path;
                    continue;
                }
                if (string.IsNullOrEmpty(name) || match is "none" or "global")
                    continue;
            }
            else if (!last && current.Kind == XfaNodeKind.ExclGroup)
            {
                if (current.Format != XfaExclGroupFormat.Long || current.DataScope?.Name.LocalName != name)
                    continue;
            }
            else if (!last)
            {
                continue;   // areas are transparent
            }

            var parent = chain[i - 1];
            int index = 0;
            foreach (var sibling in parent.Children)
            {
                if (ReferenceEquals(sibling, current))
                    break;
                if (sibling.Kind == current.Kind && sibling.Element.Attr("name") == name)
                    index++;
            }
            path += "." + name + "[" + index.ToString(CultureInfo.InvariantCulture) + "]";
        }
        return path;
    }
}
