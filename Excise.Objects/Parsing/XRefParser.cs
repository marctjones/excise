using System.Buffers;
using System.Globalization;
using System.Text.RegularExpressions;
using System.Text;
using Excise.Objects.Filters;
using Excise.Objects.Primitives;

namespace Excise.Objects.Parsing;

/// <summary>
/// Parser for PDF cross-reference tables and streams.
/// ISO 32000-2:2020 Section 7.5.
/// </summary>
internal sealed class XRefParser : IDisposable
{
    private readonly Stream _stream;
    private readonly PdfLexer _lexer;
    private const int XRefRepairTailSearchSize = 1024 * 1024;
    private const int XRefNearbyOffsetRepairWindow = 128;
    private const long XRefReconstructionSizeLimit = 256L * 1024 * 1024;
    /// <summary>
    /// Matches an indirect object header at the start of a line.
    /// </summary>
    /// <remarks>
    /// The anchor is <c>(?&lt;![^\r\n])</c> — "at the start of input, or directly
    /// after a CR or an LF" — and NOT <c>(?m)^</c>.
    ///
    /// .NET's multiline <c>^</c> matches only at the start of input and after
    /// <b>\n</b>. It never matches after a lone <b>\r</b>. Classic Mac-style
    /// CR-only line endings are still emitted by real producers, and on such a
    /// file this regex found essentially nothing: on pdfium's
    /// linearized_bug_1055.pdf (143 lone CRs, 51 CRLFs) it matched
    /// <b>1 of 37</b> object headers.
    ///
    /// This regex is the sole engine behind BOTH xref reconstruction and
    /// offset repair, so the failure was silent and total in exactly the case
    /// those exist for. linearized_bug_1055's xref is 5 bytes early on nearly
    /// every entry (claims 1804 for object 36, which really starts at 1809 —
    /// the offsets land on the "d" of the preceding "endobj"), and
    /// RepairInvalidUncompressedXRefOffsets DID detect that and call the
    /// scanner. The scanner then patched nothing, because it could not see the
    /// headers. Found by root-causing #884; the initial hypothesis — that the
    /// repair path was never reached — was wrong.
    /// </remarks>
    // The pattern, kept as the specification of FindIndirectObjectHeaders:
    // (?<![^\r\n])[\t\n\f\r ]*(\d{1,10})[\t\n\f\r ]+(\d{1,5})[\t\n\f\r ]+obj\b
    //
    // It was a Regex until #2265. A backtracking engine restarts the leading
    // whitespace run at every line break inside it, so a run of n newlines cost
    // O(n²): 60 KB of newlines after %%EOF took 4.3 s to open once every open
    // scanned the tail. The hand scanner below visits each byte a bounded
    // number of times.
    private readonly record struct ObjectHeader(int NumberIndex, string Number, string Generation, int End);

    private static List<ObjectHeader> FindIndirectObjectHeaders(string content, bool firstOnly = false)
    {
        var headers = new List<ObjectHeader>();
        var atLineStart = true;
        var i = 0;
        while (i < content.Length)
        {
            var c = content[i];
            if (IsHeaderWhitespace(c))
            {
                if (c is '\r' or '\n')
                    atLineStart = true;
                i++;
                continue;
            }

            if (atLineStart && TryMatchObjectHeader(content, i, out var header))
            {
                headers.Add(header);
                if (firstOnly)
                    break;
                i = header.End;
            }
            else
            {
                i++;
            }

            // A file that lost its line ends on the way has "endobj74 0 obj".
            atLineStart = c == 'j' && i >= 6 && string.CompareOrdinal(content, i - 6, "endobj", 0, 6) == 0;
        }

        return headers;
    }

    private static bool TryMatchObjectHeader(string content, int start, out ObjectHeader header)
    {
        header = default;
        var pos = start;
        if (!TakeDigits(content, ref pos, 10))
            return false;
        var numberEnd = pos;
        if (!TakeHeaderWhitespace(content, ref pos))
            return false;
        var generationStart = pos;
        if (!TakeDigits(content, ref pos, 5))
            return false;
        var generationEnd = pos;
        if (!TakeHeaderWhitespace(content, ref pos))
            return false;
        if (string.CompareOrdinal(content, pos, "obj", 0, 3) != 0)
            return false;
        pos += 3;
        if (pos < content.Length && (char.IsLetterOrDigit(content[pos]) || content[pos] == '_'))
            return false;

        header = new ObjectHeader(
            start,
            content[start..numberEnd],
            content[generationStart..generationEnd],
            pos);
        return true;
    }

    /// <summary>1..<paramref name="max"/> ASCII digits, followed by whitespace (a longer run fails).</summary>
    private static bool TakeDigits(string content, ref int pos, int max)
    {
        var start = pos;
        while (pos < content.Length && content[pos] is >= '0' and <= '9')
            pos++;
        var length = pos - start;
        return length >= 1 && length <= max && pos < content.Length && IsHeaderWhitespace(content[pos]);
    }

    private static bool TakeHeaderWhitespace(string content, ref int pos)
    {
        var start = pos;
        while (pos < content.Length && IsHeaderWhitespace(content[pos]))
            pos++;
        return pos > start;
    }

    private static bool IsHeaderWhitespace(char c) => c is '\t' or '\n' or '\f' or '\r' or ' ';

    /// <summary>An offset in the file was wrong and another one was used instead.</summary>
    internal bool OffsetsRepaired { get; private set; }

    /// <summary>
    /// Creates a new XRef parser for the specified stream.
    /// </summary>
    public XRefParser(Stream stream)
    {
        _stream = stream ?? throw new ArgumentNullException(nameof(stream));
        _lexer = new PdfLexer(stream, ownsStream: false);
    }

    /// <summary>
    /// Disposes the lexer only. The lexer is built with <c>ownsStream: false</c>, so this
    /// never closes the caller's stream (#2165).
    /// </summary>
    public void Dispose() => _lexer.Dispose();

    /// <summary>
    /// Find the startxref position by scanning from the end of file.
    /// </summary>
    public long FindStartXRef() => FindStartXRef(out _);

    private static readonly SearchValues<byte> Padding = SearchValues.Create("\0\t\n\f\r "u8);

    /// <summary>The file's length without the blanks and zeros that a failed copy leaves after its end.</summary>
    private long LengthWithoutPadding()
    {
        var buffer = new byte[64 * 1024];
        for (var end = _stream.Length; end > 0;)
        {
            var start = Math.Max(0, end - buffer.Length);
            var piece = buffer.AsSpan(0, (int)(end - start));
            _stream.Position = start;
            _stream.ReadExactly(piece);
            var last = piece.LastIndexOfAnyExcept(Padding);
            if (last >= 0)
                return start + last + 1;
            end = start;
        }
        return _stream.Length;
    }

    /// <summary>
    /// Find the startxref position, also returning the absolute byte position
    /// of the <c>startxref</c> keyword itself.
    /// </summary>
    private long FindStartXRef(out long keywordPosition)
    {
        // ISO 32000 expects startxref near EOF, but real files sometimes
        // append signatures, logs, or transport garbage after %%EOF. Search a
        // bounded tail window so those files can still open without turning
        // this into an unbounded full-file scan.
        const int searchSize = 64 * 1024;
        long searchStart = Math.Max(0, LengthWithoutPadding() - searchSize);

        // Search for "startxref" backwards
        string content = Encoding.ASCII.GetString(ReadFrom(searchStart, searchSize));
        int idx = content.LastIndexOf("startxref", StringComparison.Ordinal);

        if (idx < 0)
            throw new PdfParseException("Could not find startxref");

        keywordPosition = searchStart + idx;

        // Parse the position after "startxref"
        int pos = idx + 9; // Length of "startxref"

        // Skip whitespace
        while (pos < content.Length && char.IsWhiteSpace(content[pos]))
            pos++;

        // Read the number
        var sb = new StringBuilder();
        while (pos < content.Length && char.IsDigit(content[pos]))
        {
            sb.Append(content[pos]);
            pos++;
        }

        if (sb.Length == 0)
            throw new PdfParseException("Invalid startxref value");

        return long.Parse(sb.ToString(), CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// Parse the document's root xref section, falling back to conservative
    /// repair paths only after the standards-compliant startxref path fails
    /// or is proven stale.
    /// </summary>
    /// <remarks>
    /// <para>#2265: a section found from the file's tail is only trusted when no
    /// indirect object follows it. When the newest revision's tail is damaged
    /// (truncated, or its <c>startxref</c> overwritten), the last READABLE
    /// <c>startxref</c> or <c>xref</c> belongs to an earlier revision. It parses
    /// cleanly, so excise used to open that older revision without a word and
    /// drop every object the lost update added or changed: four annotations
    /// and a CropBox on the issue's files. ISO 32000-2 §7.5.6 places an update's
    /// objects before its own section, so objects after the section in use are
    /// the proof that a newer section existed. Such files are rebuilt from an
    /// object scan in which the last definition in the file wins, as MuPDF's
    /// repair does.</para>
    /// </remarks>
    internal RootXRefResult ParseRootXRef()
    {
        PdfParseException? primaryFailure = null;
        string rebuildReason;
        (PdfDictionary Trailer, Dictionary<int, XRefEntry> XRef)? staleRevision = null;

        try
        {
            var startXRef = FindStartXRef(out var keywordPosition);
            var parsed = ParseXRef(startXRef);
            RepairInvalidUncompressedXRefOffsets(parsed.XRef);
            if (!HasIndirectObjectHeaderAfter(keywordPosition))
                return new RootXRefResult(parsed.Trailer, parsed.XRef);

            // #2745: an object stuck on after %%EOF, with no newer table of its own, is not an
            // update. MuPDF, Poppler, PDFium and Ghostscript ignore it. Rebuild only when a
            // later cross-reference section was started and then lost (#2265).
            // Search after this startxref, not at it: the keyword itself is not a later table.
            if (!HasSignOfLaterCrossReferenceAfter(keywordPosition + "startxref".Length))
                return new RootXRefResult(
                    parsed.Trailer,
                    parsed.XRef,
                    Warning: "Objects after the end of this file were ignored.");

            staleRevision = parsed;
            rebuildReason =
                $"indirect objects follow the last startxref (byte {keywordPosition}), so the newest " +
                "revision's cross-reference section is missing";
        }
        catch (Exception ex) when (IsRecoverableXRefParseException(ex))
        {
            primaryFailure = WrapXRefParseException(ex);
            rebuildReason = $"startxref does not lead to a readable cross-reference section ({primaryFailure.Message})";
        }

        if (primaryFailure != null
            && TryFindLastTraditionalXRef(out var xrefPosition)
            && !HasIndirectObjectHeaderAfter(xrefPosition))
        {
            try
            {
                var repaired = ParseXRef(xrefPosition);
                RepairUncompressedXRefOffsets(repaired.XRef);
                return new RootXRefResult(
                    repaired.Trailer,
                    repaired.XRef,
                    Warning: $"The cross-reference data is damaged: {rebuildReason}. " +
                             $"Used the last cross-reference section in the file (byte {xrefPosition}).");
            }
            catch (Exception ex) when (IsRecoverableXRefParseException(ex))
            {
                primaryFailure = WrapXRefParseException(ex);
            }
        }

        try
        {
            var rebuilt = ReconstructXRefFromIndirectObjects();
            return new RootXRefResult(
                rebuilt.Trailer,
                rebuilt.XRef,
                Warning: $"The cross-reference data is damaged: {rebuildReason}. " +
                         "Rebuilt it by scanning the file for objects; content that was cut off or " +
                         "overwritten may be missing.",
                RecoveredObjectStreams: rebuilt.ObjectStreams);
        }
        catch (PdfParseException ex)
        {
            if (staleRevision is { } stale)
            {
                return new RootXRefResult(
                    stale.Trailer,
                    stale.XRef,
                    Warning: $"The cross-reference data is damaged: {rebuildReason}, and the file could " +
                             $"not be rebuilt ({ex.Message}). Opened an earlier revision; later changes are missing.");
            }

            throw new PdfParseException(
                $"Could not recover PDF cross-reference data: {ex.Message}",
                primaryFailure ?? ex);
        }
    }

    /// <summary>
    /// True when an indirect object header starts after <paramref name="position"/>.
    /// Trailing bytes that are not object headers (signatures, logs, transport
    /// padding after <c>%%EOF</c>) do not count: those files must keep opening.
    /// </summary>
    private bool HasIndirectObjectHeaderAfter(long position)
    {
        var buffer = ReadFrom(position, XRefRepairTailSearchSize);
        return FindIndirectObjectHeaders(Encoding.Latin1.GetString(buffer), firstOnly: true).Count > 0;
    }

    /// <summary>
    /// True when a cross-reference section or its <c>startxref</c> starts after
    /// <paramref name="position"/>, or an object stream does. That is the mark of an update whose
    /// table was lost (#2265), as against an object added after a complete file (#2745). An object
    /// stream counts because only a cross-reference stream can point into one (ISO 32000-2 §7.5.7):
    /// a file cut off just before that stream has no other sign of it.
    /// </summary>
    private bool HasSignOfLaterCrossReferenceAfter(long position)
    {
        var buffer = ReadFrom(position, XRefRepairTailSearchSize);
        for (var i = 0; i < buffer.Length; i++)
        {
            if (MatchesKeyword(buffer, i, "startxref"u8)
                && IsPdfTokenBoundary(buffer, i - 1) && IsPdfTokenBoundary(buffer, i + 9))
                return true;
            if (MatchesKeyword(buffer, i, "xref"u8)
                && IsPdfTokenBoundary(buffer, i - 1) && IsPdfTokenBoundary(buffer, i + 4)
                && (i < 5 || !MatchesKeyword(buffer, i - 5, "start"u8)))
                return true;
            if ((MatchesKeyword(buffer, i, "/ObjStm"u8) && IsPdfTokenBoundary(buffer, i + 7))
                || (MatchesKeyword(buffer, i, "/XRef"u8) && IsPdfTokenBoundary(buffer, i + 5)))
                return true;
        }

        return false;
    }

    /// <summary>
    /// The bytes from <paramref name="position"/> on, <paramref name="most"/> at the most. Empty when
    /// it is outside the file.
    /// </summary>
    private byte[] ReadFrom(long position, int most)
    {
        if (position < 0 || position >= _stream.Length)
            return [];

        var buffer = new byte[Math.Min(_stream.Length - position, most)];
        _stream.Position = position;
        var read = _stream.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream: false);
        return read == buffer.Length ? buffer : buffer[..read];
    }

    /// <summary>
    /// Parse the cross-reference section at the specified position.
    /// Returns the trailer dictionary and populates the xref table.
    /// </summary>
    public (PdfDictionary Trailer, Dictionary<int, XRefEntry> XRef) ParseXRef(long position)
    {
        _lexer.Seek(position);

        var token = _lexer.NextToken();

        if (token.IsKeyword("xref"))
        {
            // Traditional xref table
            return ParseTraditionalXRef();
        }
        else if (token.Type == PdfTokenType.Integer)
        {
            // XRef stream (PDF 1.5+)
            try
            {
                _lexer.Seek(position);
                return ParseXRefStream();
            }
            catch (Exception ex) when (IsRecoverableXRefParseException(ex))
            {
                if (TryFindNearbyTraditionalXRef(position, out var repairedPosition))
                {
                    _lexer.Seek(repairedPosition);
                    token = _lexer.NextToken();
                    if (token.IsKeyword("xref"))
                        return ParseTraditionalXRef();
                }

                throw;
            }
        }
        else
        {
            if (TryFindNearbyTraditionalXRef(position, out var repairedPosition))
            {
                _lexer.Seek(repairedPosition);
                token = _lexer.NextToken();
                if (token.IsKeyword("xref"))
                    return ParseTraditionalXRef();
            }

            throw new PdfParseException($"Expected 'xref' or xref stream at position {position}, got {token.Value}");
        }
    }

    internal (PdfDictionary Trailer, Dictionary<int, XRefEntry> XRef) ParseDocumentXRef(long position)
    {
        var parsed = ParseXRef(position);
        RepairInvalidUncompressedXRefOffsets(parsed.XRef);
        return parsed;
    }

    private bool TryFindLastTraditionalXRef(out long position)
    {
        position = 0;
        var fileSize = _stream.Length;
        var searchSize = (int)Math.Min(XRefRepairTailSearchSize, fileSize);
        var searchStart = fileSize - searchSize;
        var buffer = new byte[searchSize];

        _stream.Position = searchStart;
        var bytesRead = _stream.Read(buffer, 0, buffer.Length);

        for (var i = bytesRead - 4; i >= 0; i--)
        {
            if (!MatchesKeyword(buffer, i, "xref"u8))
                continue;

            if (!IsPdfTokenBoundary(buffer, i - 1) || !IsPdfTokenBoundary(buffer, i + 4))
                continue;

            position = searchStart + i;
            return true;
        }

        return false;
    }

    /// <summary>
    /// Locate a traditional <c>xref</c> keyword near a stated offset that does
    /// not land on one.
    /// </summary>
    /// <remarks>
    /// The window spans <see cref="XRefNearbyOffsetRepairWindow"/> bytes on
    /// BOTH sides of <paramref name="position"/>, nearest match first.
    ///
    /// It searched only BACKWARDS until #1382, and the forward half is the one
    /// that was needed. pdfium's <c>bug_602650.pdf</c> states every section
    /// offset 4 bytes early — they land on the <c>obj</c> tail of the preceding
    /// <c>endobj</c>, with the keyword just AHEAD ("obj\nxref"). The root
    /// section survived that only by accident: its failure fell through to
    /// <see cref="TryFindLastTraditionalXRef"/>, which rescans the file tail.
    /// A <c>/Prev</c> section gets no such fallback — <see cref="ParseDocumentXRef"/>
    /// simply threw, the open pipeline caught it and dropped the older revision,
    /// and with it objects 1-3 of that file. The page's <c>/Contents 3 0 R</c>
    /// then resolved to null and the page rendered BLANK, where mutool and
    /// pdftocairo both draw its two text strings.
    ///
    /// Nearest-first ordering matters: an early offset must not be allowed to
    /// reach past its own section to an unrelated <c>xref</c> further away, so
    /// candidates are tried in order of distance rather than backward-then-forward.
    /// The keyword is still required to stand as a whole token, so the "xref"
    /// inside a neighbouring "startxref" is never accepted.
    /// </remarks>
    private bool TryFindNearbyTraditionalXRef(long position, out long repairedPosition)
    {
        repairedPosition = 0;
        if (position <= 0 || position > _stream.Length)
            return false;

        var searchStart = Math.Max(0, position - XRefNearbyOffsetRepairWindow);
        var searchEnd = Math.Min(_stream.Length, position + XRefNearbyOffsetRepairWindow);
        var searchSize = checked((int)(searchEnd - searchStart));
        if (searchSize < 4)
            return false;

        var buffer = new byte[searchSize];
        _stream.Position = searchStart;
        var bytesRead = _stream.Read(buffer, 0, buffer.Length);

        // Index of `position` within the buffer; candidates are scanned outward
        // from here so the closest keyword wins.
        var origin = checked((int)(position - searchStart));
        for (var distance = 0; distance <= searchSize; distance++)
        {
            for (var sign = 0; sign < 2; sign++)
            {
                var i = sign == 0 ? origin - distance : origin + distance;
                if (distance == 0 && sign == 1)
                    continue;
                if (i < 0 || i + 4 > bytesRead)
                    continue;

                if (!MatchesKeyword(buffer, i, "xref"u8))
                    continue;

                if (!IsPdfTokenBoundary(buffer, i - 1) || !IsPdfTokenBoundary(buffer, i + 4))
                    continue;

                OffsetsRepaired = true;
                repairedPosition = searchStart + i;
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Rebuild the cross-reference table by scanning the file for indirect
    /// object headers, for callers that only discover the parsed xref is
    /// unusable after assembling it (see PdfDocument.OpenCore's /Root
    /// reachability check, #884). Returns false rather than throwing when the
    /// file yields nothing to rebuild from — the caller already has a failure
    /// to report and a reconstruction error would only mask it.
    /// </summary>
    internal bool TryReconstructXRef(
        out PdfDictionary trailer,
        out Dictionary<int, XRefEntry> xref,
        out IReadOnlyList<int> objectStreams)
    {
        try
        {
            (trailer, xref, objectStreams) = ReconstructXRefFromIndirectObjects();
            return true;
        }
        catch (Exception ex) when (IsRecoverableXRefParseException(ex))
        {
            trailer = new PdfDictionary();
            xref = new Dictionary<int, XRefEntry>();
            objectStreams = [];
            return false;
        }
    }

    /// <summary>Every object header in the file, the last of each number; empty when the file is too large to scan.</summary>
    internal Dictionary<int, XRefEntry> FindObjects()
    {
        try
        {
            return ScanIndirectObjectHeaders(ReadRepairContent());
        }
        catch (PdfParseException)
        {
            return [];
        }
    }

    private (PdfDictionary Trailer, Dictionary<int, XRefEntry> XRef, IReadOnlyList<int> ObjectStreams)
        ReconstructXRefFromIndirectObjects()
    {
        var content = ReadRepairContent();
        var xref = ScanIndirectObjectHeaders(content);

        if (xref.Count == 0)
            throw new PdfParseException("No indirect object headers found");

        // The trailer written LAST describes the newest revision (#2265). A
        // classic trailer used to win over a later cross-reference stream
        // dictionary whatever their order.
        var classic = FindRecoverableTrailer(content);
        var stream = FindRecoverableXRefStreamTrailer(content);
        var trailer = (classic, stream) switch
        {
            ({ } c, { } x) => c.Position >= x.Position ? c.Trailer : x.Trailer,
            ({ } c, null) => c.Trailer,
            (null, { } x) => x.Trailer,
            // Without a catalog either, the open pipeline looks for the pages among the objects.
            _ => MakeTrailer(content, xref),
        };

        var scannedSize = xref.Keys.Max() + 1;
        if (!trailer.GetOptional("Size").TryGetNumber(out var size) || size < scannedSize)
            trailer["Size"] = new PdfInteger(scannedSize);

        return (trailer, xref, FindObjectStreamCandidates(content, xref));
    }

    /// <summary>
    /// The scanned objects whose dictionary names <c>/ObjStm</c>, in file order.
    /// The open pipeline expands them once a security handler exists, because
    /// an encrypted file's object streams are ciphertext until then (#2265).
    /// </summary>
    private static List<int> FindObjectStreamCandidates(string content, Dictionary<int, XRefEntry> xref)
    {
        const int dictionaryWindow = 4096;
        var candidates = new List<(long Offset, int ObjectNumber)>();
        foreach (var (objectNumber, entry) in xref)
        {
            var start = (int)entry.Offset;
            var window = Math.Min(dictionaryWindow, content.Length - start);
            var streamIndex = content.IndexOf("stream", start, window, StringComparison.Ordinal);
            if (streamIndex >= 0
                && content.IndexOf("/ObjStm", start, streamIndex - start, StringComparison.Ordinal) >= 0)
            {
                candidates.Add((entry.Offset, objectNumber));
            }
        }

        candidates.Sort();
        return candidates.ConvertAll(c => c.ObjectNumber);
    }

    private void RepairUncompressedXRefOffsets(Dictionary<int, XRefEntry> xref, HashSet<int>? only = null)
    {
        OffsetsRepaired = true;
        var repairedOffsets = ScanIndirectObjectHeaders(ReadRepairContent());

        foreach (var (objectNumber, repaired) in repairedOffsets)
        {
            if (!xref.TryGetValue(objectNumber, out var existing) || existing.IsCompressed || only?.Contains(objectNumber) == false)
                continue;

            xref[objectNumber] = new XRefEntry
            {
                Offset = repaired.Offset,
                Generation = repaired.Generation,
                InUse = existing.InUse
            };
        }
    }

    private void RepairInvalidUncompressedXRefOffsets(Dictionary<int, XRefEntry> xref)
    {
        // Only the wrong ones: the last object with a number isn't always the one the table means, because
        // damage can turn another object's number into it.
        var wrong = xref
            .Where(x => x.Value is { IsCompressed: false, InUse: true } && !OffsetLooksLikeIndirectObjectHeader(x.Key, x.Value.Offset))
            .Select(x => x.Key)
            .ToHashSet();
        if (wrong.Count > 0)
            RepairUncompressedXRefOffsets(xref, wrong);
    }

    private bool OffsetLooksLikeIndirectObjectHeader(int objectNumber, long offset)
    {
        if (offset < 0 || offset >= _stream.Length)
            return false;

        Span<byte> buffer = stackalloc byte[64];
        _stream.Position = offset;
        var read = _stream.Read(buffer);
        var pos = 0;

        SkipPdfWhitespace(buffer[..read], ref pos);
        if (!TryReadUnsignedInteger(buffer[..read], ref pos, out var parsedObjectNumber)
            || parsedObjectNumber != objectNumber)
        {
            return false;
        }

        if (!TryRequirePdfWhitespace(buffer[..read], ref pos))
            return false;

        if (!TryReadUnsignedInteger(buffer[..read], ref pos, out _))
            return false;

        if (!TryRequirePdfWhitespace(buffer[..read], ref pos))
            return false;

        return pos + 3 <= read
               && buffer[pos] == (byte)'o'
               && buffer[pos + 1] == (byte)'b'
               && buffer[pos + 2] == (byte)'j'
               && (pos + 3 == read || IsPdfTokenBoundary((char)buffer[pos + 3]));
    }

    private static void SkipPdfWhitespace(ReadOnlySpan<byte> buffer, ref int pos)
    {
        while (pos < buffer.Length && IsPdfWhitespace(buffer[pos]))
            pos++;
    }

    private static bool TryRequirePdfWhitespace(ReadOnlySpan<byte> buffer, ref int pos)
    {
        if (pos >= buffer.Length || !IsPdfWhitespace(buffer[pos]))
            return false;

        SkipPdfWhitespace(buffer, ref pos);
        return true;
    }

    private static bool TryReadUnsignedInteger(ReadOnlySpan<byte> buffer, ref int pos, out int value)
    {
        value = 0;
        var start = pos;
        while (pos < buffer.Length && buffer[pos] is >= (byte)'0' and <= (byte)'9')
        {
            checked
            {
                value = value * 10 + (buffer[pos] - (byte)'0');
            }
            pos++;
        }

        return pos > start;
    }

    private static bool IsPdfWhitespace(byte b)
        => b is 0x00 or 0x09 or 0x0A or 0x0C or 0x0D or 0x20;

    private static Dictionary<int, XRefEntry> ScanIndirectObjectHeaders(string content)
    {
        var xref = new Dictionary<int, XRefEntry>();

        foreach (var match in FindIndirectObjectHeaders(content))
        {
            // TryParse, not Parse. This is the best-effort xref RECONSTRUCTION
            // path, reached only for files whose xref is already broken, so the
            // digits matched here are untrusted: a header like "99999999999 0 obj"
            // parses as a regex match and overflows Int32
            // (pdfium bug_455199.pdf). An object number that does not fit in an
            // Int32 cannot be referenced by any valid indirect reference anyway,
            // so skipping the entry loses nothing — whereas throwing turns a
            // repairable file into an unhandled OverflowException, which is the
            // DoS shape #648 exists to close.
            if (!int.TryParse(match.Number, NumberStyles.Integer, CultureInfo.InvariantCulture, out var objectNumber) ||
                !int.TryParse(match.Generation, NumberStyles.Integer, CultureInfo.InvariantCulture, out var generation))
            {
                continue;
            }

            var offset = match.NumberIndex;

            xref[objectNumber] = new XRefEntry
            {
                Offset = offset,
                Generation = generation,
                InUse = true
            };
        }

        return xref;
    }

    /// <summary>The file, one character for each byte. Read in pieces, so that only one copy of a large file is held.</summary>
    private string ReadRepairContent()
    {
        if (_stream.Length > XRefReconstructionSizeLimit)
        {
            throw new PdfParseException(
                $"PDF is too large for xref reconstruction ({_stream.Length} bytes)");
        }

        _stream.Position = 0;
        return string.Create(checked((int)_stream.Length), _stream, static (content, stream) =>
        {
            var buffer = new byte[81920];
            while (content.Length > 0)
            {
                var read = stream.Read(buffer, 0, Math.Min(buffer.Length, content.Length));
                if (read == 0)
                    throw new PdfParseException("Unexpected end of file while reconstructing xref");
                Encoding.Latin1.GetChars(buffer.AsSpan(0, read), content);
                content = content[read..];
            }
        });
    }

    /// <summary>
    /// #2652: most bytes the failed trailer candidates may cost together. Each can be read to the end
    /// of the file, so without a limit many of them cost the square of its size.
    /// </summary>
    private static long CandidateReadBudget(string content) => 8L * content.Length + 65536;

    private (PdfDictionary Trailer, int Position)? FindRecoverableTrailer(string content)
    {
        var budget = CandidateReadBudget(content);
        var searchFrom = content.Length;
        while (searchFrom > 0)
        {
            var trailerIndex = content.LastIndexOf("trailer", searchFrom - 1, StringComparison.Ordinal);
            if (trailerIndex < 0)
                return null;

            if (!IsTrailerKeywordAt(content, trailerIndex))
            {
                searchFrom = trailerIndex;
                continue;
            }

            try
            {
                var trailerBodyPosition = trailerIndex + "trailer".Length;
                _lexer.Seek(trailerBodyPosition);
                if (ParseObjectAtLexer() is PdfDictionary trailer
                    && IsUsableTrailer(trailer))
                {
                    return (trailer, trailerIndex);
                }
            }
            catch (Exception ex) when (IsRecoverableXRefParseException(ex))
            {
                // Fall through to the partial parser below. Some real files
                // have a valid /Root and /Size followed by a malformed optional
                // entry such as /ID.
            }
            budget -= Math.Max(0, _lexer.Position - trailerIndex);

            try
            {
                var trailerBodyPosition = trailerIndex + "trailer".Length;
                _lexer.Seek(trailerBodyPosition);
                var firstToken = _lexer.NextToken();
                if (firstToken.Type == PdfTokenType.DictionaryStart)
                {
                    var partialTrailer = ParsePartialTrailerDictionary();
                    if (partialTrailer != null)
                        return (partialTrailer, trailerIndex);
                }
                else if (firstToken.Type == PdfTokenType.Name)
                {
                    var bareTrailer = ParseBareTrailerDictionary(firstToken);
                    if (bareTrailer != null)
                        return (bareTrailer, trailerIndex);
                }
            }
            catch (Exception ex) when (IsRecoverableXRefParseException(ex))
            {
                // Try the previous trailer marker. Malformed files sometimes
                // contain incidental marker text in stream data or junk.
            }

            budget -= Math.Max(0, _lexer.Position - trailerIndex);
            if (budget < 0)
                return null;

            searchFrom = trailerIndex;
        }

        return null;
    }

    private PdfDictionary? ParseBareTrailerDictionary(PdfToken firstKeyToken)
    {
        var dict = new PdfDictionary();
        using var parser = new PdfParser(_lexer);
        var keyToken = firstKeyToken;

        while (true)
        {
            if (keyToken.Type != PdfTokenType.Name)
                return IsUsableTrailer(dict) ? dict : null;

            try
            {
                dict[keyToken.Value] = parser.ParseObject();
            }
            catch (Exception ex) when (IsRecoverableXRefParseException(ex))
            {
                return IsUsableTrailer(dict) ? dict : null;
            }

            var next = _lexer.NextToken();
            if (next.Type == PdfTokenType.Eof || next.IsKeyword("startxref"))
                return IsUsableTrailer(dict) ? dict : null;

            keyToken = next;
        }
    }

    private PdfDictionary? ParsePartialTrailerDictionary()
    {
        var dict = new PdfDictionary();
        using var parser = new PdfParser(_lexer);

        while (true)
        {
            var keyToken = _lexer.NextToken();
            if (keyToken.Type == PdfTokenType.Eof
                || keyToken.IsKeyword("startxref")
                || keyToken.Type == PdfTokenType.DictionaryEnd)
            {
                return IsUsableTrailer(dict) ? dict : null;
            }

            if (keyToken.Type != PdfTokenType.Name)
                return IsUsableTrailer(dict) ? dict : null;

            try
            {
                dict[keyToken.Value] = parser.ParseObject();
            }
            catch (Exception ex) when (IsRecoverableXRefParseException(ex))
            {
                return IsUsableTrailer(dict) ? dict : null;
            }
        }
    }

    private (PdfDictionary Trailer, int Position)? FindRecoverableXRefStreamTrailer(string content)
    {
        // #2652: every search stays inside the object, which ends at the latest where the next begins.
        var candidates = new List<(int Position, int End)>();
        var headers = FindIndirectObjectHeaders(content);
        for (var h = 0; h < headers.Count; h++)
        {
            var match = headers[h];
            var end = EndOfObject(content, headers, h);
            if (!int.TryParse(match.Number, NumberStyles.None, CultureInfo.InvariantCulture, out _))
                continue;

            var dictionaryStart = content.IndexOf("<<", match.End, end - match.End, StringComparison.Ordinal);
            if (dictionaryStart < 0)
                continue;

            var streamIndex = content.IndexOf("stream", dictionaryStart, end - dictionaryStart, StringComparison.Ordinal);
            if (streamIndex < 0)
                continue;

            if (streamIndex > match.NumberIndex && content.IndexOf("/Type", dictionaryStart, streamIndex - dictionaryStart, StringComparison.Ordinal) >= 0
                && content.IndexOf("/XRef", dictionaryStart, streamIndex - dictionaryStart, StringComparison.Ordinal) >= 0)
            {
                candidates.Add((match.NumberIndex, end));
            }
        }

        var budget = CandidateReadBudget(content);
        for (var i = candidates.Count - 1; i >= 0 && budget >= 0; i--)
        {
            var (position, end) = candidates[i];
            try
            {
                _lexer.Seek(position);
                var parsed = ParseIndirectObjectAtLexer();
                if (parsed.Value is PdfStream stream
                    && stream.GetDirectNameOrNull("Type") == "XRef"
                    && IsUsableTrailer(stream))
                {
                    return (stream, position);
                }
            }
            catch (Exception ex) when (IsRecoverableXRefParseException(ex))
            {
                budget -= Math.Max(0, _lexer.Position - position);
                var dictionaryStart = content.IndexOf("<<", position, end - position, StringComparison.Ordinal);
                if (dictionaryStart < 0)
                    continue;

                try
                {
                    _lexer.Seek(dictionaryStart);
                    if (ParseObjectAtLexer() is PdfDictionary trailer
                        && trailer.GetDirectNameOrNull("Type") == "XRef"
                        && IsUsableTrailer(trailer))
                    {
                        return (trailer, position);
                    }
                }
                catch (Exception parseEx) when (IsRecoverableXRefParseException(parseEx))
                {
                    // Try the previous xref stream candidate.
                }
            }
            budget -= Math.Max(0, _lexer.Position - position);
        }

        return null;
    }

    private static int EndOfObject(string content, List<ObjectHeader> headers, int index)
        => index + 1 < headers.Count ? headers[index + 1].NumberIndex : content.Length;

    /// <summary>
    /// A trailer that names the only catalog in the file, with what can still be read of the last trailer:
    /// without its /Encrypt and /ID an encrypted file can't be read.
    /// </summary>
    private PdfDictionary MakeTrailer(string content, Dictionary<int, XRefEntry> xref)
    {
        var trailer = SynthesizeTrailerFromCatalog(content, xref) ?? new PdfDictionary();
        var position = content.LastIndexOf("trailer", StringComparison.Ordinal);
        if (position < 0 || !IsTrailerKeywordAt(content, position))
            return trailer;
        try
        {
            _lexer.Seek(position + "trailer".Length);
            using var parser = new PdfParser(_lexer) { KeepsWhatIsReadable = true };
            if (parser.ParseObject() is PdfDictionary damaged and not PdfStream)
            {
                foreach (var key in new[] { "Encrypt", "ID", "Info" })
                {
                    if (damaged.GetOptional(key) is { } value and not PdfNull)
                        trailer[key] = value;
                }
            }
        }
        catch (Exception ex) when (IsRecoverableXRefParseException(ex))
        {
            // Nothing of it can be read.
        }
        return trailer;
    }

    private static PdfDictionary? SynthesizeTrailerFromCatalog(
        string content,
        Dictionary<int, XRefEntry> xref)
    {
        var catalogRef = FindUniqueCatalogObject(content);
        if (catalogRef == null)
            return null;

        var trailer = new PdfDictionary
        {
            ["Root"] = catalogRef,
            ["Size"] = new PdfInteger(xref.Keys.Max() + 1)
        };
        return trailer;
    }

    private static PdfReference? FindUniqueCatalogObject(string content)
    {
        PdfReference? catalogRef = null;

        var headers = FindIndirectObjectHeaders(content);
        for (var h = 0; h < headers.Count; h++)
        {
            var match = headers[h];
            // The scan captures a digit RUN, which can be longer than an
            // Int32 ("99999999999 0 obj"). int.Parse threw a raw
            // OverflowException out of PdfDocument.Open here; an object header
            // that cannot name an object is simply not a candidate, so skip it
            // and keep reconstructing (#974, found by the #960 token fuzzer).
            if (!int.TryParse(match.Number, NumberStyles.Integer,
                              CultureInfo.InvariantCulture, out var objectNumber))
                continue;

            var objectStart = match.End;
            var limit = EndOfObject(content, headers, h);
            var objectEnd = content.IndexOf("endobj", objectStart, limit - objectStart, StringComparison.Ordinal);
            if (objectEnd < 0)
                objectEnd = Math.Min(limit, objectStart + 4096);

            var objectText = content.Substring(objectStart, objectEnd - objectStart);
            if (!ContainsCatalogDictionary(objectText))
                continue;

            if (catalogRef != null)
                return null;

            if (!int.TryParse(match.Generation, NumberStyles.Integer,
                              CultureInfo.InvariantCulture, out var generation))
                continue;

            catalogRef = new PdfReference(objectNumber, generation);
        }

        return catalogRef;
    }

    /// <remarks>
    /// Dictionary keys are unordered (ISO 32000-2 §7.3.7), so the two entries are
    /// matched independently. The single pattern this replaced demanded <c>/Type</c>
    /// before <c>/Pages</c>, and a file whose only trailer was cut off and whose
    /// catalog reads <c>&lt;&lt; /Pages 1 0 R /Type /Catalog &gt;&gt;</c> failed to open at
    /// all, where MuPDF repairs it (#2265).
    /// </remarks>
    private static bool ContainsCatalogDictionary(string objectText)
        => objectText.Contains("<<", StringComparison.Ordinal)
           && CatalogTypeRegex.IsMatch(objectText)
           && CatalogPagesRegex.IsMatch(objectText);

    private static readonly Regex CatalogTypeRegex = new(
        @"/Type\s*/Catalog\b", RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly Regex CatalogPagesRegex = new(
        @"/Pages\s+\d+\s+\d+\s+R\b", RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static bool IsUsableTrailer(PdfDictionary dict)
        => dict.GetOptional("Root") is PdfReference || dict.GetOptional("Root") is PdfDictionary root && root.ContainsKey("Pages");

    private static bool IsTrailerKeywordAt(string content, int index)
    {
        var before = index == 0 ? '\0' : content[index - 1];
        var afterIndex = index + "trailer".Length;
        var after = afterIndex >= content.Length ? '\0' : content[afterIndex];

        return IsPdfTokenBoundary(before) && IsPdfTokenBoundary(after);
    }

    private static bool MatchesKeyword(byte[] buffer, int offset, ReadOnlySpan<byte> keyword)
    {
        if (offset < 0 || offset + keyword.Length > buffer.Length)
            return false;

        for (var i = 0; i < keyword.Length; i++)
        {
            if (buffer[offset + i] != keyword[i])
                return false;
        }

        return true;
    }

    private static bool IsPdfTokenBoundary(byte[] buffer, int index)
    {
        if (index < 0 || index >= buffer.Length)
            return true;

        return IsPdfTokenBoundary((char)buffer[index]);
    }

    private static bool IsPdfTokenBoundary(char c)
        => c == '\0'
           || c == 0x00
           || c == 0x09
           || c == 0x0A
           || c == 0x0C
           || c == 0x0D
           || c == 0x20
           || c is '(' or ')' or '<' or '>' or '[' or ']' or '{' or '}' or '/' or '%';

    private static bool IsRecoverableXRefParseException(Exception ex)
        => ex is PdfParseException or FormatException or OverflowException;

    private static PdfParseException WrapXRefParseException(Exception ex)
        => ex as PdfParseException
           ?? new PdfParseException($"Invalid cross-reference data: {ex.Message}", ex);

    /// <summary>
    /// Parse a traditional cross-reference table.
    /// </summary>
    private (PdfDictionary Trailer, Dictionary<int, XRefEntry> XRef) ParseTraditionalXRef()
    {
        var xref = new Dictionary<int, XRefEntry>();

        // Parse subsections
        while (true)
        {
            var token = _lexer.NextToken();

            if (token.IsKeyword("trailer"))
                break;

            if (token.Type != PdfTokenType.Integer)
                throw new PdfParseException($"Expected subsection start number, got {token.Type}");

            int startObj = int.Parse(token.Value, CultureInfo.InvariantCulture);

            var countToken = _lexer.NextToken();
            if (countToken.Type != PdfTokenType.Integer)
                throw new PdfParseException($"Expected subsection count, got {countToken.Type}");

            int count = int.Parse(countToken.Value, CultureInfo.InvariantCulture);

            // Read entries
            for (int i = 0; i < count; i++)
            {
                var entry = ParseXRefEntry();

                // #2233: a section that starts at object 1 but opens with the free-list head
                // (offset 0, generation 65535, 'f') is numbered one too high; the head is object 0.
                // mutool, pdfium and pdf.js all renumber it. Read literally, object 1 (often the page
                // image or a font) is free and every later entry points at its neighbour's offset.
                if (i == 0 && startObj == 1 && !entry.InUse && entry.Offset == 0 && entry.Generation == 65535)
                    startObj = 0;

                xref[startObj + i] = entry;
            }
        }

        // Parse trailer dictionary
        using var parser = new PdfParser(_lexer);
        var trailer = parser.ParseObject() as PdfDictionary
            ?? throw new PdfParseException("Expected trailer dictionary");

        return (trailer, xref);
    }

    /// <summary>
    /// Parse a single xref entry (20 bytes: offset gen status).
    /// </summary>
    private XRefEntry ParseXRefEntry()
    {
        // Each entry is exactly 20 bytes: 10 digits offset, space, 5 digits gen, space, f/n, EOL
        // But we'll use the lexer for robustness

        var offsetToken = _lexer.NextToken();
        if (offsetToken.Type != PdfTokenType.Integer)
            throw new PdfParseException($"Expected offset in xref entry, got {offsetToken.Type}");

        var genToken = _lexer.NextToken();
        if (genToken.Type != PdfTokenType.Integer)
            throw new PdfParseException($"Expected generation in xref entry, got {genToken.Type}");

        var statusToken = _lexer.NextToken();
        if (statusToken.Type != PdfTokenType.Keyword || (statusToken.Value != "n" && statusToken.Value != "f"))
            throw new PdfParseException($"Expected 'n' or 'f' in xref entry, got '{statusToken.Value}'");

        return new XRefEntry
        {
            Offset = long.Parse(offsetToken.Value, CultureInfo.InvariantCulture),
            Generation = int.Parse(genToken.Value, CultureInfo.InvariantCulture),
            InUse = statusToken.Value == "n"
        };
    }

    /// <summary>
    /// Parse a cross-reference stream (PDF 1.5+).
    /// </summary>

    /// <summary>
    /// An integer element of an xref stream's /W or /Index array. A non-number made
    /// <see cref="PdfArray.GetDirectInt"/> throw a raw <see cref="InvalidCastException"/> out of
    /// PdfDocument.Open (#2135, found by the 100,000-iteration fuzz sweep); this makes it typed.
    /// </summary>
    private static int GetNumericEntry(PdfArray array, int index, string entry)
    {
        try
        {
            return array.GetDirectInt(index);
        }
        catch (Exception ex) when (ex is InvalidCastException or OverflowException)
        {
            throw new PdfParseException($"XRef stream {entry} entry {index} is not a usable integer", ex);
        }
    }

    private (PdfDictionary Trailer, Dictionary<int, XRefEntry> XRef) ParseXRefStream()
    {
        using var parser = new PdfParser(_lexer);
        var indirectObj = parser.ParseIndirectObject();

        if (indirectObj.Value is not PdfStream stream)
            throw new PdfParseException("Expected xref stream");

        if (stream.GetDirectNameOrNull("Type") != "XRef")
            throw new PdfParseException("Stream is not an XRef stream");

        // Decode the stream
        var decompressor = new StreamDecompressor();
        try
        {
            decompressor.Decompress(stream);
        }
        catch (NotSupportedException ex)
        {
            throw new PdfParseException("The XRef stream can't be decoded", ex);
        }

        var data = stream.DecodedData;

        // Get W array (field widths). §7.5.8.2 REQUIRES /W; GetArray throws a
        // raw KeyNotFoundException without it, escaping Open past the #352
        // typed-failure contract (#960 deep sweep, seeds 9601/9604). The
        // element-count check below already had the typed form — the key's
        // ABSENCE was simply not covered.
        // GetDirect deliberately (#1050): /W and /Index are read while BUILDING the
        // cross-reference table, so there is no resolver yet -- resolving would need
        // the very table being constructed. §7.5.8.2 also requires them direct.
        var wArray = stream.GetDirectArrayOrNull("W");
        if (wArray == null)
            throw new PdfParseException(
                "XRef stream has no /W array; §7.5.8.2 requires it to describe field widths");
        if (wArray.Count != 3)
            throw new PdfParseException("XRef stream /W array must have 3 elements");

        int w1 = GetNumericEntry(wArray, 0, "/W"); // Type field width
        int w2 = GetNumericEntry(wArray, 1, "/W"); // Field 2 width
        int w3 = GetNumericEntry(wArray, 2, "/W"); // Field 3 width

        // §7.5.8.2: /W entries are non-negative integers, and each names a
        // field that must fit a long. Unvalidated, a NEGATIVE width walked
        // dataPos backwards past the start of the buffer and ReadBigEndianLong
        // threw a raw IndexOutOfRangeException out of PdfDocument.Open — the
        // per-entry bounds check below could not catch it because it tests the
        // SUM, which a negative width makes smaller rather than larger
        // (#974, found by the #960 token fuzzer).
        if (w1 < 0 || w2 < 0 || w3 < 0 || w1 > 8 || w2 > 8 || w3 > 8)
            throw new PdfParseException(
                $"XRef stream /W widths must be non-negative and at most 8 bytes; got [{w1} {w2} {w3}]");

        int entrySize = w1 + w2 + w3;
        if (entrySize <= 0)
            throw new PdfParseException("XRef stream /W array describes a zero-width entry");

        // Get Index array (subsections)
        var indexArray = stream.GetDirectArrayOrNull("Index");
        var subsections = new List<(int Start, int Count)>();

        if (indexArray != null)
        {
            // §7.5.8.2: /Index is an array of PAIRS (first object number,
            // count). An odd length made the last iteration read i + 1 off the
            // end — a raw ArgumentOutOfRangeException escaping
            // PdfDocument.Open (#960 deep sweep, seed 9601 iteration 5632).
            if (indexArray.Count % 2 != 0)
                throw new PdfParseException(
                    $"XRef stream /Index has {indexArray.Count} entries; §7.5.8.2 requires " +
                    "pairs of (first object number, count)");

            for (int i = 0; i < indexArray.Count; i += 2)
            {
                subsections.Add((GetNumericEntry(indexArray, i, "/Index"), GetNumericEntry(indexArray, i + 1, "/Index")));
            }
        }
        else
        {
            // Default: single section from 0 to Size. /Size is required by
            // §7.5.8.2 when /Index is absent (#974, #960 token fuzzer).
            int size = stream.GetDirectInt("Size", -1);
            if (size < 0)
                throw new PdfParseException(
                    "XRef stream has neither /Index nor the required /Size entry");

            // The data is made for the table alone: when it holds more whole entries, /Size is what is damaged.
            if (data.Length % entrySize == 0 && data.Length / entrySize > size)
            {
                size = data.Length / entrySize;
                stream["Size"] = new PdfInteger(size);
            }
            subsections.Add((0, size));
        }

        // Parse entries
        var xref = new Dictionary<int, XRefEntry>();
        int dataPos = 0;

        foreach (var (start, count) in subsections)
        {
            for (int i = 0; i < count; i++)
            {
                if (dataPos + entrySize > data.Length)
                    throw new PdfParseException("XRef stream data too short");

                // Read fields
                int type = w1 > 0 ? ReadBigEndianInt(data, dataPos, w1) : 1; // Default type is 1
                dataPos += w1;

                long field2 = w2 > 0 ? ReadBigEndianLong(data, dataPos, w2) : 0;
                dataPos += w2;

                int field3 = w3 > 0 ? ReadBigEndianInt(data, dataPos, w3) : 0;
                dataPos += w3;

                var entry = type switch
                {
                    0 => new XRefEntry { InUse = false, Offset = 0, Generation = field3 }, // Free entry
                    1 => new XRefEntry { InUse = true, Offset = field2, Generation = field3 }, // In use
                    2 => new XRefEntry { InUse = true, ObjectStreamNumber = (int)field2, IndexInStream = field3 }, // Compressed
                    _ => throw new PdfParseException($"Unknown xref entry type: {type}")
                };

                xref[start + i] = entry;
            }
        }

        // The stream dictionary is also the trailer
        return (stream, xref);
    }

    private static int ReadBigEndianInt(byte[] data, int offset, int width)
    {
        int result = 0;
        for (int i = 0; i < width; i++)
        {
            result = (result << 8) | data[offset + i];
        }
        return result;
    }

    private static long ReadBigEndianLong(byte[] data, int offset, int width)
    {
        long result = 0;
        for (int i = 0; i < width; i++)
        {
            result = (result << 8) | data[offset + i];
        }
        return result;
    }

    // A parser over the shared lexer does not own it; disposing it is a no-op kept so the
    // ownership rule (CA2000) holds at every call site.
    private PdfObject ParseObjectAtLexer()
    {
        using var parser = new PdfParser(_lexer);
        return parser.ParseObject();
    }

    private PdfIndirectObject ParseIndirectObjectAtLexer()
    {
        using var parser = new PdfParser(_lexer);
        return parser.ParseIndirectObject();
    }
}

/// <summary>
/// The document's root cross-reference table as <see cref="XRefParser.ParseRootXRef"/>
/// read it. <see cref="Warning"/> is set whenever damage was repaired.
/// <see cref="RecoveredObjectStreams"/> is non-null only for a table rebuilt
/// from an object scan: the scanned object streams in file order, for the open
/// pipeline to expand (#2265). A rebuilt table is complete on its own; the open
/// pipeline must not fill it from <c>/Prev</c> sections, which describe older
/// revisions.
/// </summary>
internal sealed record RootXRefResult(
    PdfDictionary Trailer,
    Dictionary<int, XRefEntry> XRef,
    string? Warning = null,
    IReadOnlyList<int>? RecoveredObjectStreams = null)
{
    public bool Reconstructed => RecoveredObjectStreams != null;
}

/// <summary>
/// Entry in the cross-reference table.
/// </summary>
internal class XRefEntry
{
    /// <summary>
    /// Byte offset of the object in the file (for uncompressed objects).
    /// </summary>
    public long Offset { get; init; }

    /// <summary>
    /// Generation number of the object.
    /// </summary>
    public int Generation { get; init; }

    /// <summary>
    /// Whether this object is in use (true) or free (false).
    /// </summary>
    public bool InUse { get; init; }

    /// <summary>
    /// For compressed objects: the object number of the object stream containing this object.
    /// </summary>
    public int? ObjectStreamNumber { get; init; }

    /// <summary>
    /// For compressed objects: the index of this object within the object stream.
    /// </summary>
    public int? IndexInStream { get; init; }

    /// <summary>
    /// Whether this object is stored in an object stream.
    /// </summary>
    public bool IsCompressed => ObjectStreamNumber.HasValue;

    /// <inheritdoc />
    public override string ToString()
    {
        if (IsCompressed)
            return $"Compressed in obj {ObjectStreamNumber} index {IndexInStream}";
        return $"Offset {Offset} gen {Generation} {(InUse ? "n" : "f")}";
    }
}
