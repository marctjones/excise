using System.Xml;
using System.Xml.Linq;
using Excise.Core.Document;

namespace Excise.Core.Xfa;

internal static class XfaDatasetRules
{
    internal const string DataNamespacePrefix = "http://www.xfa.org/schema/xfa-data/";
    internal const string DefaultDataNamespace = "http://www.xfa.org/schema/xfa-data/1.0/";

    internal static bool IsOff(string? value) => value == null || value == "Off";

    internal static string NormalizeNewlines(string value)
        => value.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');

    internal static string BindMatch(XElement element) => element.Child("bind").AttrOr("match", "once");

    internal static string? UiKind(XElement field)
        => field.Child("ui")?.Elements()
            .FirstOrDefault(w => w.Name.LocalName is not ("extras" or "picture"))?.Name.LocalName;

    /// <summary>
    /// A choice list with a display column and a <c>save="1"</c> column stores
    /// the saved value of the chosen row (XFA 3.3 p758, p760). The AcroForm
    /// value may be either; a display text maps to its row's saved value. The
    /// rows are this instance's (<see cref="XfaValues.ChoiceItems"/>: resolved
    /// <c>bindItems</c> and <c>items ref</c> included).
    /// </summary>
    internal static string SaveValueFor(XfaFormNode field, string value)
    {
        var items = XfaValues.ChoiceItems(field);
        if (items.Any(i => i.Save == value))
            return value;
        foreach (var item in items)
        {
            if (item.Display == value)
                return item.Save;
        }
        return value;
    }
}


/// <summary>The field a value is written for: its full name (for notes) and, for a radio field, its widgets' on states.</summary>
internal sealed record XfaDatasetField(string FullName, IReadOnlyList<string> ButtonExportValues);

/// <summary>Maps one AcroForm value onto the data nodes of one resolved field.</summary>
internal sealed class XfaDatasetWriter
{
    private readonly XfaDatasetSnapshot _snapshot;
    private readonly List<XfaFormNode> _chain;
    private readonly Action<string> _note;
    private readonly Action<string> _keptAsTyped;
    private bool _changed;

    public XfaDatasetWriter(XfaDatasetSnapshot snapshot, List<XfaFormNode> chain, Action<string> note, Action<string>? keptAsTyped = null)
    {
        _snapshot = snapshot;
        _chain = chain;
        _note = note;
        _keptAsTyped = keptAsTyped ?? note;
    }

    private XfaFormNode Target => _chain[^1];

    public bool Write(XfaDatasetField field, string? value)
    {
        var node = Target;
        switch (node.Kind)
        {
            case XfaNodeKind.Field when _chain.Count > 1 && XfaFieldMap.SelectsThroughGroup(_chain[^2])
                                        && XfaDatasetRules.UiKind(node.Element) == "checkButton":
                WriteMemberThroughGroup(field, _chain[^2], node, value);
                break;
            case XfaNodeKind.Field:
                WriteField(field, node, value);
                break;
            case XfaNodeKind.ExclGroup:
                WriteExclGroup(field, node, value);
                break;
            default:
                _note($"XFA datasets not updated for '{field.FullName}': its SOM name points at a " +
                      $"{node.Element.Name.LocalName}, not a field.");
                break;
        }
        return _changed;
    }

    private void WriteField(XfaDatasetField field, XfaFormNode node, string? value)
    {
        var element = node.Element;
        var ui = XfaDatasetRules.UiKind(element);

        if (ui == "checkButton")
        {
            var on = XfaValues.OnValue(node);
            var off = XfaValues.OffValue(node);
            if (XfaDatasetRules.IsOff(value))
            {
                // Several check boxes can share one data node (the W-9's
                // seven c1_1 boxes, match="global", items 1..7 / 0). Turning
                // one box off clears the node only when it holds THIS box's
                // on value; otherwise another box owns the node.
                var existing = FindData(node);
                if (existing == null)
                    SetText(field, EnsureData(field, node), off);
                else if (existing.Value == on)
                    SetText(field, existing, off);
            }
            else
            {
                SetText(field, EnsureData(field, node), on);
            }
            return;
        }

        var text = value == null ? string.Empty : XfaDatasetRules.NormalizeNewlines(value);
        if (ui == "choiceList")
        {
            if (element.Child("ui")?.Child("choiceList")?.Attr("open") == "multiSelect")
            {
                WriteMultiSelect(field, EnsureData(field, node), text);
                return;
            }
            text = XfaDatasetRules.SaveValueFor(node, text);
        }
        else
        {
            text = BindLocal(field, element, text);
        }

        SetText(field, EnsureData(field, node), text, htmlValue: element.Child("value")?.Child("exData") != null);
    }

    /// <summary>
    /// #2035 item 4: a member of an exclusion group whose selection the group's own data value holds
    /// (the short format, p196) has no data node of its own. Creating one would turn the group into
    /// the long format on the next merge, so its selection is written through the group: on selects
    /// it, off clears the group only when this member is the selected one.
    /// </summary>
    private void WriteMemberThroughGroup(XfaDatasetField field, XfaFormNode group, XfaFormNode member, string? value)
    {
        var on = XfaValues.OnValue(member);
        if (!XfaDatasetRules.IsOff(value) && value != XfaValues.OffValue(member))
        {
            WriteExclGroup(field, group, on);
            return;
        }
        if (group.BoundData != null && group.BoundData.Value == on)
            WriteExclGroup(field, group, null);
    }

    /// <summary>
    /// #2019: the data text for a field value. The datasets hold the bind picture's local form (XFA 3.3
    /// p176: on save "the bind picture is used in the reverse direction to convert the data from canonical
    /// format into local format"). A value already in that form stays; a canonical value is written through
    /// the picture (<see cref="XfaBindPicture.TryLocalize"/>). A value the picture cannot write, or a
    /// picture excise cannot apply, is written as typed and noted: it does not match the picture, so a
    /// reader takes it as canonical (p163 Rule 2) and the value is kept.
    /// </summary>
    private string BindLocal(XfaDatasetField field, XElement element, string text)
    {
        if (text.Length == 0 || element.Child("bind")?.Child("picture") is not { } picture
            || string.IsNullOrWhiteSpace(picture.Value))
            return text;
        if (XfaBindPicture.TryCreate(element) is not { } bind)
        {
            _keptAsTyped($"XFA datasets for '{field.FullName}' hold the value as typed: its bind picture cannot be " +
                  $"applied ({XfaBindPicture.Problem(element)}).");
            return text;
        }
        if (bind.TryLocalize(text, held: false, out var data, out var fits, out var error) && fits)
            return data;
        _keptAsTyped($"XFA datasets for '{field.FullName}' hold the value as typed: " +
              (error.Length > 0 ? error : $"it does not fit the form's picture {bind.Source}"));
        return data.Length > 0 ? data : text;
    }

    private void WriteExclGroup(XfaDatasetField field, XfaFormNode group, string? value)
    {
        var members = group.Children.Where(c => c.Kind == XfaNodeKind.Field).ToList();
        XfaFormNode? selected = null;
        if (!XfaDatasetRules.IsOff(value))
        {
            selected = members.FirstOrDefault(m => XfaValues.OnValue(m) == value);
            if (selected == null)
            {
                // The AcroForm on-state names need not equal the XFA items
                // (a producer may number them); fall back to widget order.
                var exports = field.ButtonExportValues;
                int index = -1;
                for (int i = 0; i < exports.Count; i++)
                    if (exports[i] == value) index = i;
                var checkMembers = members.Where(m => XfaDatasetRules.UiKind(m.Element) == "checkButton").ToList();
                if (index >= 0 && index < checkMembers.Count && exports.Count == checkMembers.Count)
                    selected = checkMembers[index];
            }
            if (selected == null)
            {
                _note($"XFA datasets not updated for '{field.FullName}': value '{value}' matches no " +
                      "member of its exclusion group.");
                return;
            }
        }

        // Long exclusion format (XFA 3.3 p196): members bound to their own
        // data values. Short format: the group's own data value.
        var boundMembers = members.Where(m => m.BoundData != null).ToList();
        if (group.BoundData == null && boundMembers.Count > 0)
        {
            foreach (var member in boundMembers)
                SetText(field, member.BoundData!,
                    ReferenceEquals(member, selected) ? XfaValues.OnValue(member) : XfaValues.OffValue(member));
            return;
        }

        SetText(field, EnsureData(field, group), selected == null ? string.Empty : XfaValues.OnValue(selected));
    }

    private void WriteMultiSelect(XfaDatasetField field, XElement? data, string text)
    {
        if (data == null)
            return;
        // XFA 3.3 p198: a multi-select choice list binds to a data group whose
        // children hold one value each; the field value is them joined by newlines.
        var lines = text.Split('\n').Where(l => l.Length > 0).ToList();
        if (lines.Count == 0)
        {
            WriteNull(data);
            return;
        }
        RemoveNullMarker(data);
        data.RemoveNodes();
        var ns = ChildNamespace(data);
        foreach (var line in lines)
            data.Add(new XElement(ns + "value", line));
        _changed = true;
    }

    /// <param name="htmlValue">
    /// The field holds rich text (<c>value/exData</c>). Real forms save it as an XHTML body without the
    /// XHTML namespace, which is the value all the same, not a group of values (#2631).
    /// </param>
    private void SetText(XfaDatasetField field, XElement? data, string text, bool htmlValue = false)
    {
        if (data == null)
            return;

        bool rich = data.Elements().Any();
        if (rich)
        {
            if (XfaRichText.FindXhtmlBody(data) == null
                && !(htmlValue && data.Elements().All(e => e.Name.LocalName is "body" or "html")))
            {
                _note($"XFA datasets not updated for '{field.FullName}': its data node is a group, " +
                      "not a value.");
                return;
            }
            // A rich-text value replaced by plain text: drop the XHTML and
            // the content type that announced it.
            data.Attributes().Where(a => a.Name.LocalName == "contentType"
                && a.Name.NamespaceName.StartsWith(XfaDatasetRules.DataNamespacePrefix, StringComparison.Ordinal)).Remove();
        }

        if (text.Length == 0)
        {
            WriteNull(data);
            return;
        }

        bool hadNullMarker = RemoveNullMarker(data);
        if (!rich && !hadNullMarker && data.Value == text && !data.Nodes().Skip(1).Any())
            return;

        data.RemoveNodes();
        data.Add(new XText(text));
        _changed = true;
    }

    /// <summary>
    /// #2032: a cleared value is null, unloaded as its <c>nullType</c> says (XFA 3.3 p151): <c>empty</c>
    /// (the default) as an empty element with no marker, <c>xsi</c> as an empty element marked
    /// <c>xsi:nil="true"</c>, <c>exclude</c> as no element at all.
    /// </summary>
    private void WriteNull(XElement data)
    {
        var nullType = XfaNulls.Of(data);
        // Same-named nodes are read back by position, so removing one that others follow would give
        // each of them the value of the next; it stays, empty.
        if (nullType == XfaNullType.Exclude && !data.ElementsAfterSelf(data.Name).Any())
        {
            if (data.Parent != null)
            {
                data.Remove();
                _changed = true;
            }
            return;
        }

        bool changedBefore = _changed;
        var before = data.ToString(SaveOptions.DisableFormatting);
        RemoveNullMarker(data);
        data.RemoveNodes();
        if (nullType == XfaNullType.Xsi)
        {
            if (data.GetPrefixOfNamespace(XfaNulls.Xsi) == null)
                data.SetAttributeValue(XNamespace.Xmlns + "xsi", XfaNulls.Xsi.NamespaceName);
            data.SetAttributeValue(XfaNulls.Xsi + "nil", "true");
        }
        _changed = changedBefore || data.ToString(SaveOptions.DisableFormatting) != before;
    }

    /// <summary>
    /// Drop an <c>xsi:nil</c> marker before a write (#2020). Every write states the node's
    /// nullness afresh: a value makes it non-null (XFA 3.3 p141: an assigned value means the
    /// node "is no longer marked as null"), and a cleared field is null. With the default
    /// nullType <c>empty</c> (p150; excise reads no data description) both unload with no
    /// marker, as <c>&lt;n&gt;value&lt;/n&gt;</c> and <c>&lt;n/&gt;</c> (p151). A kept
    /// <c>"true"</c> would load the new value as null; a kept <c>"false"</c> would load a
    /// cleared node as a non-null empty string (p139-140). Any prefix and both the 2001 URI
    /// real forms use and the 2000/10 one the spec names (p139) count.
    /// </summary>
    private bool RemoveNullMarker(XElement data)
    {
        var markers = data.Attributes().Where(a => a.Name.LocalName == "nil"
            && a.Name.NamespaceName.EndsWith("XMLSchema-instance", StringComparison.Ordinal)).ToList();
        if (markers.Count == 0)
            return false;
        foreach (var marker in markers)
            marker.Remove();
        _changed = true;
        return true;
    }

    /// <summary>The node the merge bound, without creating one.</summary>
    /// <summary>
    /// When the written field is a check box: every OTHER check box bound to the same data node,
    /// with its on-value and whether the node holds it (#2285). Empty for anything else.
    /// </summary>
    public List<(XfaFormNode Node, string OnValue, bool IsOn)> SharedCheckSiblings()
    {
        var result = new List<(XfaFormNode, string, bool)>();
        var target = Target;
        if (target.Kind != XfaNodeKind.Field || XfaDatasetRules.UiKind(target.Element) != "checkButton"
            || (_chain.Count > 1 && XfaFieldMap.SelectsThroughGroup(_chain[^2]))
            || FindData(target) is not { } data)
            return result;
        var pending = new Stack<XfaFormNode>();
        pending.Push(_snapshot.Form);
        while (pending.Count > 0)
        {
            var node = pending.Pop();
            foreach (var child in node.Children)
                pending.Push(child);
            if (ReferenceEquals(node, target) || node.Kind != XfaNodeKind.Field
                || XfaDatasetRules.UiKind(node.Element) != "checkButton" || !ReferenceEquals(FindData(node), data))
                continue;
            var on = XfaValues.OnValue(node);
            result.Add((node, on, data.Value == on));
        }
        return result;
    }

    private XElement? FindData(XfaFormNode node)
    {
        // A node an exclude-null clear removed (#2032) is no longer bound.
        if (node.BoundData != null && (node.BoundData.Parent != null || ReferenceEquals(node.BoundData, _snapshot.DataRoot)))
            return node.BoundData;
        if (XfaDatasetRules.BindMatch(node.Element) == "global" && _snapshot.DataRoot != null
            && node.Element.Attr("name") is { Length: > 0 } name)
        {
            return XfaMerge.FindGlobal(_snapshot.DataRoot, name, budget: null);
        }
        return null;
    }

    /// <summary>
    /// The bound data node, created when the merge found none — as an XFA
    /// processor's merge creates it (XFA 3.3 p199; ch. 4 re-normalization,
    /// p209). Never for <c>match="none"</c> (no data by design). A
    /// <c>dataRef</c> creates the node its ref names (p199, #2021).
    /// </summary>
    private XElement? EnsureData(XfaDatasetField field, XfaFormNode node)
    {
        if (FindData(node) is { } existing)
        {
            node.BoundData = existing;
            return existing;
        }

        var match = XfaDatasetRules.BindMatch(node.Element);
        var name = node.Element.Attr("name");
        if (match == "none")
            return null;
        if (match == "dataRef")
        {
            // p200: a dataRef binding does not use the name, so a nameless object binds too.
            var reference = node.Element.Child("bind")?.Attr("ref");
            XElement? refScope = null;
            if (RefStartsAtScope(reference))
            {
                refScope = EnsureScope(field);
                if (refScope == null)
                    return null;
            }
            var dataRef = CreateByDataRef(field, reference, refScope);
            if (dataRef != null)
                node.BoundData = dataRef;
            return dataRef;
        }
        if (string.IsNullOrEmpty(name))
        {
            _note($"XFA datasets not updated for '{field.FullName}': it has no data node and its " +
                  "binding (unnamed) is not one excise creates.");
            return null;
        }

        XElement? parent;
        if (match == "global")
        {
            // Global data lives outside any record subtree, at the record
            // level or above (XFA 3.3 p245-246): the W-9 keeps c1_1 there.
            parent = _snapshot.EnsureDataRoot(_chain[0].Element.Attr("name"));
        }
        else
        {
            parent = EnsureScope(field);
        }
        if (parent == null)
            return null;

        var created = NewData(ChildNamespace(parent), name);
        if (match == "global")
            parent.Add(created);
        else
            AddInMergeOrder(ScopeOwner(_chain.Count - 1), node, parent, created);
        node.BoundData = created;
        _changed = true;
        return created;
    }

    /// <summary>
    /// The data group the target's container binds within, walking the
    /// chain and creating each missing data group a named,
    /// <c>match="once"</c> subform instance would have bound.
    /// </summary>
    public XElement? EnsureScope(XfaDatasetField field)
    {
        var scope = _snapshot.EnsureDataRoot(_chain[0].Element.Attr("name"));
        if (scope == null)
        {
            _note($"XFA datasets not updated for '{field.FullName}': the root subform is unnamed, so " +
                  "there is no data record to create.");
            return null;
        }
        _chain[0].DataScope ??= scope;

        for (int i = 1; i < _chain.Count - 1; i++)
        {
            var container = _chain[i];
            if (container.Kind != XfaNodeKind.Subform)
                continue;   // areas and exclusion groups bind in their parent's scope

            var name = container.Element.Attr("name");
            var match = XfaDatasetRules.BindMatch(container.Element);
            if (string.IsNullOrEmpty(name) || match is "none" or "global" || container.Element.Attr("scope") == "none")
                continue;   // transparent to data (XfaMerge.ExpandSubform; scope="none", p849)

            if (container.DataScope != null)
            {
                scope = container.DataScope;
                continue;
            }

            if (match == "dataRef")
            {
                var reference = container.Element.Child("bind")?.Attr("ref");
                var bound = CreateByDataRef(field, reference, RefStartsAtScope(reference) ? scope : null);
                if (bound == null)
                    return null;
                container.DataScope = bound;
                scope = bound;
                continue;
            }

            var group = NewData(ChildNamespace(scope), name);
            AddInMergeOrder(ScopeOwner(i), container, scope, group);
            container.DataScope = group;
            scope = group;
            _changed = true;
        }
        return scope;
    }

    /// <summary>
    /// The data group for one more instance of the subform at the end of the chain, whose <c>dataRef</c> names
    /// all of its instances' groups (<see cref="XfaSom.NamesAllOfOne"/>), behind the last of them.
    /// </summary>
    public XElement? AddByDataRef(XfaDatasetField field, XElement scope)
    {
        var reference = _chain[^1].Element.Child("bind")?.Attr("ref");
        return CreateByDataRef(field, reference, RefStartsAtScope(reference) ? scope : null, another: true);
    }

    /// <summary>
    /// Add the data node created for <paramref name="target"/>. The merge gives same-named objects of
    /// one scope their data nodes in document order (XFA 3.3 p191), so a node created for the third of
    /// three same-named groups alone would be read back as the first one's. The namesakes before it
    /// that have no node get one first, holding the value they show, as an XFA processor's merge
    /// creates each missing one (p209), and the new node goes between its neighbours'.
    /// </summary>
    private static void AddInMergeOrder(XfaFormNode owner, XfaFormNode target, XElement parent, XElement created)
    {
        var name = created.Name.LocalName;
        var namesakes = new List<XfaFormNode>();
        CollectNamesakes(owner, name, parent, namesakes);
        int at = namesakes.FindIndex(n => ReferenceEquals(n, target));

        XElement? previous = null;
        for (int i = 0; i < at; i++)
        {
            var data = NodeIn(namesakes[i], parent);
            if (data == null)
            {
                data = Placeholder(namesakes[i], created.Name);
                Insert(data, previous, i + 1);
            }
            previous = data;
        }
        Insert(created, previous, at + 1);

        void Insert(XElement element, XElement? after, int next)
        {
            if (after != null)
                after.AddAfterSelf(element);
            else if (at >= 0 && namesakes.Skip(next).Select(n => NodeIn(n, parent)).FirstOrDefault(d => d != null) is { } following)
                following.AddBeforeSelf(element);
            else
                parent.Add(element);
        }
    }

    /// <summary>The container whose data scope the object at <paramref name="index"/> of the chain binds in.</summary>
    private XfaFormNode ScopeOwner(int index)
    {
        for (int i = index - 1; i > 0; i--)
        {
            if (_chain[i].Kind == XfaNodeKind.Subform && !IsTransparent(_chain[i].Element))
                return _chain[i];
        }
        return _chain[0];
    }

    /// <summary>A subform that binds no data group: its children bind in the enclosing scope.</summary>
    private static bool IsTransparent(XElement subform)
        => string.IsNullOrEmpty(subform.Attr("name")) || XfaDatasetRules.BindMatch(subform) is "none" or "global" || subform.Attr("scope") == "none";

    /// <summary>The objects that bind by <paramref name="name"/> in one scope, in the order the merge reaches them.</summary>
    private static void CollectNamesakes(XfaFormNode container, string name, XElement scope, List<XfaFormNode> into)
    {
        foreach (var child in container.Children)
        {
            bool binds = child.Kind is XfaNodeKind.Field or XfaNodeKind.ExclGroup or XfaNodeKind.Subform
                         && XfaDatasetRules.BindMatch(child.Element) == "once";
            bool transparent = child.Kind == XfaNodeKind.Area
                               || (child.Kind == XfaNodeKind.Subform && IsTransparent(child.Element));
            if (binds && !transparent && child.Element.Attr("name") == name)
                into.Add(child);
            // The members of an exclusion group with no data node of its own bind in the group's scope (p196).
            if (transparent || (child.Kind == XfaNodeKind.ExclGroup && NodeIn(child, scope) == null))
                CollectNamesakes(child, name, scope, into);
        }
    }

    /// <summary>The data node the merge bound <paramref name="node"/> to among the children of <paramref name="scope"/>.</summary>
    private static XElement? NodeIn(XfaFormNode node, XElement scope)
        => node.BoundData != null && ReferenceEquals(node.BoundData.Parent, scope) ? node.BoundData
            : node.Kind != XfaNodeKind.Field && node.DataScope != null && ReferenceEquals(node.DataScope.Parent, scope) ? node.DataScope
            : null;

    /// <summary>A data node for an object that has none: an empty group, or the value the object shows (its template default).</summary>
    private static XElement Placeholder(XfaFormNode node, XName name)
    {
        var element = new XElement(name);
        if (node.Kind == XfaNodeKind.Subform)
        {
            element.SetAttributeValue(XName.Get("dataNode", XfaDatasetRules.DefaultDataNamespace), "dataGroup");
            node.DataScope = element;
            return element;
        }

        node.BoundData = element;
        var shown = node.Kind == XfaNodeKind.ExclGroup
            ? node.Children.Where(c => c.Kind == XfaNodeKind.Field && XfaValues.IsOn(c)).Select(XfaValues.OnValue).FirstOrDefault()
            : node.Value;
        if (node.RichValue != null)
            element.Add(new XElement(node.RichValue));
        else if (!string.IsNullOrEmpty(shown))
            element.Add(new XText(XfaBindPicture.TryCreate(node.Element) is { } bind && bind.TryLocalize(shown, held: true, out var local, out _, out _) ? local : shown));
        return element;
    }

    /// <summary>
    /// The node a <c>dataRef</c> names, created with any missing ancestor when absent (XFA 3.3
    /// p199, #2021) through <see cref="XfaSom.EvaluateOrCreate"/>; null (and a note) when the
    /// expression is one the spec or excise refuses to create.
    /// </summary>
    private XElement? CreateByDataRef(XfaDatasetField field, string? reference, XElement? scope, bool another = false)
    {
        var root = _snapshot.EnsureDataRoot(_chain[0].Element.Attr("name"));
        if (root == null)
        {
            _note($"XFA datasets not updated for '{field.FullName}': the root subform is unnamed, so " +
                  "there is no data record to create.");
            return null;
        }

        var node = XfaSom.EvaluateOrCreate(reference, scope, root, new XfaBudget(XfaDatasetSnapshot.MergeTimeLimit, CancellationToken.None),
            (parent, name) =>
            {
                var child = NewData(ChildNamespace(parent), name);
                if (another && parent.Elements().LastOrDefault(e => e.Name.LocalName == name) is { } last)
                    last.AddAfterSelf(child);
                else
                    parent.Add(child);
                return child;
            },
            out var created, out var refusal, another);
        if (node == null)
        {
            _note($"XFA datasets not updated for '{field.FullName}': it has no data node and {refusal}.");
            return null;
        }
        if (created)
            _changed = true;
        return node;
    }

    /// <summary>A <c>$</c> or bare relative ref starts at the binding object's data scope.</summary>
    private static bool RefStartsAtScope(string? reference)
    {
        var expr = (reference ?? string.Empty).Trim();
        return !(expr.StartsWith("$record", StringComparison.Ordinal)
                 || expr.StartsWith("$data", StringComparison.Ordinal)
                 || expr.StartsWith('!')
                 || expr.StartsWith("xfa.", StringComparison.Ordinal));
    }

    /// <summary>
    /// A new data node for a template name. The template need not hold a legal XML name; a value
    /// that cannot be stored is refused, as any other the caller reports.
    /// </summary>
    internal static XElement NewData(XNamespace ns, string name)
    {
        try
        {
            return new XElement(ns + name);
        }
        catch (XmlException)
        {
            throw new XfaLayoutException("the template names a field or its container in a way XML data cannot hold.");
        }
    }

    internal static XNamespace ChildNamespace(XElement parent)
        => parent.Name.NamespaceName.StartsWith(XfaDatasetRules.DataNamespacePrefix, StringComparison.Ordinal)
            ? XNamespace.None
            : parent.Name.Namespace;
}
