using Excise.Core.Parsing;
using Excise.Core.Primitives;
using System.Collections;

namespace Excise.Core.Document;

/// <summary>
/// Collection of pages in a PDF document.
/// Provides methods for adding, removing, inserting, and reordering pages.
/// </summary>
public class PageCollection : IReadOnlyList<PdfPage>
{
    private readonly PdfDocument _document;
    private readonly List<PdfPage> _pages;
    // Each page by its /Kids reference (value equality on object and generation
    // number) and by its dictionary instance (reference equality).
    private readonly Dictionary<PdfObject, int> _pageNumbers = new();
    private readonly PdfDictionary _pagesDict;
    private PdfArray _kidsArray;
    private int _declaredCount;
    private bool _malformedPageTree;
    // The walk met a stream where a page-tree node belongs (#2185).
    private bool _refusedStreamNode;
    private bool _recoveredByScan;
    // Object numbers of pages RemoveAt took out of the tree, and of annotations
    // taken out of a page's /Annots (#2012).
    private HashSet<int>? _removedPageObjects;
    private HashSet<int>? _removedAnnotationObjects;
    private readonly ReferenceCutLog _cutsForThisWrite = new();
    private const int MaxRecoverableMalformedPageCountOverage = 128;

    /// <summary>
    /// #2648: how often in all the walk may come back to nodes it has already read. A tree may list
    /// a page twice, but nested nodes that repeat their kids multiply at every level.
    /// </summary>
    internal const int MaxRepeatedNodeVisits = 10_000;

    private int _repeatedNodeVisits;
    private bool _walkStopped;

    /// <summary>
    /// Creates a new page collection for the document.
    /// </summary>
    internal PageCollection(PdfDocument document)
    {
        _document = document;
        _pages = new List<PdfPage>();

        // Get the Pages dictionary from catalog. A hostile/malformed catalog
        // may lack a valid /Pages — fail with a typed PdfParseException so
        // callers see graceful failure, not a raw InvalidOperationException. (#352)
        var pagesRef = document.Catalog.GetReferenceOrNull("Pages");
        if (pagesRef == null)
            throw new PdfParseException("Document has no Pages dictionary");

        _pagesDict = document.GetObject(pagesRef) as PdfDictionary
            ?? throw new PdfParseException("Pages is not a dictionary");

        // Get or create Kids array
        var kidsObj = _pagesDict.GetOptional("Kids");
        _kidsArray = kidsObj != null
            ? document.Resolve(kidsObj) as PdfArray ?? new PdfArray()
            : new PdfArray();

        // Load all pages (flatten page tree if necessary)
        LoadPages();
    }

    /// <summary>How often the pages were read from the page tree: once, and again after each page added, removed or moved.</summary>
    internal int LoadCount { get; private set; }

    /// <summary>
    /// Load all pages from the page tree.
    /// </summary>
    private void LoadPages()
    {
        LoadCount++;
        _pages.Clear();
        _pageNumbers.Clear();
        _malformedPageTree = false;
        _refusedStreamNode = false;
        _recoveredByScan = false;
        _repeatedNodeVisits = 0;
        _walkStopped = false;
        _declaredCount = GetDeclaredRootPageCount();
        var visited = new HashSet<PdfDictionary>(ReferenceEqualityComparer.Instance);
        var seen = new HashSet<PdfDictionary>(ReferenceEqualityComparer.Instance);
        LoadPagesRecursive(_pagesDict, reference: null, visited, seen, depth: 0);
        // #2651: a /Count far beyond the pages found, and beyond every object in the file, is not a
        // page count; callers size their work by it.
        if ((long)_declaredCount - _pages.Count > Math.Max(MaxRecoverableMalformedPageCountOverage, _document.XRefEntryCount))
            _declaredCount = 0;
        if (_pages.Count == 0 && _refusedStreamNode)
            RecoverPagesByScan();
    }

    /// <summary>
    /// True when the page tree led only to streams and the pages were found by
    /// scanning the file's live objects instead (#2185). Such a tree cannot be
    /// edited or saved: nothing in the file links these pages to the Catalog.
    /// </summary>
    internal bool RecoveredByScan => _recoveredByScan;

    /// <summary>
    /// A page is a dictionary (ISO 32000-2 §7.7.3), never a stream. A damaged
    /// file whose Catalog /Pages, or a /Kids entry, names the cross-reference
    /// or object stream showed that stream as a blank page while the real page
    /// stayed unreachable, so text search and redaction never saw its text
    /// (#2185). When the tree yields no page at all because of that, take every
    /// live, in-use <c>/Type /Page</c> dictionary in object-number order. Only
    /// the xref's in-use entries are read, so a page an update replaced or
    /// freed does not come back. mutool 1.28.5, poppler and Ghostscript open
    /// such a file with no pages, and pdfium with one blank page.
    /// </summary>
    private void RecoverPagesByScan()
    {
        var found = new List<(int ObjectNumber, int Generation, PdfDictionary Page)>();
        try
        {
            foreach (var (objectNumber, generation, obj) in _document.GetAllObjects())
            {
                if (obj is PdfDictionary dict && obj is not PdfStream && dict.ResolveName(_document, "Type") == "Page")
                    found.Add((objectNumber, generation, dict));
            }
        }
        catch (PdfParseException)
        {
            // A damaged object ends the scan; keep the pages found before it.
        }

        foreach (var (objectNumber, generation, page) in found.OrderBy(f => f.ObjectNumber))
            AddLeaf(page, new PdfReference(objectNumber, generation));
        _recoveredByScan = _pages.Count > 0;
    }

    private void ThrowIfRecoveredByScan()
    {
        if (_recoveredByScan)
            throw new PdfParseException(
                "Cannot edit pages: the document's page tree is damaged and its pages were recovered by scanning the file.");
    }

    /// <summary>
    /// Refresh this stable collection after changing the authoritative page
    /// tree, then invalidate document projections that embed page positions.
    /// </summary>
    private void ReloadAfterStructureMutation()
    {
        LoadPages();
        _document.InvalidateDerivedState(PdfDocumentDerivedStateScope.PageTree);
    }

    private int GetDeclaredRootPageCount()
    {
        try
        {
            var countObj = _pagesDict.GetOptional("Count");
            if (countObj == null || !_document.Resolve(countObj).TryGetNumber(out var count))
                return 0;

            if (count <= 0 || count > int.MaxValue)
                return 0;

            return (int)count;
        }
        catch (Exception ex) when (ex is FormatException or OverflowException)
        {
            return 0;
        }
    }

    /// <summary>
    /// Maximum legal /Pages tree depth. PDF 2.0 doesn't impose a hard
    /// limit but real documents rarely exceed depth 4–6; anything above
    /// 32 is almost certainly a malformed or malicious file. We bail
    /// rather than let a pathologically-deep tree consume stack.
    /// </summary>
    private const int MaxPageTreeDepth = 32;

    /// <summary>
    /// Recursively load pages from a Pages node. Defended against
    /// circular references (a Pages dict whose /Kids points back to
    /// itself or an ancestor) and depth-exhaustion attacks via a
    /// reference-equality visited-set + a hard depth limit.
    ///
    /// Pre-this-fix, a circular page tree caused a stack overflow that
    /// crashed the test host — caught by the differential corpus run
    /// against pdf.js's regression PDFs, which include exactly this
    /// shape of malformed input.
    /// </summary>
    private void LoadPagesRecursive(
        PdfDictionary node, PdfReference? reference,
        HashSet<PdfDictionary> visited, HashSet<PdfDictionary> seen, int depth)
    {
        if (_walkStopped)
            return;

        if (depth > MaxPageTreeDepth)
        {
            _malformedPageTree = true;
            return;
        }

        if (node is PdfStream)
        {
            _malformedPageTree = true;
            _refusedStreamNode = true;
            return; // never a page or a /Pages node (#2185)
        }

        if (!visited.Add(node))
        {
            _malformedPageTree = true;
            return; // cycle — already on this path
        }

        if (!seen.Add(node) && ++_repeatedNodeVisits > MaxRepeatedNodeVisits)
        {
            _malformedPageTree = true;
            _walkStopped = true;
            visited.Remove(node);
            return;
        }

        try
        {
            if (IsLeaf(node, out var kids))
            {
                if (node.ResolveName(_document, "Type") != "Page")
                    _malformedPageTree = true; // the wrong-/Type recovery
                AddLeaf(node, reference);
                return;
            }

            if (kids == null)
                return;

            foreach (var kidObj in kids)
            {
                // Kids may be either indirect references (standard) or inline
                // dictionaries (our mutation path — AddBlank/Insert — writes
                // inline dicts because a full indirect-object registry isn't
                // wired up yet). Handle both.
                var kid = ResolvePageTreeKid(kidObj);
                if (kid == null) continue;

                LoadPagesRecursive(kid, kidObj as PdfReference, visited, seen, depth + 1);
            }
        }
        finally
        {
            visited.Remove(node);
        }
    }

    /// <summary>
    /// The one page-tree leaf rule (#1833, #1848): a node typed <c>/Page</c>,
    /// or a kid-less node typed as something other than <c>/Pages</c>. For a
    /// non-leaf, <paramref name="kids"/> is its resolved <c>/Kids</c>.
    /// </summary>
    /// <remarks>
    /// The second clause recovers a leaf carrying the WRONG /Type. pdfium's
    /// bad_page_type.pdf gives its second page /Type /Template, so testing
    /// <c>/Page</c> alone dropped it and the document reported 1 page where
    /// qpdf, pdfinfo and mutool all report 2 — losing an intact text page and
    /// six images. It is deliberately NOT the simpler "no /Kids means leaf":
    /// an empty or malformed /Pages node has no /Kids either, and promoting
    /// those would manufacture phantom pages across a 3,915-document corpus.
    /// Requiring /Type to be present-and-not-/Pages keeps the recovery to nodes
    /// that actually claim to be something other than an internal node.
    /// </remarks>
    private bool IsLeaf(PdfDictionary node, out PdfArray? kids)
    {
        kids = null;
        var type = node.ResolveName(_document, "Type");
        if (type == "Page")
            return true;

        kids = node.ResolveArray(_document, "Kids");
        return kids == null && type != null && type != "Pages";
    }

    /// <summary>
    /// Accept a leaf and record its identity, so every destination, <c>/P</c>
    /// and <c>/Pg</c> resolves to a page number by this walk's leaf rule
    /// (#1833). The first occurrence wins when a tree lists one page twice.
    /// </summary>
    private void AddLeaf(PdfDictionary node, PdfReference? reference)
    {
        var pageNumber = _pages.Count + 1;
        _pageNumbers.TryAdd(node, pageNumber);
        if (reference != null)
            _pageNumbers.TryAdd(reference, pageNumber);
        _pages.Add(new PdfPage(_document, node, pageNumber, reference));
    }

    /// <summary>
    /// The 1-based number of the page <paramref name="page"/> names: the
    /// reference its parent's /Kids holds, or its dictionary.
    /// </summary>
    internal bool TryGetPageNumber(PdfObject page, out int pageNumber)
        => _pageNumbers.TryGetValue(page, out pageNumber);

    /// <summary>
    /// The reference page <paramref name="pageNumber"/> (1-based) has in its
    /// parent's /Kids; null for an inline page or one the tree does not hold.
    /// </summary>
    internal PdfReference? GetPageReference(int pageNumber)
        => pageNumber >= 1 && pageNumber <= _pages.Count ? _pages[pageNumber - 1].Reference : null;

    /// <summary>The leaves the walk found, without the declared-/Count padding of <see cref="Count"/>.</summary>
    internal IReadOnlyList<PdfPage> LoadedLeaves => _pages;

    /// <summary>
    /// Number of pages in the collection.
    /// </summary>
    public int Count
    {
        get
        {
            if (_recoveredByScan)
                return _pages.Count;

            if (!_malformedPageTree)
                return _declaredCount > 0 ? _declaredCount : _pages.Count;

            if (_declaredCount > _pages.Count &&
                _declaredCount - _pages.Count <= MaxRecoverableMalformedPageCountOverage)
            {
                return _declaredCount;
            }

            return _pages.Count;
        }
    }

    /// <summary>
    /// Get a page by index (0-based).
    /// </summary>
    public PdfPage this[int index]
    {
        get
        {
            if (index < 0 || index >= _pages.Count)
            {
                if (index < 0 || index >= Count)
                    throw new ArgumentOutOfRangeException(nameof(index), $"Page index must be between 0 and {Count - 1}");

                return FindPageByIndex(index);
            }
            return _pages[index];
        }
    }

    private PdfPage FindPageByIndex(int targetIndex)
    {
        if (_walkStopped)
            throw new PdfParseException("The page tree repeats its nodes too often to read");

        int currentIndex = 0;
        var page = FindPageByIndexRecursive(
            _pagesDict,
            targetIndex,
            ref currentIndex,
            new HashSet<PdfDictionary>(ReferenceEqualityComparer.Instance),
            depth: 0);

        if (page != null)
            return page;

        throw new PdfParseException(
            $"Page {targetIndex + 1} is missing from this damaged file: it claims {_declaredCount} pages, but its page list has {currentIndex}");
    }

    private PdfPage? FindPageByIndexRecursive(
        PdfDictionary node,
        int targetIndex,
        ref int currentIndex,
        HashSet<PdfDictionary> path,
        int depth)
    {
        if (depth > MaxPageTreeDepth)
            throw new PdfParseException("Page tree exceeds maximum depth");
        if (node is PdfStream)
            return null; // see LoadPagesRecursive (#2185)
        if (!path.Add(node))
            throw new PdfParseException("Page tree contains a circular reference");

        try
        {
            if (IsLeaf(node, out var kids))
            {
                if (currentIndex == targetIndex)
                    return new PdfPage(_document, node, targetIndex + 1, reference: null);

                currentIndex++;
                return null;
            }

            if (kids == null)
                return null;

            foreach (var kidObj in kids)
            {
                var kid = ResolvePageTreeKid(kidObj);
                if (kid == null) continue;

                var page = FindPageByIndexRecursive(kid, targetIndex, ref currentIndex, path, depth + 1);
                if (page != null)
                    return page;
            }

            return null;
        }
        finally
        {
            path.Remove(node);
        }
    }

    private PdfDictionary? ResolvePageTreeKid(PdfObject kidObj)
        => kidObj switch
        {
            PdfReference kr => _document.GetObject(kr) as PdfDictionary,
            PdfDictionary kd => kd,
            _ => null,
        };

    /// <summary>
    /// Add a page from another document to the end of this document.
    /// Creates a copy of the page.
    /// </summary>
    /// <param name="page">The page to add (can be from another document).</param>
    public void Add(PdfPage page)
    {
        Insert(_pages.Count, page);
    }

    /// <summary>
    /// Append a blank page of the given size (in points) to the document
    /// and return it. Default size is US Letter (612 × 792 points).
    /// </summary>
    public PdfPage AddBlank(double widthPoints = 612, double heightPoints = 792)
    {
        ThrowIfRecoveredByScan();
        _kidsArray.Add(NewBlankPage(widthPoints, heightPoints));
        _pagesDict["Kids"] = _kidsArray;
        _pagesDict.SetInt("Count", _pages.Count + 1);

        ReloadAfterStructureMutation();
        return _pages[^1];
    }

    /// <summary>
    /// Insert a blank page of the given size (in points) at a 0-based index
    /// and return it (#2375). Default size is US Letter (612 × 792 points).
    /// </summary>
    public PdfPage InsertBlank(int index, double widthPoints = 612, double heightPoints = 792)
    {
        if (index < 0 || index > _pages.Count)
            throw new ArgumentOutOfRangeException(nameof(index), $"Insert index must be between 0 and {_pages.Count}");

        ThrowIfRecoveredByScan();
        EnsureFlatKids();
        _kidsArray.Insert(index, NewBlankPage(widthPoints, heightPoints));
        _pagesDict["Kids"] = _kidsArray;
        _pagesDict.SetInt("Count", _pages.Count + 1);

        ReloadAfterStructureMutation();
        return _pages[index];
    }

    /// <summary>
    /// A blank page registered as an indirect object, so the writer produces a proper
    /// <c>N 0 obj … endobj</c> frame. Every inheritable attribute is written on the page: a
    /// /Rotate or /CropBox on the root /Pages node is meant for the document's own pages.
    /// /Contents is omitted: callers get one on demand through SetContentStreamBytes or
    /// GetGraphics + Flush.
    /// </summary>
    private PdfReference NewBlankPage(double widthPoints, double heightPoints)
    {
        var pageDict = new PdfDictionary();
        pageDict["Type"] = new PdfName("Page");
        pageDict["Parent"] = _document.Catalog.GetReference("Pages");
        var mediaBox = new PdfArray();
        mediaBox.Add(0.0);
        mediaBox.Add(0.0);
        mediaBox.Add(widthPoints);
        mediaBox.Add(heightPoints);
        pageDict["MediaBox"] = mediaBox;
        pageDict["Resources"] = new PdfDictionary();
        if (_pagesDict.ContainsKey("CropBox"))
            pageDict["CropBox"] = new PdfArray(mediaBox.AsEnumerable());
        if (_pagesDict.ContainsKey("Rotate"))
            pageDict.SetInt("Rotate", 0);
        return _document.AddIndirectObject(pageDict);
    }

    /// <summary>
    /// Insert a page at the specified index.
    /// Creates a copy of the page, except for a page <see cref="RemoveAt"/> took
    /// out of this document: that page itself goes back (#2058).
    /// </summary>
    /// <param name="index">Index at which to insert the page.</param>
    /// <param name="page">The page to insert.</param>
    public void Insert(int index, PdfPage page)
    {
        if (index < 0 || index > _pages.Count)
            throw new ArgumentOutOfRangeException(nameof(index), $"Insert index must be between 0 and {_pages.Count}");

        ThrowIfRecoveredByScan();
        EnsureFlatKids();

        if (TryRelinkRemovedPage(index, page))
            return;

        InsertCopies(index, [page]);
    }

    /// <summary>
    /// Insert copies of several pages, in order, starting at <paramref name="index"/>. A link from one of them
    /// to another leads to that page's copy, and a font or picture they share is copied once. A link to a page
    /// that is not among them is left without a destination.
    /// </summary>
    internal void InsertCopies(int index, IReadOnlyList<PdfPage> pages)
    {
        if (index < 0 || index > _pages.Count)
            throw new ArgumentOutOfRangeException(nameof(index), $"Insert index must be between 0 and {_pages.Count}");
        if (pages.Count == 0)
            return;

        ThrowIfRecoveredByScan();
        EnsureFlatKids();

        // Every page gets its place before any content is copied, so a link to a later page finds it.
        var references = pages.Select(_ => _document.AddIndirectObject(PdfNull.Instance)).ToList();
        var cloner = new PdfObjectCloner(_document) { PageMap = new() };
        for (var i = 0; i < pages.Count; i++)
            cloner.PageMap[pages[i].Dictionary] = references[i];

        var copied = new HashSet<PdfDictionary>(ReferenceEqualityComparer.Instance);
        var clonedBySource = new Dictionary<PdfDocument, Dictionary<(int, int), PdfReference>>();
        for (var i = 0; i < pages.Count; i++)
        {
            var source = pages[i].Document;
            var known = clonedBySource.TryGetValue(source, out var clonedRefs);
            // A page listed twice gets annotations and fields of its own each time, but not layers.
            if (!copied.Add(pages[i].Dictionary) || !known)
                clonedBySource[source] = clonedRefs = Layers(source, clonedRefs);
            var copy = cloner.ClonePageDictionary(pages[i], clonedRefs!);
            copy["Parent"] = _document.Catalog.GetReference("Pages");
            _document.ReplaceIndirectObject(references[i].ObjectNum, copy);
            _kidsArray.Insert(index + i, references[i]);
            LayerSettings.Copy(_document, source, cloner, clonedRefs!);
        }

        _pagesDict["Kids"] = _kidsArray;
        _pagesDict.SetInt("Count", _pages.Count + pages.Count);

        // Reload pages to get correct page numbers
        ReloadAfterStructureMutation();

        // The layers that need no copy: this document's own, and those copied with an earlier page.
        Dictionary<(int, int), PdfReference> Layers(PdfDocument source, Dictionary<(int, int), PdfReference>? earlier)
        {
            var layers = new Dictionary<(int, int), PdfReference>();
            foreach (var group in LayerSettings.Groups(source))
            {
                var key = (group.ObjectNum, group.Generation);
                if (ReferenceEquals(source, _document))
                    layers[key] = group;
                else if (earlier != null && earlier.TryGetValue(key, out var copy))
                    layers[key] = copy;
            }
            return layers;
        }
    }

    /// <summary>
    /// Put a page <see cref="RemoveAt"/> took out of this document back into the
    /// tree as itself, not as a copy (#2058). Everything that pointed at it (a
    /// bookmark, a link, a destination, the open action, a structure element's
    /// <c>/Pg</c>, its widgets in <c>/AcroForm/Fields</c>) then points at a live
    /// page again, so the pre-save cut (#2012) leaves it alone. A copy has new
    /// object numbers nothing points at, while the original stays recorded as
    /// removed and the cut takes those references, the page's structure
    /// elements and its form fields out of the saved file.
    /// </summary>
    /// <returns>False for a page of another document, a page still in the tree
    /// (Insert duplicates it), or an inline page (never recorded as removed).</returns>
    private bool TryRelinkRemovedPage(int index, PdfPage page)
    {
        if (!ReferenceEquals(page.Document, _document)
            || page.Reference is not { } original
            || _removedPageObjects?.Contains(original.ObjectNum) != true
            || _pageNumbers.ContainsKey(original)
            || _document.GetObject(original) is not PdfDictionary pageDict)
            return false;

        pageDict["Parent"] = _document.Catalog.GetReference("Pages");
        _removedPageObjects.Remove(original.ObjectNum);
        _kidsArray.Insert(index, original);
        _pagesDict["Kids"] = _kidsArray;
        _pagesDict.SetInt("Count", _pages.Count + 1);
        ReloadAfterStructureMutation();
        return true;
    }

    /// <summary>
    /// Append a page reference that has already been registered as an
    /// indirect object in this document (#628 — used by
    /// <c>PdfDocumentMerger</c>, which reserves and fills page objects
    /// itself via <see cref="PdfDocument.AddIndirectObject"/>/
    /// <see cref="PdfDocument.ReplaceIndirectObject"/> before wiring them
    /// into any target's page tree, so cross-page destinations across the
    /// whole merge can resolve regardless of which page gets appended
    /// first). Does no cloning — the caller is responsible for the
    /// object already existing and being a valid <c>/Type Page</c> dict
    /// with the correct <c>/Parent</c>.
    /// </summary>
    internal void AppendPreRegisteredPage(PdfReference pageRef)
    {
        ThrowIfRecoveredByScan();
        _kidsArray.Add(pageRef);
        _pagesDict["Kids"] = _kidsArray;
        _pagesDict.SetInt("Count", _pages.Count + 1);
        ReloadAfterStructureMutation();
    }

    /// <summary>
    /// Remove the page at the specified index.
    /// </summary>
    /// <param name="index">Index of the page to remove.</param>
    public void RemoveAt(int index)
    {
        if (index < 0 || index >= _pages.Count)
            throw new ArgumentOutOfRangeException(nameof(index), $"Page index must be between 0 and {_pages.Count - 1}");

        if (_pages.Count <= 1)
            throw new InvalidOperationException("Cannot remove the last page from a document");

        ThrowIfRecoveredByScan();
        EnsureFlatKids();

        // Anything else that points at the page (a bookmark, a link, /Pg) would
        // keep it, and its content, in the saved file (#2012). Cut those
        // references when the document is saved, after every removal is in.
        if (_pages[index].Reference is { } removedRef)
            RecordRemovedPage(removedRef.ObjectNum);

        // Remove from Kids array
        _kidsArray.RemoveAt(index);
        _pagesDict["Kids"] = _kidsArray;

        // Update Count
        _pagesDict.SetInt("Count", _pages.Count - 1);

        // Reload pages
        ReloadAfterStructureMutation();
    }

    private void RecordRemovedPage(int objectNumber)
    {
        EnsureRemovalScrubRegistered();
        _removedPageObjects.Add(objectNumber);
    }

    /// <summary>
    /// An annotation was taken out of a page's <c>/Annots</c>: cut whatever
    /// else still points at it when the document is saved, unless a page lists
    /// it again by then (#2012).
    /// </summary>
    internal void RecordRemovedAnnotation(int objectNumber)
    {
        EnsureRemovalScrubRegistered();
        _removedAnnotationObjects.Add(objectNumber);
    }

    /// <summary>What a save has yet to cut the references to, for a crash recovery copy (#2664).</summary>
    internal (int[] Pages, int[] Annotations) RecordedRemovals =>
        (_removedPageObjects?.ToArray() ?? [], _removedAnnotationObjects?.ToArray() ?? []);

    /// <summary>Record the removals of a recovered document again.</summary>
    internal void RestoreRemovals(IEnumerable<int> pages, IEnumerable<int> annotations)
    {
        foreach (var number in pages)
            RecordRemovedPage(number);
        foreach (var number in annotations)
            RecordRemovedAnnotation(number);
    }

    [System.Diagnostics.CodeAnalysis.MemberNotNull(nameof(_removedPageObjects), nameof(_removedAnnotationObjects))]
    private void EnsureRemovalScrubRegistered()
    {
        if (_removedPageObjects != null && _removedAnnotationObjects != null)
            return;
        _removedPageObjects = new HashSet<int>();
        _removedAnnotationObjects = new HashSet<int>();
        _document.RegisterPreSaveAction(ScrubRemovedReferences, afterWrite: _cutsForThisWrite.Restore);
    }

    /// <summary>
    /// Pre-save: cut every reference to a removed page that is not back in the
    /// tree, to the annotations only it listed, and to deleted annotations no
    /// page lists again (#2012). See <see cref="RemovedPageReferenceScrubber"/>. The references
    /// come back after the write, for an undo of the removal (<see cref="ReferenceCutLog"/>).
    /// </summary>
    private void ScrubRemovedReferences()
    {
        if (_removedPageObjects == null || _removedAnnotationObjects == null)
            return;
        foreach (var page in _pages)
        {
            if (page.Reference is { } live)
                _removedPageObjects.Remove(live.ObjectNum);
        }
        RemovedPageReferenceScrubber.Scrub(
            _document, _removedPageObjects, _removedAnnotationObjects, _pages.Select(p => p.Dictionary), _cutsForThisWrite);
    }

    /// <summary>
    /// Move a page from one position to another.
    /// </summary>
    /// <param name="fromIndex">Current index of the page.</param>
    /// <param name="toIndex">New index for the page.</param>
    public void Move(int fromIndex, int toIndex)
    {
        if (fromIndex < 0 || fromIndex >= _pages.Count)
            throw new ArgumentOutOfRangeException(nameof(fromIndex), $"From index must be between 0 and {_pages.Count - 1}");
        if (toIndex < 0 || toIndex >= _pages.Count)
            throw new ArgumentOutOfRangeException(nameof(toIndex), $"To index must be between 0 and {_pages.Count - 1}");

        if (fromIndex == toIndex)
            return;

        ThrowIfRecoveredByScan();
        EnsureFlatKids();

        // Get the page reference from Kids array
        var pageRef = _kidsArray[fromIndex];

        // Remove from current position
        _kidsArray.RemoveAt(fromIndex);

        // Insert at new position (adjust if moving forward)
        _kidsArray.Insert(toIndex, pageRef);

        _pagesDict["Kids"] = _kidsArray;

        // Reload pages
        ReloadAfterStructureMutation();
    }

    /// <summary>
    /// Every index-based structural operation in this class addresses the
    /// ROOT /Kids array by global page number — which is only correct when
    /// the page tree is FLAT (one leaf per root kid). Real documents nest:
    /// on a nested tree, the old RemoveAt(0) removed an intermediate
    /// /Pages node — silently deleting every page under it — and Move threw
    /// or relocated a whole subtree (#961, found by the #945 conservation
    /// gates on scotus-trump-v-anderson and irs-pub509).
    ///
    /// So before any index-based structural mutation, flatten: materialize
    /// the four inheritable attributes (§7.7.3.4: /Resources, /MediaBox,
    /// /CropBox, /Rotate) onto each leaf that inherits them, then rebuild
    /// the root /Kids as one entry per leaf in reading order and reparent
    /// the leaves to the root. Orphaned intermediate nodes simply stop
    /// being referenced. Append-only paths (Add/AddBlank/
    /// AppendPreRegisteredPage) are correct on nested trees without this —
    /// appending a leaf to the root Kids puts it last in reading order —
    /// and keep working on the flattened tree identically.
    /// </summary>
    private void EnsureFlatKids()
    {
        if (KidsAreFlat())
            return;

        var pagesRef = _document.Catalog.GetReference("Pages");
        var flat = new PdfArray();
        foreach (var page in _pages)
        {
            var leaf = page.Dictionary;
            if (ReferenceEquals(leaf, _pagesDict))
                throw new PdfParseException("Page tree cannot be flattened for structural editing: its root is a page");
            foreach (var key in PdfPage.InheritableKeys)
            {
                if (!leaf.ContainsKey(key) && page.GetInheritedRaw(key) is { } inherited)
                    leaf[key] = inherited;
            }
            leaf["Parent"] = pagesRef;
            // The leaf's ORIGINAL kid entry: its reference, or the inline dict.
            flat.Add((PdfObject?)page.Reference ?? leaf);
        }

        _kidsArray = flat;
        _pagesDict["Kids"] = flat;
        _pagesDict.SetInt("Count", _pages.Count);
        ReloadAfterStructureMutation();
    }

    /// <summary>
    /// Makes a damaged page list say what it holds: a list that contains itself, or counts pages the file doesn't
    /// have, is written anew with the pages that can be read. Other lists stay as they are.
    /// </summary>
    internal void LeaveOutMissingPages()
    {
        if (!_malformedPageTree && Count == _pages.Count)
            return;
        if (_recoveredByScan || _walkStopped || _pages.Count == 0 || _pages.Any(p => ReferenceEquals(p.Dictionary, _pagesDict)))
            return;

        EnsureFlatKids();
        _pagesDict.SetInt("Count", _pages.Count);
        ReloadAfterStructureMutation();
    }

    /// <summary>
    /// A tree is flat only when every root kid is itself a leaf. The count
    /// comparison alone is not enough: two intermediates holding 2+0 pages
    /// also give kids.Count == pages.Count while kids[1] is not page 1.
    /// </summary>
    private bool KidsAreFlat()
    {
        if (_kidsArray.Count != _pages.Count)
            return false;
        foreach (var kidObj in _kidsArray)
        {
            var kid = ResolvePageTreeKid(kidObj);
            if (kid == null || !IsLeaf(kid, out _))
                return false;
        }
        return true;
    }

    /// <inheritdoc />
    public IEnumerator<PdfPage> GetEnumerator() => _pages.GetEnumerator();

    /// <inheritdoc />
    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}
