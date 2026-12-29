using Excise.Core.Primitives;
using Excise.Core.Redaction;
using static Excise.Core.Document.RemovedPageReferenceScrubber;

namespace Excise.Core.Document;

/// <summary>
/// Cuts the removed pages out of the logical structure tree (#2014), while every <c>/Pg</c> still names its
/// page. <see cref="StructureTreeContent"/> says what is on a removed page; this type edits the file.
/// </summary>
/// <remarks>
/// <para><b>Dropped.</b> An element with nothing on a kept page goes, with
/// everything under it.</para>
/// <para><b>Kept but spanning.</b> An element with content on a kept page
/// stays; its removed-page items and dropped children leave its <c>/K</c>.
/// Left in place, a removed page's integer MCID would bind to MCID n of
/// whatever page the element is read against once its <c>/Pg</c> is cut.
/// Its <c>/ActualText</c>, <c>/Alt</c>, <c>/E</c> and <c>/T</c> go: the
/// first three describe the element and ALL its children (§14.9.3,
/// §14.9.4, Table 355), so they spell out the removed page's part and no
/// longer describe what is left; <c>/T</c> is a carrier for the reason
/// redaction scrubs it (#1583). Which part of such a string came from the
/// removed page is unknowable, so none of it stays.</para>
/// <para><b>Indexes.</b> A page's <c>/ParentTree</c> value is an array
/// indexed by MCID (§14.7.5.4): a dropped element's slot becomes
/// <c>null</c>, never removed, or every later MCID would map to the wrong
/// element. The removed pages' and removed annotations' entries go whole,
/// as do <c>/IDTree</c> entries naming a dropped element. The generic walk
/// would remove an array element instead and break the key/value pairing
/// of <c>/Nums</c> and <c>/Names</c>, which is why these are cut here.</para>
/// <para>No removal report reaches a caller from this path: the page
/// collection's pre-save action has no report channel.</para>
/// </remarks>
internal sealed class StructureTreePageCut
{
    private readonly PdfDocument _document;
    private readonly PdfDictionary _root;
    private readonly int? _rootOwner;
    private readonly HashSet<int> _edited;
    private readonly ReferenceCutLog _undo;
    private int _cut;

    private StructureTreePageCut(
        PdfDocument document, PdfDictionary root, int? rootOwner, HashSet<int> edited, ReferenceCutLog undo)
    {
        _document = document;
        _root = root;
        _rootOwner = rootOwner;
        _edited = edited;
        _undo = undo;
    }

    /// <summary>
    /// Returns the number of elements, content items, text fields and tree entries cut.
    /// </summary>
    /// <param name="document">The document being saved.</param>
    /// <param name="removedPages">Object numbers of the removed pages.</param>
    /// <param name="removedObjects">Object numbers of the annotations that go with them. Each indirect element
    /// dropped joins them, so the generic walk cuts any other reference to it (a <c>/Ref</c>, ...).</param>
    /// <param name="livePages">The pages that stay.</param>
    /// <param name="edited">Gets the indirect objects an edit landed in.</param>
    /// <param name="undo">Gets what every edit replaced.</param>
    internal static int Run(
        PdfDocument document,
        IReadOnlySet<int> removedPages,
        HashSet<int> removedObjects,
        IReadOnlyCollection<PdfDictionary> livePages,
        HashSet<int> edited,
        ReferenceCutLog undo)
    {
        if (removedPages.Count == 0 && removedObjects.Count == 0)
            return 0;
        if (document.Catalog.GetOptional("StructTreeRoot") is not { } rootRaw
            || Resolve(document, rootRaw) is not PdfDictionary root)
        {
            return 0;
        }
        var rootOwner = rootRaw is PdfReference r ? r.ObjectNum : document.Trailer.GetReferenceOrNull("Root")?.ObjectNum;

        var tree = new StructureTreePageCut(document, root, rootOwner, edited, undo);
        var removedKeys = tree.KeysOfRemoved(removedPages, removedObjects, livePages);
        var content = new StructureTreeContent(
            document, root, rootOwner, removedPages, removedObjects, tree.ElementsOnlyUnder(removedKeys));

        tree.CutRootItems(content.RootItems);
        foreach (var element in content.Elements)
        {
            if (element is { IsTied: true, IsDropped: false })
                tree.CutFromSpanning(element, removedPages);
        }

        var dropped = content.Elements.Where(e => e.IsDropped).ToList();
        var droppedDictionaries = new HashSet<PdfDictionary>(
            dropped.Select(e => e.Dictionary), ReferenceEqualityComparer.Instance);
        tree.CutParentTree(removedKeys, droppedDictionaries);
        tree.CutIdTree(droppedDictionaries);
        removedObjects.UnionWith(dropped.Select(e => e.Number).OfType<int>());
        return tree._cut + dropped.Count;
    }

    /// <summary>The parent tree keys of the removed pages and annotations that no kept page uses.</summary>
    private HashSet<long> KeysOfRemoved(
        IReadOnlySet<int> removedPages, HashSet<int> removedObjects, IReadOnlyCollection<PdfDictionary> livePages)
    {
        var keys = new HashSet<long>();
        keys.UnionWith(Keys(removedPages.Select(n => TryGet(_document, n) as PdfDictionary), "StructParents"));
        keys.UnionWith(Keys(removedObjects.Select(n => TryGet(_document, n) as PdfDictionary), "StructParent"));
        keys.ExceptWith(Keys(livePages, "StructParents"));
        return keys;
    }

    private IEnumerable<long> Keys(IEnumerable<PdfDictionary?> holders, string entry)
    {
        foreach (var holder in holders)
        {
            if (holder?.GetOptional(entry) is { } raw && Resolve(_document, raw) is PdfInteger key)
                yield return key.Value;
        }
    }

    /// <summary>The elements the parent tree names under <paramref name="removedKeys"/> and under no other key.</summary>
    private HashSet<PdfDictionary> ElementsOnlyUnder(HashSet<long> removedKeys)
    {
        var onRemovedPage = new HashSet<PdfDictionary>(ReferenceEqualityComparer.Instance);
        var onKeptPage = new HashSet<PdfDictionary>(ReferenceEqualityComparer.Instance);
        foreach (var leaf in Leaves("ParentTree", "Nums"))
        {
            for (var i = 0; i + 1 < leaf.Pairs.Count; i += 2)
            {
                if (Resolve(_document, leaf.Pairs[i]) is not PdfInteger key)
                    continue;
                var into = removedKeys.Contains(key.Value) ? onRemovedPage : onKeptPage;
                var value = Resolve(_document, leaf.Pairs[i + 1]);
                if (value is PdfDictionary element)
                    into.Add(element);
                else if (value is PdfArray slots)
                    into.UnionWith(slots.Select(slot => Resolve(_document, slot)).OfType<PdfDictionary>());
            }
        }
        onRemovedPage.ExceptWith(onKeptPage);
        return onRemovedPage;
    }

    private void CutRootItems(IReadOnlyList<StructureTreeContent.Item> items)
    {
        if (CutItems(_root, items))
            MarkEdited(_rootOwner);
    }

    /// <summary>An element with content on a kept page loses what was on a removed one, and its text fields.</summary>
    private void CutFromSpanning(StructureTreeContent.Element element, IReadOnlySet<int> removedPages)
    {
        var dictionary = element.Dictionary;
        CutItems(dictionary, element.Items);
        if (dictionary.GetOptional("Pg") is PdfReference page && removedPages.Contains(page.ObjectNum))
        {
            _undo.BeforeSetting(dictionary, "Pg");
            dictionary.Remove("Pg");
        }
        foreach (var carrier in StructureTreeRedactionScrubber.StructureElementTextCarriers)
        {
            _undo.BeforeSetting(dictionary, carrier);
            if (dictionary.Remove(carrier))
                _cut++;
        }
        MarkEdited(element.Owner);
    }

    /// <summary>Takes the cut items out of the <c>/K</c> of <paramref name="holder"/>; false when there are none.</summary>
    private bool CutItems(PdfDictionary holder, IReadOnlyList<StructureTreeContent.Item> items)
    {
        if (!items.Any(item => item.IsCut))
            return false;
        var kept = items.Where(item => !item.IsCut && !item.WouldHoldItself).Select(item => item.Raw).ToList();
        _undo.BeforeSetting(holder, "K");
        holder["K"] = new PdfArray(kept);
        _cut += items.Count - kept.Count;
        return true;
    }

    private void CutParentTree(HashSet<long> removedKeys, HashSet<PdfDictionary> dropped)
    {
        foreach (var leaf in Leaves("ParentTree", "Nums"))
        {
            Rewrite(leaf, (key, value) =>
            {
                if ((Resolve(_document, key) is PdfInteger number && removedKeys.Contains(number.Value))
                    || IsOneOf(dropped, value))
                {
                    _cut++;
                    return null;
                }
                return Resolve(_document, value) is PdfArray slots ? WithoutDropped(value, slots, dropped) : value;
            });
        }
    }

    /// <summary><paramref name="value"/> with <c>null</c> for each dropped element in its slots, or null when no slot is left.</summary>
    private PdfObject? WithoutDropped(PdfObject value, PdfArray slots, HashSet<PdfDictionary> dropped)
    {
        var count = slots.Count(slot => IsOneOf(dropped, slot));
        if (count == 0)
            return value;
        _cut += count;
        var nulled = new PdfArray(slots.Select(slot => IsOneOf(dropped, slot) ? PdfNull.Instance : slot));
        return nulled.All(slot => slot is PdfNull) ? null : nulled;
    }

    private void CutIdTree(HashSet<PdfDictionary> dropped)
    {
        if (dropped.Count == 0)
            return;
        foreach (var leaf in Leaves("IDTree", "Names"))
        {
            Rewrite(leaf, (_, value) =>
            {
                if (!IsOneOf(dropped, value))
                    return value;
                _cut++;
                return null;
            });
        }
    }

    private bool IsOneOf(HashSet<PdfDictionary> elements, PdfObject raw) =>
        Resolve(_document, raw) is PdfDictionary dictionary && elements.Contains(dictionary);

    /// <summary>Gives each pair of a leaf the value <paramref name="valueFor"/> returns; a pair it returns null for goes.</summary>
    private void Rewrite(Leaf leaf, Func<PdfObject, PdfObject, PdfObject?> valueFor)
    {
        var rebuilt = new PdfArray();
        var changed = false;
        for (var i = 0; i + 1 < leaf.Pairs.Count; i += 2)
        {
            var (key, old) = (leaf.Pairs[i], leaf.Pairs[i + 1]);
            var value = valueFor(key, old);
            changed |= !ReferenceEquals(value, old);
            if (value == null)
                continue;
            rebuilt.Add(key);
            rebuilt.Add(value);
        }
        if (!changed)
            return;
        _undo.BeforeSetting(leaf.Node, leaf.Entry);
        leaf.Node[leaf.Entry] = rebuilt;
        MarkEdited(leaf.Owner);
    }

    private void MarkEdited(int? owner)
    {
        if (owner is { } number)
            _edited.Add(number);
    }

    /// <summary>One leaf of a number or name tree: the key and value pairs in <paramref name="Entry"/> of <paramref name="Node"/>.</summary>
    private readonly record struct Leaf(PdfDictionary Node, string Entry, PdfArray Pairs, int? Owner);

    /// <summary>The leaves of a number or name tree of the structure tree root. A leaf may be rewritten while they are read.</summary>
    private IEnumerable<Leaf> Leaves(string tree, string entry)
    {
        if (_root.GetOptional(tree) is not { } treeRaw)
            yield break;
        var seen = new HashSet<PdfDictionary>(ReferenceEqualityComparer.Instance);
        var stack = new Stack<(PdfObject Raw, int? Owner)>();
        stack.Push((treeRaw, _rootOwner));
        while (stack.Count > 0)
        {
            var (raw, parentOwner) = stack.Pop();
            if (Resolve(_document, raw) is not PdfDictionary node || !seen.Add(node))
                continue;
            var owner = raw is PdfReference r ? r.ObjectNum : parentOwner;
            if (node.GetOptional(entry) is { } leafRaw && Resolve(_document, leafRaw) is PdfArray pairs)
                yield return new Leaf(node, entry, pairs, owner);
            if (node.GetOptional("Kids") is { } kidsRaw && Resolve(_document, kidsRaw) is PdfArray kids)
            {
                var kidsOwner = kidsRaw is PdfReference kr ? kr.ObjectNum : owner;
                foreach (var kid in kids)
                    stack.Push((kid, kidsOwner));
            }
        }
    }
}
