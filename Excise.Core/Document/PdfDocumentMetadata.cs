using Excise.Core.IO;
using Excise.Core.Primitives;

namespace Excise.Core.Document;

/// <summary>
/// Info strings, XMP description sync, and metadata scrubs. <see cref="PdfDocument"/>
/// keeps the public names and forwards here. Open, page access and lifetime stay
/// on the document.
/// </summary>
internal sealed class PdfDocumentMetadata
{
    private readonly PdfDocument _document;

    internal PdfDocumentMetadata(PdfDocument document) => _document = document;

    internal void SetTitle(string title) => SetInfoString("Title", title);

    internal void SetAuthor(string author) => SetInfoString("Author", author);

    internal void SetSubject(string subject) => SetInfoString("Subject", subject);

    internal void SetKeywords(string keywords) => SetInfoString("Keywords", keywords);

    internal void SetCreator(string creator) => SetInfoString("Creator", creator);

    internal void SetProducer(string producer) => SetInfoString("Producer", producer);

    internal void SetInfoString(string key, string? value)
    {
        EnsureInfo().SetString(key, value ?? string.Empty);
        _document.InvalidateDerivedState(PdfDocumentDerivedStateScope.Metadata);
    }

    /// <summary>
    /// Return the Info dictionary, creating and wiring it into the trailer
    /// (<c>/Info</c>) on first use. Newly created documents have no Info dict.
    /// </summary>
    private PdfDictionary EnsureInfo()
    {
        if (_document.Info != null) return _document.Info;
        var info = new PdfDictionary();
        var reference = _document.AddIndirectObject(info);
        _document.Trailer["Info"] = reference;
        _document.Info = info;
        return info;
    }

    /// <summary>
    /// Get the raw XMP metadata stream bytes, or null if the document has no
    /// /Metadata entry on the catalog. The bytes are the decoded XMP RDF/XML
    /// body. PDF spec §14.3.2 / XMP spec part 1 §7.6.
    /// </summary>
    internal byte[]? GetXmpMetadata()
    {
        var metaObj = _document.Catalog.GetOptional("Metadata");
        if (metaObj == null) return null;
        if (_document.Resolve(metaObj) is not PdfStream stream) return null;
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
        if (_document.Catalog.GetOptional("Metadata") is not { } metadataRef
            || _document.Resolve(metadataRef) is not PdfStream stream
            || (stream.IsFiltered && !stream.TryEnsureDecoded()))
            return false;

        var updated = XmpDescription.Update(
            stream.DecodedData, _document.Title ?? string.Empty, _document.Author ?? string.Empty,
            _document.Subject ?? string.Empty, _document.Keywords ?? string.Empty, modified);
        if (updated == null)
            return false;

        // Uncompressed, as XMP is meant to be found by tools that do not parse PDF (§14.3.2).
        stream.ReplaceEncoding(updated, updated, filter: null);
        _document.InvalidateDerivedState(PdfDocumentDerivedStateScope.Metadata);
        return true;
    }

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
        foreach (var objNum in _document.ComputeReachableObjects())
        {
            PdfObject obj;
            try { obj = _document.GetObject(objNum); }
            catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex)) { continue; }
            if (obj is not PdfDictionary dict) continue;

            // A damaged file can reach a packet through another key only.
            if (dict is PdfStream packet && packet.GetNameOrNull("Type") == "Metadata" && seen.Add(objNum))
                yield return packet;

            var mdRef = dict.GetOptional("Metadata");
            if (mdRef == null) continue;
            if (mdRef is PdfReference r && !seen.Add(r.ObjectNum)) continue;
            if (_document.Resolve(mdRef) is PdfStream md) yield return md;
        }
    }

    /// <summary>
    /// Remove all document-level metadata and optionally embedded files.
    /// Clears the Info dictionary keys, removes catalog and object
    /// <c>/Metadata</c> packets, and optionally scrubs embedded files.
    /// </summary>
    internal void ScrubMetadata(bool scrubAttachments = true)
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
        if (_document.Info != null)
        {
            foreach (var key in _document.Info.Keys.Select(k => k.Value).ToList())
                _document.Info.Remove(key);
        }

        // Drop the XMP metadata stream from the catalog. The stream object
        // remains in the file until the next save rewrites the xref; the
        // catalog no longer points at it.
        _document.Catalog.Remove("Metadata");
        // #2657: a page, picture, form or font can have a packet of its own (§14.3.2).
        var dictionaries = Excise.Core.Redaction.RedactionFeatureStripper.ReachableDictionaries(_document);
        foreach (var (owner, key) in ObjectMetadata(dictionaries))
            owner.Remove(key);
        // One that something still reaches under another key loses its content. With the entries
        // gone only a stream typed as metadata can be one, so without any there is no second walk (#2670).
        if (dictionaries.Any(d => d is PdfStream && d.GetNameOrNull("Type") == "Metadata"))
            foreach (var packet in EnumerateMetadataStreams().Where(IsMetadataPacket).ToList())
                packet.ReplaceEncoding([], [], filter: null);
        _document.InvalidateDerivedState(PdfDocumentDerivedStateScope.Metadata);

        // Optionally scrub embedded files (portfolios, associated files).
        if (scrubAttachments)
            _document.ScrubEmbeddedFiles();
    }

    /// <summary>
    /// Each reachable <c>/Metadata</c> entry that holds an XMP packet, with its owner. A resource may be
    /// named "Metadata" too, so the stream has to be one.
    /// </summary>
    internal List<(PdfDictionary Owner, string Key)> ObjectMetadata() =>
        ObjectMetadata(Excise.Core.Redaction.RedactionFeatureStripper.ReachableDictionaries(_document));

    private List<(PdfDictionary Owner, string Key)> ObjectMetadata(List<PdfDictionary> dictionaries) =>
        dictionaries
            .Where(d => d.GetOptional("Metadata") is { } value && _document.Resolve(value) is PdfStream packet && IsMetadataPacket(packet))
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
    internal bool ScrubMetadataPreservingPdfAIdentity(
        bool scrubAttachments, string placeholderTitle = PdfUaIdentityXmp.PlaceholderTitle)
    {
        // Read BEFORE the strip — afterwards there is no packet to read.
        var identity = PdfAIdentityXmp.TryRead(_document);
        // #1586: the same move for a PDF/UA claim.
        var uaIdentity = PdfUaIdentityXmp.TryRead(_document);

        ScrubMetadata(scrubAttachments);

        // No identification, or one we could not validate: leave the document
        // as the wholesale strip left it. Emitting a claim excise could not read
        // back would be worse than withdrawing one.
        if (identity == null && uaIdentity == null) return false;

        PdfAIdentityXmp.Write(_document, identity, uaIdentity, placeholderTitle);

        // PDF/A-4 (ISO 19005-4 6.1.3, veraPDF PDFA-4): the Info key "shall not
        // be present ... unless there exists a PieceInfo entry", and an Info
        // dictionary that IS present "shall only contain a ModDate entry".
        if (identity != null && _document.Info is { Count: 0 })
        {
            _document.Trailer.Remove("Info");
            _document.Info = null;
            _document.InvalidateDerivedState(PdfDocumentDerivedStateScope.Metadata);
        }

        return true;
    }

    /// <summary>
    /// Selectively scrub Info-dict keys without touching XMP.
    /// </summary>
    internal void ScrubInfoKeys(params string[] keys)
    {
        if (_document.Info == null || keys == null) return;
        foreach (var k in keys) _document.Info.Remove(k);
        _document.InvalidateDerivedState(PdfDocumentDerivedStateScope.Metadata);
    }
}
