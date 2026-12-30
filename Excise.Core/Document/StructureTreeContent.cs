using Excise.Objects.Primitives;
using static Excise.Core.Document.RemovedPageReferenceScrubber;

namespace Excise.Core.Document;

/// <summary>
/// Which page each part of the structure tree is on, when some pages are being removed, and which elements
/// have nothing left without them. It reads the tree and changes nothing; <see cref="StructureTreePageCut"/>
/// does the cutting.
/// </summary>
/// <remarks>
/// <para><b>Where content is.</b> A content item of an element is an integer
/// MCID or an <c>/MCR</c> on a page, or an <c>/OBJR</c> naming an object
/// (ISO 32000-2 §14.7.2 Table 355, §14.7.5). Its page is the item's own
/// <c>/Pg</c> (an MCR's or OBJR's), else the element's. Table 355 requires
/// the element's <c>/Pg</c> whenever <c>/K</c> holds an integer and defines
/// no inheritance from an ancestor; readers take the nearest ancestor's,
/// and so does this. An item no <c>/Pg</c> places is placed by the
/// <c>/ParentTree</c> (§14.7.5.4): on a removed page when only a removed
/// page's entry names its element. An OBJR is removed content when its
/// <c>/Obj</c> is a removed annotation or page, or its page is removed.</para>
/// <para><b>Dropped.</b> An element whose subtree has no content on a kept
/// page, and which is tied to a removed page (removed content, a dropped
/// child, or a removed <c>/Pg</c> of its own or inherited), goes with
/// everything under it. An element with no content and no page is not
/// touched: nothing ties it to the removed page.</para>
/// </remarks>
internal sealed class StructureTreeContent
{
    /// <summary>
    /// The entries of a structure element that hold text (§14.7.2 Table 355), in scrub
    /// order. <c>/T</c> is the element's human-readable title — "Section
    /// Quillfeather" — and #1583 measured it surviving a redaction that
    /// cleared <c>/ActualText</c>, <c>/Alt</c> and <c>/E</c> around it. It is
    /// shown in Acrobat's tag tree and read by assistive technology, so it is
    /// a carrier in exactly the sense #636 was filed for.
    /// </summary>
    internal static readonly string[] TextKeys =
        { "ActualText", "Alt", "E", "T" };

    private readonly PdfDocument _document;
    private readonly IReadOnlySet<int> _removedPages;
    private readonly IReadOnlySet<int> _removedObjects;
    // The elements only a removed page's entry in the parent tree names.
    private readonly IReadOnlySet<PdfDictionary> _onRemovedPage;

    private readonly Dictionary<PdfDictionary, Element> _known = new(ReferenceEqualityComparer.Instance);
    private readonly Stack<Element> _unread = new();
    private readonly List<Element> _elements = [];
    private readonly List<Item> _rootItems = [];

    /// <param name="document">The document.</param>
    /// <param name="root">The structure tree root.</param>
    /// <param name="rootOwner">The indirect object the root lives in.</param>
    /// <param name="removedPages">Object numbers of the removed pages.</param>
    /// <param name="removedObjects">Object numbers of the annotations that go with them.</param>
    /// <param name="onRemovedPage">The elements only a removed page's parent tree entry names.</param>
    public StructureTreeContent(
        PdfDocument document,
        PdfDictionary root,
        int? rootOwner,
        IReadOnlySet<int> removedPages,
        IReadOnlySet<int> removedObjects,
        IReadOnlySet<PdfDictionary> onRemovedPage)
    {
        _document = document;
        _removedPages = removedPages;
        _removedObjects = removedObjects;
        _onRemovedPage = onRemovedPage;
        ReadElements(root, rootOwner);
        DecideWhatIsDropped();
    }

    /// <summary>Every element under the root, once each.</summary>
    public IReadOnlyList<Element> Elements => _elements;

    /// <summary>The root's own <c>/K</c> items.</summary>
    public IReadOnlyList<Item> RootItems => _rootItems;

    private void ReadElements(PdfDictionary root, int? rootOwner)
    {
        foreach (var (raw, owner) in KidItems(root, rootOwner))
        {
            var child = Resolve(_document, raw) is PdfDictionary dictionary && dictionary.ContainsKey("S")
                ? Discover(dictionary, raw, owner, inheritedPage: null)
                : null;
            _rootItems.Add(new Item(raw, child, OnRemovedPage: false));
        }
        while (_unread.Count > 0)
        {
            var element = _unread.Pop();
            foreach (var (raw, owner) in KidItems(element.Dictionary, element.Owner))
                element.Items.Add(Read(raw, owner, element));
        }
    }

    /// <summary>
    /// The items of a structure node's <c>/K</c> (an array's entries, or the
    /// single value), each with the indirect object an inline item lives in:
    /// an indirect <c>/K</c> array's own, else the node's.
    /// </summary>
    private IEnumerable<(PdfObject Raw, int? Owner)> KidItems(PdfDictionary node, int? nodeOwner)
    {
        if (node.GetOptional("K") is not { } raw)
            return [];
        if (Resolve(_document, raw) is not PdfArray array)
            return [(raw, nodeOwner)];
        var owner = raw is PdfReference r ? r.ObjectNum : nodeOwner;
        return array.Select(item => (item, owner));
    }

    private Element Discover(PdfDictionary dictionary, PdfObject raw, int? parentOwner, int? inheritedPage)
    {
        if (_known.TryGetValue(dictionary, out var known))
            return known;
        var number = raw is PdfReference r ? r.ObjectNum : (int?)null;
        var element = new Element(dictionary, number, number ?? parentOwner, PageOf(dictionary, inheritedPage));
        _known[dictionary] = element;
        _elements.Add(element);
        _unread.Push(element);
        return element;
    }

    private Item Read(PdfObject raw, int? owner, Element parent)
    {
        switch (Resolve(_document, raw))
        {
            case PdfInteger:
                return new Item(raw, null, IsRemoved(parent.Page, parent));
            case PdfDictionary dictionary when dictionary.ResolveName(_document, "Type") is "MCR":
                return new Item(raw, null, IsRemoved(PageOf(dictionary, parent.Page), parent));
            case PdfDictionary dictionary when dictionary.ResolveName(_document, "Type") is "OBJR":
                return new Item(raw, null,
                    NamesRemovedObject(dictionary) || IsRemoved(PageOf(dictionary, parent.Page), parent));
            case PdfDictionary dictionary when dictionary.ContainsKey("S"):
                return new Item(raw, Discover(dictionary, raw, owner, parent.Page), OnRemovedPage: false);
            default:
                return new Item(raw, null, OnRemovedPage: false);
        }
    }

    private static int? PageOf(PdfDictionary dictionary, int? inherited) =>
        dictionary.GetOptional("Pg") is PdfReference page ? page.ObjectNum : inherited;

    private bool NamesRemovedObject(PdfDictionary objectReference) =>
        objectReference.GetOptional("Obj") is PdfReference target
        && (_removedObjects.Contains(target.ObjectNum) || _removedPages.Contains(target.ObjectNum));

    private bool IsRemoved(int? page, Element element) =>
        page is { } number ? _removedPages.Contains(number) : _onRemovedPage.Contains(element.Dictionary);

    // Children before parents: iterative post-order. The back edge of a cycle (malformed) is ignored.
    private void DecideWhatIsDropped()
    {
        var order = new Stack<Element>(_rootItems.Select(i => i.Child).OfType<Element>());
        while (order.Count > 0)
        {
            var element = order.Peek();
            if (element.Progress == Progress.Unseen)
            {
                element.Progress = Progress.ChildrenPending;
                for (var i = 0; i < element.Items.Count; i++)
                {
                    var item = element.Items[i];
                    if (item.Child is { Progress: Progress.Unseen } child)
                        order.Push(child);
                    // Only an ancestor, or the element itself, is still waiting for its children here.
                    else if (item.Child is { Progress: Progress.ChildrenPending, Number: null })
                        element.Items[i] = item with { WouldHoldItself = true };
                }
                continue;
            }
            order.Pop();
            if (element.Progress == Progress.ChildrenPending)
                Decide(element);
        }
    }

    private void Decide(Element element)
    {
        element.Progress = Progress.Decided;
        var tied = element.Page is { } page && _removedPages.Contains(page);
        var kept = false;
        foreach (var item in element.Items)
        {
            tied |= item.IsCut;
            kept |= item.Child is { } child
                ? child is { Progress: Progress.Decided, IsDropped: false }
                : !item.OnRemovedPage;
        }
        element.IsTied = tied;
        element.IsDropped = tied && !kept;
    }

    internal enum Progress { Unseen, ChildrenPending, Decided }

    /// <summary>One structure element.</summary>
    internal sealed class Element(PdfDictionary dictionary, int? number, int? owner, int? page)
    {
        public PdfDictionary Dictionary { get; } = dictionary;

        /// <summary>The element's object number when it is indirect.</summary>
        public int? Number { get; } = number;

        /// <summary>The indirect object the element lives in.</summary>
        public int? Owner { get; } = owner;

        /// <summary>Its own <c>/Pg</c>, else the nearest ancestor's.</summary>
        public int? Page { get; } = page;

        /// <summary>Its <c>/K</c> items.</summary>
        public List<Item> Items { get; } = [];

        /// <summary>Something of it is on a removed page.</summary>
        public bool IsTied { get; set; }

        /// <summary>It has nothing on a kept page, so it goes.</summary>
        public bool IsDropped { get; set; }

        internal Progress Progress { get; set; }
    }

    /// <summary>One <c>/K</c> item: a child element, or a content item and whether it is on a removed page.</summary>
    internal readonly record struct Item(PdfObject Raw, Element? Child, bool OnRemovedPage)
    {
        /// <summary>It leaves the <c>/K</c> that holds it.</summary>
        public bool IsCut => OnRemovedPage || Child is { IsDropped: true };

        /// <summary>
        /// The child is an ancestor written inside another object, not an object of its own. A damaged file
        /// can name one through a shared <c>/K</c> array. Written into a new <c>/K</c>, it would hold itself,
        /// and nothing that walks the document would end.
        /// </summary>
        public bool WouldHoldItself { get; init; }
    }
}
