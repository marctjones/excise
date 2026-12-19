using System.Text;
using static Excise.Core.Fonts.CMapTokenizer;

namespace Excise.Core.Fonts;

/// <summary>One <c>notdefchar</c> / <c>notdefrange</c> entry: every code of
/// <paramref name="Bytes"/> length in [Low, High] maps to the single <paramref name="Cid"/>.</summary>
internal readonly record struct NotdefRange(int Low, int High, int Bytes, int Cid);

/// <summary>
/// Parses Type 0 font Encoding CMaps into character-code to CID mappings and
/// decodes strings with them (ISO 32000-2 §9.7.6.2–9.7.6.3, Adobe TN #5014).
/// The one code→CID decoder: <see cref="Content.ContentStreamWalker"/>
/// (extraction and redaction bounds) and the renderer both call
/// <see cref="DecodeDetailed"/>.
/// </summary>
internal sealed class CidCMap
{
    private readonly Dictionary<(int Code, int Bytes), int> _codeToCid;
    private readonly List<CodespaceRange> _codespaces;
    private readonly NotdefRange[] _notdefs;
    // Code length whose every code maps to the CID of equal value (2 under
    // usecmap /Identity-H|V, 1 for OneByteIdentity), or 0.
    private readonly int _identityBytes;

    // Codespace lengths ascending: §9.7.6.2 matches 1-byte ranges first, then
    // 2-byte, and so on. Declaration order within one length.
    private readonly CodespaceRange[] _matchOrder;

    private CidCMap(
        Dictionary<(int Code, int Bytes), int> codeToCid,
        List<CodespaceRange> codespaces,
        NotdefRange[] notdefs,
        int identityBytes,
        int wMode)
    {
        _codeToCid = codeToCid;
        _codespaces = codespaces;
        _notdefs = notdefs;
        _identityBytes = identityBytes;
        WMode = wMode;

        // No begincodespacerange at all is malformed and the spec defines no
        // default codespace. Keep decoding 2 bytes at a time (the Identity
        // layout) so such a CMap's 2-byte mappings stay reachable. #2181
        _matchOrder = codespaces.Count == 0
            ? [new CodespaceRange(0, 0xffff, 2)]
            : codespaces.Where(r => r.Bytes > 0).OrderBy(r => r.Bytes).ToArray();
    }

    /// <summary>The character mappings (cidchar/cidrange, tolerated bfchar/bfrange),
    /// keyed by code AND code length: a 1-byte <c>&lt;29&gt;</c> and a 2-byte
    /// <c>&lt;0029&gt;</c> are different codes (§9.7.6.2). #2181</summary>
    public IReadOnlyDictionary<(int Code, int Bytes), int> Mapping => _codeToCid;

    public IReadOnlyList<CodespaceRange> CodespaceRanges => _codespaces;

    /// <summary>The notdef mappings (§9.7.6.3), own entries before inherited ones.</summary>
    public IReadOnlyList<NotdefRange> NotdefRanges => _notdefs;

    /// <summary>True when the CMap declared nothing usable (no codespace, mapping or notdef mapping).</summary>
    public bool IsEmpty => _codespaces.Count == 0 && _codeToCid.Count == 0 && _notdefs.Length == 0 && _identityBytes == 0;

    /// <summary>One-byte codes, CID = code: the #659 decoding of an /Encoding
    /// stream the parser cannot read but whose codespace is uniformly 1-byte.</summary>
    public static CidCMap OneByteIdentity { get; } =
        new(new Dictionary<(int Code, int Bytes), int>(), [new CodespaceRange(0x00, 0xff, 1)], [], identityBytes: 1, wMode: 0);

    /// <summary>
    /// The CMap's <c>/WMode</c> (PDF §9.7.5.2): 0 = horizontal (default),
    /// 1 = vertical writing. Read from the CMap's own <c>/WMode n def</c>
    /// entry; not inherited through <c>usecmap</c> (each CMap declares its
    /// own writing mode — the -V variants carry their own WMode 1). #515
    /// </summary>
    public int WMode { get; }

    public static CidCMap Parse(byte[] cmapData, Func<string, CidCMap?>? usecmapResolver = null)
        => Parse(Encoding.UTF8.GetString(cmapData), usecmapResolver);

    public static CidCMap Parse(string cmapContent, Func<string, CidCMap?>? usecmapResolver = null)
    {
        var parser = new Parser(cmapContent, usecmapResolver);
        parser.Parse();
        return new CidCMap(
            parser.Mapping,
            parser.Codespaces,
            [.. parser.Notdefs, .. parser.InheritedNotdefs],
            parser.IdentityBytes,
            parser.WMode);
    }

    public int[] Decode(byte[] bytes)
        => DecodeDetailed(bytes).Select(d => d.Cid).ToArray();

    /// <summary>
    /// The CID for <paramref name="code"/> of <paramref name="byteLength"/> bytes:
    /// its character mapping for codes of that length, else its notdef mapping,
    /// else CID 0 (§9.7.6.2–9.7.6.3). Never the raw code. #2181
    /// </summary>
    public int MapCode(int code, int byteLength)
    {
        if (_codeToCid.TryGetValue((code, byteLength), out var cid))
            return cid;

        // usecmap /Identity-H|V (2-byte) or OneByteIdentity: every code of that
        // length maps to the CID of equal value.
        if (_identityBytes == byteLength)
            return code;

        return NotdefCid(code, byteLength);
    }

    private int NotdefCid(int code, int byteLength)
    {
        foreach (var notdef in _notdefs)
        {
            if (notdef.Bytes == byteLength && InRange(code, notdef.Low, notdef.High))
                return notdef.Cid;
        }

        return 0;
    }

    // Codes are read as int bit patterns (a 4-byte code may be negative), so
    // compare unsigned.
    private static bool InRange(int code, int low, int high)
        => (uint)code >= (uint)low && (uint)code <= (uint)high;

    /// <summary>
    /// Decodes <paramref name="bytes"/> against this CMap's codespace ranges,
    /// returning for each decoded source code the mapped CID and the number of
    /// bytes the code occupied. Mixed-width codespaces (e.g. 90ms-RKSJ-H's
    /// 1-byte + 2-byte ranges) yield per-code byte lengths. #515 #2181
    /// </summary>
    public IReadOnlyList<(int Code, int Cid, int ByteLength)> DecodeDetailed(byte[] bytes)
    {
        if (bytes.Length == 0)
            return Array.Empty<(int, int, int)>();

        var result = new List<(int Code, int Cid, int ByteLength)>(bytes.Length / 2);
        var offset = 0;
        while (offset < bytes.Length)
        {
            var length = MatchCodespace(bytes, offset);
            if (length > 0)
            {
                var code = ReadBigEndian(bytes, offset, length);
                result.Add((code, MapCode(code, length), length));
                offset += length;
                continue;
            }

            // Invalid code (§9.7.6.3): no codespace range matches. The best
            // partially matching range decides how many bytes it consumes (one
            // byte when nothing claims the first; see InvalidCodeLength); a
            // code cut short by the end of the string consumes what is left.
            // It has no character mapping, so it takes its notdef mapping or CID 0.
            var invalidLength = Math.Min(InvalidCodeLength(bytes, offset), bytes.Length - offset);
            var invalidCode = ReadBigEndian(bytes, offset, invalidLength);
            result.Add((invalidCode, NotdefCid(invalidCode, invalidLength), invalidLength));
            offset += invalidLength;
        }

        return result;
    }

    /// <summary>
    /// §9.7.6.2: the first byte against the 1-byte ranges, then two bytes
    /// against the 2-byte ranges, and so on. Returns the matched code length,
    /// or 0 when no range matches.
    /// </summary>
    private int MatchCodespace(byte[] bytes, int offset)
    {
        foreach (var range in _matchOrder)
        {
            if (offset + range.Bytes > bytes.Length)
                break;   // ranges are sorted by length: no longer one fits either

            // Byte-wise containment (§9.7.6.2): a code is inside a range only
            // when EVERY byte lies within the corresponding byte range of the
            // bounds. A scalar compare wrongly accepts e.g. <81FF> for
            // <8140> <FEFE>. #515
            if (ContainsByteWise(range, bytes, offset, range.Bytes))
                return range.Bytes;
        }

        return 0;
    }

    /// <summary>
    /// The length of an invalid code. §9.7.6.3 (b): when the first byte
    /// matches some range's first byte, the range with the longest partial
    /// match wins, ties going to the shorter codes. A first byte that matches
    /// no range consumes ONE byte. That departs from §9.7.6.3 (a), which takes
    /// the shortest code length, but mutool, pdftotext and Ghostscript all
    /// skip one byte there (on <c>&lt;FF81418142&gt;</c> under <c>&lt;8140&gt; &lt;FEFE&gt;</c>
    /// all three read "AB", where (a) reads nothing). Reading less than every
    /// viewer shows is text redaction cannot find. #2181
    /// </summary>
    private int InvalidCodeLength(byte[] bytes, int offset)
    {
        var bestPrefix = 0;
        var bestLength = 0;
        foreach (var range in _matchOrder)
        {
            var available = Math.Min(range.Bytes, bytes.Length - offset);
            var prefix = 0;
            while (prefix < available && ContainsByteWise(range, bytes, offset, prefix + 1))
                prefix++;

            // _matchOrder is shortest-first, so a strict > keeps the shorter
            // range on a tie.
            if (prefix > bestPrefix)
            {
                bestPrefix = prefix;
                bestLength = range.Bytes;
            }
        }

        return bestPrefix > 0 ? bestLength : 1;
    }

    /// <summary>Whether the first <paramref name="count"/> bytes at
    /// <paramref name="offset"/> lie within the corresponding byte ranges of
    /// <paramref name="range"/>'s bounds.</summary>
    private static bool ContainsByteWise(in CodespaceRange range, byte[] bytes, int offset, int count)
    {
        for (var i = 0; i < count; i++)
        {
            var shift = 8 * (range.Bytes - 1 - i);
            var b = bytes[offset + i];
            if (b < ((range.Low >> shift) & 0xFF) || b > ((range.High >> shift) & 0xFF))
                return false;
        }

        return true;
    }

    private static int ReadBigEndian(byte[] bytes, int offset, int length)
    {
        var value = 0;
        for (var i = 0; i < length; i++)
            value = (value << 8) | bytes[offset + i];
        return value;
    }

    private sealed class Parser
    {
        private readonly List<Token> _tokens;
        private readonly Func<string, CidCMap?>? _usecmapResolver;

        public Parser(string content, Func<string, CidCMap?>? usecmapResolver = null)
        {
            _tokens = Tokenize(content);
            _usecmapResolver = usecmapResolver;
        }

        public Dictionary<(int Code, int Bytes), int> Mapping { get; } = new();

        public List<CodespaceRange> Codespaces { get; } = new();

        public List<NotdefRange> Notdefs { get; } = new();

        public List<NotdefRange> InheritedNotdefs { get; } = new();

        public int IdentityBytes { get; private set; }

        public int WMode { get; private set; }

        public void Parse()
        {
            var i = 0;
            while (i < _tokens.Count)
            {
                var token = _tokens[i];
                if (token.Type == TokenType.Keyword)
                {
                    switch (token.Text)
                    {
                        case "begincodespacerange":
                            i = ParseCodespace(_tokens, i + 1, Codespaces);
                            continue;
                        case "begincidchar":
                            i = ParseCharMappings(i + 1, "endcidchar");
                            continue;
                        case "beginbfchar":
                            i = ParseCharMappings(i + 1, "endbfchar");
                            continue;
                        case "begincidrange":
                            i = ParseCidRanges(i + 1);
                            continue;
                        case "beginbfrange":
                            i = ParseBfRanges(i + 1);
                            continue;
                        case "beginnotdefchar":
                            i = ParseNotdefChars(i + 1);
                            continue;
                        case "beginnotdefrange":
                            i = ParseNotdefRanges(i + 1);
                            continue;
                        case "usecmap":
                            if (i > 0 && _tokens[i - 1].Type == TokenType.Name)
                                AddPredefinedCMap(_tokens[i - 1].Text);
                            i++;
                            continue;
                    }
                }
                else if (token.Type == TokenType.Name && token.Text == "WMode"
                         && i + 1 < _tokens.Count
                         && _tokens[i + 1].Type == TokenType.Number
                         && int.TryParse(_tokens[i + 1].Text, out var wMode))
                {
                    // /WMode 1 def — vertical writing (§9.7.5.2). Any value
                    // other than 1 is treated as horizontal.
                    WMode = wMode == 1 ? 1 : 0;
                    i += 2;
                    continue;
                }

                i++;
            }
        }

        // A source code's length is the length of the hex string that wrote it
        // (§9.7.6.2 looks codes up "in the character code mappings for codes of
        // that length"). Clamped like codespace bounds: codes are at most 4 bytes.
        private static int CodeLength(Token hex) => Math.Min(4, Math.Max(1, (hex.Text.Length + 1) / 2));

        private int ParseCharMappings(int i, string endKeyword)
        {
            while (i < _tokens.Count && _tokens[i].Type != TokenType.Keyword)
            {
                if (i + 1 >= _tokens.Count)
                    break;

                var source = _tokens[i];
                var destination = _tokens[i + 1];
                if (source.Type != TokenType.HexString)
                    break;

                if (TryGetCid(destination, out var cid))
                    Mapping[(HexToInt(source.Text), CodeLength(source))] = cid;

                i += 2;
            }

            return SkipPast(_tokens, i, endKeyword);
        }

        private int ParseCidRanges(int i)
        {
            while (i < _tokens.Count && _tokens[i].Type != TokenType.Keyword)
            {
                if (i + 2 >= _tokens.Count)
                    break;

                var low = _tokens[i];
                var high = _tokens[i + 1];
                var destination = _tokens[i + 2];
                if (low.Type != TokenType.HexString ||
                    high.Type != TokenType.HexString ||
                    !TryGetCid(destination, out var firstCid))
                    break;

                AddIncrementingRange(HexToInt(low.Text), HexToInt(high.Text), CodeLength(low), firstCid);
                i += 3;
            }

            return SkipPast(_tokens, i, "endcidrange");
        }

        private int ParseBfRanges(int i)
        {
            while (i < _tokens.Count && _tokens[i].Type != TokenType.Keyword)
            {
                if (i + 2 >= _tokens.Count)
                    break;

                var low = _tokens[i];
                var high = _tokens[i + 1];
                var destination = _tokens[i + 2];
                if (low.Type != TokenType.HexString || high.Type != TokenType.HexString)
                    break;

                var lowCode = HexToInt(low.Text);
                var highCode = HexToInt(high.Text);
                var length = CodeLength(low);
                if (destination.Type == TokenType.ArrayStart)
                {
                    var code = lowCode;
                    var j = i + 3;
                    while (j < _tokens.Count && _tokens[j].Type != TokenType.ArrayEnd)
                    {
                        if (code <= highCode && TryGetCid(_tokens[j], out var cid))
                            Mapping[(code++, length)] = cid;
                        j++;
                    }

                    i = j < _tokens.Count ? j + 1 : j;
                }
                else if (TryGetCid(destination, out var firstCid))
                {
                    AddIncrementingRange(lowCode, highCode, length, firstCid);
                    i += 3;
                }
                else
                {
                    break;
                }
            }

            return SkipPast(_tokens, i, "endbfrange");
        }

        // §9.7.6.3 notdef mappings: <code> CID pairs and <low> <high> CID
        // triples. Every code of a notdefrange maps to the SAME CID; unlike
        // cidrange it does not increment. Stored as ranges, never expanded.
        private int ParseNotdefChars(int i)
        {
            while (i + 1 < _tokens.Count
                   && _tokens[i].Type == TokenType.HexString
                   && TryGetCid(_tokens[i + 1], out var cid))
            {
                var code = HexToInt(_tokens[i].Text);
                Notdefs.Add(new NotdefRange(code, code, CodeLength(_tokens[i]), cid));
                i += 2;
            }

            return SkipPast(_tokens, i, "endnotdefchar");
        }

        private int ParseNotdefRanges(int i)
        {
            while (i + 2 < _tokens.Count
                   && _tokens[i].Type == TokenType.HexString
                   && _tokens[i + 1].Type == TokenType.HexString
                   && TryGetCid(_tokens[i + 2], out var cid))
            {
                Notdefs.Add(new NotdefRange(
                    HexToInt(_tokens[i].Text), HexToInt(_tokens[i + 1].Text), CodeLength(_tokens[i]), cid));
                i += 3;
            }

            return SkipPast(_tokens, i, "endnotdefrange");
        }

        /// <summary>Total code mappings one CMap's ranges may expand to (#2300).</summary>
        internal const long MaxTotalRangeWrites = 1 << 20;

        private long _rangeWrites;

        private void AddIncrementingRange(int lowCode, int highCode, int length, int firstCid)
        {
            if (highCode < lowCode)
                return;

            // Cap the expansion so a malformed range like
            // <00000000> <7FFFFFFF> cannot hang the parser or exhaust memory
            // (a naive int loop would also wrap at int.MaxValue and never
            // terminate). Real CMap ranges vary only in their final byte; the
            // largest legitimate full range (<0000> <FFFF> N) still fits the
            // cap exactly. #515
            const long MaxRangeEntries = 65536;
            var end = Math.Min(highCode, (long)lowCode + MaxRangeEntries - 1);

            // The per-range cap alone still lets a CMap of many wide ranges cost
            // ranges x 65,536 writes: a one-byte change to a libharu CMap made one
            // parse take 3.6-8 s (#2300). A CMap past the total budget is refused,
            // never truncated: a truncated map would silently stop extraction, and
            // so redaction, from reading the codes past it. The largest predefined
            // CMap needs about 29,000 writes; a full 2-byte range 65,536.
            _rangeWrites += end - lowCode + 1;
            if (_rangeWrites > MaxTotalRangeWrites)
                throw new Parsing.PdfParseException(
                    $"CMap ranges expand to more than {MaxTotalRangeWrites} code mappings; refused (#2300).");

            for (var code = (long)lowCode; code <= end; code++)
                Mapping[((int)code, length)] = firstCid + (int)(code - lowCode);
        }

        private void AddPredefinedCMap(string name)
        {
            if (name is "Identity-H" or "Identity-V")
            {
                // Identity-H/V: the 2-byte codespace <0000> <FFFF> and the
                // mapping of every 2-byte code to the CID of equal value.
                AddCodespaceIfMissing(new CodespaceRange(0x0000, 0xffff, 2));
                IdentityBytes = 2;
                return;
            }

            // usecmap of a non-Identity CMap: inherit the referenced CMap's
            // codespaces, character mappings and notdef mappings (per
            // PostScript CMap semantics the using CMap's own entries
            // override). The resolver — when provided — loads registered
            // CMaps such as /UniJIS-UCS2-H or /90ms-RKSJ-H by name (#515);
            // cycle protection lives in the resolver (PredefinedCMapProvider).
            var parent = _usecmapResolver?.Invoke(name);
            if (parent == null)
                return;

            foreach (var range in parent.CodespaceRanges)
                AddCodespaceIfMissing(range);
            foreach (var (key, cid) in parent.Mapping)
                Mapping.TryAdd(key, cid);
            InheritedNotdefs.AddRange(parent.NotdefRanges);
            if (parent._identityBytes != 0)
                IdentityBytes = parent._identityBytes;
        }

        private void AddCodespaceIfMissing(CodespaceRange range)
        {
            if (!Codespaces.Contains(range))
                Codespaces.Add(range);
        }

        private static bool TryGetCid(Token token, out int cid)
        {
            switch (token.Type)
            {
                case TokenType.HexString:
                    cid = HexToInt(token.Text);
                    return true;
                case TokenType.Number:
                    return int.TryParse(token.Text, out cid);
                default:
                    cid = 0;
                    return false;
            }
        }
    }
}
