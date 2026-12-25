using Excise.Core.IO;
using Excise.Core.Parsing;
using Excise.Core.Primitives;
using System.Linq;

namespace Excise.Core.Document;

/// <summary>
/// Represents a PDF document.
/// Main entry point for reading and manipulating PDFs.
/// </summary>
public partial class PdfDocument : IDisposable
{
    private readonly PdfDocumentObjectStore _objectStore;
    private PageCollection? _pages;
    private IReadOnlyList<PdfOcg>? _ocgs;
    private PdfOcgConfig? _ocgConfig;
    private PdfStructElement? _structureTree;
    private bool? _isTaggedPdf;
    private IReadOnlyList<PdfEmbeddedFile>? _embeddedFiles;

    /// <summary>
    /// The trailer dictionary.
    /// </summary>
    public PdfDictionary Trailer { get; }

    /// <summary>
    /// The document catalog.
    /// </summary>
    public PdfDictionary Catalog { get; }

    /// <summary>
    /// Number of pages in the document.
    /// </summary>
    public int PageCount => Pages.Count;

    /// <summary>
    /// PDF version (e.g., "1.4", "1.7", "2.0").
    /// </summary>
    public string Version { get; }

    /// <summary>
    /// Register <paramref name="obj"/> as a new indirect object in this
    /// document. Allocates the next free object number, wires it into
    /// the xref and object cache, and returns a reference callers can
    /// drop into other dictionaries or arrays.
    /// </summary>
    /// <remarks>
    /// Used by mutation paths (AddBlank, SetContentStreamBytes, …) that
    /// need to produce objects the writer can serialize at the top level
    /// with a real <c>N 0 obj … endobj</c> frame — critical for stream
    /// objects which are not valid inline in PDF syntax.
    /// </remarks>
    internal PdfReference AddIndirectObject(PdfObject obj)
        => _objectStore.AddIndirectObject(obj);

    /// <inheritdoc cref="PdfDocumentObjectStore.NextFreeObjectNumber"/>
    internal int NextFreeObjectNumber => _objectStore.NextFreeObjectNumber;

    /// <inheritdoc cref="PdfDocumentObjectStore.XRefEntryCount"/>
    internal int XRefEntryCount => _objectStore.XRefEntryCount;

    /// <inheritdoc cref="PdfDocumentObjectStore.ReserveObjectNumbersBelow"/>
    internal void ReserveObjectNumbersBelow(int number) => _objectStore.ReserveObjectNumbersBelow(number);

    /// <inheritdoc cref="PdfDocumentObjectStore.FindObjectNumber"/>
    internal int? FindObjectNumber(PdfObject obj) => _objectStore.FindObjectNumber(obj);

    /// <inheritdoc cref="PdfDocumentObjectStore.GenerationOf"/>
    internal int GenerationOf(int objectNumber) => _objectStore.GenerationOf(objectNumber);

    // #1445: embedded font objects already built into this document, keyed by
    // PdfFont.FontProgramIdentity (reference equality). A font is a document-wide
    // resource; building it per page wrote one FontFile2 per page.
    private readonly Dictionary<object, AuthoringResourceCacheEntry> _embeddedFontObjects =
        new(ReferenceEqualityComparer.Instance);

    internal bool TryGetEmbeddedFontObject(
        object fontProgramIdentity,
        [System.Diagnostics.CodeAnalysis.MaybeNullWhen(false)] out PdfReference reference)
    {
        if (_embeddedFontObjects.TryGetValue(fontProgramIdentity, out var entry) && entry.IsValid(this))
        {
            reference = entry.Reference;
            return true;
        }
        _embeddedFontObjects.Remove(fontProgramIdentity);
        reference = null;
        return false;
    }

    internal void RememberEmbeddedFontObject(object fontProgramIdentity, PdfReference reference)
        => _embeddedFontObjects[fontProgramIdentity] = new(this, reference);

    // The authoring font legitimately grows its ToUnicode map and finalizes its
    // subset. Refresh only an unedited cache entry around that trusted update;
    // an external edit must not acquire a new accepted snapshot (#1919).
    internal void UpdateEmbeddedFontObject(object fontProgramIdentity, Action update)
    {
        var valid = TryGetEmbeddedFontObject(fontProgramIdentity, out var reference);
        update();
        if (valid)
            RememberEmbeddedFontObject(fontProgramIdentity, reference!);
    }

    // #1626: the static-XFA multi-line field names, memoized against the packet
    // arrays they were read from (XfaMultilineFieldNames.Read owns the key).
    internal volatile Xfa.XfaMultilineFieldNames.Memo? XfaMultilineNamesMemo;

    // #2629: the packets last read, so that filling a form does not read its unchanged template again.
    internal volatile Xfa.XfaPacketsMemo? XfaPacketsMemo;

    // #1918: image XObjects PdfGraphics.DrawImage built in this document, keyed by
    // PdfImage.Identity: a logo drawn on N pages is stored once, not N times.
    private readonly Dictionary<string, AuthoringResourceCacheEntry> _drawnImages = new();

    internal PdfReference GetOrAddDrawnImage(Graphics.PdfImage image)
    {
        if (FindDrawnImage(image.Identity) is { } drawn)
            return drawn;
        var reference = image.AddTo(this);
        _drawnImages[image.Identity] = new(this, reference);
        return reference;
    }

    /// <summary>The image drawn before with this <see cref="Graphics.PdfImage.Identity"/>; null when there is none, or it was edited since.</summary>
    internal PdfReference? FindDrawnImage(string identity)
        => _drawnImages.TryGetValue(identity, out var entry) && entry.IsValid(this) ? entry.Reference : null;

    // #1444: widgets AcroFormAuthoring wrote an /AP for in this session, with the
    // font that encodes their value, so PdfField.SetValue can redraw the
    // appearance instead of setting NeedAppearances. Keyed by the widget
    // dictionary instance (reference equality); empty for a document opened from
    // bytes, which therefore keeps the NeedAppearances fallback.
    private readonly Dictionary<PdfDictionary, AuthoredWidgetAppearance> _authoredWidgetAppearances =
        new(ReferenceEqualityComparer.Instance);

    internal void RememberAuthoredWidgetAppearance(PdfDictionary widget, AuthoredWidgetAppearance appearance)
        => _authoredWidgetAppearances[widget] = appearance;

    internal bool TryGetAuthoredWidgetAppearance(
        PdfDictionary widget,
        [System.Diagnostics.CodeAnalysis.MaybeNullWhen(false)] out AuthoredWidgetAppearance appearance)
        => _authoredWidgetAppearances.TryGetValue(widget, out appearance);

    // #2013: the parsed XFA datasets and merged form of a static XFA form,
    // kept between PdfField.SetValue calls so filling N fields parses the
    // template once. Null until the first field value is set.
    internal Excise.Core.Xfa.XfaStaticDataSync? XfaStaticDataSync { get; set; }

    // #2029: the field map and layout options of a dynamic XFA form this
    // document laid out, so PdfField.SetValue on a generated field can write
    // the datasets and lay the form out again. Null otherwise.
    internal Excise.Core.Xfa.XfaFillSession? XfaFillSession { get; set; }

    // #2629: the fallback font of an XFA form's pages. Null until a layout draws with it.
    internal Excise.Core.Xfa.XfaFallbackEmbedding? XfaFallbackEmbedding { get; set; }

    /// <summary>
    /// #2031: why a dynamic XFA form excise laid out and saved could not be made fillable again when it
    /// was reopened (pages added since, an older layout engine, a layout failure); null otherwise.
    /// </summary>
    internal string? XfaFillRefusal { get; set; }

    // #2024: what the saves of this document removed of its certification, one
    // line each, for the life of the document. Null until a save path asked for
    // the strip (CertificationStripper.StripOnEverySave); empty until a save ran it.
    internal List<string>? CertificationRemovals { get; set; }

    /// <summary>
    /// Overwrite the content of an already-registered indirect object.
    /// </summary>
    /// <remarks>
    /// Used by the merge/split page-cloning path (#628) to <em>reserve</em>
    /// a stable <see cref="PdfReference"/> for every page across every
    /// source up front (via <see cref="AddIndirectObject"/> with a
    /// placeholder), so links/outlines being cloned in the same pass can
    /// resolve a forward reference to a page that hasn't been fully cloned
    /// yet — then fill in each page's real content once cloning completes.
    /// The xref entry from the original <see cref="AddIndirectObject"/>
    /// call is left untouched; only the cached object changes.
    /// </remarks>
    internal void ReplaceIndirectObject(int objectNumber, PdfObject obj)
    {
        ForgetAuthoringResourceCacheEntry(objectNumber);
        _objectStore.ReplaceIndirectObject(objectNumber, obj);
    }

    /// <summary>
    /// Mark an indirect object as free so it is no longer serialized.
    /// Used by flatten-then-redact (#355) to drop a Form XObject that has
    /// been inlined into a page and is no longer reachable from the trailer.
    /// The writer already saves only reachable objects (#359); freeing also
    /// drops the orphan from the in-memory table, so nothing that enumerates
    /// the store (<see cref="GetAllObjects"/>) still finds the text the
    /// redaction removed. Callers must confirm the object is unreachable
    /// before calling this.
    /// </summary>
    internal void RemoveObject(int objectNumber)
    {
        ForgetAuthoringResourceCacheEntry(objectNumber);
        _objectStore.RemoveObject(objectNumber);
    }

    // Document-wide authoring caches hold indirect references. A mutation can
    // replace or free their target; retaining that reference would make the
    // next equal DrawImage/AddFont point at unrelated or missing content (#1919).
    private void ForgetAuthoringResourceCacheEntry(int objectNumber)
    {
        foreach (var key in _embeddedFontObjects
                     .Where(pair => pair.Value.Reference.ObjectNum == objectNumber)
                     .Select(pair => pair.Key)
                     .ToArray())
            _embeddedFontObjects.Remove(key);

        foreach (var key in _drawnImages
                     .Where(pair => pair.Value.Reference.ObjectNum == objectNumber)
                     .Select(pair => pair.Key)
                     .ToArray())
            _drawnImages.Remove(key);
    }

    // #1919: removal/replacement hooks cannot see edits through the mutable PDF
    // graph or exposed byte arrays. Keep a snapshot of the authored resource and
    // its dependencies (SMask, FontFile2, ToUnicode, etc.), not just its root.
    // Hash encoded bytes without decoding or copying large image/font buffers.
    private sealed class AuthoringResourceCacheEntry
    {
        internal PdfReference Reference { get; }
        private readonly List<(PdfReference Reference, PdfObject Target)> _references = new();
        private readonly List<(PdfDictionary Dictionary, KeyValuePair<PdfName, PdfObject>[] Entries)> _dictionaries = new();
        private readonly List<(PdfArray Array, PdfObject[] Items)> _arrays = new();
        private readonly List<(PdfStream Stream, byte[] Encoded, byte[]? Decoded)> _streams = new();
        private readonly List<(PdfString String, byte[] Bytes)> _strings = new();
        private readonly Dictionary<byte[], byte[]> _bytes = new(ReferenceEqualityComparer.Instance);

        internal AuthoringResourceCacheEntry(PdfDocument document, PdfReference reference)
        {
            Reference = reference;
            var seen = new HashSet<PdfObject>(ReferenceEqualityComparer.Instance);
            var pending = new Stack<PdfObject>();
            pending.Push(reference);
            while (pending.TryPop(out var obj))
            {
                if (!seen.Add(obj))
                    continue;
                switch (obj)
                {
                    case PdfReference indirect:
                        var target = document.Resolve(indirect);
                        _references.Add((indirect, target));
                        pending.Push(target);
                        break;
                    case PdfDictionary dictionary:
                        _dictionaries.Add((dictionary, dictionary.ToArray()));
                        foreach (var value in dictionary.Values)
                            pending.Push(value);
                        if (dictionary is PdfStream stream)
                        {
                            var decoded = stream.IsDecoded ? stream.DecodedData : null;
                            _streams.Add((stream, stream.EncodedData, decoded));
                            RememberBytes(stream.EncodedData);
                            if (decoded != null)
                                RememberBytes(decoded);
                        }
                        break;
                    case PdfArray array:
                        _arrays.Add((array, array.ToArray()));
                        foreach (var value in array)
                            pending.Push(value);
                        break;
                    case PdfString str:
                        _strings.Add((str, str.Bytes));
                        RememberBytes(str.Bytes);
                        break;
                }
            }
        }

        private void RememberBytes(byte[] bytes)
        {
            if (!_bytes.ContainsKey(bytes))
                _bytes.Add(bytes, System.Security.Cryptography.SHA256.HashData(bytes));
        }

        internal bool IsValid(PdfDocument document)
        {
            foreach (var (reference, target) in _references)
                if (!ReferenceEquals(document.Resolve(reference), target))
                    return false;
            foreach (var (dictionary, entries) in _dictionaries)
            {
                if (dictionary.Count != entries.Length)
                    return false;
                foreach (var entry in entries)
                    if (!Equals(dictionary.GetOptional(entry.Key.Value), entry.Value))
                        return false;
            }
            foreach (var (array, items) in _arrays)
            {
                if (array.Count != items.Length)
                    return false;
                for (var i = 0; i < items.Length; i++)
                    if (!ReferenceEquals(array[i], items[i]))
                        return false;
            }
            foreach (var (stream, encoded, decoded) in _streams)
                if (!ReferenceEquals(stream.EncodedData, encoded)
                    || (decoded == null ? stream.IsDecoded : !ReferenceEquals(stream.DecodedData, decoded)))
                    return false;
            foreach (var (str, bytes) in _strings)
                if (!ReferenceEquals(str.Bytes, bytes))
                    return false;
            foreach (var (bytes, fingerprint) in _bytes)
                if (!System.Security.Cryptography.SHA256.HashData(bytes).AsSpan().SequenceEqual(fingerprint))
                    return false;
            return true;
        }
    }

    /// <summary>See <see cref="PdfDocumentObjectStore.TryEvictFromCache"/> (F3).</summary>
    internal bool TryEvictFromCache(PdfObject obj)
        => _objectStore.TryEvictFromCache(obj);

    /// <summary>
    /// Object numbers reachable from the trailer by walking the object graph
    /// (mark phase of a mark-and-sweep). Used to confirm an inlined Form
    /// XObject is truly orphaned before <see cref="RemoveObject"/> frees it.
    /// </summary>
    internal HashSet<int> ComputeReachableObjects()
        => _objectStore.ComputeReachableObjects(Trailer.Values);

    /// <summary>
    /// What a save would leave out because Excise cannot read it, as a sentence for the person, or null when
    /// nothing is (#2726). It resolves every object the document uses, as a save does.
    /// </summary>
    internal string? DescribeUnreadableObjects() => _objectStore.CountUnreadableObjects(Trailer.Values) switch
    {
        0 => null,
        1 => "One part of this file is damaged and Excise cannot read it. The saved file will not have it.",
        var count => $"{count} parts of this file are damaged and Excise cannot read them. The saved file will not have them.",
    };

    /// <summary>Object numbers the cross-reference table marks in use (snapshot).</summary>
    internal int[] SnapshotInUseObjectNumbers() => _objectStore.SnapshotInUseObjectNumbers();

    /// <summary>
    /// The bytes this document was opened from, or null (not seekable, created
    /// in memory, or larger than <paramref name="maxBytes"/>).
    /// </summary>
    internal byte[]? TryReadSourceBytes(long maxBytes) => _objectStore.TryReadSourceBytes(maxBytes);

    /// <inheritdoc cref="PdfDocumentObjectStore.TryCopySourceTo"/>
    internal bool TryCopySourceTo(Stream destination) => _objectStore.TryCopySourceTo(destination);

    /// <inheritdoc cref="PdfDocumentObjectStore.CaptureChanges"/>
    internal (List<ChangedObject> Changed, int[] Removed) CaptureChangedObjects() => _objectStore.CaptureChanges();

    /// <summary>
    /// Every indirect object in the file, whether or not anything references
    /// it. Used by the de-redaction audit (#1608): an editor that "redacts" an
    /// image by repointing the page at a new one leaves the ORIGINAL object in
    /// the file, unreferenced and fully recoverable by any object walker.
    /// Finding that requires seeing objects the reachable set excludes, which
    /// is exactly what this exposes.
    /// </summary>
    internal IEnumerable<(int ObjectNumber, int Generation, PdfObject Object)> GetAllObjects()
        => _objectStore.GetAllObjects();

    /// <summary>
    /// Every XMP <c>/Metadata</c> stream reachable in the document, not just
    /// the catalog's. §14.3.2 permits a <c>/Metadata</c> stream on ANY object
    /// (pages, Form XObjects, images), and a redacted term can survive in a
    /// page-level packet while the catalog packet is clean (#1129). Distinct
    /// by object number so a shared packet is scrubbed once.
    /// </summary>
    internal IEnumerable<PdfStream> EnumerateMetadataStreams()
    {
        var seen = new HashSet<int>();
        foreach (var objNum in ComputeReachableObjects())
        {
            PdfObject obj;
            try { obj = GetObject(objNum); }
            catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex)) { continue; }
            if (obj is not PdfDictionary dict) continue;

            // A damaged file can reach a packet through another key only.
            if (dict is PdfStream packet && packet.GetNameOrNull("Type") == "Metadata" && seen.Add(objNum))
                yield return packet;

            var mdRef = dict.GetOptional("Metadata");
            if (mdRef == null) continue;
            if (mdRef is PdfReference r && !seen.Add(r.ObjectNum)) continue;
            if (Resolve(mdRef) is PdfStream md) yield return md;
        }
    }

    /// <summary>
    /// Whether this document is encrypted.
    /// </summary>
    public bool IsEncrypted => Trailer.ContainsKey("Encrypt");

    /// <summary>
    /// The document's decoded <c>/P</c> permission flags (ISO 32000-2
    /// Table 22) — issue #642. Always non-null:
    /// <see cref="Excise.Core.Encryption.PdfPermissions.AllAllowed"/> for
    /// unencrypted documents (an unencrypted document genuinely has no
    /// restrictions, and callers at the action layer shouldn't have to
    /// null-check), and the decoded <c>/P</c> value for encrypted ones.
    /// A malformed /P, or an unreadable /Encrypt opened with
    /// <c>allowEncrypted</c>, also decodes as all-allowed — /P is advisory
    /// metadata, and failing open on a broken mask matches every mainstream reader.
    ///
    /// This is the raw document policy; enforcement points should consult
    /// <see cref="EffectivePermissions"/>, which additionally accounts for
    /// owner-password authority. See <see cref="Excise.Core.Encryption.PdfPermissions"/>
    /// for the full enforcement policy (action-layer only, accessibility
    /// carve-out, explicit overrides).
    /// </summary>
    public Excise.Core.Encryption.PdfPermissions Permissions { get; }

    /// <summary>
    /// Whether the document was opened with the OWNER password. Per spec
    /// the owner password confers full permissions, so enforcement only
    /// applies to user-password (including empty-password) opens. excise's
    /// decrypt path currently verifies only the USER password —
    /// owner-password-only opening is #324 and unsupported — so this is
    /// always <c>false</c> today; #324's owner-open path is expected to
    /// set it, which flips <see cref="EffectivePermissions"/> to
    /// all-allowed without any enforcement-point changes.
    /// </summary>
    public bool OpenedWithOwnerPassword { get; }

    /// <summary>
    /// The permissions that apply to THIS open of the document: the
    /// decoded <see cref="Permissions"/> for a user-password open, or
    /// <see cref="Excise.Core.Encryption.PdfPermissions.AllAllowed"/> when the
    /// document is unencrypted or was opened with the owner password.
    /// GUI/CLI/scripting enforcement points consult this, not
    /// <see cref="Permissions"/>.
    /// </summary>
    public Excise.Core.Encryption.PdfPermissions EffectivePermissions =>
        OpenedWithOwnerPassword ? Excise.Core.Encryption.PdfPermissions.AllAllowed : Permissions;

    /// <summary>
    /// Information dictionary (metadata). Publicly read-only; created on demand
    /// by the metadata setters (<see cref="SetTitle"/> etc.) when absent.
    /// </summary>
    public PdfDictionary? Info { get; private set; }

    /// <summary>
    /// Collection of pages in the document.
    /// Provides methods for adding, removing, and reordering pages.
    /// </summary>
    public PageCollection Pages
    {
        get
        {
            _pages ??= new PageCollection(this);
            return _pages;
        }
    }

    /// <summary>The page collection if something has loaded it; the writer checks its leaves (#2141).</summary>
    internal PageCollection? LoadedPages => _pages;

    /// <summary>
    /// Get the list of Optional Content Groups (OCGs/layers) in this document.
    /// Returns an empty list if the document has no optional content.
    /// Cached after first call.
    /// </summary>
    public IReadOnlyList<PdfOcg> GetOptionalContentGroups()
    {
        _ocgs ??= PdfOcgParser.ParseOptionalContentGroups(this).ocgs;
        return _ocgs;
    }

    /// <summary>
    /// Get the Optional Content Groups configuration (visibility defaults, intent, etc).
    /// Returns a config with empty OCG list if the document has no optional content.
    /// Cached after first call.
    /// </summary>
    public PdfOcgConfig GetOptionalContentGroupConfig()
    {
        if (_ocgConfig == null)
        {
            (_ocgs, _ocgConfig) = PdfOcgParser.ParseOptionalContentGroups(this);
        }
        return _ocgConfig!;
    }

    /// <summary>
    /// Get the root element of the document's structure tree (tagged PDF).
    /// Returns null if the document has no /StructTreeRoot.
    /// Cached after first call.
    /// </summary>
    public PdfStructElement? GetStructureTree()
    {
        _structureTree ??= PdfStructTreeParser.ParseStructureTree(this) ?? null;
        return _structureTree;
    }

    /// <summary>
    /// Check if this is a tagged PDF (has /MarkInfo/Marked = true).
    /// Tagged PDFs have a structure tree that associates content with semantic roles.
    /// </summary>
    public bool IsTaggedPdf
    {
        get
        {
            if (!_isTaggedPdf.HasValue)
            {
                var markInfo = Catalog.GetOptional("MarkInfo");
                var markInfoDict = markInfo != null ? (Resolve(markInfo) as PdfDictionary) : null;
                var markedObj = markInfoDict?.GetOptional("Marked");
                _isTaggedPdf = (markedObj is PdfName name && name.Value == "true") ||
                               (markedObj is PdfBoolean bool_ && bool_.Value);
            }
            return _isTaggedPdf.Value;
        }
    }

    internal PdfDocument(PdfDocumentOpenResult openResult)
    {
        _objectStore = openResult.ObjectStore;
        Permissions = openResult.Permissions;
        // Owner-password opening is #324 (unsupported): every successful
        // open today verifies the USER password, so permissions apply.
        OpenedWithOwnerPassword = false;

        Trailer = openResult.Trailer;
        Catalog = openResult.Catalog;
        Info = openResult.Info;
        Version = openResult.Version;
        LoadWarnings = openResult.LoadWarnings ?? [];
        WasRepairedToOpen = LoadWarnings.Count > 0 || openResult.OffsetsRepaired;
    }

    /// <summary>
    /// Damage the open repaired, one sentence each; empty for an intact file.
    /// A non-empty list means content may be missing: redaction cannot remove
    /// what the reader never recovered, so callers must surface it (#2265).
    /// </summary>
    public IReadOnlyList<string> LoadWarnings { get; }

    /// <summary>
    /// The file's cross-reference data was wrong, whether or not anything was lost: also true for
    /// offsets that were put right without a warning (#2592).
    /// </summary>
    internal bool WasRepairedToOpen { get; }

    /// <summary>Open a PDF document from a file.</summary>
    public static PdfDocument Open(string path, PdfOpenOptions? options = null)
        // #1955: atomic replacement needs delete sharing on Windows. Keep write
        // sharing disabled so in-place writers cannot mutate this reader's bytes.
        => OpenCore(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete), ownsStream: true, options);

    /// <summary>Open a PDF document from a stream; <see cref="PdfOpenOptions.OwnsStream"/> defaults to false.</summary>
    public static PdfDocument Open(Stream stream, PdfOpenOptions? options = null)
        => OpenCore(stream, options?.OwnsStream ?? false, options);

    /// <summary>Open a PDF document from a byte array.</summary>
    public static PdfDocument Open(byte[] data, PdfOpenOptions? options = null)
        => OpenCore(new MemoryStream(data, writable: false), ownsStream: true, options);

    private static PdfDocument OpenCore(Stream stream, bool ownsStream, PdfOpenOptions? options)
    {
        // Taken before parsing so it describes the bytes the document reads
        // (#1683); see OnDiskFileState.FromSource.
        var source = IO.OnDiskFileState.FromSource(stream);
        var document = PdfDocumentOpenPipeline.Open(
            stream, ownsStream, options?.AllowEncrypted ?? false, options?.UserPassword, options?.Changes);
        document.SourceFileState = source;
        return document;
    }

    /// <summary>
    /// Create a new empty in-memory PDF document. The returned document
    /// has a <c>/Catalog</c>, an empty <c>/Pages</c> tree, and no pages.
    /// Use <see cref="Pages"/>.<see cref="PageCollection.AddBlank"/> to
    /// append pages.
    /// </summary>
    /// <remarks>
    /// The catalog and page-tree root are registered in the one object store
    /// over an empty stream, exactly as every authoring mutation registers its
    /// objects; the writer is the only thing that ever serializes them.
    /// </remarks>
    public static PdfDocument CreateNew(string version = "1.7")
    {
#pragma warning disable CA2000 // #2363: owned by the returned document
        var store = new PdfDocumentObjectStore(
            new MemoryStream(), ownsStream: true, new Dictionary<int, XRefEntry>());
#pragma warning restore CA2000
        var catalog = new PdfDictionary { ["Type"] = new PdfName("Catalog") };
        var catalogReference = store.AddIndirectObject(catalog);
        catalog["Pages"] = store.AddIndirectObject(new PdfDictionary
        {
            ["Type"] = new PdfName("Pages"),
            ["Kids"] = new PdfArray(),
            ["Count"] = new PdfInteger(0),
        });
        var trailer = new PdfDictionary { ["Root"] = catalogReference };
        return new PdfDocument(new PdfDocumentOpenResult(
            store, trailer, catalog, Info: null, version, Excise.Core.Encryption.PdfPermissions.AllAllowed));
    }

    /// <summary>
    /// Get a page by number (1-based).
    /// </summary>
    public PdfPage GetPage(int pageNumber)
    {
        if (pageNumber < 1 || pageNumber > PageCount)
            throw new ArgumentOutOfRangeException(nameof(pageNumber), $"Page number must be between 1 and {PageCount}");

        // Delegate to the PageCollection, which already handles both
        // indirect-reference and inline-dictionary kids uniformly.
        return Pages[pageNumber - 1];
    }

    /// <summary>
    /// The indirect reference of page <paramref name="pageNumber"/> (1-based)
    /// as <see cref="Pages"/> recorded it; null when the page is inline.
    /// Used by tagged-PDF authoring (/Pg) and annotation and form authoring (/P).
    /// </summary>
    internal PdfReference? GetPageReference(int pageNumber) => Pages.GetPageReference(pageNumber);

    /// <summary>
    /// The 1-based number of the page a destination, <c>/P</c> or <c>/Pg</c>
    /// names, by its reference or its dictionary. The one page-identity
    /// lookup (#1833): it numbers pages exactly as <see cref="Pages"/> does.
    /// </summary>
    internal bool TryGetPageNumber(PdfObject? page, out int pageNumber)
    {
        pageNumber = 0;
        try
        {
            return page != null && Pages.TryGetPageNumber(page, out pageNumber);
        }
        catch (PdfParseException ex) when (!ex.IsResourceGuard)
        {
            return false; // no loadable page tree names any page; outlines still parse
        }
    }

    /// <summary>
    /// Get all pages.
    /// </summary>
    public IEnumerable<PdfPage> GetPages()
    {
        for (int i = 1; i <= PageCount; i++)
        {
            yield return GetPage(i);
        }
    }

    /// <summary>
    /// Get an object by reference.
    /// </summary>
    public PdfObject GetObject(PdfReference reference)
        => _objectStore.GetObject(reference);

    /// <summary>
    /// Get an object by object number.
    /// </summary>
    public PdfObject GetObject(int objectNumber)
        => _objectStore.GetObject(objectNumber);

    /// <summary>
    /// Resolve a reference to its actual object.
    /// If the object is a reference, follows it. Otherwise returns the object itself.
    /// </summary>
    public PdfObject Resolve(PdfObject obj)
        => _objectStore.Resolve(obj);

    /// <summary>
    /// Get document metadata title.
    /// </summary>
    public string? Title => Info?.GetStringOrNull("Title");

    /// <summary>
    /// Get document metadata author.
    /// </summary>
    public string? Author => Info?.GetStringOrNull("Author");

    /// <summary>
    /// Get document metadata subject.
    /// </summary>
    public string? Subject => Info?.GetStringOrNull("Subject");

    /// <summary>
    /// Get document metadata keywords.
    /// </summary>
    public string? Keywords => Info?.GetStringOrNull("Keywords");

    /// <summary>
    /// Get document metadata creator.
    /// </summary>
    public string? Creator => Info?.GetStringOrNull("Creator");

    /// <summary>
    /// Get document metadata producer.
    /// </summary>
    public string? Producer => Info?.GetStringOrNull("Producer");

    // ── Metadata / catalog authoring (#381) ──────────────────────────────────

    /// <summary>
    /// The document's natural language as a BCP 47 tag (catalog <c>/Lang</c>,
    /// e.g. <c>"en-US"</c>). Required by PDF/UA for accessible documents so
    /// screen readers pronounce content correctly. Setting <c>null</c> removes
    /// the entry. PDF spec §14.9.2.
    /// </summary>
    public string? Language
    {
        get => Catalog.GetStringOrNull("Lang");
        set
        {
            if (value == null) Catalog.Remove("Lang");
            else Catalog.SetString("Lang", value);
            InvalidateDerivedState(PdfDocumentDerivedStateScope.Metadata);
        }
    }

    /// <summary>Set the document title (Info <c>/Title</c>).</summary>
    public void SetTitle(string title) => SetInfoString("Title", title);

    /// <summary>Set the document author (Info <c>/Author</c>).</summary>
    public void SetAuthor(string author) => SetInfoString("Author", author);

    /// <summary>Set the document subject (Info <c>/Subject</c>).</summary>
    public void SetSubject(string subject) => SetInfoString("Subject", subject);

    /// <summary>Set the document keywords (Info <c>/Keywords</c>).</summary>
    public void SetKeywords(string keywords) => SetInfoString("Keywords", keywords);

    /// <summary>Set the creating application (Info <c>/Creator</c>).</summary>
    public void SetCreator(string creator) => SetInfoString("Creator", creator);

    /// <summary>Set the producer (Info <c>/Producer</c>).</summary>
    public void SetProducer(string producer) => SetInfoString("Producer", producer);

    private void SetInfoString(string key, string? value)
    {
        EnsureInfo().SetString(key, value ?? string.Empty);
        InvalidateDerivedState(PdfDocumentDerivedStateScope.Metadata);
    }

    /// <summary>
    /// Return the Info dictionary, creating and wiring it into the trailer
    /// (<c>/Info</c>) on first use. Newly created documents have no Info dict.
    /// </summary>
    private PdfDictionary EnsureInfo()
    {
        if (Info != null) return Info;
        var info = new PdfDictionary();
        var reference = AddIndirectObject(info);
        Trailer["Info"] = reference;
        Info = info;   // keep the read-side properties (Title/Author/…) in sync
        return info;
    }

    /// <summary>
    /// Get the document's interactive form (AcroForm), if present.
    /// Returns null if the document has no AcroForm.
    /// PDF spec §12.7.
    /// </summary>
    public PdfAcroForm? GetAcroForm()
    {
        var acroFormObj = Catalog.GetOptional("AcroForm");
        if (acroFormObj == null)
            return null;

        if (Resolve(acroFormObj) is not PdfDictionary acroFormDict)
            return null;

        return PdfAcroFormParser.Parse(this, acroFormDict);
    }

    /// <summary>
    /// Mark the AcroForm dictionary as requiring appearance stream regeneration
    /// (sets /NeedAppearances true). Called automatically by
    /// <see cref="PdfField.SetValue(string?)"/>; expose for callers that mutate
    /// field dictionaries directly.
    /// No-op if the document has no AcroForm.
    /// </summary>
    public void SetAcroFormNeedAppearances()
    {
        var acroFormObj = Catalog.GetOptional("AcroForm");
        if (acroFormObj == null) return;
        if (Resolve(acroFormObj) is not PdfDictionary acroFormDict) return;
        acroFormDict.SetBool("NeedAppearances", true);
    }

    /// <summary>
    /// Whether this document is meant to be PDF/A (#1498, #1499). Consulted
    /// before emitting a construct PDF/A forbids — notably
    /// <c>/NeedAppearances</c> (ISO 19005-2 6.4.1#3, ISO 19005-1 6.9#1), which
    /// the redaction field
    /// scrub used to set unconditionally and which silently turned a redacted
    /// PDF/A form into a non-conformant file (#1499).
    ///
    /// <para>Two sources, because neither alone covers the cases that matter:
    /// <see cref="Authoring.PdfDocumentBuilder.PdfA"/> declares the intent up
    /// front but the XMP that records it is only written at save time, so a
    /// document still being authored has no <c>pdfaid</c> to read; a document
    /// opened from bytes conversely carries the intent ONLY in its XMP, since
    /// nothing in this session declared it.</para>
    ///
    /// <para>Read from the XMP on every call rather than memoized: XMP is the
    /// one metadata projection this class deliberately does not cache (see the
    /// remarks on <see cref="InvalidateDerivedState"/>), and a stale "not
    /// PDF/A" answer here would quietly re-introduce #1499.</para>
    /// </summary>
    internal bool TargetsPdfA
    {
        get
        {
            if (_declaredPdfATarget) return true;
            var xmp = GetXmpMetadata();
            if (xmp == null || xmp.Length == 0) return false;
            // pdfaid:part is the identifier ISO 19005 §6.7.11 requires of every
            // conforming file, and this is the PRESENCE question: a claim whose
            // VALUE excise cannot validate must still count as a claim, because
            // this decides not to EMIT something PDF/A forbids and reading
            // "pdfaid:part 9" as "not PDF/A" would put it back (#1526).
            // DeclaresAnyIdentification is that semantic, named, on the one
            // pdfaid parser (#1524) — it matches the property name, so it
            // covers both the element (<pdfaid:part>2</pdfaid:part>) and
            // attribute (pdfaid:part="2") serialisations XMP permits.
            return Document.PdfAIdentityXmp.DeclaresAnyIdentification(
                System.Text.Encoding.UTF8.GetString(xmp));
        }
    }

    private bool _declaredPdfATarget;

    /// <summary>
    /// Record that this document is being authored as PDF/A, before the XMP
    /// that says so exists (#1498, #1499). Idempotent.
    /// </summary>
    internal void DeclarePdfATarget() => _declaredPdfATarget = true;

    /// <summary>
    /// Bake all current AcroForm field values into static page content and
    /// remove the interactive form. After flattening:
    ///   • Each field is page content wherever it was seen, drawn as its
    ///     appearance draws it. An answer too long for its box is drawn
    ///     smaller, a password as asterisks, and a hidden field not at all;
    ///   • Each widget annotation is removed from its host page's /Annots
    ///     array;
    ///   • The /AcroForm catalog entry is removed;
    ///   • Any cached page state (letters, text) is invalidated so subsequent
    ///     reads see the baked content.
    ///
    /// Call <see cref="Save(Stream)"/> afterwards to persist.
    ///
    /// Signature fields are skipped (their visual representation comes from
    /// the signature appearance, not /V) and their widget annotations are
    /// preserved.
    /// </summary>
    /// <returns>The number of fields flattened: 0 without a form, and signature fields are not counted.</returns>
    public int FlattenAcroForm()
    {
        var form = GetAcroForm();
        if (form == null) return 0;

        AcroFormFlattener.Flatten(this, form);

        Catalog.Remove("AcroForm");
        return form.Fields.Count(f => f.FieldType != PdfFieldType.Signature);
    }

    /// <summary>
    /// Check whether this document has embedded files (PDF 2.0 portfolios /
    /// associated files, INCLUDING a /FileAttachment annotation's own /FS —
    /// #1428: this used to check /Catalog/Names/EmbeddedFiles and /Catalog/AF
    /// directly and disagreed with <see cref="GetEmbeddedFiles"/>, which is the
    /// one place that also walks annotation-level attachments; a document with
    /// ONLY an annotation-owned attachment read as having none). Delegates to
    /// <see cref="GetEmbeddedFiles"/> (cached after first call) so there is one
    /// source of truth instead of two detection paths that can drift apart.
    /// </summary>
    public bool HasEmbeddedFiles => GetEmbeddedFiles().Count > 0;

    /// <summary>
    /// Get the list of embedded files in this document.
    /// Returns an empty list if the document has no embedded files.
    /// Walks /Catalog/Names/EmbeddedFiles (PDF 2.0 name tree) and falls back to
    /// legacy /Catalog/Names/AF and /Catalog/AF arrays per PDF 2.0 §7.7.4.
    /// Cached after first call.
    /// </summary>
    public IReadOnlyList<PdfEmbeddedFile> GetEmbeddedFiles()
    {
        _embeddedFiles ??= PdfEmbeddedFileParser.ParseEmbeddedFiles(this);
        return _embeddedFiles;
    }

    /// <summary>
    /// Remove every embedded file from this document (#467, #1572). Idempotent.
    /// </summary>
    /// <remarks>
    /// <para>Covers every route an embedded file reaches a reader by: the
    /// <c>/Catalog/Names/EmbeddedFiles</c> name tree, the catalog's and each
    /// page's and annotation's <c>/AF</c> arrays, <c>/FileAttachment</c>,
    /// RichMedia and Sound annotations (removed from the page), Screen and
    /// Movie annotations whose media is embedded, and any other file
    /// specification with an <c>/EF</c> entry (actions, form XObjects,
    /// structure elements), whose embedded stream is detached in place.</para>
    /// <para>Until #1572 this removed only the two catalog entries, so a file
    /// attached through a page annotation survived a redacted copy that
    /// reported "attachments scrubbed".</para>
    /// <para>The change is applied to the in-memory document; call Save
    /// afterwards to persist. The writer saves only objects reachable from the
    /// catalog, so the detached streams are not written.</para>
    /// </remarks>
    public void ScrubEmbeddedFiles() => RemoveAllAttachments();

    /// <summary>
    /// <see cref="ScrubEmbeddedFiles"/>, returning each file it removed with
    /// its name, size and where it was attached (#1572).
    /// </summary>
    public IReadOnlyList<AttachmentRedactionResult> RemoveAllAttachments()
        => PdfAttachmentGraph.RemoveAll(this);

    /// <summary>
    /// <see cref="ScrubEmbeddedFiles"/>, returning what it removed and an
    /// action that puts back exactly what it changed — the GUI's undo for
    /// "Remove All Attachments" (#1563).
    /// </summary>
    /// <remarks>
    /// The restore re-attaches the same in-memory objects the scrub detached,
    /// so it is only valid on this document instance and before anything else
    /// rewrites the dictionaries and arrays it touched; the GUI clears its undo
    /// history on every save, open and close, which keeps it inside that window.
    /// </remarks>
    internal (IReadOnlyList<AttachmentRedactionResult> Removed, Action Restore) ScrubEmbeddedFilesReversibly()
    {
        var undo = new List<Action>();
        var removed = PdfAttachmentGraph.RemoveAll(this, undo);
        return (removed, () =>
        {
            for (var i = undo.Count - 1; i >= 0; i--)
                undo[i]();
            InvalidateDerivedState(PdfDocumentDerivedStateScope.Attachments);
        }
        );
    }

    /// <summary>
    /// Get the raw XMP metadata stream bytes, or null if the document has no
    /// /Metadata entry on the catalog. The bytes are the decoded XMP RDF/XML
    /// body. PDF spec §14.3.2 / XMP spec part 1 §7.6.
    /// </summary>
    public byte[]? GetXmpMetadata()
    {
        var metaObj = Catalog.GetOptional("Metadata");
        if (metaObj == null) return null;
        if (Resolve(metaObj) is not PdfStream stream) return null;
        try { return stream.DecodedData; }
        catch (Exception __ex) when (ExceptionPolicy.IsRecoverable(__ex)) { return null; }
    }

    /// <summary>
    /// Bring the XMP packet's title, creator, description and keywords into line with the Info
    /// dictionary's /Title, /Author, /Subject and /Keywords, and stamp /ModDate and
    /// xmp:ModifyDate with <paramref name="modified"/> (#2501). A document with no packet gets
    /// none. Returns false, changing no XMP, when there is no packet or it cannot be read.
    /// </summary>
    internal bool SyncXmpDescription(DateTimeOffset modified)
    {
        SetInfoString("ModDate", PdfDate.Format(modified));
        if (Catalog.GetOptional("Metadata") is not { } metadataRef
            || Resolve(metadataRef) is not PdfStream stream
            || (stream.IsFiltered && !stream.TryEnsureDecoded()))
            return false;

        var updated = XmpDescription.Update(
            stream.DecodedData, Title ?? string.Empty, Author ?? string.Empty,
            Subject ?? string.Empty, Keywords ?? string.Empty, modified);
        if (updated == null)
            return false;

        // Uncompressed, as XMP is meant to be found by tools that do not parse PDF (§14.3.2).
        stream.ReplaceEncoding(updated, updated, filter: null);
        InvalidateDerivedState(PdfDocumentDerivedStateScope.Metadata);
        return true;
    }

    /// <summary>
    /// Remove all document-level metadata and optionally embedded files.
    /// Clears the Info dictionary keys (/Title /Author /Subject /Keywords /Creator
    /// /Producer /CreationDate /ModDate), removes the Catalog's /Metadata stream,
    /// and optionally scrubs embedded files (portfolios, associated files).
    ///
    /// This is critical for redaction: even after content-level redaction
    /// removes glyphs from the page body, the title, author, and attachments
    /// of the document still surface the redacted data to anyone viewing the
    /// file's properties, running pdfinfo, or extracting attachments.
    ///
    /// The change is applied to the in-memory document; call Save afterwards
    /// to persist.
    ///
    /// <param name="scrubAttachments">If true (default), also calls ScrubEmbeddedFiles
    /// to remove every embedded file (#1572). For backwards compatibility, defaults to true.</param>
    /// </summary>
    public void ScrubMetadata(bool scrubAttachments = true)
    {
        // Wipe the legacy Info dictionary in place — keep the dict so xref
        // structure is preserved, just empty it.
        //
        // ⚠️ EVERY key, not the standard list (#1583/#1586). This used to
        // iterate InfoKeysToScrub, which is the §14.3.3 Table 349 set, and
        // §14.3.3 explicitly allows "any other key" — so a producer's
        // /CaseName (TOKEN) sat untouched in a dictionary the API said it had
        // scrubbed. Measured: the carrier-trap survey's `info-custom-key`
        // still leaked to qpdf after this method ran. A wholesale strip that
        // strips a fixed list is not wholesale; it is a targeted scrub with a
        // misleading name.
        if (Info != null)
        {
            foreach (var key in Info.Keys.Select(k => k.Value).ToList())
                Info.Remove(key);
        }

        // Drop the XMP metadata stream from the catalog. The stream object
        // remains in the file until the next save rewrites the xref; the
        // catalog no longer points at it.
        Catalog.Remove("Metadata");
        // #2657: a page, picture, form or font can have a packet of its own (§14.3.2).
        var dictionaries = Excise.Core.Redaction.RedactionFeatureStripper.ReachableDictionaries(this);
        foreach (var (owner, key) in ObjectMetadata(dictionaries))
            owner.Remove(key);
        // One that something still reaches under another key loses its content. With the entries
        // gone only a stream typed as metadata can be one, so without any there is no second walk (#2670).
        if (dictionaries.Any(d => d is PdfStream && d.GetNameOrNull("Type") == "Metadata"))
            foreach (var packet in EnumerateMetadataStreams().Where(IsMetadataPacket).ToList())
                packet.ReplaceEncoding([], [], filter: null);
        InvalidateDerivedState(PdfDocumentDerivedStateScope.Metadata);

        // Optionally scrub embedded files (portfolios, associated files).
        if (scrubAttachments)
            ScrubEmbeddedFiles();
    }

    /// <summary>
    /// Each reachable <c>/Metadata</c> entry that holds an XMP packet, with its owner. A resource may be
    /// named "Metadata" too, so the stream has to be one.
    /// </summary>
    internal List<(PdfDictionary Owner, string Key)> ObjectMetadata() =>
        ObjectMetadata(Excise.Core.Redaction.RedactionFeatureStripper.ReachableDictionaries(this));

    private List<(PdfDictionary Owner, string Key)> ObjectMetadata(List<PdfDictionary> dictionaries) =>
        dictionaries
            .Where(d => d.GetOptional("Metadata") is { } value && Resolve(value) is PdfStream packet && IsMetadataPacket(packet))
            .Select(d => (d, "Metadata")).ToList();

    private static bool IsMetadataPacket(PdfStream stream)
    {
        if (stream.GetNameOrNull("Type") == "Metadata" || stream.GetNameOrNull("Subtype") == "XML") return true;
        if (stream.GetNameOrNull("Subtype") is "Form" or "Image" || (stream.IsFiltered && !stream.TryEnsureDecoded())) return false;
        var data = stream.DecodedData.AsSpan();
        return data.IndexOf("xmpmeta"u8) >= 0 || data.IndexOf("<?xpacket"u8) >= 0 || data.IndexOf("rdf:RDF"u8) >= 0;
    }

    /// <summary>
    /// <see cref="ScrubMetadata"/>, but a document that arrived identifying
    /// itself as PDF/A keeps that identification (#1507).
    /// </summary>
    /// <remarks>
    /// <para><b>The defect this closes.</b> Area redaction strips the
    /// positionless document carriers wholesale (#897) — it has only a
    /// rectangle, so there is no term to scrub them BY. That strip removes the
    /// catalog <c>/Metadata</c> stream, which on a PDF/A input is the XMP packet
    /// carrying <c>pdfaid:part</c>. Every PDF/A part requires that stream to
    /// exist and to carry the identification (veraPDF PDFA-1B/2B/4:
    /// <c>containsMetadata == true</c>, <c>containsPDFAIdentification ==
    /// true</c>), so area-redacting a PDF/A file always produced a file that was
    /// no longer PDF/A — silently, in the core feature, and only discoverable by
    /// validating it later. On a PDF/A-1 input it cost conformance twice over:
    /// <see cref="Writing.PdfDocumentWriter"/> decides whether to write object
    /// streams (which PDF/A-1 forbids) by reading <c>pdfaid:part</c> back out of
    /// that same packet.</para>
    ///
    /// <para><b>Why the scrub is not simply skipped.</b> The XMP is a real
    /// carrier: a redacted name can sit in <c>dc:title</c>, <c>dc:description</c>
    /// or a schema we have never heard of (#608). So the packet still goes; what
    /// replaces it is an identification-ONLY packet built from at most three
    /// pattern-validated tokens (<see cref="Document.PdfAIdentityXmp"/>).
    /// Nothing else is carried over, so this cannot reintroduce redacted text —
    /// it is the wholesale strip plus a claim, not a selective scrub.</para>
    ///
    /// <para>Ordering matters to callers: the identification is back in place
    /// before this returns, so a later stage reading <see cref="TargetsPdfA"/>
    /// (#1499's per-widget appearance decision) sees the truth rather than a
    /// document the strip just made anonymous.</para>
    /// </remarks>
    /// <returns>
    /// True when an identification was preserved — i.e. when the XMP packet was
    /// NOT simply deleted. Callers that report what they did to a user must say
    /// so: "XMP metadata removed" is no longer the whole truth for such a
    /// document, and a scrub report that overstates is the same class of problem
    /// as a carrier that silently keeps a term (#1188's rule — surface it).
    /// </returns>
    internal bool ScrubMetadataPreservingPdfAIdentity(
        bool scrubAttachments, string placeholderTitle = Excise.Core.Document.PdfUaIdentityXmp.PlaceholderTitle)
    {
        // Read BEFORE the strip — afterwards there is no packet to read.
        var identity = Excise.Core.Document.PdfAIdentityXmp.TryRead(this);
        // #1586: the same move for a PDF/UA claim. This used to be deliberately
        // NOT preserved because PDF/UA-1 requires a dc:title the strip deletes;
        // the packet now carries a synthesised placeholder title, so the claim
        // is one the output still satisfies (measured against veraPDF — see
        // PdfUaIdentityXmp).
        var uaIdentity = Excise.Core.Document.PdfUaIdentityXmp.TryRead(this);

        ScrubMetadata(scrubAttachments);

        // No identification, or one we could not validate: leave the document
        // as the wholesale strip left it. Emitting a claim excise could not read
        // back would be worse than withdrawing one.
        if (identity == null && uaIdentity == null) return false;

        Excise.Core.Document.PdfAIdentityXmp.Write(this, identity, uaIdentity, placeholderTitle);

        // PDF/A-4 (ISO 19005-4 6.1.3, veraPDF PDFA-4): the Info key "shall not
        // be present ... unless there exists a PieceInfo entry", and an Info
        // dictionary that IS present "shall only contain a ModDate entry". The
        // strip empties the dictionary but keeps it (to preserve xref
        // structure), which satisfies neither rule. An empty Info dictionary
        // carries nothing, so drop it rather than ship a file that fails 6.1.3
        // for the sake of an object with no entries. PDF/A-1/2/3 do not care
        // either way (their Info rules are all "absent or consistent"), and this
        // runs only on the PDF/A path, so non-archival documents keep the
        // emptied dictionary exactly as before.
        // #1586: still gated on the PDF/A identification specifically. PDF/UA
        // has no Info-dictionary rule, so a UA-only document keeps the emptied
        // dictionary exactly as the strip left it.
        if (identity != null && Info is { Count: 0 })
        {
            Trailer.Remove("Info");
            Info = null;
            InvalidateDerivedState(PdfDocumentDerivedStateScope.Metadata);
        }

        return true;
    }

    /// <summary>
    /// Selectively scrub Info-dict keys without touching XMP. Useful when
    /// the caller wants finer control (e.g. preserve /CreationDate but
    /// drop /Title).
    /// </summary>
    public void ScrubInfoKeys(params string[] keys)
    {
        if (Info == null || keys == null) return;
        foreach (var k in keys) Info.Remove(k);
        InvalidateDerivedState(PdfDocumentDerivedStateScope.Metadata);
    }


    /// <summary>
    /// True if this document was opened with a working security handler.
    /// </summary>
    public bool IsDecrypting => _objectStore.IsDecrypting;

    /// <summary>
    /// True when the document can be read but its attachments are encrypted and the password for them was
    /// missing or wrong. Such a document cannot be saved, because that would destroy them.
    /// </summary>
    internal bool HasLockedAttachments => _objectStore.HasLockedAttachments;

    /// <summary>Like <see cref="HasLockedAttachments"/>, for attachments on a page: only those are copied with it.</summary>
    internal bool HasLockedAttachmentsOnPages => _objectStore.HasLockedStreamsUnder(Catalog.GetReference("Pages"));

    internal bool IsLocked(PdfStream stream) => _objectStore.IsLocked(stream);

    /// <summary>
    /// Get the page label for a given page number (1-based).
    /// Returns the formatted label string (e.g., "i", "1", "A-1"), or null if no labels defined.
    /// </summary>
    public string? GetPageLabel(int pageNumber)
    {
        if (pageNumber < 1 || pageNumber > PageCount)
            return null;

        _pageLabelCache ??= PdfPageLabelParser.ParsePageLabels(this);

        if (_pageLabelCache.Count == 0)
            return null;

        // Find the label definition that applies to this page (0-based index)
        int pageIndex = pageNumber - 1;
        int applicableIndex = -1;

        // Find the highest index <= pageIndex that has a label definition
        foreach (var key in _pageLabelCache.Keys.OrderBy(k => k))
        {
            if (key <= pageIndex)
                applicableIndex = key;
            else
                break;
        }

        if (applicableIndex < 0)
            return null;

        var label = _pageLabelCache[applicableIndex];
        int offset = pageIndex - applicableIndex;
        return label.Format(offset);
    }

    /// <summary>
    /// Get all named destinations in the document.
    /// Returns an empty dictionary if no named destinations defined.
    /// </summary>
    public IReadOnlyDictionary<string, NamedDestination> GetNamedDestinations()
    {
        _namedDestinationsCache ??= BuildNamedDestinations();
        return _namedDestinationsCache;
    }

    /// <summary>
    /// Build the named destinations from the catalog.
    /// </summary>
    private Dictionary<string, NamedDestination> BuildNamedDestinations()
    {
        var result = new Dictionary<string, NamedDestination>();

        // Get the raw named destination objects (name → destination array or dict)
        var rawDests = PdfOutlineParser.BuildNamedDestinations(this);
        if (rawDests == null)
            return result;

        foreach (var kvp in rawDests)
        {
            var name = kvp.Key;
            var destObj = Resolve(kvp.Value) as PdfArray;
            if (destObj == null || destObj.Count == 0)
                continue;

            // First element is the page reference
            int? pageNumber = TryGetPageNumber(destObj[0], out var pageNum) ? pageNum : null;

            // Parse the destination array: [page /Fit|/FitH|etc params...]
            var (fitMode, x, y, zoom) = ParseDestinationArray(destObj);

            var dest = new NamedDestination(
                Name: name,
                PageNumber: pageNumber,
                X: x,
                Y: y,
                Zoom: zoom,
                FitMode: fitMode);

            result[name] = dest;
        }

        return result;
    }

    /// <summary>
    /// Parse a destination array to extract fit mode and coordinates.
    /// Format: [page /FitMode param1 param2 ...]
    /// </summary>
    private static (string FitMode, double? X, double? Y, double? Zoom) ParseDestinationArray(PdfArray arr)
    {
        if (arr.Count < 2)
            return ("XYZ", null, null, null);

        var fitModeObj = arr[1];
        string fitMode = fitModeObj is PdfName name ? name.Value : "XYZ";

        // Parse parameters based on fit mode (ISO 32000-2 §12.3.2.2)
        // Note: PdfName.Value does not include the "/" prefix
        return fitMode switch
        {
            "Fit" => ("Fit", null, null, null),
            "FitH" => ("FitH", null, arr.Count > 2 ? GetNumber(arr[2]) : null, null),
            "FitV" => ("FitV", arr.Count > 2 ? GetNumber(arr[2]) : null, null, null),
            "FitB" => ("FitB", null, null, null),
            "FitBH" => ("FitBH", null, arr.Count > 2 ? GetNumber(arr[2]) : null, null),
            "FitBV" => ("FitBV", arr.Count > 2 ? GetNumber(arr[2]) : null, null, null),
            "FitR" => ("FitR",
                arr.Count > 2 ? GetNumber(arr[2]) : null,
                arr.Count > 3 ? GetNumber(arr[3]) : null,
                null),  // FitR has left, bottom, right, top but we simplify
            "XYZ" => ("XYZ",
                arr.Count > 2 ? GetNumber(arr[2]) : null,
                arr.Count > 3 ? GetNumber(arr[3]) : null,
                arr.Count > 4 ? GetNumber(arr[4]) : null),
            _ => ("XYZ", null, null, null)
        };
    }

    /// <summary>
    /// Extract a numeric value from a PDF object.
    /// </summary>
    private static double? GetNumber(PdfObject obj)
    {
        return obj switch
        {
            PdfInteger i => i.Value,
            PdfReal r => r.Value,
            PdfNull => null,
            _ => null
        };
    }

    /// <summary>
    /// Cache for page labels (parsed on first access).
    /// </summary>
    private Dictionary<int, PdfPageLabel>? _pageLabelCache;

    /// <summary>
    /// Cache for named destinations (parsed on first access).
    /// </summary>
    private Dictionary<string, NamedDestination>? _namedDestinationsCache;

    /// <summary>
    /// The document-open action (/Catalog/OpenAction, ISO 32000-2:2020 §12.3.2 / §12.6).
    /// May be an action dictionary (e.g. a GoTo, or a JavaScript action run on open —
    /// never executed by excise) or, in legacy documents, a bare destination array.
    /// Null if the catalog has no /OpenAction.
    /// </summary>
    public PdfAction? OpenAction
    {
        get
        {
            if (!_openActionParsed)
            {
                _openActionCache = PdfActionParser.Parse(this, Catalog.GetOptional("OpenAction"));
                _openActionParsed = true;
            }
            return _openActionCache;
        }
    }
    private PdfAction? _openActionCache;
    private bool _openActionParsed;

    /// <summary>
    /// Document-level additional actions (/Catalog/AA, ISO 32000-2:2020 §12.6.3, Table 204).
    /// Keys are trigger names: "WC" (before close), "WS" (before save), "DS" (after save),
    /// "WP" (before print), "DP" (after print). Empty if the catalog has no /AA.
    /// Never executed by excise — parsed for round-trip and inspection only.
    /// </summary>
    public IReadOnlyDictionary<string, PdfAction> AdditionalActions
    {
        get
        {
            _additionalActionsCache ??= PdfActionParser.ParseAdditionalActions(this, Catalog.GetOptional("AA"));
            return _additionalActionsCache;
        }
    }
    private Dictionary<string, PdfAction>? _additionalActionsCache;

    /// <summary>
    /// Document-level JavaScript actions from the /Catalog/Names/JavaScript name tree
    /// (ISO 32000-2:2020 §7.7.4.3) — scripts a conforming viewer would run once, when
    /// the document is opened. Keyed by script name. Never executed by excise;
    /// <see cref="PdfAction.JavaScriptSource"/> exposes the decoded source for
    /// inspection/auditing only. Empty if the catalog has no such name tree.
    /// </summary>
    public IReadOnlyDictionary<string, PdfAction> DocumentJavaScriptActions
    {
        get
        {
            _documentJavaScriptCache ??= BuildDocumentJavaScriptActions();
            return _documentJavaScriptCache;
        }
    }
    private Dictionary<string, PdfAction>? _documentJavaScriptCache;

    private Dictionary<string, PdfAction> BuildDocumentJavaScriptActions()
    {
        var result = new Dictionary<string, PdfAction>();
        var names = Resolve(Catalog.GetOptional("Names") ?? PdfNull.Instance) as PdfDictionary;
        foreach (var (key, value) in PdfNameTree.Enumerate(this, names?.GetOptional("JavaScript")))
        {
            if (key is PdfString name && PdfActionParser.Parse(this, value) is { } action)
                result[name.Value] = action;
        }
        return result;
    }

    /// <inheritdoc />
    public void Dispose()
    {
        _objectStore.Dispose();
        GC.SuppressFinalize(this);
    }
}
