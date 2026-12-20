using System.Text;

namespace Excise.Core.Fonts;

/// <summary>
/// #2167: remove glyphs from an embedded Type 1 program (<c>/FontFile</c>).
/// A Type 1 font addresses glyphs by name, so a removed glyph's
/// <c>/CharStrings</c> entry is deleted, name and outline together, and so is
/// any <c>dup code /name put</c> line of the program's built-in encoding that
/// names it. Every other byte is kept: the cleartext, the Private dictionary,
/// every <c>/Subrs</c> entry and every kept charstring, still encrypted as it
/// was. The edit is read back and compared before it is returned.
/// </summary>
/// <remarks>
/// The encrypted section stays as it was stored: binary, hex, or in PFB
/// segments (issue14462). Refused rather than guessed: an encrypted section
/// whose end the stream lengths do not give, PFB segments out of order, a <c>/Subrs</c> or
/// <c>/CharStrings</c> entry in a shape this does not read, a charstring
/// operator it does not know. A subroutine only removed glyphs reach is
/// emptied to a bare <c>return</c>: an outline fragment or a hint set (whose
/// stems identify the glyph) goes with them, and the <c>/Subrs</c> numbering
/// stays. One a remaining glyph reaches is part of that glyph and stays, and
/// so do subroutines 0-3, whose content the format fixes (§8.4). A <c>seac</c>
/// glyph's base and accent are kept with it and removed with it.
/// Glyphs are identified by their index in the <c>/CharStrings</c> dictionary.
/// </remarks>
internal static class Type1GlyphEditor
{
    /// <summary>The glyph names in <c>/CharStrings</c> order, and the indices of those that draw an outline.</summary>
    public sealed record Glyphs(IReadOnlyList<string> Names, IReadOnlySet<int> Outlines);

    /// <summary>The edited program, its three segment lengths and the glyphs it no longer has.</summary>
    public sealed record Edit(byte[] Data, int Length1, int Length2, int Length3, IReadOnlySet<int> Removed,
        IReadOnlyList<string> RemovedNames, IReadOnlyList<int> EmptiedSubrs);

    private sealed record Entry(string Name, int Start, int End, int BodyStart, int BodyEnd);
    private sealed record EncodingEntry(int Code, string Name, int Start, int End);

    private sealed class Program
    {
        public required byte[] Data;
        public required Type1Eexec.Framing Framing;
        public required int ClearStart;          // the cleartext: [ClearStart, ClearEnd) of Data
        public required int ClearEnd;
        public required int EncEnd;
        public required byte[] Plain;            // decrypted, with the four leading bytes
        public required int CharStringsStart;    // offset in Plain of "/CharStrings"
        public required List<Entry> CharStrings;
        public required Dictionary<int, (int Start, int End)> Subrs;
        public required Dictionary<int, (int Start, int End)> SubrLengthTokens;
        public required int LenIV;
        public required List<EncodingEntry> Encoding;
    }

    /// <summary>What running a charstring does: draws a path, draws part of it from a subroutine, uses seac.</summary>
    private sealed record CharStringInfo(bool HasPath, IReadOnlySet<int> Subrs, (int Base, int Accent)? Seac);

    public static Glyphs? ReadGlyphs(byte[] data, int? length1, int? length2, out string? refusal)
    {
        var program = Parse(data, length1, length2, out refusal);
        if (program == null) return null;
        var outlines = new HashSet<int>();
        for (var i = 0; i < program.CharStrings.Count; i++)
        {
            var info = Analyze(program, Body(program, program.CharStrings[i]));
            if (info == null) { refusal = $"its Type1 glyph /{program.CharStrings[i].Name} could not be read"; return null; }
            if (info.HasPath || info.Seac != null) outlines.Add(i);
        }
        return new Glyphs(program.CharStrings.Select(e => e.Name).ToList(), outlines);
    }

    /// <summary>
    /// The program without the glyphs <paramref name="remove"/>, or null: with a
    /// <paramref name="refusal"/> when it cannot be edited safely, without one when
    /// nothing is left to remove after <paramref name="keep"/>. The built-in
    /// encoding is edited only when it lists mostly glyphs in <paramref name="drawnBefore"/>.
    /// </summary>
    public static Edit? RemoveGlyphs(byte[] data, int? length1, int? length2, IReadOnlySet<int> remove,
        IReadOnlySet<int> keep, IReadOnlySet<int> drawnBefore, out string? refusal)
    {
        var program = Parse(data, length1, length2, out refusal);
        if (program == null) return null;
        var names = program.CharStrings.Select(e => e.Name).ToList();
        var indexOf = new Dictionary<string, int>(StringComparer.Ordinal);
        for (var i = 0; i < names.Count; i++) indexOf.TryAdd(names[i], i);

        var infos = new CharStringInfo[names.Count];
        for (var i = 0; i < names.Count; i++)
        {
            var info = Analyze(program, Body(program, program.CharStrings[i]));
            if (info == null) { refusal = $"its Type1 glyph /{names[i]} could not be read"; return null; }
            infos[i] = info;
        }

        // A seac glyph draws its base and accent: keep them with a kept glyph,
        // and remove them with a removed one unless something kept draws them.
        var kept = new HashSet<int>(keep);
        if (indexOf.TryGetValue(".notdef", out var notdef)) kept.Add(notdef);
        foreach (var i in kept.ToList())
            foreach (var c in SeacComponents(infos, i, indexOf)) kept.Add(c);
        var removed = new HashSet<int>(remove.Where(i => i >= 0 && i < names.Count));
        foreach (var i in removed.ToList())
            foreach (var c in SeacComponents(infos, i, indexOf)) removed.Add(c);
        removed.ExceptWith(kept);
        if (removed.Count == 0) return null;

        // Subroutines that only removed glyphs reach go with them.
        var reachedByRemaining = Enumerable.Range(0, names.Count).Where(i => !removed.Contains(i))
            .SelectMany(i => infos[i].Subrs).ToHashSet();
        var emptied = removed.SelectMany(i => infos[i].Subrs).Distinct()
            .Where(s => s > 3 && !reachedByRemaining.Contains(s) && program.Subrs.ContainsKey(s)
                && !Decode(program, SubrBody(program, s)).SequenceEqual(new byte[] { 11 }))
            .OrderBy(s => s).ToList();

        // The private section without the removed entries, the emptied subroutines' bodies replaced.
        var splices = new List<(int Start, int End, byte[] With)>();
        foreach (var entry in program.CharStrings.Where((_, i) => removed.Contains(i)))
            splices.Add((entry.Start, SkipLineEnd(program.Plain, entry.End), Array.Empty<byte>()));
        foreach (var s in emptied)
        {
            var body = EmptySubr(program, s);
            var (lenStart, lenEnd) = program.SubrLengthTokens[s];
            splices.Add((lenStart, lenEnd, Encoding.ASCII.GetBytes(body.Length.ToString(System.Globalization.CultureInfo.InvariantCulture))));
            splices.Add((program.Subrs[s].Start, program.Subrs[s].End, body));
        }
        var plain = new MemoryStream();
        var at = 0;
        foreach (var (start, end, with) in splices.OrderBy(x => x.Start))
        {
            plain.Write(program.Plain, at, start - at);
            plain.Write(with);
            at = end;
        }
        plain.Write(program.Plain, at, program.Plain.Length - at);
        var expectedPlain = plain.ToArray();

        // The cleartext without the built-in encoding lines naming them.
        var removedNames = new HashSet<string>(removed.Select(i => names[i]), StringComparer.Ordinal);
        var encodingIndices = program.Encoding.Select(e => indexOf.GetValueOrDefault(e.Name, -1)).ToList();
        var editEncoding = SfntGlyphEditor.TracksUsage(encodingIndices, drawnBefore);
        var clear = new MemoryStream();
        at = program.ClearStart;
        if (editEncoding)
            foreach (var entry in program.Encoding.Where(e => removedNames.Contains(e.Name)))
            {
                clear.Write(program.Data, at, entry.Start - at);
                at = SkipLineEnd(program.Data, entry.End);
            }
        clear.Write(program.Data, at, program.ClearEnd - at);

        var encrypted = Type1Eexec.Encrypt(expectedPlain, Type1Eexec.EexecSeed);
        var encoded = program.Framing == Type1Eexec.Framing.Hex ? Type1Eexec.ToAsciiHex(encrypted) : encrypted;
        var output = new MemoryStream();
        if (program.Framing == Type1Eexec.Framing.Pfb) output.Write(PfbHeader(1, (int)clear.Length));
        output.Write(clear.ToArray());
        if (program.Framing == Type1Eexec.Framing.Pfb) output.Write(PfbHeader(2, encoded.Length));
        output.Write(encoded);
        output.Write(program.Data, program.EncEnd, program.Data.Length - program.EncEnd);
        var edited = output.ToArray();
        var length1Out = (int)clear.Length;
        var length2Out = encoded.Length;
        var length3Out = program.Data.Length - program.EncEnd;

        // Read it back: everything kept is byte for byte what it was.
        var back = Parse(edited, length1Out, length2Out, out _);
        if (back == null
            || !back.CharStrings.Select(e => e.Name).SequenceEqual(names.Where((_, i) => !removed.Contains(i)))
            || !back.Plain.AsSpan().SequenceEqual(expectedPlain)
            || back.LenIV != program.LenIV
            || back.Subrs.Count != program.Subrs.Count
            || back.Subrs.Any(s => !program.Subrs.ContainsKey(s.Key)
                || (emptied.Contains(s.Key)
                    ? !Decode(back, SubrBody(back, s.Key)).SequenceEqual(new byte[] { 11 })
                    : !SubrBody(back, s.Key).SequenceEqual(SubrBody(program, s.Key))))
            || !KeptBodiesEqual(program, back, removed)
            || !back.Encoding.Select(e => (e.Code, e.Name)).SequenceEqual(
                program.Encoding.Where(e => !editEncoding || !removedNames.Contains(e.Name)).Select(e => (e.Code, e.Name))))
        {
            refusal = "its Type1 program did not read back unchanged after the edit";
            return null;
        }

        return new Edit(edited, length1Out, length2Out, length3Out, removed,
            removed.OrderBy(i => i).Select(i => names[i]).ToList(), emptied);
    }

    private static bool KeptBodiesEqual(Program before, Program after, HashSet<int> removed)
    {
        var j = 0;
        for (var i = 0; i < before.CharStrings.Count; i++)
        {
            if (removed.Contains(i)) continue;
            if (!Body(after, after.CharStrings[j++]).SequenceEqual(Body(before, before.CharStrings[i]))) return false;
        }
        return j == after.CharStrings.Count;
    }

    private static IEnumerable<int> SeacComponents(CharStringInfo[] infos, int i, Dictionary<string, int> indexOf)
    {
        if (infos[i].Seac is not { } seac) yield break;
        foreach (var code in new[] { seac.Base, seac.Accent })
            if (code is >= 0 and < 256 && StandardEncoding.Names[code] is { } name && indexOf.TryGetValue(name, out var c))
                yield return c;
    }

    private static ReadOnlySpan<byte> SubrBody(Program program, int index)
    {
        var (start, end) = program.Subrs[index];
        return program.Plain.AsSpan(start, end - start);
    }

    /// <summary>A subroutine that only returns, encrypted as the font's others are, with its original leading bytes.</summary>
    private static byte[] EmptySubr(Program program, int index)
    {
        if (program.LenIV < 0) return [11];
        var lead = Type1Eexec.Decrypt(SubrBody(program, index), Type1Eexec.CharStringSeed).AsSpan(0, program.LenIV).ToArray();
        return Type1Eexec.Encrypt([.. lead, 11], Type1Eexec.CharStringSeed);
    }

    private static int SkipLineEnd(byte[] data, int p)
    {
        if (p < data.Length && data[p] == '\r') p++;
        if (p < data.Length && data[p] == '\n') p++;
        else if (p < data.Length && data[p] == ' ') p++;
        return p;
    }

    // ---- reading -----------------------------------------------------------------

    private static ReadOnlySpan<byte> Body(Program program, Entry entry) =>
        Decode(program, program.Plain.AsSpan(entry.BodyStart, entry.BodyEnd - entry.BodyStart));

    private static ReadOnlySpan<byte> Decode(Program program, ReadOnlySpan<byte> body)
    {
        // §7.3: lenIV -1 means the charstrings are not encrypted.
        if (program.LenIV < 0) return body;
        var plain = Type1Eexec.Decrypt(body, Type1Eexec.CharStringSeed);
        return plain.Length >= program.LenIV ? plain.AsSpan(program.LenIV) : ReadOnlySpan<byte>.Empty;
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

    private static byte[] PfbHeader(int type, int length) =>
        [0x80, (byte)type, (byte)length, (byte)(length >> 8), (byte)(length >> 16), (byte)(length >> 24)];

    private static Program? Parse(byte[] data, int? length1, int? length2, out string? refusal)
    {
        refusal = null;
        var encStart = Type1Eexec.EncryptedStart(data);
        if (encStart < 0) { refusal = "its Type1 program has no eexec section"; return null; }

        byte[] encrypted;
        int encEnd, clearStart = 0, clearEnd = encStart;
        Type1Eexec.Framing framing;
        if (data[0] == 0x80)
        {
            // PFB: an ASCII segment (0x80 0x01, little-endian length) holding the
            // cleartext, then binary segments (0x80 0x02) holding the encrypted
            // section, then the rest. A length that runs past the stream is clamped.
            framing = Type1Eexec.Framing.Pfb;
            if (data.Length < 6 || data[1] != 1) { refusal = "its Type1 program's PFB segments could not be read"; return null; }
            clearStart = 6;
            clearEnd = (int)Math.Min(6L + System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(2, 4)), data.Length);
            if (encStart > clearEnd || clearEnd + 6 > data.Length || data[clearEnd] != 0x80 || data[clearEnd + 1] != 2)
            {
                refusal = "its Type1 program's PFB segments could not be read";
                return null;
            }
            encrypted = Type1Eexec.TryReadPfbBinarySegments(data, clearEnd)!;
            encEnd = clearEnd;
            while (encEnd + 6 <= data.Length && data[encEnd] == 0x80 && data[encEnd + 1] == 2)
                encEnd = (int)Math.Min(encEnd + 6L + System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(encEnd + 2, 4)), data.Length);
        }
        else if (data[encStart] == 0x80)
        {
            refusal = "its Type1 program's eexec section is PFB-framed but its cleartext is not";
            return null;
        }
        else if (Type1Eexec.LooksLikeAsciiHex(data, encStart))
        {
            framing = Type1Eexec.Framing.Hex;
            encrypted = Type1Eexec.ReadAsciiHex(data, encStart, out encEnd);
        }
        else
        {
            framing = Type1Eexec.Framing.Binary;
            if (length1 == encStart && length2 is > 0 && length1 + length2 <= data.Length)
                encEnd = length1.Value + length2.Value;
            else if (data.AsSpan(Math.Max(encStart, data.Length - 1100)).IndexOf("cleartomark"u8) < 0)
                encEnd = data.Length;
            else if (TrailerStart(data, encStart) is int trailer)
                encEnd = trailer;   // lengths that miss (issue3928): the zeros before cleartomark, as FreeType finds them
            else
            {
                refusal = "its Type1 program's /Length1 and /Length2 do not give the encrypted section";
                return null;
            }
            encrypted = data[encStart..encEnd];
        }
        if (encrypted.Length <= 4) { refusal = "its Type1 program has no private section"; return null; }
        var plain = Type1Eexec.Decrypt(encrypted, Type1Eexec.EexecSeed);

        var reader = new Reader(plain);
        var subrs = new Dictionary<int, (int, int)>();
        var subrLengths = new Dictionary<int, (int, int)>();
        var subrsAt = reader.IndexOf("/Subrs", 4);
        var searchFrom = 4;
        if (subrsAt >= 0)
        {
            reader.P = subrsAt + "/Subrs".Length;
            if (!reader.Int(out _) || reader.Token() != "array") { refusal = "its Type1 /Subrs could not be read"; return null; }
            while (true)
            {
                var mark = reader.P;
                if (reader.Token() != "dup") { reader.P = mark; break; }
                var ok = reader.Int(out var index);
                reader.SkipWhite();
                var lengthStart = reader.P;
                var length = 0;
                ok = ok && reader.Int(out length);
                var lengthEnd = reader.P;
                if (!ok || reader.Token() is not ("RD" or "-|")
                    || !reader.Binary(length, out var start)
                    || !reader.Close("NP", "|", "put"))
                {
                    refusal = "its Type1 /Subrs could not be read";
                    return null;
                }
                subrs[index] = (start, start + length);
                subrLengths[index] = (lengthStart, lengthEnd);
            }
            searchFrom = reader.P;
        }

        var charStringsAt = reader.IndexOf("/CharStrings", searchFrom);
        if (charStringsAt < 0) { refusal = "its Type1 program has no /CharStrings"; return null; }
        reader.P = charStringsAt + "/CharStrings".Length;
        if (!reader.Int(out _) || reader.Token() != "dict" || reader.Token() != "dup" || reader.Token() != "begin")
        {
            refusal = "its Type1 /CharStrings could not be read";
            return null;
        }
        var entries = new List<Entry>();
        while (true)
        {
            reader.SkipWhite();
            var start = reader.P;
            if (start < plain.Length && plain[start] == '/')
            {
                reader.P++;
                // The empty name "/" is a valid key (bug1252420's Garamond has one).
                var name = reader.NameBody();
                if (!reader.Int(out var length) || reader.Token() is not ("RD" or "-|")
                    || !reader.Binary(length, out var bodyStart) || !reader.Close("ND", "|-", "def"))
                {
                    refusal = "its Type1 /CharStrings could not be read";
                    return null;
                }
                entries.Add(new Entry(name, start, reader.P, bodyStart, bodyStart + length));
                continue;
            }
            if (reader.Token() != "end") { refusal = "its Type1 /CharStrings could not be read"; return null; }
            break;
        }

        var lenIV = 4; // Type 1 Font Format §5.7: the default when /lenIV is absent
        var lenIVAt = reader.IndexOf("/lenIV", 4);
        if (lenIVAt >= 0 && lenIVAt < charStringsAt)
        {
            reader.P = lenIVAt + "/lenIV".Length;
            if (!reader.Int(out lenIV)) { refusal = "its Type1 /lenIV could not be read"; return null; }
        }

        return new Program
        {
            Data = data,
            Framing = framing,
            ClearStart = clearStart,
            ClearEnd = clearEnd,
            EncEnd = encEnd,
            Plain = plain,
            CharStringsStart = charStringsAt,
            CharStrings = entries,
            Subrs = subrs,
            SubrLengthTokens = subrLengths,
            LenIV = lenIV,
            Encoding = ReadEncoding(data, clearEnd),
        };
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
            if (reader.P >= clearEnd || data[reader.P] != '/') continue;
            reader.P++;
            var name = reader.Token();
            if (name.Length == 0 || reader.Token() != "put") continue;
            entries.Add(new EncodingEntry(code, name, at, reader.P));
            from = reader.P;
        }
        return entries;
    }

    /// <summary>
    /// Run a charstring (Type 1 Font Format §6) far enough to know whether it
    /// draws a path, whether any of that path is drawn inside a subroutine,
    /// and its seac components. A <c>callsubr</c> runs the subroutine on the
    /// caller's stack, as an interpreter does: hint replacement's subroutine 4
    /// (<c>1 3 callothersubr pop callsubr</c>) calls the subroutine number the
    /// glyph pushed. Null for an operator this does not know, a missing or too
    /// deeply nested subroutine, or a malformed number.
    /// </summary>
    private static CharStringInfo? Analyze(Program program, ReadOnlySpan<byte> cs)
    {
        var state = new RunState();
        return Run(program, cs, state, depth: 0) == RunEnd.Failed ? null
            : new CharStringInfo(state.HasPath, state.Called, state.Seac);
    }

    private sealed class RunState
    {
        public readonly List<int> Stack = new();
        public readonly Stack<int> Ps = new();
        public bool HasPath;
        public readonly HashSet<int> Called = new();
        public (int, int)? Seac;

        public int Pop()
        {
            if (Stack.Count == 0) return 0;
            var v = Stack[^1];
            Stack.RemoveAt(Stack.Count - 1);
            return v;
        }
    }

    private enum RunEnd { Return, EndChar, Failed }

    private static RunEnd Run(Program program, ReadOnlySpan<byte> cs, RunState st, int depth)
    {
        for (var i = 0; i < cs.Length; i++)
        {
            int b = cs[i];
            if (b >= 32)
            {
                if (b <= 246) st.Stack.Add(b - 139);
                else if (b <= 250) { if (++i >= cs.Length) return RunEnd.Failed; st.Stack.Add((b - 247) * 256 + cs[i] + 108); }
                else if (b <= 254) { if (++i >= cs.Length) return RunEnd.Failed; st.Stack.Add(-(b - 251) * 256 - cs[i] - 108); }
                else { if (i + 4 >= cs.Length) return RunEnd.Failed; st.Stack.Add((cs[i + 1] << 24) | (cs[i + 2] << 16) | (cs[i + 3] << 8) | cs[i + 4]); i += 4; }
                continue;
            }
            if (b == 12)
            {
                if (++i >= cs.Length) return RunEnd.Failed;
                switch (cs[i])
                {
                    case 6: // seac: asb adx ady bchar achar
                        if (st.Stack.Count < 5) return RunEnd.Failed;
                        st.Seac = (st.Stack[^2], st.Stack[^1]);
                        st.Stack.Clear();
                        break;
                    case 16: // callothersubr: args... n othersubr
                        {
                            st.Pop();
                            var n = st.Pop();
                            if (n < 0 || n > st.Stack.Count) return RunEnd.Failed;
                            var args = st.Stack.GetRange(st.Stack.Count - n, n);
                            st.Stack.RemoveRange(st.Stack.Count - n, n);
                            for (var k = args.Count - 1; k >= 0; k--) st.Ps.Push(args[k]);
                            break;
                        }
                    case 17: st.Stack.Add(st.Ps.Count > 0 ? st.Ps.Pop() : 0); break; // pop
                    case 12: { var d = st.Pop(); var a = st.Pop(); st.Stack.Add(d == 0 ? 0 : a / d); break; } // div
                    case 0: case 1: case 2: case 7: case 33: st.Stack.Clear(); break; // dotsection vstem3 hstem3 sbw setcurrentpoint
                    default: return RunEnd.Failed;
                }
                continue;
            }
            switch (b)
            {
                case 10: // callsubr
                    {
                        var index = st.Pop();
                        if (depth >= 10 || !program.Subrs.TryGetValue(index, out var range)) return RunEnd.Failed;
                        st.Called.Add(index);
                        var inner = new RunState();
                        inner.Stack.AddRange(st.Stack);
                        foreach (var v in st.Ps.Reverse()) inner.Ps.Push(v);
                        var end = Run(program, Decode(program, program.Plain.AsSpan(range.Start, range.End - range.Start)), inner, depth + 1);
                        if (end == RunEnd.Failed) return end;
                        st.Stack.Clear();
                        st.Stack.AddRange(inner.Stack);
                        st.Ps.Clear();
                        foreach (var v in inner.Ps.Reverse()) st.Ps.Push(v);
                        st.HasPath |= inner.HasPath;
                        st.Called.UnionWith(inner.Called);
                        st.Seac ??= inner.Seac;
                        if (end == RunEnd.EndChar) return end;
                        break;
                    }
                case 11: return RunEnd.Return;                       // return
                case 14: return RunEnd.EndChar;                      // endchar
                case 4:
                case 5:
                case 6:
                case 7:
                case 8:
                case 9:
                case 21:
                case 22:
                case 30:
                case 31:
                    st.HasPath = true; st.Stack.Clear(); break;      // path construction
                case 1: case 3: case 13: st.Stack.Clear(); break;    // hstem vstem hsbw
                // 15: undocumented, used by some old fonts as an absolute moveto
                // before the outline; FreeType pops its operands and draws nothing.
                case 15: st.Stack.Clear(); break;
                default: return RunEnd.Failed;
            }
        }
        return RunEnd.Return;
    }

    private sealed class Reader(byte[] data)
    {
        public int P;

        public int IndexOf(string needle, int from) =>
            from > data.Length ? -1 : data.AsSpan(from).IndexOf(Encoding.ASCII.GetBytes(needle)) is var i and >= 0 ? from + i : -1;

        public static bool IsDelimiterOrWhite(byte b) => Type1Eexec.IsAsciiWhite(b) || b is (byte)'/' or (byte)'[' or (byte)']'
            or (byte)'{' or (byte)'}' or (byte)'(' or (byte)')' or (byte)'<' or (byte)'>';

        public void SkipWhite()
        {
            while (P < data.Length && Type1Eexec.IsAsciiWhite(data[P])) P++;
        }

        /// <summary>The characters of a name after its slash, up to a delimiter or white space; possibly none.</summary>
        public string NameBody()
        {
            var start = P;
            while (P < data.Length && !IsDelimiterOrWhite(data[P])) P++;
            return Encoding.Latin1.GetString(data, start, P - start);
        }

        public string Token()
        {
            SkipWhite();
            var start = P;
            while (P < data.Length && !IsDelimiterOrWhite(data[P])) P++;
            return Encoding.Latin1.GetString(data, start, P - start);
        }

        public bool Int(out int value)
        {
            var mark = P;
            var token = Token();
            if (int.TryParse(token, System.Globalization.NumberStyles.AllowLeadingSign, System.Globalization.CultureInfo.InvariantCulture, out value))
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
