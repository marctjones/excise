using Excise.Core.Primitives;
using System.Collections.Generic;

namespace Excise.Core.Document;

/// <summary>
/// Parser for the PDF structure tree (tagged PDF) at /Catalog/StructTreeRoot:
/// the one structure model accessibility, text and PDF/UA validation read
/// (ISO 32000-2 §14.7).
/// </summary>
internal sealed class PdfStructTreeParser
{
    private const int MaxDepth = 64;

    /// <summary>The standard structure types (ISO 32000-1 §14.8.4), where role mapping stops.</summary>
    internal static readonly HashSet<string> StandardStructureTypes = new()
    {
        // Grouping
        "Document", "Part", "Art", "Sect", "Div", "BlockQuote", "Caption", "TOC",
        "TOCI", "Index", "NonStruct", "Private",
        // Paragraph-like / heading
        "P", "H", "H1", "H2", "H3", "H4", "H5", "H6",
        // List
        "L", "LI", "Lbl", "LBody",
        // Table
        "Table", "TR", "TH", "TD", "THead", "TBody", "TFoot",
        // Inline
        "Span", "Quote", "Note", "Reference", "BibEntry", "Code", "Link", "Annot",
        "Ruby", "RB", "RT", "RP", "Warichu", "WT", "WP",
        // Illustration
        "Figure", "Formula", "Form",
    };

    private readonly PdfDocument _doc;
    private readonly Dictionary<string, string> _roleMap = new();
    // A /K that names an ancestor, or one element under two parents, is parsed once.
    private readonly HashSet<PdfDictionary> _visited = new(ReferenceEqualityComparer.Instance);

    private PdfStructTreeParser(PdfDocument doc, PdfDictionary root)
    {
        _doc = doc;
        if (doc.Resolve(root.GetOptional("RoleMap") ?? PdfNull.Instance) is not PdfDictionary roleMap) return;
        foreach (var key in roleMap.Keys)
        {
            if (doc.Resolve(roleMap.GetOptional(key.Value)!) is PdfName target)
                _roleMap[key.Value] = target.Value;
        }
    }

    /// <summary>
    /// The structure tree's single top-level element, or a synthetic /Document
    /// wrapping several; null when there is no /StructTreeRoot or no element.
    /// </summary>
    public static PdfStructElement? ParseStructureTree(PdfDocument doc)
    {
        if (doc.Resolve(doc.Catalog.GetOptional("StructTreeRoot") ?? PdfNull.Instance) is not PdfDictionary root)
            return null;

        var parser = new PdfStructTreeParser(doc, root);
        var children = parser.ParseElements(parser.Kids(root.GetOptional("K")), parentPage: null, depth: 0);
        return children.Count switch
        {
            0 => null,
            1 => children[0],
            _ => new PdfStructElement("/Document", children: children, rawDictionary: root),
        };
    }

    /// <summary>
    /// The outermost tables with content on <paramref name="page"/>. They are found upwards from the
    /// page's own content through the /ParentTree (ISO 32000-2 §14.7.5.4), because reading the whole
    /// tree of a long document takes too long for one page.
    /// </summary>
    public static List<PdfStructElement> TablesOn(PdfPage page)
    {
        var doc = page.Document;
        var tables = new List<PdfStructElement>();
        if (OwnersOn(page) is not var (parser, owners)) return tables;

        var seen = new HashSet<PdfDictionary>(ReferenceEqualityComparer.Instance);
        foreach (var owner in owners)
        {
            PdfDictionary? table = null;
            var element = doc.Resolve(owner) as PdfDictionary;
            for (var depth = 0; element != null && depth <= MaxDepth && seen.Add(element); depth++)
            {
                if (doc.Resolve(element.GetOptional("S") ?? PdfNull.Instance) is PdfName type && parser.RoleMapped(type.Value) == "Table")
                    table = element;
                element = doc.Resolve(element.GetOptional("P") ?? PdfNull.Instance) as PdfDictionary;
            }
            if (table != null && parser.ParseElement(table, parentPage: null, depth: 0) is { } parsed) tables.Add(parsed);
        }
        return tables;
    }

    /// <summary>
    /// The list item each marked-content sequence on <paramref name="page"/> belongs to, with the
    /// item's nesting from 0. Chrome draws bullets as shapes, so the tags are the only list marks (#2773).
    /// </summary>
    public static Dictionary<int, TaggedListItem> ListItemsOn(PdfPage page)
    {
        var doc = page.Document;
        var items = new Dictionary<int, TaggedListItem>();
        if (OwnersOn(page) is not var (parser, owners)) return items;

        for (var mcid = 0; mcid < owners.Count; mcid++)
        {
            PdfDictionary? item = null;
            var level = 0;
            var ordered = false;
            var isLabel = false;
            PdfDictionary? list = null;
            var seen = new HashSet<PdfDictionary>(ReferenceEqualityComparer.Instance);
            var element = doc.Resolve(owners[mcid]) as PdfDictionary;
            for (var depth = 0; element != null && depth <= MaxDepth && seen.Add(element); depth++)
            {
                if (doc.Resolve(element.GetOptional("S") ?? PdfNull.Instance) is PdfName type)
                {
                    var role = parser.RoleMapped(type.Value);
                    if (role == "Lbl" && item == null) isLabel = true;
                    if (role == "LI") item ??= element;
                    if (role == "L" && item != null)
                    {
                        level++;
                        if (list == null) ordered = IsOrderedList(doc, element);
                        list ??= element;
                    }
                }
                element = doc.Resolve(element.GetOptional("P") ?? PdfNull.Instance) as PdfDictionary;
            }
            if (item != null) items[mcid] = new(item, Math.Max(level - 1, 0), ordered ? PlaceIn(list!, item) : null, isLabel, StartsBefore(item));
        }
        return items;

        // An item's place among the items of its list, from 1.
        int PlaceIn(PdfDictionary list, PdfDictionary item) =>
            Kids(list).TakeWhile(kid => kid != item).Count(kid =>
                doc.Resolve(kid.GetOptional("S") ?? PdfNull.Instance) is PdfName type && parser.RoleMapped(type.Value) == "LI") + 1;

        // Whether the item's first content is on another page than this one.
        bool StartsBefore(PdfDictionary item)
        {
            PdfObject? pageOfItem = null;
            var element = item;
            for (var depth = 0; element != null && depth <= MaxDepth; depth++)
            {
                pageOfItem = element.GetOptional("Pg") ?? pageOfItem;
                var kid = doc.Resolve(element.GetOptional("K") ?? PdfNull.Instance);
                if (kid is PdfArray { Count: > 0 } kids) kid = doc.Resolve(kids[0]);
                element = kid as PdfDictionary;
            }
            return pageOfItem != null && doc.Resolve(pageOfItem) is PdfDictionary first && first != page.Dictionary;
        }

        IEnumerable<PdfDictionary> Kids(PdfDictionary element) => doc.Resolve(element.GetOptional("K") ?? PdfNull.Instance) switch
        {
            PdfArray kids => kids.Select(doc.Resolve).OfType<PdfDictionary>(),
            PdfDictionary kid => [kid],
            _ => [],
        };
    }

    /// <summary>
    /// The paragraph, heading, list item or cell that each marked-content sequence on <paramref name="page"/>
    /// belongs to. The same element on two pages is the same object.
    /// </summary>
    public static Dictionary<int, PdfDictionary> ParagraphsOn(PdfPage page)
    {
        var doc = page.Document;
        var paragraphs = new Dictionary<int, PdfDictionary>();
        if (OwnersOn(page) is not var (parser, owners)) return paragraphs;

        for (var mcid = 0; mcid < owners.Count; mcid++)
        {
            var element = doc.Resolve(owners[mcid]) as PdfDictionary;
            for (var depth = 0; element != null && depth <= MaxDepth; depth++)
            {
                if (doc.Resolve(element.GetOptional("S") ?? PdfNull.Instance) is PdfName type && ParagraphTypes.Contains(parser.RoleMapped(type.Value)))
                {
                    paragraphs[mcid] = element;
                    break;
                }
                element = doc.Resolve(element.GetOptional("P") ?? PdfNull.Instance) as PdfDictionary;
            }
        }
        return paragraphs;
    }

    private static readonly HashSet<string> ParagraphTypes =
        ["P", "H", "H1", "H2", "H3", "H4", "H5", "H6", "Lbl", "LBody", "LI", "TH", "TD", "Caption", "Note", "TOCI", "BibEntry"];

    /// <summary>The element that owns each marked-content sequence of the page, from the /ParentTree; null without tags.</summary>
    private static (PdfStructTreeParser Parser, PdfArray Owners)? OwnersOn(PdfPage page)
    {
        var doc = page.Document;
        return doc.Resolve(doc.Catalog.GetOptional("StructTreeRoot") ?? PdfNull.Instance) is PdfDictionary root
            && doc.Resolve(page.Dictionary.GetOptional("StructParents") ?? PdfNull.Instance) is PdfInteger { Value: var key }
            && doc.Resolve(PdfNumberTree.Enumerate(doc, root.GetOptional("ParentTree"))
                .FirstOrDefault(entry => doc.Resolve(entry.Key) is PdfInteger number && number.Value == key).Value ?? PdfNull.Instance) is PdfArray owners
            ? (new PdfStructTreeParser(doc, root), owners) : null;
    }

    /// <summary>A list item that text on a page belongs to.</summary>
    /// <param name="Level">Its nesting, from 0.</param>
    /// <param name="Number">Its place in a numbered list, from 1; null in a list with bullets.</param>
    /// <param name="IsLabel">This text is the item's bullet or number, not its words.</param>
    /// <param name="StartsOnOtherPage">The item began on an earlier page.</param>
    internal sealed record TaggedListItem(PdfDictionary Item, int Level, int? Number, bool IsLabel, bool StartsOnOtherPage);

    private static bool IsOrderedList(PdfDocument doc, PdfDictionary list)
    {
        var attributes = doc.Resolve(list.GetOptional("A") ?? PdfNull.Instance);
        IEnumerable<PdfObject> all = attributes switch
        {
            PdfArray array => array,
            PdfDictionary one => [one],
            _ => [],
        };
        foreach (var attribute in all)
        {
            if (doc.Resolve(attribute) is not PdfDictionary dict) continue;
            if (doc.Resolve(dict.GetOptional("ListNumbering") ?? PdfNull.Instance) is PdfName { Value: var numbering }
                && numbering is not ("None" or "Disc" or "Circle" or "Square"))
                return true;
        }
        return false;
    }

    private List<PdfStructElement> ParseElements(IEnumerable<PdfObject> kids, int? parentPage, int depth)
    {
        var elements = new List<PdfStructElement>();
        foreach (var kid in kids)
        {
            if (ParseElement(kid, parentPage, depth) is { } element)
                elements.Add(element);
        }
        return elements;
    }

    private PdfStructElement? ParseElement(PdfObject obj, int? parentPage, int depth)
    {
        if (depth > MaxDepth
            || _doc.Resolve(obj) is not PdfDictionary dict
            || _doc.Resolve(dict.GetOptional("S") ?? PdfNull.Instance) is not PdfName { Value: var type }
            || !_visited.Add(dict))
            return null;

        // /K holds MCIDs (on the element's /Pg), /MCR dictionaries (on their own
        // /Pg, else the element's), /OBJR dictionaries and child elements
        // (ISO 32000-2 Tables 355, 357 and 358).
        int? ownPage = PageOf(dict);
        int? referencePage = null;
        var content = new List<PdfMarkedContentReference>();
        var childKids = new List<PdfObject>();
        foreach (var kid in Kids(dict.GetOptional("K")))
        {
            switch (_doc.Resolve(kid))
            {
                case PdfInteger mcid:
                    content.Add(new PdfMarkedContentReference((int)mcid.Value, ownPage));
                    break;
                case PdfDictionary child when child.ContainsKey("S"):
                    childKids.Add(child);
                    break;
                case PdfDictionary reference:
                    int? page = PageOf(reference);
                    referencePage ??= page;
                    if (_doc.Resolve(reference.GetOptional("MCID") ?? PdfNull.Instance) is PdfInteger mcrMcid)
                        content.Add(new PdfMarkedContentReference((int)mcrMcid.Value, page ?? ownPage));
                    break;
            }
        }

        int? pageNumber = ownPage ?? referencePage ?? parentPage;
        return new PdfStructElement(
            "/" + type,
            altText: dict.GetStringOrNull("Alt"),
            actualText: dict.GetStringOrNull("ActualText"),
            language: dict.GetStringOrNull("Lang"),
            pageNumber: pageNumber,
            children: ParseElements(childKids, pageNumber, depth + 1),
            markedContent: content,
            rawDictionary: dict,
            roleMappedType: "/" + RoleMapped(type));
    }

    /// <summary>
    /// Follow the role map from <paramref name="type"/> until a standard type or
    /// a type already met (ISO 32000-2 §14.7.3). The first step is taken even
    /// from a standard type: a role map entry always applies.
    /// </summary>
    private string RoleMapped(string type)
    {
        if (!_roleMap.ContainsKey(type))
            return type;

        var seen = new HashSet<string>();
        var current = type;
        while (_roleMap.TryGetValue(current, out var next) && seen.Add(current))
        {
            current = next;
            if (StandardStructureTypes.Contains(current))
                break;
        }
        return current;
    }

    private IEnumerable<PdfObject> Kids(PdfObject? k) => _doc.Resolve(k ?? PdfNull.Instance) switch
    {
        PdfArray array => array,
        PdfNull => [],
        var single => [single],
    };

    private int? PageOf(PdfDictionary dict)
        => _doc.TryGetPageNumber(dict.GetOptional("Pg"), out var page) ? page : null;
}
