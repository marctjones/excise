using System.Text;
using Excise.Core.Parsing;
using Excise.Core.Primitives;
using Excise.Core.Encryption;

namespace Excise.Core.Document;

/// <summary>
/// The fully assembled inputs for one <see cref="PdfDocument"/>. The result
/// makes transfer of the single object store, and therefore source-stream
/// ownership, explicit at the document-construction boundary.
/// </summary>
internal sealed record PdfDocumentOpenResult(
    PdfDocumentObjectStore ObjectStore,
    PdfDictionary Trailer,
    PdfDictionary Catalog,
    PdfDictionary? Info,
    string Version,
    PdfPermissions Permissions,
    IReadOnlyList<string>? LoadWarnings = null,
    bool OffsetsRepaired = false);

/// <summary>
/// Composes the existing PDF header, xref, parser, and Standard security
/// implementations into one document-open lifecycle.
/// </summary>
/// <remarks>
/// This pipeline owns revision traversal, hybrid-xref precedence, trailer and
/// catalog validation, encryption negotiation, construction of the one
/// <see cref="PdfDocumentObjectStore"/>, and cleanup after a failed open. It is
/// orchestration only: <see cref="XRefParser"/>, <see cref="PdfParser"/>, and
/// <see cref="PdfStandardSecurityHandler"/> remain the authoritative
/// algorithms, and no second reader or document graph is introduced.
/// </remarks>
internal static class PdfDocumentOpenPipeline
{
    internal static PdfDocument Open(
        Stream stream,
        bool ownsStream,
        bool allowEncrypted,
        string? userPassword,
        DocumentChanges? changes = null)
    {
        PdfDocument? document = null;
        try
        {
            var opening = new Opening(stream, ReadVersion(stream), allowEncrypted, userPassword, changes);
            document = OpenWithItsOwnTable(opening);
            changes?.RestoreSaveActions(document);
            document.OwnsSource = ownsStream;
            return document;
        }
        catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex))
        {
            document?.Dispose();
            if (ownsStream)
                stream.Dispose();
            throw;
        }
    }

    /// <summary>What every attempt at one file starts from.</summary>
    private sealed record Opening(
        Stream Stream, string Version, bool AllowEncrypted, string? UserPassword, DocumentChanges? Changes);

    private sealed record FileTable(
        PdfDictionary Trailer,
        Dictionary<int, XRefEntry> XRef,
        IReadOnlyList<int>? RecoveredObjectStreams,
        bool OffsetsRepaired,
        List<string> Warnings);

    /// <summary>
    /// Opens the file by its own cross-reference table. When that leads to no page, the table is made again by
    /// scanning the file, and used if it leads to one. Last, the pages the scan finds are shown without a
    /// page tree.
    /// </summary>
    private static PdfDocument OpenWithItsOwnTable(Opening opening)
    {
        PdfDocument? asStated = null;
        PdfParseException? failure = null;
        FileTable? table = null;
        try
        {
            table = AssembleCrossReferences(opening.Stream);
            asStated = OpenWith(opening, table);
            if (LeadsToAPage(asStated))
                return asStated;
        }
        catch (PdfParseException ex) when (!ex.IsResourceGuard)
        {
            failure = ex;
        }

        PdfDocument? repaired = null;
        try
        {
            if (asStated == null && table != null)
            {
                // Its table may be right, and only the way to the catalog wrong.
                repaired = OpenRepaired(opening, table, findsLostCatalog: true);
                if (repaired != null && LeadsToAPage(repaired))
                    return repaired;
                repaired?.Dispose();
                repaired = null;
            }
            if (table?.RecoveredObjectStreams == null)
            {
                table = ScanForTable(opening.Stream);
                if (table != null)
                    repaired = OpenRepaired(opening, table);
            }
            if (repaired != null && LeadsToAPage(repaired))
            {
                asStated?.Dispose();
                return repaired;
            }
            // By the file's own table first: a scan also finds pages that an update deleted.
            if (asStated != null && PageCountOf(asStated) > 0)
            {
                repaired?.Dispose();
                return asStated;
            }
            if (table != null)
            {
                repaired?.Dispose();
                repaired = OpenWithoutPageTree(opening, table);
            }
        }
        catch (PdfParseException) when (failure != null || asStated != null)
        {
            // Told below as the file's own table has it.
        }

        if (repaired is { LoadedPages.Count: > 0 })
        {
            asStated?.Dispose();
            return repaired;
        }
        repaired?.Dispose();
        if (asStated != null && PageCountOf(asStated) == 0)
        {
            // Not shown as an empty document: a redaction would call it done.
            asStated.Dispose();
            throw new PdfParseException("None of the document's pages can be read.");
        }
        return asStated ?? throw failure!;
    }

    /// <summary>Null when the catalog isn't where the trailer says it is, or not found.</summary>
    private static PdfDocument? OpenRepaired(Opening opening, FileTable table, bool findsLostCatalog = false)
    {
        try
        {
            return OpenWith(opening, table, findsLostCatalog);
        }
        catch (PdfParseException ex) when (!ex.IsResourceGuard)
        {
            return null;
        }
    }

    /// <summary>Null when the document leads to no page tree, which its reader is told when it asks for a page.</summary>
    private static int? PageCountOf(PdfDocument document)
    {
        try
        {
            return document.PageCount;
        }
        catch (PdfParseException)
        {
            return null;
        }
    }

    private static PdfDocument OpenWith(Opening opening, FileTable table, bool findsLostCatalog = false)
    {
        var trailer = table.Trailer;
        var warnings = new List<string>(table.Warnings);
#pragma warning disable CA2000 // #2363: owned by the returned document; the catch below disposes it on failure
        var objectStore = new PdfDocumentObjectStore(opening.Stream, ownsStream: false, new Dictionary<int, XRefEntry>(table.XRef));
#pragma warning restore CA2000
        try
        {
            if (table.RecoveredObjectStreams == null)
                objectStore.FindObjectByScan = ObjectFinder(opening.Stream);
            var permissions = NegotiateEncryption(
                objectStore, trailer, opening.AllowEncrypted, opening.UserPassword);
            if (!trailer.ContainsKey("Encrypt"))
                objectStore.ReadLineEndsAsLineFeeds();
            if (table.RecoveredObjectStreams != null)
                warnings.AddRange(objectStore.AdoptRecoveredObjectStreams(table.RecoveredObjectStreams));
            // Before the catalog and /Info are looked up: they may be among the changed objects.
            opening.Changes?.RestoreObjects(objectStore, trailer);
            if (findsLostCatalog)
                FindLostCatalog(objectStore, trailer, warnings);
            var result = CompleteResult(objectStore, trailer, opening.Version, permissions) with
            {
                LoadWarnings = warnings,
                OffsetsRepaired = table.OffsetsRepaired,
            };
            return new PdfDocument(result);
        }
        catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex))
        {
            objectStore.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Whether the first branch of the page tree ends in something, without reading the rest of the tree. A
    /// document that says it has no pages is as it should be.
    /// </summary>
    private static bool LeadsToAPage(PdfDocument document)
    {
        var node = document.Catalog.GetOptional("Pages") is { } pages ? document.Resolve(pages) : null;
        for (var depth = 0; depth < MaxFirstBranchDepth; depth++)
        {
            if (node is not PdfDictionary dictionary || node is PdfStream)
                return false;
            if (document.Resolve(dictionary.GetOptional("Kids") ?? PdfNull.Instance) is not PdfArray kids)
                return depth > 0;
            if (kids.Count == 0)
                return true;
            node = kids.Select(document.Resolve).FirstOrDefault(kid => kid is PdfDictionary and not PdfStream);
        }
        return true;
    }

    private const int MaxFirstBranchDepth = 64;

    private static FileTable? ScanForTable(Stream stream)
    {
        using var xrefParser = new XRefParser(stream);
        if (!xrefParser.TryReconstructXRef(out var trailer, out var xref, out var objectStreams))
            return null;
        return new FileTable(trailer, xref, objectStreams, OffsetsRepaired: true,
            ["The cross-reference data is damaged: it leads to no page. Rebuilt it by scanning the file for objects; " +
             "content that was cut off or overwritten may be missing."]);
    }

    /// <summary>Where the file has an object that its table has wrong. The file is scanned once, when first asked.</summary>
    private static Func<int, XRefEntry?> ObjectFinder(Stream stream)
    {
        Dictionary<int, XRefEntry>? found = null;
        return number =>
        {
            if (found == null)
            {
                using var xrefParser = new XRefParser(stream);
                found = xrefParser.FindObjects();
            }
            return found.GetValueOrDefault(number);
        };
    }

    /// <summary>
    /// A document whose catalog or page tree is lost, with what the scan found: the root of the page tree if it
    /// is there, and otherwise the pages alone, which <see cref="PageCollection"/> then looks for.
    /// </summary>
    private static PdfDocument OpenWithoutPageTree(Opening opening, FileTable table)
    {
        var document = OpenWith(opening, table, findsLostCatalog: true);
        try
        {
            _ = document.Pages;
            return document;
        }
        catch (PdfParseException)
        {
            document.Dispose();
            throw;
        }
    }

    private static void FindLostCatalog(PdfDocumentObjectStore objectStore, PdfDictionary trailer, List<string> warnings)
    {
        if (trailer.GetReferenceOrNull("Root") is { } root && objectStore.GetObject(root) is PdfDictionary stated and not PdfStream
            && (stated.ContainsKey("Pages") || stated.GetDirectNameOrNull("Type") == "Catalog"))
        {
            return;
        }

        int? catalog = null, pageTree = null;
        foreach (var number in objectStore.SnapshotInUseObjectNumbers())
        {
            if (objectStore.GetObject(number, decodeLater: true) is not PdfDictionary found || found is PdfStream)
                continue;
            switch (found.GetDirectNameOrNull("Type"))
            {
                case "Catalog" when found.ContainsKey("Pages"):
                    catalog = number;
                    break;
                case "Pages" when found.ContainsKey("Kids") && !found.ContainsKey("Parent"):
                    pageTree = number;
                    break;
                case null when !trailer.ContainsKey("Encrypt") && found.ContainsKey("Filter") && found.ContainsKey("O") && found.ContainsKey("U"):
                    throw new PdfParseException(
                        "The document is encrypted, and the part of the file that says how to read it is missing.");
            }
        }

        if (catalog is { } number1)
        {
            trailer["Root"] = new PdfReference(number1, objectStore.GenerationOf(number1));
            if (warnings.Count == 0)
                warnings.Add("The file doesn't say where its document catalog is. Used the one found among its objects.");
            return;
        }

        var made = new PdfDictionary { ["Type"] = new PdfName("Catalog") };
        if (pageTree is { } number2)
            made["Pages"] = new PdfReference(number2, objectStore.GenerationOf(number2));
        trailer["Root"] = objectStore.AddIndirectObject(made);
        warnings.Add("The document catalog is missing, so bookmarks, form fields and document settings are lost.");
    }

    private static FileTable AssembleCrossReferences(Stream stream)
    {
        var warnings = new List<string>();
        using var xrefParser = new XRefParser(stream);
        var root = xrefParser.ParseRootXRef();
        if (root.Warning != null)
            warnings.Add(root.Warning);

        // A table rebuilt from an object scan already holds the newest
        // definition of every object it found. /Prev sections describe OLDER
        // revisions; filling gaps from them put a superseded page back (#2265).
        if (root.Reconstructed)
            return new FileTable(root.Trailer, new Dictionary<int, XRefEntry>(root.XRef), root.RecoveredObjectStreams, true, warnings);

        var trailer = root.Trailer;
        var fullXRef = new Dictionary<int, XRefEntry>(root.XRef);
        var currentTrailer = trailer;
        var parsedPreviousXRefs = new HashSet<long>();
        var parsedHybridXRefStreams = new HashSet<long>();

        // The root section may itself carry /XRefStm, so merge it before
        // walking /Prev rather than only inspecting older sections (#872).
        MergeHybridXRefStream(
            xrefParser, stream, trailer, fullXRef, parsedHybridXRefStreams, warnings);

        while (currentTrailer.GetReferenceOrNull("Prev") != null
               || currentTrailer.ContainsKey("Prev"))
        {
            var prevObj = currentTrailer.GetOptional("Prev");
            if (prevObj == null)
                break;

            // /Prev is a direct integer offset. A damaged link costs the
            // older revisions, not the otherwise readable document (#960).
            if (!prevObj.TryGetNumber(out var prevNumber))
            {
                warnings.Add(OlderRevisionsLost("a /Prev entry is not a byte offset"));
                break;
            }

            var prevXRef = (long)prevNumber;
            if (prevXRef < 0 || prevXRef >= stream.Length)
            {
                warnings.Add(OlderRevisionsLost($"/Prev {prevXRef} lies outside the {stream.Length}-byte file"));
                break;
            }

            // A /Prev cycle revisits a section already merged: nothing is lost.
            if (!parsedPreviousXRefs.Add(prevXRef))
                break;

            (PdfDictionary Trailer, Dictionary<int, XRefEntry> XRef) previous;
            try
            {
                previous = xrefParser.ParseDocumentXRef(prevXRef);
            }
            catch (Exception ex) when (IsRecoverableIncrementalXRefException(ex))
            {
                warnings.Add(OlderRevisionsLost($"the section at /Prev {prevXRef} is unreadable ({ex.Message})"));
                break;
            }

            // Newer entries remain authoritative; older revisions fill gaps.
            MergeMissingEntries(fullXRef, previous.XRef);
            MergeHybridXRefStream(
                xrefParser,
                stream,
                previous.Trailer,
                fullXRef,
                parsedHybridXRefStreams,
                warnings);
            currentTrailer = previous.Trailer;
        }

        RecoverUnreachableRoot(xrefParser, trailer, fullXRef, warnings);
        return new FileTable(trailer, fullXRef, null, xrefParser.OffsetsRepaired, warnings);
    }

    private static string OlderRevisionsLost(string why)
        => $"The cross-reference chain is damaged: {why}. Objects defined only in older revisions are missing.";

    /// <summary>
    /// Merge the cross-reference stream named by a classic trailer's
    /// <c>/XRefStm</c> (a hybrid-reference file, ISO 32000-1 §7.5.8.4).
    /// </summary>
    /// <remarks>
    /// The classic table is merged first and the stream fills gaps it cannot
    /// express. The stream's own <c>/Prev</c> is deliberately not followed:
    /// the containing classic trailer owns revision chaining.
    /// </remarks>
    private static void MergeHybridXRefStream(
        XRefParser xrefParser,
        Stream stream,
        PdfDictionary sectionTrailer,
        Dictionary<int, XRefEntry> fullXRef,
        HashSet<long> parsedHybridXRefStreams,
        List<string> warnings)
    {
        var xrefStmObj = sectionTrailer.GetOptional("XRefStm");
        if (xrefStmObj == null)
            return;

        long offset;
        try
        {
            offset = xrefStmObj.GetLong();
        }
        catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex))
        {
            warnings.Add(HybridSectionLost("its /XRefStm entry is not a byte offset"));
            return;
        }

        if (offset <= 0 || offset >= stream.Length)
        {
            warnings.Add(HybridSectionLost($"/XRefStm {offset} lies outside the {stream.Length}-byte file"));
            return;
        }

        if (!parsedHybridXRefStreams.Add(offset))
            return;

        Dictionary<int, XRefEntry> entries;
        try
        {
            entries = xrefParser.ParseDocumentXRef(offset).XRef;
        }
        catch (Exception ex) when (IsRecoverableIncrementalXRefException(ex))
        {
            // Best effort: a broken hybrid stream leaves the classic section
            // usable rather than making the entire open fail.
            warnings.Add(HybridSectionLost($"the stream at {offset} is unreadable ({ex.Message})"));
            return;
        }

        MergeMissingEntries(fullXRef, entries);
    }

    private static string HybridSectionLost(string why)
        => $"A hybrid cross-reference stream was skipped: {why}. Objects listed only there are missing.";

    private static void RecoverUnreachableRoot(
        XRefParser xrefParser,
        PdfDictionary trailer,
        Dictionary<int, XRefEntry> fullXRef,
        List<string> warnings)
    {
        // Reconstruction belongs after the complete /Prev walk. One healthy
        // incremental section may legitimately omit a catalog stored in an
        // older section, so only the assembled table can prove it missing.
        if (RootIsReachable(trailer, fullXRef)
            || !xrefParser.TryReconstructXRef(out var rebuiltTrailer, out var rebuiltXRef, out _))
        {
            return;
        }

        // Real xref entries, including FREE entries, stay authoritative.
        MergeMissingEntries(fullXRef, rebuiltXRef);
        warnings.Add(
            "The document catalog is not in the cross-reference table; objects missing from the table " +
            "were filled in by scanning the file.");

        if (!RootIsReachable(trailer, fullXRef)
            && rebuiltTrailer.GetOptional("Root") is { } rebuiltRoot
            && RootIsReachable(rebuiltTrailer, fullXRef))
        {
            trailer["Root"] = rebuiltRoot;
        }
    }

    private static void MergeMissingEntries(
        Dictionary<int, XRefEntry> target,
        Dictionary<int, XRefEntry> olderOrRecovered)
    {
        foreach (var (objectNumber, entry) in olderOrRecovered)
        {
            if (!target.ContainsKey(objectNumber))
                target[objectNumber] = entry;
        }
    }

    private static bool RootIsReachable(
        PdfDictionary trailer,
        Dictionary<int, XRefEntry> xref)
    {
        var rootRef = trailer.GetReferenceOrNull("Root");
        if (rootRef == null)
            return trailer.GetOptional("Root") is PdfDictionary;

        return xref.TryGetValue(rootRef.ObjectNum, out var entry) && entry.InUse;
    }

    private static PdfPermissions NegotiateEncryption(
        PdfDocumentObjectStore objectStore,
        PdfDictionary trailer,
        bool allowEncrypted,
        string? userPassword)
    {
        var permissions = PdfPermissions.AllAllowed;
        if (!trailer.ContainsKey("Encrypt"))
            return permissions;

        try
        {
            var encryptObj = trailer.GetOptional("Encrypt");
            var encryptRef = encryptObj as PdfReference;
            if (encryptRef != null)
                encryptObj = objectStore.GetObject(encryptRef);

            if (encryptObj is PdfNull)
            {
                // §7.3.9: a null entry is an absent entry. A direct /Encrypt null
                // never reaches the trailer (the dictionary drops it); a reference
                // to an object the file declares null is the same file (#1850).
                if (encryptRef != null && objectStore.IsDeclaredNull(encryptRef))
                {
                    trailer.Remove("Encrypt");
                    return permissions;
                }

                // A missing or unparseable object resolves to null too. Opening
                // without a handler would hand ciphertext to every reader (#1828).
                throw new PdfEncryptionNotSupportedException(
                    "The /Encrypt dictionary is missing or unreadable, so this document cannot be decrypted.");
            }

            if (encryptObj is not PdfDictionary encryptDict)
                throw new PdfParseException("/Encrypt is not a dictionary");

            // /P is plain policy metadata and is available even if a handler
            // cannot be built (#642).
            permissions = ReadPermissions(encryptDict);

            try
            {
                objectStore.SecurityHandler = PdfStandardSecurityHandler.Build(
                    encryptDict, FirstId(trailer, encryptDict), userPassword);
            }
            catch (Exception ex) when (ex is PdfEncryptionNotSupportedException or PdfParseException
                                       && UsesIdentityCryptFiltersForDocumentContent(encryptDict))
            {
                // PDF 2.0 can encrypt embedded files only, while document strings and streams use /Identity
                // (#1167). The document is readable without the password.
                objectStore.LockedMethods = CryptMethods.Read(encryptDict, encryptDict.GetDirectInt("V", 0));
            }
        }
        catch (PdfEncryptionNotSupportedException) when (allowEncrypted)
        {
            // Inspection-only: callers explicitly accept ciphertext.
        }

        return permissions;
    }

    private static byte[] FirstId(PdfDictionary trailer, PdfDictionary encryptDict)
    {
        // /ID must be direct because it is needed before a handler
        // exists to decrypt indirect objects.
        var idArray = trailer.GetDirectArrayOrNull("ID");
        if (idArray is { Count: > 0 } && idArray[0] is PdfString firstId)
            return firstId.Bytes;
        if (UsesDocumentIdInKeyDerivation(encryptDict))
            throw new PdfParseException("/ID array missing or empty");
        // R5/R6 (/V 5) derive the key from the password and /U /UE
        // only (ISO 32000-2 §7.6.4.3.3, Algorithm 2.A); /ID is unused,
        // so a file without one is still valid (#2248).
        return [];
    }

    /// <summary>
    /// True when the standard handler mixes the trailer <c>/ID</c> into key
    /// derivation: R2-R4 (Algorithm 2). R5/R6 (<c>/V 5</c>, AES-256) do not.
    /// Mirrors the <c>V == 5</c> dispatch in <c>PdfStandardSecurityHandler.Build</c>.
    /// </summary>
    private static bool UsesDocumentIdInKeyDerivation(PdfDictionary encryptDict)
    {
        // A /V or /R that is no number is refused by Build, with a reason.
        return encryptDict.GetDirectInt("V", 0) != 5 && encryptDict.GetDirectInt("R", 0) < 5;
    }

    private static PdfDocumentOpenResult CompleteResult(
        PdfDocumentObjectStore objectStore,
        PdfDictionary trailer,
        string version,
        PdfPermissions permissions)
    {
        // A hostile or truncated trailer fails with a typed parse error, not a
        // raw missing-key/cast exception (#352).
        var catalogReference = trailer.GetReferenceOrNull("Root")
            ?? throw new PdfParseException("Trailer has no valid /Root reference");
        var catalog = objectStore.GetObject(catalogReference) as PdfDictionary
            ?? throw new PdfParseException("Could not load document catalog");

        PdfDictionary? info = null;
        var infoReference = trailer.GetReferenceOrNull("Info");
        if (infoReference != null)
        {
            try
            {
                info = objectStore.GetObject(infoReference) as PdfDictionary;
            }
            catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex))
            {
                info = null;
            }
        }

        return new PdfDocumentOpenResult(
            objectStore, trailer, catalog, info, EffectiveVersion(version, catalog), permissions);
    }

    /// <summary>
    /// The document version §7.5.5 says applies: the catalog's <c>/Version</c>
    /// when it is present and LATER than the header, otherwise the header
    /// (#1533).
    /// </summary>
    /// <remarks>
    /// <para>The catalog entry exists precisely so an incremental update can
    /// raise a file's version without rewriting byte 0. Reading the header
    /// alone made <c>PdfDocument.Version</c> understate such a file, and
    /// exactly one behaviour gate consumes it —
    /// <c>PdfDocumentWriter.ShouldUseCompressedObjects</c> via
    /// <c>VersionAtLeast(…, 1, 5)</c> — so a 1.7 document with a 1.4 header was
    /// denied object streams it was entitled to use.</para>
    /// <para>⚠️ Only an override that RAISES the version is honoured. §7.5.5
    /// gives the catalog precedence outright, but a catalog claiming a version
    /// LOWER than the header would let a malformed file talk excise out of a
    /// capability the header already promised, and every consumer here is a
    /// capability gate. Taking the maximum keeps the spec's purpose — letting
    /// an update raise the version — without that.</para>
    /// </remarks>
    private static string EffectiveVersion(string headerVersion, PdfDictionary catalog)
    {
        if (catalog.GetOptional("Version") is not PdfName declared)
            return headerVersion;

        var catalogVersion = declared.Value;
        if (!IsValidPdfVersion(catalogVersion))
            return headerVersion;

        return string.CompareOrdinal(catalogVersion, headerVersion) > 0
            ? catalogVersion
            : headerVersion;
    }

    /// <summary>
    /// Decode <c>/P</c> from the encryption dictionary. Malformed or missing
    /// advisory permission metadata fails open to all-allowed.
    /// </summary>
    private static PdfPermissions ReadPermissions(PdfDictionary encryptDict)
    {
        try
        {
            var value = encryptDict.GetOptional("P");
            if (value is PdfInteger or PdfReal)
                return new PdfPermissions(value.GetLong());
        }
        catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex))
        {
            // Fall through to the compatibility default.
        }

        return PdfPermissions.AllAllowed;
    }

    private static bool UsesIdentityCryptFiltersForDocumentContent(PdfDictionary encryptDict)
        => string.Equals(
               encryptDict.GetDirectNameOrNull("StmF"), "Identity", StringComparison.Ordinal)
           && string.Equals(
               encryptDict.GetDirectNameOrNull("StrF"), "Identity", StringComparison.Ordinal);

    private static bool IsRecoverableIncrementalXRefException(Exception ex)
        => ex is PdfParseException or FormatException or OverflowException or KeyNotFoundException;

    private static string ReadVersion(Stream stream)
    {
        stream.Position = 0;
        var buffer = new byte[Math.Min(1024, Math.Max(20, (int)Math.Min(stream.Length, 1024)))];
        var read = stream.Read(buffer, 0, buffer.Length);

        var header = Encoding.ASCII.GetString(buffer, 0, read);
        var headerStart = header.IndexOf("%PDF-", StringComparison.Ordinal);
        if (headerStart < 0)
            return "0.0";

        var end = headerStart + 5;
        while (end < header.Length && (char.IsDigit(header[end]) || header[end] == '.'))
            end++;

        var version = header.Substring(headerStart + 5, end - (headerStart + 5));
        return IsValidPdfVersion(version) ? version : "0.0";
    }

    private static bool IsValidPdfVersion(string version)
        => version.Length == 3
           && version[1] == '.'
           && char.IsDigit(version[0])
           && char.IsDigit(version[2]);
}
