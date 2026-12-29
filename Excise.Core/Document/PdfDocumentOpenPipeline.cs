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
        PdfDocumentObjectStore? objectStore = null;
        try
        {
            var version = ReadVersion(stream);
            var warnings = new List<string>();
            var (trailer, xref, recoveredObjectStreams, offsetsRepaired) = AssembleCrossReferences(stream, warnings);
#pragma warning disable CA2000 // #2363: owned by the returned document; the catch below disposes it on failure
            objectStore = new PdfDocumentObjectStore(stream, ownsStream, xref);
#pragma warning restore CA2000
            var permissions = NegotiateEncryption(
                objectStore, trailer, allowEncrypted, userPassword);
            if (!trailer.ContainsKey("Encrypt"))
                objectStore.ReadLineEndsAsLineFeeds();
            if (recoveredObjectStreams != null)
                warnings.AddRange(objectStore.AdoptRecoveredObjectStreams(recoveredObjectStreams));
            // Before the catalog and /Info are looked up: they may be among the changed objects.
            changes?.RestoreObjects(objectStore, trailer);
            var result = CompleteResult(objectStore, trailer, version, permissions) with
            {
                LoadWarnings = warnings,
                OffsetsRepaired = offsetsRepaired,
            };
#pragma warning disable CA2000 // #2363: returned; on failure the catch below disposes the store it owns
            var document = new PdfDocument(result);
#pragma warning restore CA2000
            changes?.RestoreSaveActions(document);
            return document;
        }
        catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex))
        {
            // Before store construction the pipeline still owns the raw
            // stream. Afterwards disposal flows through the one store owner.
            if (objectStore != null)
                objectStore.Dispose();
            else if (ownsStream)
                stream.Dispose();
            throw;
        }
    }

    private static (PdfDictionary Trailer, Dictionary<int, XRefEntry> XRef, IReadOnlyList<int>? RecoveredObjectStreams, bool OffsetsRepaired)
        AssembleCrossReferences(Stream stream, List<string> warnings)
    {
        using var xrefParser = new XRefParser(stream);
        var root = xrefParser.ParseRootXRef();
        if (root.Warning != null)
            warnings.Add(root.Warning);

        // A table rebuilt from an object scan already holds the newest
        // definition of every object it found. /Prev sections describe OLDER
        // revisions; filling gaps from them put a superseded page back (#2265).
        if (root.Reconstructed)
            return (root.Trailer, new Dictionary<int, XRefEntry>(root.XRef), root.RecoveredObjectStreams, true);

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
        return (trailer, fullXRef, null, xrefParser.OffsetsRepaired);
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
            || !xrefParser.TryReconstructXRef(out var rebuiltTrailer, out var rebuiltXRef))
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
