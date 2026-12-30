using Excise.Core.IO;
using Excise.Core.Parsing;
using Excise.Core.Primitives;

namespace Excise.Core.Document;

/// <summary>
/// Represents a PDF document.
/// Main entry point for reading and manipulating PDFs.
/// Open, page access and the object graph stay here. Authoring caches,
/// navigation, catalog actions, forms, optional content, the structure tree,
/// PDF/A and attachments have their own owners; this type keeps the public
/// names callers already use.
/// </summary>
public partial class PdfDocument : IDisposable
{
    private readonly PdfDocumentObjectStore _objectStore;
    private readonly PdfDocumentMetadata _metadata;
    private readonly PdfDocumentAttachments _attachments;
    private readonly PdfDocumentAuthoringCache _authoring;
    private readonly PdfDocumentNavigation _navigation;
    private readonly PdfDocumentCatalogActions _catalogActions;
    private readonly PdfDocumentOptionalContent _optionalContent;
    private readonly PdfDocumentStructure _structure;
    private readonly PdfDocumentPdfA _pdfA;
    private PageCollection? _pages;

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

    /// <inheritdoc cref="PdfDocumentObjectStore.AddIndirectObject(int, PdfObject)"/>
    internal void AddIndirectObject(int number, PdfObject obj)
        => _objectStore.AddIndirectObject(number, obj);

    /// <inheritdoc cref="PdfDocumentObjectStore.TakeObjects"/>
    internal void TakeObjects(PdfDocument other, int first, int end)
        => _objectStore.TakeObjects(other._objectStore, first, end);

    /// <inheritdoc cref="PdfDocumentObjectStore.Parts"/>
    internal Writing.PdfFileInParts? Parts
    {
        get => _objectStore.Parts;
        set => _objectStore.Parts = value;
    }

    /// <inheritdoc cref="PdfDocumentObjectStore.NextFreeObjectNumber"/>
    internal int NextFreeObjectNumber => _objectStore.NextFreeObjectNumber;

    /// <inheritdoc cref="PdfDocumentObjectStore.OwnsStream"/>
    internal bool OwnsSource { set => _objectStore.OwnsStream = value; }

    /// <inheritdoc cref="PdfDocumentObjectStore.XRefEntryCount"/>
    internal int XRefEntryCount => _objectStore.XRefEntryCount;

    /// <inheritdoc cref="PdfDocumentObjectStore.ReserveObjectNumbersBelow"/>
    internal void ReserveObjectNumbersBelow(int number) => _objectStore.ReserveObjectNumbersBelow(number);

    /// <inheritdoc cref="PdfDocumentObjectStore.FindObjectNumber"/>
    internal int? FindObjectNumber(PdfObject obj) => _objectStore.FindObjectNumber(obj);

    /// <inheritdoc cref="PdfDocumentObjectStore.GenerationOf"/>
    internal int GenerationOf(int objectNumber) => _objectStore.GenerationOf(objectNumber);

    internal bool TryGetEmbeddedFontObject(
        object fontProgramIdentity,
        [System.Diagnostics.CodeAnalysis.MaybeNullWhen(false)] out PdfReference reference)
        => _authoring.TryGetEmbeddedFontObject(fontProgramIdentity, out reference);

    internal void RememberEmbeddedFontObject(object fontProgramIdentity, PdfReference reference)
        => _authoring.RememberEmbeddedFontObject(fontProgramIdentity, reference);

    internal void UpdateEmbeddedFontObject(object fontProgramIdentity, Action update)
        => _authoring.UpdateEmbeddedFontObject(fontProgramIdentity, update);

    // #1626: the static-XFA multi-line field names, memoized against the packet
    // arrays they were read from (XfaMultilineFieldNames.Read owns the key).
    internal volatile Xfa.XfaMultilineFieldNames.Memo? XfaMultilineNamesMemo;

    // #2629: the packets last read, so that filling a form does not read its unchanged template again.
    internal volatile Xfa.XfaPacketsMemo? XfaPacketsMemo;

    // #2889: the form last read, with what it was read from (PdfDocumentForms.GetAcroForm owns it).
    internal volatile AcroFormMemo? AcroFormMemo;

    internal int ObjectTableChanges => _objectStore.ObjectTableChanges;

    internal PdfReference GetOrAddDrawnImage(Graphics.PdfImage image)
        => _authoring.GetOrAddDrawnImage(image);

    /// <summary>The image drawn before with this <see cref="Graphics.PdfImage.Identity"/>; null when there is none, or it was edited since.</summary>
    internal PdfReference? FindDrawnImage(string identity)
        => _authoring.FindDrawnImage(identity);

    /// <inheritdoc cref="PdfDocumentAuthoringCache.DrawnImages"/>
    internal Dictionary<string, PdfReference> DrawnImages()
        => _authoring.DrawnImages();

    /// <inheritdoc cref="PdfDocumentAuthoringCache.ShareDrawnImages"/>
    internal void ShareDrawnImages(IReadOnlyDictionary<string, PdfReference> elsewhere)
        => _authoring.ShareDrawnImages(elsewhere);

    /// <inheritdoc cref="PdfDocumentAuthoringCache.TakeDrawnImages"/>
    internal void TakeDrawnImages(PdfDocument other)
        => _authoring.TakeDrawnImages(other._authoring);

    internal void RememberAuthoredWidgetAppearance(PdfDictionary widget, AuthoredWidgetAppearance appearance)
        => _authoring.RememberAuthoredWidgetAppearance(widget, appearance);

    internal bool TryGetAuthoredWidgetAppearance(
        PdfDictionary widget,
        [System.Diagnostics.CodeAnalysis.MaybeNullWhen(false)] out AuthoredWidgetAppearance appearance)
        => _authoring.TryGetAuthoredWidgetAppearance(widget, out appearance);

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
        _authoring.Forget(objectNumber);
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
        _authoring.Forget(objectNumber);
        _objectStore.RemoveObject(objectNumber);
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
    internal string? DescribeUnreadableObjects() => CountUnreadableObjects() switch
    {
        0 => null,
        1 => "One part of this file is damaged and Excise cannot read it. The saved file will not have it.",
        var count => $"{count} parts of this file are damaged and Excise cannot read them. The saved file will not have them.",
    };

    /// <summary>How many objects the document uses that are in the file and cannot be read. It resolves every one it uses.</summary>
    internal int CountUnreadableObjects() => _objectStore.CountUnreadableObjects(Trailer.Values);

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
    internal IEnumerable<(int ObjectNumber, int Generation, PdfObject Object)> GetAllObjects(bool decodeLater = false)
        => _objectStore.GetAllObjects(decodeLater);

    /// <summary>
    /// Every XMP <c>/Metadata</c> stream reachable in the document, not just
    /// the catalog's. §14.3.2 permits a <c>/Metadata</c> stream on ANY object
    /// (pages, Form XObjects, images), and a redacted term can survive in a
    /// page-level packet while the catalog packet is clean (#1129). Distinct
    /// by object number so a shared packet is scrubbed once.
    /// </summary>
    internal IEnumerable<PdfStream> EnumerateMetadataStreams()
        => _metadata.EnumerateMetadataStreams();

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
    /// applies to user-password (including empty-password) opens. A password
    /// that is both the user's and the owner's counts as the user's (#2779).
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
    public PdfDictionary? Info { get; internal set; }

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
    public IReadOnlyList<PdfOcg> GetOptionalContentGroups() => _optionalContent.Groups();

    /// <summary>
    /// Get the Optional Content Groups configuration (visibility defaults, intent, etc).
    /// Returns a config with empty OCG list if the document has no optional content.
    /// Cached after first call.
    /// </summary>
    public PdfOcgConfig GetOptionalContentGroupConfig() => _optionalContent.Config();

    /// <summary>
    /// Get the root element of the document's structure tree (tagged PDF).
    /// Returns null if the document has no /StructTreeRoot.
    /// Cached after first call.
    /// </summary>
    public PdfStructElement? GetStructureTree() => _structure.Tree();

    /// <summary>
    /// Check if this is a tagged PDF (has /MarkInfo/Marked = true).
    /// Tagged PDFs have a structure tree that associates content with semantic roles.
    /// </summary>
    public bool IsTaggedPdf => _structure.IsTaggedPdf;

    internal PdfDocument(PdfDocumentOpenResult openResult)
    {
        _objectStore = openResult.ObjectStore;
        Permissions = openResult.Permissions;
        OpenedWithOwnerPassword = _objectStore.SecurityHandler?.OpenedWithOwnerPassword ?? false;

        Trailer = openResult.Trailer;
        Catalog = openResult.Catalog;
        Info = openResult.Info;
        Version = openResult.Version;
        LoadWarnings = openResult.LoadWarnings ?? [];
        WasRepairedToOpen = LoadWarnings.Count > 0 || openResult.OffsetsRepaired;
        _metadata = new PdfDocumentMetadata(this);
        _attachments = new PdfDocumentAttachments(this);
        _authoring = new PdfDocumentAuthoringCache(this);
        _navigation = new PdfDocumentNavigation(this);
        _catalogActions = new PdfDocumentCatalogActions(this);
        _optionalContent = new PdfDocumentOptionalContent(this);
        _structure = new PdfDocumentStructure(this);
        _pdfA = new PdfDocumentPdfA(this);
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
        => PdfDocumentOpening.Open(path, options);

    /// <summary>Open a PDF document from a stream; <see cref="PdfOpenOptions.OwnsStream"/> defaults to false.</summary>
    public static PdfDocument Open(Stream stream, PdfOpenOptions? options = null)
        => PdfDocumentOpening.Open(stream, options);

    /// <summary>Open a PDF document from a byte array.</summary>
    public static PdfDocument Open(byte[] data, PdfOpenOptions? options = null)
        => PdfDocumentOpening.Open(data, options);

    /// <summary>
    /// Create a new empty in-memory PDF document. The returned document
    /// has a <c>/Catalog</c>, an empty <c>/Pages</c> tree, and no pages.
    /// Use <see cref="Pages"/>.<see cref="PageCollection.AddBlank"/> to
    /// append pages.
    /// </summary>
    public static PdfDocument CreateNew(string version = "1.7")
        => PdfDocumentOpening.CreateNew(version);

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

    /// <summary>As <see cref="Resolve"/>, but a stream read for the first time decodes only when someone asks for its bytes.</summary>
    internal PdfObject ResolveUndecoded(PdfObject obj)
        => _objectStore.Resolve(obj, decodeLater: true);

    /// <summary>
    /// Get document metadata title.
    /// </summary>
    public string? Title => Info?.ResolveString(this, "Title");

    /// <summary>
    /// Get document metadata author.
    /// </summary>
    public string? Author => Info?.ResolveString(this, "Author");

    /// <summary>
    /// Get document metadata subject.
    /// </summary>
    public string? Subject => Info?.ResolveString(this, "Subject");

    /// <summary>
    /// Get document metadata keywords.
    /// </summary>
    public string? Keywords => Info?.ResolveString(this, "Keywords");

    /// <summary>
    /// Get document metadata creator.
    /// </summary>
    public string? Creator => Info?.ResolveString(this, "Creator");

    /// <summary>
    /// Get document metadata producer.
    /// </summary>
    public string? Producer => Info?.ResolveString(this, "Producer");

    // ── Metadata / catalog authoring (#381) ──────────────────────────────────

    /// <summary>
    /// The document's natural language as a BCP 47 tag (catalog <c>/Lang</c>,
    /// e.g. <c>"en-US"</c>). Required by PDF/UA for accessible documents so
    /// screen readers pronounce content correctly. Setting <c>null</c> removes
    /// the entry. PDF spec §14.9.2.
    /// </summary>
    public string? Language
    {
        get => Catalog.ResolveString(this, "Lang");
        set
        {
            if (value == null) Catalog.Remove("Lang");
            else Catalog.SetString("Lang", value);
            InvalidateDerivedState(PdfDocumentDerivedStateScope.Metadata);
        }
    }

    /// <summary>Set the document title (Info <c>/Title</c>).</summary>
    public void SetTitle(string title) => _metadata.SetTitle(title);

    /// <summary>Set the document author (Info <c>/Author</c>).</summary>
    public void SetAuthor(string author) => _metadata.SetAuthor(author);

    /// <summary>Set the document subject (Info <c>/Subject</c>).</summary>
    public void SetSubject(string subject) => _metadata.SetSubject(subject);

    /// <summary>Set the document keywords (Info <c>/Keywords</c>).</summary>
    public void SetKeywords(string keywords) => _metadata.SetKeywords(keywords);

    /// <summary>Set the creating application (Info <c>/Creator</c>).</summary>
    public void SetCreator(string creator) => _metadata.SetCreator(creator);

    /// <summary>Set the producer (Info <c>/Producer</c>).</summary>
    public void SetProducer(string producer) => _metadata.SetProducer(producer);

    /// <summary>
    /// Get the document's interactive form (AcroForm), if present.
    /// Returns null if the document has no AcroForm.
    /// PDF spec §12.7.
    /// </summary>
    public PdfAcroForm? GetAcroForm() => PdfDocumentForms.GetAcroForm(this);

    /// <summary>
    /// Mark the AcroForm dictionary as requiring appearance stream regeneration
    /// (sets /NeedAppearances true). Called automatically by
    /// <see cref="PdfField.SetValue(string?)"/>; expose for callers that mutate
    /// field dictionaries directly.
    /// No-op if the document has no AcroForm.
    /// </summary>
    public void SetAcroFormNeedAppearances() => PdfDocumentForms.SetAcroFormNeedAppearances(this);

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
    internal bool TargetsPdfA => _pdfA.TargetsPdfA;

    /// <summary>
    /// Record that this document is being authored as PDF/A, before the XMP
    /// that says so exists (#1498, #1499). Idempotent.
    /// </summary>
    internal void DeclarePdfATarget() => _pdfA.Declare();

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
    public int FlattenAcroForm() => AcroFormFlattener.FlattenDocument(this);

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
    public bool HasEmbeddedFiles => _attachments.HasEmbeddedFiles;

    /// <summary>
    /// Get the list of embedded files in this document.
    /// Returns an empty list if the document has no embedded files.
    /// Walks /Catalog/Names/EmbeddedFiles (PDF 2.0 name tree) and falls back to
    /// legacy /Catalog/Names/AF and /Catalog/AF arrays per PDF 2.0 §7.7.4.
    /// Cached after first call.
    /// </summary>
    public IReadOnlyList<PdfEmbeddedFile> GetEmbeddedFiles() => _attachments.List();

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
        => _attachments.ScrubReversibly();

    /// <summary>
    /// Get the raw XMP metadata stream bytes, or null if the document has no
    /// /Metadata entry on the catalog. The bytes are the decoded XMP RDF/XML
    /// body. PDF spec §14.3.2 / XMP spec part 1 §7.6.
    /// </summary>
    public byte[]? GetXmpMetadata() => _metadata.GetXmpMetadata();

    /// <summary>
    /// Bring the XMP packet's title, creator, description and keywords into line with the Info
    /// dictionary's /Title, /Author, /Subject and /Keywords, and stamp /ModDate and
    /// xmp:ModifyDate with <paramref name="modified"/> (#2501). A document with no packet gets
    /// none. Returns false, changing no XMP, when there is no packet or it cannot be read.
    /// </summary>
    internal bool SyncXmpDescription(DateTimeOffset modified)
        => _metadata.SyncXmpDescription(modified);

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
        RemoveMetadata();
        if (scrubAttachments)
            ScrubEmbeddedFiles();
    }

    /// <summary>
    /// The metadata alone: every Info key, the catalog's XMP packet and the packets of single objects.
    /// Attachments stay; <see cref="ScrubEmbeddedFiles"/> removes those.
    /// </summary>
    internal void RemoveMetadata() => _metadata.RemoveMetadata();

    /// <summary>
    /// Each reachable <c>/Metadata</c> entry that holds an XMP packet, with its owner. A resource may be
    /// named "Metadata" too, so the stream has to be one.
    /// </summary>
    internal List<(PdfDictionary Owner, string Key)> ObjectMetadata() => _metadata.ObjectMetadata();

    /// <summary>
    /// <see cref="RemoveMetadata"/>, but a document that arrived identifying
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
        string placeholderTitle = Excise.Core.Document.PdfUaIdentityXmp.PlaceholderTitle)
        => _metadata.ScrubMetadataPreservingPdfAIdentity(placeholderTitle);

    /// <summary>
    /// Selectively scrub Info-dict keys without touching XMP. Useful when
    /// the caller wants finer control (e.g. preserve /CreationDate but
    /// drop /Title).
    /// </summary>
    public void ScrubInfoKeys(params string[] keys) => _metadata.ScrubInfoKeys(keys);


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
    public string? GetPageLabel(int pageNumber) => _navigation.GetPageLabel(pageNumber);

    /// <summary>
    /// Get all named destinations in the document.
    /// Returns an empty dictionary if no named destinations defined.
    /// </summary>
    public IReadOnlyDictionary<string, NamedDestination> GetNamedDestinations()
        => _navigation.GetNamedDestinations();

    /// <summary>
    /// The document-open action (/Catalog/OpenAction, ISO 32000-2:2020 §12.3.2 / §12.6).
    /// May be an action dictionary (e.g. a GoTo, or a JavaScript action run on open —
    /// never executed by excise) or, in legacy documents, a bare destination array.
    /// Null if the catalog has no /OpenAction.
    /// </summary>
    public PdfAction? OpenAction => _catalogActions.OpenAction;

    /// <summary>
    /// Document-level additional actions (/Catalog/AA, ISO 32000-2:2020 §12.6.3, Table 204).
    /// Keys are trigger names: "WC" (before close), "WS" (before save), "DS" (after save),
    /// "WP" (before print), "DP" (after print). Empty if the catalog has no /AA.
    /// Never executed by excise — parsed for round-trip and inspection only.
    /// </summary>
    public IReadOnlyDictionary<string, PdfAction> AdditionalActions => _catalogActions.AdditionalActions;

    /// <summary>
    /// Document-level JavaScript actions from the /Catalog/Names/JavaScript name tree
    /// (ISO 32000-2:2020 §7.7.4.3) — scripts a conforming viewer would run once, when
    /// the document is opened. Keyed by script name. Never executed by excise;
    /// <see cref="PdfAction.JavaScriptSource"/> exposes the decoded source for
    /// inspection/auditing only. Empty if the catalog has no such name tree.
    /// </summary>
    public IReadOnlyDictionary<string, PdfAction> DocumentJavaScriptActions
        => _catalogActions.DocumentJavaScriptActions;

    /// <inheritdoc />
    public void Dispose()
    {
        _objectStore.Dispose();
        GC.SuppressFinalize(this);
    }
}
