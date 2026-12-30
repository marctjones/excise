using Excise.Objects.Primitives;
using System.Collections.Generic;

namespace Excise.Core.Document;

/// <summary>
/// One node in a PDF outline (Table of Contents) tree. PDF spec §12.3.3.
/// Title is the visible label; PageNumber (1-based) is the destination if
/// the outline item carries a /Dest or /A → /D entry that resolves to a
/// page in this document. PageNumber is null when the destination can't
/// be resolved (named destinations not yet looked up, external action,
/// malformed PDF, etc.).
/// </summary>
public sealed class PdfOutlineItem
{
    public string Title { get; }
    public int? PageNumber { get; }
    public IReadOnlyList<PdfOutlineItem> Children { get; }

    /// <summary>How far up the page the item leads, in that page's own units (y up); null when the file does not say (#2781).</summary>
    public double? DestinationTop { get; init; }

    /// <summary>How far from the left the item leads, in that page's own units; null when the file does not say.</summary>
    public double? DestinationLeft { get; init; }

    public PdfOutlineItem(string title, int? pageNumber, IReadOnlyList<PdfOutlineItem> children)
    {
        Title = title;
        PageNumber = pageNumber;
        Children = children;
    }
}

/// <summary>
/// Lazy parser for the document's /Outlines tree.
/// </summary>
public static class PdfOutlineParser
{
    /// <summary>
    /// Build the outline tree for <paramref name="doc"/>. Returns an empty
    /// list when the document has no outline.
    /// </summary>
    public static IReadOnlyList<PdfOutlineItem> Parse(PdfDocument doc)
    {
        var rootObj = doc.Catalog.GetOptional("Outlines");
        if (rootObj == null) return System.Array.Empty<PdfOutlineItem>();
        var root = doc.Resolve(rootObj) as PdfDictionary;
        if (root == null) return System.Array.Empty<PdfOutlineItem>();

        // Build named-destinations map — PDF spec §12.3.2.3. Some outlines
        // reference destinations by name rather than direct page reference.
        var namedDests = BuildNamedDestinations(doc);

        // Outline root has /First pointing to the first child.
        var firstObj = root.GetOptional("First");
        if (firstObj == null) return System.Array.Empty<PdfOutlineItem>();
        return ParseSiblingChain(doc, firstObj, namedDests, new HashSet<(int, int)>(), depth: 0);
    }

    /// <summary>
    /// Every bookmark in the file: the /First and /Next tree a reader shows, plus any other
    /// dictionary shaped like an outline item. In a damaged list an item can be reachable only
    /// through its neighbour's /Prev, and it is saved all the same.
    /// </summary>
    internal static List<PdfDictionary> AllItems(PdfDocument document)
    {
        var items = new List<PdfDictionary>();
        var visited = new HashSet<PdfDictionary>();
        var stack = new Stack<PdfObject>(
            Excise.Core.Document.RedactionObjectGraph.ReachableDictionaries(document)
                .Where(d => d.ContainsKey("Title") && (d.ContainsKey("Parent") || d.ContainsKey("Prev") || d.ContainsKey("Next"))));
        if (document.Catalog?.ResolveDictionary(document, "Outlines") is { } outlines
            && outlines.GetOptional("First") is { } first)
            stack.Push(first);
        while (stack.Count > 0)
        {
            if (document.Resolve(stack.Pop()) is not PdfDictionary item || !visited.Add(item)) continue;
            items.Add(item);
            if (item.GetOptional("Next") is { } next) stack.Push(next);
            if (item.GetOptional("First") is { } child) stack.Push(child);
        }
        return items;
    }

    private const int MaxDepth = 32;

    private static List<PdfOutlineItem> ParseSiblingChain(PdfDocument doc, PdfObject firstObj,
        Dictionary<string, PdfObject>? namedDests,
        HashSet<(int, int)> visited,
        int depth)
    {
        var siblings = new List<PdfOutlineItem>();
        if (depth > MaxDepth) return siblings;

        var current = doc.Resolve(firstObj) as PdfDictionary;
        while (current != null)
        {
            // An item has one place in the tree. In a damaged or hostile file /First and /Next can lead back
            // to one, and with a set per chain two items that name each other grew to 2^32 (#2741).
            if (firstObj is PdfReference r)
            {
                if (!visited.Add((r.ObjectNum, r.Generation))) break;
            }

            var title = current.ResolveString(doc, "Title") ?? string.Empty;
            var destination = ResolveDestination(doc, current, namedDests);

            var childFirst = current.GetOptional("First");
            var children = childFirst != null
                ? ParseSiblingChain(doc, childFirst, namedDests, visited, depth + 1)
                : (IReadOnlyList<PdfOutlineItem>)System.Array.Empty<PdfOutlineItem>();

            siblings.Add(new PdfOutlineItem(title, destination?.PageNumber, children)
            {
                DestinationTop = destination?.Top,
                DestinationLeft = destination?.Left,
            });

            firstObj = current.GetOptional("Next") ?? (PdfObject)PdfNull.Instance;
            if (firstObj is PdfNull) break;
            current = doc.Resolve(firstObj) as PdfDictionary;
        }
        return siblings;
    }

    /// <summary>
    /// Outline items use either /Dest (a destination array or name) or
    /// /A (an action — for GoTo actions /A.D is the destination). The
    /// destination array's first element is the page reference.
    /// </summary>
    private static PdfDestination? ResolveDestination(PdfDocument doc, PdfDictionary item,
        Dictionary<string, PdfObject>? namedDests)
    {
        // /Dest can be a name, byte string, or array.
        var dest = item.GetOptional("Dest");
        if (dest == null)
        {
            // /A is a regular action; only GoTo (/S /GoTo) carries a /D destination.
            var action = doc.Resolve(item.GetOptional("A") ?? (PdfObject)PdfNull.Instance) as PdfDictionary;
            if (action != null)
            {
                var subtype = action.ResolveName(doc, "S");
                if (subtype != "GoTo") return null;
                dest = action.GetOptional("D");
            }
            if (dest == null) return null;
        }

        // Resolve named destinations to their array form.
        return PdfDestination.Read(doc, ResolveNamedDestination(doc, dest, namedDests));
    }

    private static PdfObject? ResolveNamedDestination(PdfDocument doc, PdfObject dest,
        Dictionary<string, PdfObject>? namedDests)
    {
        if (dest is PdfName name)
        {
            return namedDests != null && namedDests.TryGetValue(name.Value, out var arr) ? arr : null;
        }
        if (dest is PdfString s)
        {
            return namedDests != null && namedDests.TryGetValue(s.Value, out var arr) ? arr : null;
        }
        return doc.Resolve(dest);
    }

    /// <summary>
    /// Read /Catalog/Names/Dests (PDF 1.2+) and /Catalog/Dests (older) into
    /// a flat name → destination-array map. Returns null when the document
    /// has no named destinations (most don't). Public so link-parser code
    /// can share one resolved map across outline and per-page link parsing.
    /// </summary>
    internal static Dictionary<string, PdfObject>? BuildNamedDestinations(PdfDocument doc)
    {
        var map = new Dictionary<string, PdfObject>();

        // /Catalog/Dests — older form, dictionary of name → destination.
        if (doc.Catalog.ResolveDictionary(doc, "Dests") is { } destsDict)
        {
            foreach (var kvp in destsDict)
                map[kvp.Key.Value] = Destination(doc, kvp.Value);
        }

        // /Catalog/Names/Dests — PDF 1.2+ name tree.
        var names = doc.Catalog.ResolveDictionary(doc, "Names");
        foreach (var (key, value) in PdfNameTree.Enumerate(doc, names?.GetOptional("Dests")))
        {
            if (key is PdfString name)
                map[name.Value] = Destination(doc, value);
        }

        return map.Count > 0 ? map : null;
    }

    /// <summary>A named destination is a destination array directly, or a dictionary whose /D holds it.</summary>
    private static PdfObject Destination(PdfDocument doc, PdfObject value)
    {
        var v = doc.Resolve(value);
        if (v is PdfDictionary d && d.GetOptional("D") is { } dArr) v = doc.Resolve(dArr);
        return v;
    }
}
