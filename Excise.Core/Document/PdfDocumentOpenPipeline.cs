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
    PdfPermissions Permissions);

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
        string? userPassword)
    {
        PdfDocumentObjectStore? objectStore = null;
        try
        {
            var version = ReadVersion(stream);
            var (trailer, xref) = AssembleCrossReferences(stream);
            objectStore = new PdfDocumentObjectStore(stream, ownsStream, xref);
            var permissions = NegotiateEncryption(
                objectStore, trailer, allowEncrypted, userPassword);
            var result = CompleteResult(objectStore, trailer, version, permissions);
            return new PdfDocument(result);
        }
        catch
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

    private static (PdfDictionary Trailer, Dictionary<int, XRefEntry> XRef)
        AssembleCrossReferences(Stream stream)
    {
        using var xrefParser = new XRefParser(stream);
        var (trailer, xref) = xrefParser.ParseRootXRef();
        var fullXRef = new Dictionary<int, XRefEntry>(xref);
        var currentTrailer = trailer;
        var parsedPreviousXRefs = new HashSet<long>();
        var parsedHybridXRefStreams = new HashSet<long>();

        // The root section may itself carry /XRefStm, so merge it before
        // walking /Prev rather than only inspecting older sections (#872).
        MergeHybridXRefStream(
            xrefParser, stream, trailer, fullXRef, parsedHybridXRefStreams);

        while (currentTrailer.GetReferenceOrNull("Prev") != null
               || currentTrailer.ContainsKey("Prev"))
        {
            var prevObj = currentTrailer.GetOptional("Prev");
            if (prevObj == null)
                break;

            // /Prev is a direct integer offset. A damaged link costs the
            // older revisions, not the otherwise readable document (#960).
            if (!prevObj.TryGetNumber(out var prevNumber))
                break;

            var prevXRef = (long)prevNumber;
            if (prevXRef < 0
                || prevXRef >= stream.Length
                || !parsedPreviousXRefs.Add(prevXRef))
            {
                break;
            }

            (PdfDictionary Trailer, Dictionary<int, XRefEntry> XRef) previous;
            try
            {
                previous = xrefParser.ParseDocumentXRef(prevXRef);
            }
            catch (Exception ex) when (IsRecoverableIncrementalXRefException(ex))
            {
                break;
            }

            // Newer entries remain authoritative; older revisions fill gaps.
            MergeMissingEntries(fullXRef, previous.XRef);
            MergeHybridXRefStream(
                xrefParser,
                stream,
                previous.Trailer,
                fullXRef,
                parsedHybridXRefStreams);
            currentTrailer = previous.Trailer;
        }

        RecoverUnreachableRoot(xrefParser, trailer, fullXRef);
        return (trailer, fullXRef);
    }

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
        HashSet<long> parsedHybridXRefStreams)
    {
        var xrefStmObj = sectionTrailer.GetOptional("XRefStm");
        if (xrefStmObj == null)
            return;

        long offset;
        try
        {
            offset = xrefStmObj.GetLong();
        }
        catch
        {
            return;
        }

        if (offset <= 0
            || offset >= stream.Length
            || !parsedHybridXRefStreams.Add(offset))
        {
            return;
        }

        Dictionary<int, XRefEntry> entries;
        try
        {
            entries = xrefParser.ParseDocumentXRef(offset).XRef;
        }
        catch (Exception ex) when (IsRecoverableIncrementalXRefException(ex))
        {
            // Best effort: a broken hybrid stream leaves the classic section
            // usable rather than making the entire open fail.
            return;
        }

        MergeMissingEntries(fullXRef, entries);
    }

    private static void RecoverUnreachableRoot(
        XRefParser xrefParser,
        PdfDictionary trailer,
        Dictionary<int, XRefEntry> fullXRef)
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

            // PDF 2.0 can encrypt embedded files only while document strings
            // and streams explicitly use /Identity (#1167).
            if (!UsesIdentityCryptFiltersForDocumentContent(encryptDict))
            {
                // /ID must be direct because it is needed before a handler
                // exists to decrypt indirect objects.
                var idArray = trailer.GetDirectArrayOrNull("ID");
                byte[] firstIdBytes;
                if (idArray is { Count: > 0 } && idArray[0] is PdfString firstId)
                {
                    firstIdBytes = firstId.Bytes;
                }
                else if (UsesDocumentIdInKeyDerivation(encryptDict))
                {
                    throw new PdfParseException("/ID array missing or empty");
                }
                else
                {
                    // R5/R6 (/V 5) derive the key from the password and /U /UE
                    // only (ISO 32000-2 §7.6.4.3.3, Algorithm 2.A); /ID is unused,
                    // so a file without one is still valid (#2248).
                    firstIdBytes = [];
                }

                objectStore.SecurityHandler = PdfStandardSecurityHandler.Build(
                    encryptDict, firstIdBytes, userPassword);
            }
        }
        catch (PdfEncryptionNotSupportedException) when (allowEncrypted)
        {
            // Inspection-only: callers explicitly accept ciphertext.
        }

        return permissions;
    }

    /// <summary>
    /// True when the standard handler mixes the trailer <c>/ID</c> into key
    /// derivation: R2-R4 (Algorithm 2). R5/R6 (<c>/V 5</c>, AES-256) do not.
    /// Mirrors the <c>V == 5</c> dispatch in <c>PdfStandardSecurityHandler.Build</c>.
    /// </summary>
    private static bool UsesDocumentIdInKeyDerivation(PdfDictionary encryptDict)
    {
        if (encryptDict.ContainsKey("V") && encryptDict.GetInt("V") == 5) return false;
        return !(encryptDict.ContainsKey("R") && encryptDict.GetInt("R") >= 5);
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
            catch (Exception ex) when (ex is not OutOfMemoryException)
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
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // Fall through to the compatibility default.
        }

        return PdfPermissions.AllAllowed;
    }

    private static bool UsesIdentityCryptFiltersForDocumentContent(PdfDictionary encryptDict)
        => string.Equals(
               encryptDict.GetNameOrNull("StmF"), "Identity", StringComparison.Ordinal)
           && string.Equals(
               encryptDict.GetNameOrNull("StrF"), "Identity", StringComparison.Ordinal);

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
