using System.Buffers.Binary;
using System.Globalization;
using System.Text;

namespace Excise.Core.Fonts;

/// <summary>
/// A Type 1 program taken apart for an edit: the cleartext, the decrypted private section, and where the glyphs,
/// subroutines and encoding entries are in them.
/// </summary>
internal sealed class Type1Program
{
    /// <summary>A glyph in the private section: the whole entry, and its charstring.</summary>
    internal sealed record Glyph(string Name, int Start, int End, int BodyStart, int BodyEnd);

    /// <summary>A subroutine in the private section: its charstring, and the number that gives its length.</summary>
    internal sealed record Subroutine(int BodyStart, int BodyEnd, int LengthStart, int LengthEnd);

    /// <summary>A <c>dup code /name put</c> of the cleartext.</summary>
    internal sealed record EncodingEntry(int Code, string Name, int Start, int End);

    /// <summary>A program as a <c>/FontFile</c> stream holds it, with the lengths of its three parts.</summary>
    internal sealed record File(byte[] Data, int Length1, int Length2, int Length3);

    /// <summary>Where the parts of the stored program are, and how the encrypted one is written.</summary>
    /// <param name="ClearStart">The cleartext, up to <paramref name="ClearEnd"/>.</param>
    /// <param name="Encrypted">The encrypted section as plain bytes, without hex or PFB headers.</param>
    /// <param name="EncryptedEnd">Where what follows it starts.</param>
    private sealed record Sections(Type1Eexec.Framing Framing, int ClearStart, int ClearEnd, byte[] Encrypted, int EncryptedEnd);

    private readonly byte[] _data;
    private readonly Sections _sections;

    /// <summary>The private section, decrypted, with its four leading bytes.</summary>
    internal byte[] Private { get; }
    internal IReadOnlyList<Glyph> Glyphs { get; }
    internal IReadOnlyDictionary<int, Subroutine> Subroutines { get; }
    internal IReadOnlyList<EncodingEntry> Encoding { get; }

    /// <summary>How many random bytes each charstring starts with; -1 when they are not encrypted (§7.3).</summary>
    internal int LenIV { get; }

    /// <exception cref="FontEditRefusedException">The program is in a shape this does not read.</exception>
    internal Type1Program(byte[] data, int? length1, int? length2)
    {
        _data = data;
        _sections = ReadSections(data, length1, length2);
        if (_sections.Encrypted.Length <= 4) throw new FontEditRefusedException("its Type1 program has no private section");
        Private = Type1Eexec.Decrypt(_sections.Encrypted, Type1Eexec.EexecSeed);
        var reader = new Reader(Private);
        Subroutines = ReadSubroutines(reader);
        Glyphs = ReadGlyphs(reader, out var glyphsAt);
        LenIV = ReadLenIV(reader, glyphsAt);
        Encoding = ReadEncoding(data, _sections.ClearEnd);
    }

    internal ReadOnlySpan<byte> CharString(Glyph glyph) => Decode(Private.AsSpan(glyph.BodyStart..glyph.BodyEnd));

    internal ReadOnlySpan<byte> CharString(Subroutine subroutine) => Decode(StoredBody(subroutine));

    /// <summary>The subroutine's charstring as it is stored, encrypted.</summary>
    internal ReadOnlySpan<byte> StoredBody(Subroutine subroutine) => Private.AsSpan(subroutine.BodyStart..subroutine.BodyEnd);

    private ReadOnlySpan<byte> Decode(ReadOnlySpan<byte> body)
    {
        // §7.3: lenIV -1 means the charstrings are not encrypted.
        if (LenIV < 0) return body;
        var plain = Type1Eexec.Decrypt(body, Type1Eexec.CharStringSeed);
        return plain.Length >= LenIV ? plain.AsSpan(LenIV) : ReadOnlySpan<byte>.Empty;
    }

    // ---- writing -----------------------------------------------------------------

    /// <summary>
    /// The private section without some glyphs, and with some subroutines emptied to a bare <c>return</c>.
    /// </summary>
    internal byte[] PrivateWithout(IEnumerable<Glyph> glyphs, IEnumerable<Subroutine> emptied)
    {
        var changes = glyphs.Select(glyph => (glyph.Start, End: SkipLineEnd(Private, glyph.End), With: Array.Empty<byte>())).ToList();
        foreach (var subroutine in emptied)
        {
            var body = ReturnOnly(subroutine);
            changes.Add((subroutine.LengthStart, subroutine.LengthEnd,
                System.Text.Encoding.ASCII.GetBytes(body.Length.ToString(CultureInfo.InvariantCulture))));
            changes.Add((subroutine.BodyStart, subroutine.BodyEnd, body));
        }
        return Changed(Private.AsSpan(), 0, changes.OrderBy(change => change.Start));
    }

    /// <summary>The cleartext without some lines of the built-in encoding.</summary>
    internal byte[] ClearTextWithout(IEnumerable<EncodingEntry> entries) =>
        Changed(_data.AsSpan(0, _sections.ClearEnd), _sections.ClearStart,
            entries.Select(entry => (entry.Start, SkipLineEnd(_data, entry.End), Array.Empty<byte>())));

    /// <summary>The private section with its glyphs in the order of <paramref name="order"/>, which names each once.</summary>
    internal byte[] PrivateInOrder(IReadOnlyList<Glyph> order)
    {
        var changes = Glyphs.Zip(order, (slot, glyph) => (slot.Start, slot.End, With: Private[glyph.Start..glyph.End])).ToList();
        // The room the dictionary was made with is the number of glyphs there once were.
        var reader = new Reader(Private);
        reader.P = Private.AsSpan(0, Glyphs[0].Start).LastIndexOf("/CharStrings"u8) + "/CharStrings".Length;
        reader.SkipWhite();
        var count = reader.P;
        if (reader.Int(out _)) changes.Insert(0, (count, reader.P, Ascii(Glyphs.Count)));
        return Changed(Private.AsSpan(), 0, changes);
    }

    /// <summary>The cleartext with other lines in the place of those of the built-in encoding.</summary>
    internal byte[] ClearTextWithEncoding(IEnumerable<(int Code, string Name)> encoding)
    {
        var lines = Encoding.Zip(encoding, (slot, entry) =>
            (slot.Start, slot.End, System.Text.Encoding.Latin1.GetBytes(string.Create(CultureInfo.InvariantCulture, $"dup {entry.Code} /{entry.Name} put"))));
        return Changed(_data.AsSpan(0, _sections.ClearEnd), _sections.ClearStart, lines);
    }

    private static byte[] Ascii(int number) =>
        System.Text.Encoding.ASCII.GetBytes(number.ToString(CultureInfo.InvariantCulture));

    /// <summary>The program with these two sections, encrypted and framed as it was; what follows them is copied.</summary>
    internal File Write(byte[] clearText, byte[] privateSection)
    {
        var encrypted = Type1Eexec.Encrypt(privateSection, Type1Eexec.EexecSeed);
        if (_sections.Framing == Type1Eexec.Framing.Hex) encrypted = Type1Eexec.ToAsciiHex(encrypted);
        var isPfb = _sections.Framing == Type1Eexec.Framing.Pfb;
        var rest = _data[_sections.EncryptedEnd..];
        byte[] data =
        [
            .. isPfb ? PfbHeader(1, clearText.Length) : [], .. clearText,
            .. isPfb ? PfbHeader(2, encrypted.Length) : [], .. encrypted, .. rest,
        ];
        return new File(data, clearText.Length, encrypted.Length, rest.Length);
    }

    private static byte[] Changed(ReadOnlySpan<byte> source, int from, IEnumerable<(int Start, int End, byte[] With)> changes)
    {
        var output = new MemoryStream();
        var at = from;
        foreach (var (start, end, with) in changes)
        {
            output.Write(source[at..start]);
            output.Write(with);
            at = end;
        }
        output.Write(source[at..]);
        return output.ToArray();
    }

    /// <summary>A subroutine that only returns, encrypted as the font's others are, with its original leading bytes.</summary>
    private byte[] ReturnOnly(Subroutine subroutine)
    {
        if (LenIV < 0) return [11];
        var lead = Type1Eexec.Decrypt(StoredBody(subroutine), Type1Eexec.CharStringSeed).AsSpan(0, LenIV).ToArray();
        return Type1Eexec.Encrypt([.. lead, 11], Type1Eexec.CharStringSeed);
    }

    private static int SkipLineEnd(byte[] data, int p)
    {
        if (p < data.Length && data[p] == '\r') p++;
        if (p < data.Length && data[p] == '\n') p++;
        else if (p < data.Length && data[p] == ' ') p++;
        return p;
    }

    private static byte[] PfbHeader(int type, int length) =>
        [0x80, (byte)type, (byte)length, (byte)(length >> 8), (byte)(length >> 16), (byte)(length >> 24)];

    // ---- reading: the sections ---------------------------------------------------

    private static Sections ReadSections(byte[] data, int? length1, int? length2)
    {
        var start = Type1Eexec.EncryptedStart(data);
        if (start < 0) throw new FontEditRefusedException("its Type1 program has no eexec section");
        if (data[0] == 0x80) return ReadPfb(data, start);
        if (data[start] == 0x80)
            throw new FontEditRefusedException("its Type1 program's eexec section is PFB-framed but its cleartext is not");
        if (Type1Eexec.LooksLikeAsciiHex(data, start))
        {
            var encrypted = Type1Eexec.ReadAsciiHex(data, start, out var hexEnd);
            return new(Type1Eexec.Framing.Hex, 0, start, encrypted, hexEnd);
        }
        var end = BinaryEnd(data, start, length1, length2);
        return new(Type1Eexec.Framing.Binary, 0, start, data[start..end], end);
    }

    /// <summary>
    /// PFB: an ASCII segment (0x80 0x01, little-endian length) holding the
    /// cleartext, then binary segments (0x80 0x02) holding the encrypted
    /// section, then the rest. A length that runs past the stream is clamped.
    /// </summary>
    private static Sections ReadPfb(byte[] data, int encryptedStart)
    {
        int SegmentEnd(int at) =>
            (int)Math.Min(at + 6L + BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(at + 2, 4)), data.Length);
        bool IsBinarySegment(int at) => at + 6 <= data.Length && data[at] == 0x80 && data[at + 1] == 2;

        var clearEnd = data.Length < 6 || data[1] != 1 ? -1 : SegmentEnd(0);
        if (encryptedStart > clearEnd || !IsBinarySegment(clearEnd))
            throw new FontEditRefusedException("its Type1 program's PFB segments could not be read");
        var end = clearEnd;
        while (IsBinarySegment(end)) end = SegmentEnd(end);
        return new(Type1Eexec.Framing.Pfb, 6, clearEnd, Type1Eexec.TryReadPfbBinarySegments(data, clearEnd)!, end);
    }

    private static int BinaryEnd(byte[] data, int start, int? length1, int? length2)
    {
        if (length1 == start && length2 is > 0 && length1 + length2 <= data.Length)
            return length1.Value + length2.Value;
        if (data.AsSpan(Math.Max(start, data.Length - 1100)).IndexOf("cleartomark"u8) < 0)
            return data.Length;
        // Lengths that miss (issue3928): the zeros before cleartomark, as FreeType finds them.
        return TrailerStart(data, start)
            ?? throw new FontEditRefusedException("its Type1 program's /Length1 and /Length2 do not give the encrypted section");
    }

    /// <summary>
    /// Where the encrypted section ends when the lengths do not say: before the
    /// run of at least 64 ASCII zeros that ends at the last <c>cleartomark</c>,
    /// just after the decrypted <c>closefile</c> (ciphertext bytes can be zeros
    /// or white space too, so the run alone does not give the boundary). Null
    /// when either is missing.
    /// </summary>
    private static int? TrailerStart(byte[] data, int encStart)
    {
        var mark = data.AsSpan(encStart).LastIndexOf("cleartomark"u8);
        if (mark < 0) return null;
        var p = encStart + mark;
        var zeros = 0;
        while (p > encStart && (data[p - 1] == '0' || Type1Eexec.IsAsciiWhite(data[p - 1])))
        {
            p--;
            if (data[p] == '0') zeros++;
        }
        if (zeros < 64) return null;
        var plain = Type1Eexec.Decrypt(data.AsSpan(encStart, Math.Min(p + 70, encStart + mark) - encStart), Type1Eexec.EexecSeed);
        var closefile = plain.AsSpan().LastIndexOf("closefile"u8);
        if (closefile < 0) return null;
        var end = encStart + closefile + "closefile".Length;
        return end <= encStart + mark ? end : null;
    }

    // ---- reading: the private section --------------------------------------------

    /// <summary>The <c>/Subrs</c> by number; none when the font has no such array.</summary>
    private static Dictionary<int, Subroutine> ReadSubroutines(Reader reader)
    {
        const string unreadable = "its Type1 /Subrs could not be read";
        var subroutines = new Dictionary<int, Subroutine>();
        reader.P = 4;
        var at = reader.IndexOf("/Subrs", 4);
        if (at < 0) return subroutines;
        reader.P = at + "/Subrs".Length;
        if (!reader.Int(out _) || reader.Token() != "array") throw new FontEditRefusedException(unreadable);
        while (true)
        {
            var mark = reader.P;
            if (reader.Token() != "dup")
            {
                reader.P = mark;
                return subroutines;
            }
            if (!reader.Int(out var index)) throw new FontEditRefusedException(unreadable);
            reader.SkipWhite();
            var lengthStart = reader.P;
            if (!reader.Int(out var length)) throw new FontEditRefusedException(unreadable);
            var lengthEnd = reader.P;
            if (reader.Token() is not ("RD" or "-|") || !reader.Binary(length, out var start) || !reader.Close("NP", "|", "put"))
                throw new FontEditRefusedException(unreadable);
            subroutines[index] = new(start, start + length, lengthStart, lengthEnd);
        }
    }

    /// <summary>The <c>/CharStrings</c>, looked for after what <paramref name="reader"/> has read.</summary>
    private static List<Glyph> ReadGlyphs(Reader reader, out int at)
    {
        const string unreadable = "its Type1 /CharStrings could not be read";
        at = reader.IndexOf("/CharStrings", reader.P);
        if (at < 0) throw new FontEditRefusedException("its Type1 program has no /CharStrings");
        reader.P = at + "/CharStrings".Length;
        if (!reader.Int(out _) || reader.Token() != "dict" || reader.Token() != "dup" || reader.Token() != "begin")
            throw new FontEditRefusedException(unreadable);
        var glyphs = new List<Glyph>();
        while (true)
        {
            reader.SkipWhite();
            var start = reader.P;
            if (!reader.Slash())
                return reader.Token() == "end" ? glyphs : throw new FontEditRefusedException(unreadable);
            // The empty name "/" is a valid key (bug1252420's Garamond has one).
            var name = reader.NameBody();
            if (!reader.Int(out var length) || reader.Token() is not ("RD" or "-|")
                || !reader.Binary(length, out var bodyStart) || !reader.Close("ND", "|-", "def"))
                throw new FontEditRefusedException(unreadable);
            glyphs.Add(new Glyph(name, start, reader.P, bodyStart, bodyStart + length));
        }
    }

    private static int ReadLenIV(Reader reader, int before)
    {
        var at = reader.IndexOf("/lenIV", 4);
        if (at < 0 || at >= before) return 4; // Type 1 Font Format §5.7: the default when /lenIV is absent
        reader.P = at + "/lenIV".Length;
        return reader.Int(out var lenIV) ? lenIV : throw new FontEditRefusedException("its Type1 /lenIV could not be read");
    }

    /// <summary>The <c>dup code /name put</c> entries of the cleartext, as Type1BuiltInEncoding reads them.</summary>
    private static List<EncodingEntry> ReadEncoding(byte[] data, int clearEnd)
    {
        var entries = new List<EncodingEntry>();
        var reader = new Reader(data[..clearEnd]);
        var from = 0;
        int at;
        while ((at = reader.IndexOf("dup", from)) >= 0)
        {
            reader.P = at + 3;
            from = at + 3;
            if (at > 0 && !Reader.IsDelimiterOrWhite(data[at - 1])) continue;
            if (!reader.Int(out var code) || code is < 0 or >= 256) continue;
            reader.SkipWhite();
            if (!reader.Slash()) continue;
            var name = reader.Token();
            if (name.Length == 0 || reader.Token() != "put") continue;
            entries.Add(new EncodingEntry(code, name, at, reader.P));
            from = reader.P;
        }
        return entries;
    }

    private sealed class Reader(byte[] data)
    {
        public int P;

        public int IndexOf(string needle, int from) =>
            from > data.Length ? -1 : data.AsSpan(from).IndexOf(System.Text.Encoding.ASCII.GetBytes(needle)) is var i and >= 0 ? from + i : -1;

        public static bool IsDelimiterOrWhite(byte b) => Type1Eexec.IsAsciiWhite(b) || b is (byte)'/' or (byte)'[' or (byte)']'
            or (byte)'{' or (byte)'}' or (byte)'(' or (byte)')' or (byte)'<' or (byte)'>';

        public void SkipWhite()
        {
            while (P < data.Length && Type1Eexec.IsAsciiWhite(data[P])) P++;
        }

        /// <summary>Move past a slash; false when there is none here.</summary>
        public bool Slash()
        {
            if (P >= data.Length || data[P] != '/') return false;
            P++;
            return true;
        }

        /// <summary>The characters of a name after its slash, up to a delimiter or white space; possibly none.</summary>
        public string NameBody()
        {
            var start = P;
            while (P < data.Length && !IsDelimiterOrWhite(data[P])) P++;
            return System.Text.Encoding.Latin1.GetString(data, start, P - start);
        }

        public string Token()
        {
            SkipWhite();
            var start = P;
            while (P < data.Length && !IsDelimiterOrWhite(data[P])) P++;
            return System.Text.Encoding.Latin1.GetString(data, start, P - start);
        }

        public bool Int(out int value)
        {
            var mark = P;
            var token = Token();
            if (int.TryParse(token, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out value))
                return true;
            P = mark;
            return false;
        }

        /// <summary>One space after RD, then <paramref name="length"/> bytes.</summary>
        public bool Binary(int length, out int start)
        {
            start = P + 1;
            if (length < 0 || P >= data.Length || !Type1Eexec.IsAsciiWhite(data[P]) || start + length > data.Length) return false;
            P = start + length;
            return true;
        }

        /// <summary>The closing token of an entry: <paramref name="a"/>, <paramref name="b"/>, or <c>noaccess</c> <paramref name="noaccessThen"/>.</summary>
        public bool Close(string a, string b, string noaccessThen)
        {
            var token = Token();
            if (token == a || token == b) return true;
            return token == "noaccess" && Token() == noaccessThen;
        }
    }
}
