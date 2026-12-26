using System;
using System.Collections.Generic;
using System.Linq;

namespace Excise.Core.Fonts;

/// <summary>
/// #1920: empty some glyphs of a CID-keyed CFF program (a <c>/FontFile3</c>
/// <c>/CIDFontType0C</c>, or the <c>CFF </c> table of an OpenType one) and keep
/// every other byte that describes a kept glyph. Glyph ids do not change: the
/// CharStrings INDEX is rebuilt with each emptied glyph's charstring replaced by
/// the font's own empty charstring, and only the offsets of structures stored
/// after it move. Everything else (charset, FDSelect, FDArray, Private DICTs) is
/// copied byte for byte.
/// </summary>
/// <remarks>
/// A name-keyed CFF (a Type 1 font's <c>/Type1C</c> program) spells each glyph's
/// name in its charset, so there a removed glyph is always deleted
/// (<see cref="RemoveNamedGlyphs"/>). A subroutine only the removed glyphs
/// call is emptied to a <c>return</c> of the same length, so an outline fragment that lived
/// there goes with them; one a kept glyph still calls stays. Refused rather
/// than guessed: more than one font in the set, a charstring the walker
/// cannot follow, and an offset that must move but is not encoded in five bytes.
/// <para>#2167: where the charset lists only the CIDs the document draws, an
/// emptied glyph would still be named by its CID, so the glyph is deleted
/// instead (<c>DeleteCore</c>): charset, FDSelect and CharStrings lose it, later
/// glyph ids move down, and the program is written out again. Only a bare
/// CIDFontType0C program may take that, since nothing outside it addresses a
/// glyph id; the OpenType route never reaches it.</para>
/// </remarks>
internal static class CffGlyphEditor
{
    private const int OpCharset = 15, OpEncoding = 16, OpCharStrings = 17, OpPrivate = 18, OpSubrs = 19;
    private const int OpCharstringType = 1206, OpRos = 1230, OpFdArray = 1236, OpFdSelect = 1237;

    private sealed record DictOperand(int Position, int Length, int Value);

    private sealed class Dict
    {
        public Dictionary<int, List<DictOperand>> Ops { get; } = new();
    }

    private sealed class Parsed
    {
        public required byte[] Data;
        public required int TopDictStart;
        public required int TopDictEnd;
        public required int NameIndexStart;
        public required int TopIndexStart;
        public required int StringIndexStart;
        public required int GsubrEnd;
        public required List<(int Start, int End)> FdDictRanges;
        public required Dict Top;
        public required int GlobalSubrCount;
        public required List<(int Offset, int Length)> CharStrings;
        public required int CharStringsStart;
        public required int CharStringsEnd;
        public required List<(int Start, Dict Dict)> FdDicts;
        public int[]? GidToCid;
    }

    /// <summary>CID → GID through the charset of a CID-keyed CFF; null when it is not one or cannot be read.</summary>
    public static Dictionary<int, int>? CidToGid(byte[] cff)
    {
        try
        {
            var p = Parse(cff);
            if (p?.GidToCid == null) return null;
            var map = new Dictionary<int, int>();
            for (var gid = 0; gid < p.GidToCid.Length; gid++)
                map.TryAdd(p.GidToCid[gid], gid);
            return map;
        }
        catch (Exception ex) when (ex is IndexOutOfRangeException or ArgumentException or InvalidOperationException)
        {
            return null;
        }
    }

    /// <summary>Glyphs whose charstring draws a mark; null when unreadable. A glyph that only calls a subroutine is two bytes and still draws.</summary>
    public static HashSet<int>? OutlineGids(byte[] cff)
    {
        try
        {
            var p = Parse(cff);
            if (p == null) return null;
            var set = new HashSet<int>();
            for (var g = 0; g < p.CharStrings.Count; g++)
            {
                var (off, len) = p.CharStrings[g];
                if (DrawsOutline(p.Data.AsSpan(off, len))) set.Add(g);
            }
            return set;
        }
        catch (Exception ex) when (ex is IndexOutOfRangeException or ArgumentException or InvalidOperationException)
        {
            return null;
        }
    }

    /// <summary>
    /// The program with <paramref name="blank"/> glyphs emptied, or null and a
    /// <paramref name="refusal"/>. <paramref name="drawnCids"/> are the CIDs the
    /// document drew before the redaction: the charset is refused when it lists
    /// mostly those (it would still name the removed CIDs).
    /// </summary>
    public static byte[]? BlankGlyphs(byte[] cff, IReadOnlySet<int> blank, IReadOnlySet<int> drawnCids, out string? refusal)
        => BlankCore(cff, blank, drawnCids, mayDelete: false, out _, out refusal);

    /// <summary>
    /// As <see cref="BlankGlyphs"/>, but where the charset lists only the drawn
    /// CIDs the glyphs are deleted rather than refused;
    /// <paramref name="removedCids"/> names the CIDs whose glyphs were deleted
    /// outright (the charset no longer lists them), or is null when glyphs were
    /// only emptied. A caller must take those CIDs out of the descriptor's
    /// <c>/CIDSet</c> too. Only for a bare CIDFontType0C program: inside an sfnt
    /// other tables share the glyph ids, so that route uses the overload above,
    /// which refuses instead of deleting.
    /// </summary>
    public static byte[]? BlankOrDeleteGlyphs(byte[] cff, IReadOnlySet<int> blank, IReadOnlySet<int> drawnCids,
        out IReadOnlySet<int>? removedCids, out string? refusal)
        => BlankCore(cff, blank, drawnCids, mayDelete: true, out removedCids, out refusal);

    private static byte[]? BlankCore(byte[] cff, IReadOnlySet<int> blank, IReadOnlySet<int> drawnCids, bool mayDelete,
        out IReadOnlySet<int>? removedCids, out string? refusal)
    {
        removedCids = null;
        try
        {
            return BlankOrDelete(cff, blank, drawnCids, mayDelete, ref removedCids, out refusal);
        }
        catch (Exception ex) when (ex is IndexOutOfRangeException or ArgumentException or InvalidOperationException)
        {
            removedCids = null;
            refusal = "its CFF program could not be read (" + ex.Message + ")";
            return null;
        }
    }

    private static byte[]? BlankOrDelete(byte[] cff, IReadOnlySet<int> blank, IReadOnlySet<int> drawnCids, bool mayDelete,
        ref IReadOnlySet<int>? removedCids, out string? refusal)
    {
        refusal = null;
        var p = Parse(cff);
        if (p == null) { refusal = "its CFF program could not be read"; return null; }
        if (p.GidToCid == null) { refusal = "its CFF program is name-keyed (the charset names each glyph)"; return null; }
        if (p.CharStrings.Count < 2) return cff;

        var count = p.CharStrings.Count;
        var targets = blank.Where(g => g > 0 && g < count).ToHashSet();
        if (targets.Count == 0) return cff;
        if (p.GlobalSubrCount > 0 || HasLocalSubrs(p))
        {
            var emptied = EmptyExclusiveSubroutines(cff, targets, out refusal);
            if (emptied == null) return null;
            if (!ReferenceEquals(emptied, cff))
            {
                cff = emptied;
                p = Parse(cff);
                if (p?.GidToCid == null) { refusal = "its CFF program could not be read after emptying subroutines"; return null; }
                count = p.CharStrings.Count;
            }
        }

        // #2167: a charset that lists the drawn CIDs only would still name the
        // removed ones next to an emptied charstring, so there the glyph is
        // deleted (charset, FDSelect and CharStrings), not emptied.
        var listed = new HashSet<int>(p.GidToCid[1..]);
        var undrawnListed = listed.Count(c => !drawnCids.Contains(c));
        if (listed.Count > 0 && undrawnListed * 2 < listed.Count)
        {
            if (!mayDelete)
            {
                refusal = "its CFF charset lists the drawn CIDs only, so it would still list the removed ones";
                return null;
            }
            var deleted = DeleteCore(p, targets, out refusal);
            if (deleted != null) removedCids = targets.Select(g => p.GidToCid[g]).ToHashSet();
            return deleted;
        }

        var empty = EmptyCharString(p, targets, drawnCids);

        // Rebuild the CharStrings INDEX.
        var items = new List<byte[]>(count);
        for (var g = 0; g < count; g++)
        {
            var (off, len) = p.CharStrings[g];
            items.Add(targets.Contains(g) ? empty : p.Data.AsSpan(off, len).ToArray());
        }
        var newIndex = BuildIndex(items);
        var oldStart = p.CharStringsStart;
        var oldEnd = p.CharStringsEnd;
        var delta = newIndex.Length - (oldEnd - oldStart);

        var output = new byte[p.Data.Length + delta];
        Array.Copy(p.Data, 0, output, 0, oldStart);
        Array.Copy(newIndex, 0, output, oldStart, newIndex.Length);
        Array.Copy(p.Data, oldEnd, output, oldStart + newIndex.Length, p.Data.Length - oldEnd);

        if (delta != 0)
        {
            int Map(int pos) => pos >= oldEnd ? pos + delta : pos;
            var slots = new List<DictOperand>();
            foreach (var op in new[] { OpCharset, OpEncoding, OpFdArray, OpFdSelect })
                if (p.Top.Ops.TryGetValue(op, out var operands) && operands.Count >= 1)
                    slots.Add(operands[0]);
            if (p.Top.Ops.TryGetValue(OpPrivate, out var priv) && priv.Count >= 2) slots.Add(priv[1]);
            foreach (var (_, fd) in p.FdDicts)
                if (fd.Ops.TryGetValue(OpPrivate, out var fdPriv) && fdPriv.Count >= 2) slots.Add(fdPriv[1]);

            foreach (var slot in slots)
            {
                // Encoding (16) values 0 and 1 are predefined encodings, not offsets.
                if (slot.Value <= 1 || slot.Value < oldEnd) continue;
                if (slot.Length != 5)
                {
                    refusal = "a CFF offset after the CharStrings would move but is not encoded in five bytes";
                    return null;
                }
                var at = Map(slot.Position);
                var v = slot.Value + delta;
                output[at] = 29;
                output[at + 1] = (byte)(v >> 24);
                output[at + 2] = (byte)(v >> 16);
                output[at + 3] = (byte)(v >> 8);
                output[at + 4] = (byte)v;
            }
        }

        // Read the result back: every kept charstring and the charset unchanged.
        var check = Parse(output);
        if (check?.GidToCid == null || check.CharStrings.Count != count ||
            !check.GidToCid.AsSpan().SequenceEqual(p.GidToCid))
        {
            refusal = "its CFF program did not read back unchanged after the edit";
            return null;
        }
        for (var g = 0; g < count; g++)
        {
            var (o1, l1) = p.CharStrings[g];
            var (o2, l2) = check.CharStrings[g];
            var expected = targets.Contains(g) ? empty : p.Data.AsSpan(o1, l1);
            if (!check.Data.AsSpan(o2, l2).SequenceEqual(expected))
            {
                refusal = "its CFF program did not read back unchanged after the edit";
                return null;
            }
        }
        return output;
    }

    // ---- deleting glyphs (#2167) -------------------------------------------------

    /// <summary>
    /// The program without the <paramref name="targets"/> glyphs: their
    /// charstrings, charset CIDs and FDSelect entries are gone and later glyph
    /// ids move down. Safe only where nothing outside the CFF addresses a glyph
    /// id: a bare CIDFontType0C program, which a CID reaches through the charset
    /// (ISO 32000-2 §9.7.4.2). Exclusive subroutines are emptied before this runs. The
    /// program is written out again in one fixed order (header, Name, Top DICT,
    /// String and Global Subr INDEXes, charset, FDSelect, CharStrings, FDArray,
    /// Private DICTs) with every offset in five bytes; every byte that describes
    /// a kept glyph is copied, and the result is read back by CID.
    /// </summary>
    private static byte[]? DeleteCore(Parsed p, HashSet<int> targets, out string? refusal)
    {
        refusal = null;
        var d = p.Data;
        var count = p.CharStrings.Count;
        var top = ReadDictOrdered(d, p.TopDictStart, p.TopDictEnd);
        if (top.Any(e => e.Op == OpEncoding))
        {
            refusal = "its CID-keyed CFF program has an /Encoding offset the editor does not move";
            return null;
        }
        if (!p.Top.Ops.TryGetValue(OpFdSelect, out var fdSelectOp) || fdSelectOp.Count < 1 || p.FdDicts.Count == 0)
        {
            refusal = "its CID-keyed CFF program has no FDSelect or FDArray";
            return null;
        }
        var fdOfGid = ReadFdSelect(d, fdSelectOp[0].Value, count, out var fdSelectFormat);
        var charsetFormat = d[p.Top.Ops[OpCharset][0].Value];
        // The shapes a real font has needed so far (#2167 corpus: charset 0 or 1,
        // FDSelect 0 or 3, one FD). Another is refused until a font needs it and
        // a test covers it.
        if (charsetFormat is not (0 or 1) || fdSelectFormat is not (0 or 3) || p.FdDicts.Count != 1)
        {
            refusal = $"its CFF charset format {charsetFormat}, FDSelect format {fdSelectFormat} with {p.FdDicts.Count} font dictionaries is not one the editor deletes glyphs from";
            return null;
        }

        var keptGids = Enumerable.Range(0, count).Where(g => !targets.Contains(g)).ToList();
        var newCids = keptGids.Select(g => p.GidToCid![g]).ToArray();
        var newFds = keptGids.Select(g => fdOfGid[g]).ToArray();

        // Private DICTs, each with the local Subrs INDEX that may follow it.
        var privates = new List<(int Size, byte[] Block)>();
        var topPrivate = PrivateBlock(d, p.Top, out var why);
        if (why != null) { refusal = why; return null; }
        var fdPrivates = new List<(int Size, byte[] Block)?>();
        foreach (var (_, fd) in p.FdDicts)
        {
            fdPrivates.Add(PrivateBlock(d, fd, out why));
            if (why != null) { refusal = why; return null; }
        }

        var header = d.AsSpan(0, d[2]).ToArray();
        var nameIndex = d.AsSpan(p.NameIndexStart, p.TopIndexStart - p.NameIndexStart).ToArray();
        var stringAndGsubrs = d.AsSpan(p.StringIndexStart, p.GsubrEnd - p.StringIndexStart).ToArray();
        var charset = WriteCharset(newCids, charsetFormat);
        var fdSelect = WriteFdSelect(newFds, fdSelectFormat);
        var charStrings = BuildIndex(keptGids.Select(g => d.AsSpan(p.CharStrings[g].Offset, p.CharStrings[g].Length).ToArray()).ToList());
        var fdDictEntries = p.FdDictRanges.Select(f => ReadDictOrdered(d, f.Start, f.End)).ToList();

        // Offsets are five bytes wide, so the sizes do not depend on the values.
        var offsets = new Dictionary<int, int> { [OpCharset] = 0, [OpCharStrings] = 0, [OpFdArray] = 0, [OpFdSelect] = 0 };
        var topBytes = EncodeDict(d, top, offsets, topPrivate is { } tp0 ? (tp0.Size, 0) : null);
        var topIndex = BuildIndex(new List<byte[]> { topBytes });
        var fdArray = BuildIndex(fdDictEntries.Select((e, i) => EncodeDict(d, e, null, fdPrivates[i] is { } fp ? (fp.Size, 0) : null)).ToList());

        var pos = header.Length + nameIndex.Length + topIndex.Length + stringAndGsubrs.Length;
        offsets[OpCharset] = pos; pos += charset.Length;
        offsets[OpFdSelect] = pos; pos += fdSelect.Length;
        offsets[OpCharStrings] = pos; pos += charStrings.Length;
        offsets[OpFdArray] = pos; pos += fdArray.Length;
        (int Size, int Offset)? topPrivateAt = null;
        if (topPrivate is { } tp) { topPrivateAt = (tp.Size, pos); pos += tp.Block.Length; }
        var fdPrivateAt = new List<(int, int)?>();
        foreach (var fp in fdPrivates)
        {
            if (fp is { } f) { fdPrivateAt.Add((f.Size, pos)); pos += f.Block.Length; }
            else fdPrivateAt.Add(null);
        }

        topBytes = EncodeDict(d, top, offsets, topPrivateAt);
        topIndex = BuildIndex(new List<byte[]> { topBytes });
        fdArray = BuildIndex(fdDictEntries.Select((e, i) => EncodeDict(d, e, null, fdPrivateAt[i])).ToList());

        var output = new List<byte>(pos);
        output.AddRange(header);
        output.AddRange(nameIndex);
        output.AddRange(topIndex);
        output.AddRange(stringAndGsubrs);
        output.AddRange(charset);
        output.AddRange(fdSelect);
        output.AddRange(charStrings);
        output.AddRange(fdArray);
        if (topPrivate is { } tpb) output.AddRange(tpb.Block);
        foreach (var fp in fdPrivates)
            if (fp is { } f) output.AddRange(f.Block);
        var result = output.ToArray();
        if (result.Length != pos) { refusal = "its CFF program was laid out inconsistently"; return null; }

        // Read it back: every kept CID keeps its charstring, FD and Private DICT; the removed CIDs are gone.
        var check = Parse(result);
        if (check?.GidToCid == null || !check.GidToCid.AsSpan().SequenceEqual(newCids) || check.CharStrings.Count != keptGids.Count
            || !ReadFdSelect(result, check.Top.Ops[OpFdSelect][0].Value, keptGids.Count, out _).AsSpan().SequenceEqual(newFds)
            || check.FdDicts.Count != p.FdDicts.Count)
        {
            refusal = "its CFF program did not read back as expected after the edit";
            return null;
        }
        for (var g = 0; g < keptGids.Count; g++)
        {
            var (o1, l1) = p.CharStrings[keptGids[g]];
            var (o2, l2) = check.CharStrings[g];
            if (!d.AsSpan(o1, l1).SequenceEqual(result.AsSpan(o2, l2)))
            {
                refusal = "its CFF program did not read back as expected after the edit";
                return null;
            }
        }
        for (var i = 0; i < p.FdDicts.Count; i++)
        {
            if (!SamePrivate(d, p.FdDicts[i].Dict, result, check.FdDicts[i].Dict))
            {
                refusal = "its CFF program did not read back as expected after the edit";
                return null;
            }
        }
        if (!SamePrivate(d, p.Top, result, check.Top))
        {
            refusal = "its CFF program did not read back as expected after the edit";
            return null;
        }
        return result;
    }

    // ---- name-keyed programs (#2167) ---------------------------------------------

    private const int StandardStringCount = 391;

    /// <summary>The Top DICT operators whose operand is a string id: version, Notice, FullName, FamilyName, Weight, Copyright, PostScript, BaseFontName.</summary>
    private static readonly int[] StringOperators = { 0, 1, 2, 3, 4, 1200, 1221, 1222 };

    /// <summary>The glyphs of a name-keyed program by glyph id, and the names its own encoding gives each code; null when it is not one or cannot be read.</summary>
    public static Type1GlyphEditor.Glyphs? ReadNamedGlyphs(byte[] cff, out string?[]? builtInEncoding)
    {
        builtInEncoding = null;
        var font = CffParser.Parse(cff);
        if (font == null || font.IsCidKeyed || OutlineGids(cff) is not { } outlines) return null;
        builtInEncoding = font.BuiltInEncodingNames;
        return new Type1GlyphEditor.Glyphs(font.GlyphNames.Select(n => n ?? "").ToList(), outlines);
    }

    /// <summary>
    /// The name-keyed program without the <paramref name="remove"/> glyphs, or
    /// null and a <paramref name="refusal"/>: their charstrings, charset and
    /// encoding entries are gone, a name of their own in the String INDEX is
    /// emptied, and later glyph ids move down. Safe only for a simple font's bare
    /// <c>/Type1C</c> program, whose glyphs are found by name (ISO 32000-2
    /// §9.6.5.2). Every byte that describes a kept glyph is copied, and the result
    /// is read back.
    /// </summary>
    public static Type1GlyphEditor.Edit? RemoveNamedGlyphs(byte[] cff, IReadOnlySet<int> remove, out string? refusal)
    {
        try
        {
            return RemoveNamedCore(cff, remove, out refusal);
        }
        catch (Exception ex) when (ex is IndexOutOfRangeException or ArgumentException or InvalidOperationException)
        {
            refusal = "its CFF program could not be read (" + ex.Message + ")";
            return null;
        }
    }

    private static Type1GlyphEditor.Edit? RemoveNamedCore(byte[] d, IReadOnlySet<int> remove, out string? refusal)
    {
        refusal = null;
        var p = Parse(d);
        var names = CffParser.Parse(d)?.GlyphNames;
        if (p == null || p.GidToCid != null || names == null || names.Length != p.CharStrings.Count)
        {
            refusal = "its CFF program is not name-keyed or could not be read";
            return null;
        }
        if (p.Top.Ops.TryGetValue(OpCharstringType, out var type) && (type.Count < 1 || type[0].Value != 2))
        {
            refusal = "its CFF program does not hold Type 2 charstrings";
            return null;
        }

        var count = p.CharStrings.Count;
        var removed = remove.Where(g => g > 0 && g < count).ToHashSet();
        if (removed.Count == 0) return null;
        if (p.GlobalSubrCount > 0 || HasLocalSubrs(p))
        {
            var emptied = EmptyExclusiveSubroutines(d, removed, out refusal);
            if (emptied == null) return null;
            d = emptied;
            p = Parse(d);
            names = CffParser.Parse(d)?.GlyphNames;
            if (p == null || names == null || names.Length != p.CharStrings.Count)
            {
                refusal = "its CFF program could not be read after emptying subroutines";
                return null;
            }
            count = p.CharStrings.Count;
        }

        // An accented glyph can be drawn from two others, named in its endchar
        // (Technical Note #5177, appendix C); deleting either would break it.
        if (!CharStringsAreReadable(p, allowSubroutines: true, out var drawnFromOthers) || drawnFromOthers)
        {
            refusal = "its CFF program has a glyph drawn from other glyphs, or one that could not be read";
            return null;
        }

        var charsetOffset = p.Top.Ops.TryGetValue(OpCharset, out var cs) && cs.Count >= 1 ? cs[0].Value : 0;
        if (charsetOffset <= 2 || d[charsetOffset] is not (0 or 1))
        {
            refusal = "its CFF charset is predefined or in a format the editor does not delete glyphs from";
            return null;
        }
        var charsetFormat = d[charsetOffset];
        var sids = ReadCharset(d, charsetOffset, count);
        var keptGids = Enumerable.Range(0, count).Where(g => !removed.Contains(g)).ToList();
        var newSids = keptGids.Select(g => sids[g]).ToArray();

        // A custom encoding lists the codes of glyphs 1, 2, ... (§12); 0 and 1 are predefined.
        var encodingOffset = p.Top.Ops.TryGetValue(OpEncoding, out var enc) && enc.Count >= 1 ? enc[0].Value : 0;
        var encoding = Array.Empty<byte>();
        if (encodingOffset > 1)
        {
            if (d[encodingOffset] != 0)
            {
                refusal = $"its CFF encoding format {d[encodingOffset]} is not one the editor deletes glyphs from";
                return null;
            }
            int coded = d[encodingOffset + 1];
            var codes = keptGids.Where(g => g > 0 && g <= coded).Select(g => d[encodingOffset + 1 + g]).ToArray();
            encoding = new[] { (byte)0, (byte)codes.Length }.Concat(codes).ToArray();
        }

        // A removed glyph's own name is emptied, not taken out, so the other string ids stay.
        var strings = ReadIndex(d, p.StringIndexStart, out var stringEnd);
        var usedSids = newSids.Concat(StringOperators.Where(p.Top.Ops.ContainsKey).SelectMany(op => p.Top.Ops[op]).Select(o => o.Value)).ToHashSet();
        var droppedSids = removed.Select(g => sids[g]).Where(s => s >= StandardStringCount && !usedSids.Contains(s)).ToHashSet();
        var stringIndex = droppedSids.Count == 0
            ? d.AsSpan(p.StringIndexStart, stringEnd - p.StringIndexStart).ToArray()
            : BuildIndex(strings.Select((s, i) => droppedSids.Contains(StandardStringCount + i) ? Array.Empty<byte>() : d.AsSpan(s.Offset, s.Length).ToArray()).ToList());

        var topPrivate = PrivateBlock(d, p.Top, out refusal);
        if (refusal != null) return null;

        var top = ReadDictOrdered(d, p.TopDictStart, p.TopDictEnd);
        var header = d.AsSpan(0, d[2]).ToArray();
        var nameIndex = d.AsSpan(p.NameIndexStart, p.TopIndexStart - p.NameIndexStart).ToArray();
        var gsubrs = d.AsSpan(stringEnd, p.GsubrEnd - stringEnd).ToArray();
        var charset = WriteCharset(newSids, charsetFormat);
        var charStrings = BuildIndex(keptGids.Select(g => d.AsSpan(p.CharStrings[g].Offset, p.CharStrings[g].Length).ToArray()).ToList());

        // Offsets are five bytes wide, so the Top DICT's size does not depend on their values.
        var offsets = new Dictionary<int, int> { [OpCharset] = 0, [OpCharStrings] = 0 };
        if (encoding.Length > 0) offsets[OpEncoding] = 0;
        byte[] TopIndex(int privateOffset) => BuildIndex(new List<byte[]>
            { EncodeDict(d, top, offsets, topPrivate is { } tp ? (tp.Size, privateOffset) : null) });
        var pos = header.Length + nameIndex.Length + TopIndex(0).Length + stringIndex.Length + gsubrs.Length;
        offsets[OpCharset] = pos; pos += charset.Length;
        if (encoding.Length > 0) offsets[OpEncoding] = pos;
        pos += encoding.Length;
        offsets[OpCharStrings] = pos; pos += charStrings.Length;

        var result = new[]
        {
            header, nameIndex, TopIndex(pos), stringIndex, gsubrs, charset, encoding, charStrings,
            topPrivate?.Block ?? Array.Empty<byte>(),
        }.SelectMany(part => part).ToArray();

        // Read it back: every kept glyph has its name, charstring and code; the removed names are gone.
        var check = Parse(result);
        var readBack = CffParser.Parse(result);
        var codesBefore = CffParser.Parse(d)!.BuiltInEncodingNames;
        var keptNames = keptGids.Select(g => names[g]).ToArray();
        var removedNames = removed.Select(g => names[g]).Where(n => n != null && !keptNames.Contains(n)).ToHashSet();
        var expectedCodes = encoding.Length == 0 ? codesBefore : codesBefore?.Select(n => n != null && removedNames.Contains(n) ? null : n).ToArray();
        var same = check != null && readBack != null && check.CharStrings.Count == keptGids.Count
            && readBack.GlyphNames.SequenceEqual(keptNames)
            && (expectedCodes ?? []).SequenceEqual(readBack.BuiltInEncodingNames ?? [])
            && SamePrivate(d, p.Top, result, check.Top);
        for (var g = 0; same && g < keptGids.Count; g++)
        {
            var (o1, l1) = p.CharStrings[keptGids[g]];
            var (o2, l2) = check!.CharStrings[g];
            same = d.AsSpan(o1, l1).SequenceEqual(result.AsSpan(o2, l2));
        }
        if (!same)
        {
            refusal = "its CFF program did not read back as expected after the edit";
            return null;
        }
        return new Type1GlyphEditor.Edit(result, 0, 0, 0, removed, removedNames.Select(n => n!).ToList(), Array.Empty<int>());
    }

    /// <summary>
    /// Whether a Type 2 charstring draws its glyph alone: it ends in an
    /// <c>endchar</c> without the four operands that name a base and an accent.
    /// False too for one that calls a subroutine or uses an operator this does
    /// not follow (Technical Note #5177 §4).
    /// </summary>
    private static bool IsSelfContained(ReadOnlySpan<byte> cs)
    {
        int operands = 0, stems = 0;
        for (var i = 0; i < cs.Length;)
        {
            int b = cs[i];
            if (b >= 32 || b == 28)
            {
                operands++;
                i += b switch { 28 => 3, 255 => 5, >= 247 => 2, _ => 1 };
                continue;
            }
            switch (b)
            {
                case 14: // endchar
                    return operands < 4;
                case 1 or 3 or 18 or 23: // hstem vstem hstemhm vstemhm
                    stems += operands / 2;
                    i++;
                    break;
                case 19 or 20: // hintmask cntrmask; operands before one are an implied vstem
                    stems += operands / 2;
                    i += 1 + (stems + 7) / 8;
                    break;
                case 4 or 5 or 6 or 7 or 8 or 21 or 22 or 24 or 25 or 26 or 27 or 30 or 31: // moves, lines, curves
                    i++;
                    break;
                case 12 when i + 1 < cs.Length && cs[i + 1] is >= 34 and <= 37: // flex
                    i += 2;
                    break;
                default:
                    return false;
            }
            operands = 0;
        }
        return false;
    }

    private static bool SamePrivate(byte[] a, Dict da, byte[] b, Dict db)
    {
        var hasA = da.Ops.TryGetValue(OpPrivate, out var pa) && pa.Count >= 2;
        var hasB = db.Ops.TryGetValue(OpPrivate, out var pb) && pb.Count >= 2;
        if (hasA != hasB) return false;
        if (!hasA) return true;
        return pa![0].Value == pb![0].Value && a.AsSpan(pa[1].Value, pa[0].Value).SequenceEqual(b.AsSpan(pb[1].Value, pb[0].Value));
    }

    /// <summary>
    /// A DICT's Private DICT bytes and the local Subrs INDEX straight after
    /// them, copied as one block so the Subrs offset (relative to the Private
    /// DICT) stays right. Null when the DICT has no Private; a Subrs INDEX
    /// anywhere else is refused rather than copied with what lies between.
    /// </summary>
    private static (int Size, byte[] Block)? PrivateBlock(byte[] d, Dict dict, out string? refusal)
    {
        refusal = null;
        if (!dict.Ops.TryGetValue(OpPrivate, out var priv) || priv.Count < 2) return null;
        int size = priv[0].Value, offset = priv[1].Value;
        var pd = ReadPrivate(d, size, offset);
        var end = offset + size;
        if (pd.Ops.TryGetValue(OpSubrs, out var subrs) && subrs.Count >= 1)
        {
            if (subrs[0].Value != size)
            {
                refusal = "its CFF local Subrs INDEX does not follow its Private DICT";
                return null;
            }
            ReadIndex(d, end, out end);
        }
        return (size, d.AsSpan(offset, end - offset).ToArray());
    }

    private sealed record DictEntry(int Op, List<DictOperand> Operands, int OpStart, int OpLength);

    /// <summary>A DICT's operators in the order they are written (§4 of Technical Note #5176).</summary>
    private static List<DictEntry> ReadDictOrdered(byte[] d, int start, int end)
    {
        var entries = new List<DictEntry>();
        var operands = new List<DictOperand>();
        var i = start;
        while (i < end)
        {
            int b = d[i];
            if (b <= 21)
            {
                var len = b == 12 ? 2 : 1;
                entries.Add(new DictEntry(b == 12 ? 1200 + d[i + 1] : b, operands, i, len));
                i += len;
                operands = new List<DictOperand>();
                continue;
            }
            var operandEnd = NextOperandEnd(d, i);
            operands.Add(new DictOperand(i, operandEnd - i, 0));
            i = operandEnd;
        }
        if (operands.Count > 0) throw new InvalidOperationException("CFF DICT ends with operands");
        return entries;
    }

    private static int NextOperandEnd(byte[] d, int i)
    {
        int b = d[i];
        if (b == 28) return i + 3;
        if (b == 29) return i + 5;
        if (b == 30)
        {
            i++;
            while ((d[i] & 0xF) != 0xF && (d[i] >> 4) != 0xF) i++;
            return i + 1;
        }
        if (b is >= 32 and <= 246) return i + 1;
        if (b is >= 247 and <= 254) return i + 2;
        throw new InvalidOperationException($"CFF DICT byte {b}");
    }

    /// <summary>
    /// The DICT again, operator for operator: offsets named in
    /// <paramref name="offsets"/> and the Private DICT pair are written as
    /// five-byte integers, every other operand byte for byte.
    /// </summary>
    private static byte[] EncodeDict(byte[] d, List<DictEntry> entries, Dictionary<int, int>? offsets, (int Size, int Offset)? privateAt)
    {
        var output = new List<byte>();
        foreach (var e in entries)
        {
            if (offsets != null && offsets.TryGetValue(e.Op, out var value))
                Int5(output, value);
            else if (e.Op == OpPrivate && privateAt is { } pa)
            {
                Int5(output, pa.Size);
                Int5(output, pa.Offset);
            }
            else
                foreach (var operand in e.Operands)
                    output.AddRange(d.AsSpan(operand.Position, operand.Length).ToArray());
            output.AddRange(d.AsSpan(e.OpStart, e.OpLength).ToArray());
        }
        return output.ToArray();

        static void Int5(List<byte> o, int v)
        {
            o.Add(29);
            o.Add((byte)(v >> 24));
            o.Add((byte)(v >> 16));
            o.Add((byte)(v >> 8));
            o.Add((byte)v);
        }
    }

    /// <summary>The charset for glyphs 1.. in format 0 (one CID each) or 1 (ranges of up to 256).</summary>
    private static byte[] WriteCharset(int[] cids, int format)
    {
        var output = new List<byte> { (byte)format };
        if (format == 0)
        {
            for (var g = 1; g < cids.Length; g++) { output.Add((byte)(cids[g] >> 8)); output.Add((byte)cids[g]); }
            return output.ToArray();
        }
        for (var g = 1; g < cids.Length;)
        {
            var first = cids[g];
            var left = 0;
            while (g + left + 1 < cids.Length && cids[g + left + 1] == first + left + 1 && left < 0xFF) left++;
            output.Add((byte)(first >> 8));
            output.Add((byte)first);
            output.Add((byte)left);
            g += left + 1;
        }
        return output.ToArray();
    }

    /// <summary>The FD index of each glyph from an FDSelect in format 0 or 3.</summary>
    private static int[] ReadFdSelect(byte[] d, int offset, int glyphs, out int format)
    {
        format = d[offset];
        var fds = new int[glyphs];
        if (format == 0)
        {
            for (var g = 0; g < glyphs; g++) fds[g] = d[offset + 1 + g];
            return fds;
        }
        if (format != 3) throw new InvalidOperationException($"CFF FDSelect format {format}");
        var ranges = (d[offset + 1] << 8) | d[offset + 2];
        var p = offset + 3;
        for (var r = 0; r < ranges; r++, p += 3)
        {
            var first = (d[p] << 8) | d[p + 1];
            var next = (d[p + 3] << 8) | d[p + 4]; // the next range's first, or the sentinel
            if (first > next || next > glyphs) throw new InvalidOperationException("CFF FDSelect ranges");
            for (var g = first; g < next; g++) fds[g] = d[p + 2];
        }
        if (((d[p] << 8) | d[p + 1]) != glyphs) throw new InvalidOperationException("CFF FDSelect sentinel");
        return fds;
    }

    /// <summary>An FDSelect in format 0 (one FD per glyph) or 3 (a range per run of glyphs with the same FD, then the sentinel).</summary>
    private static byte[] WriteFdSelect(int[] fds, int format)
    {
        if (format == 0) return new[] { (byte)0 }.Concat(fds.Select(f => (byte)f)).ToArray();
        var ranges = new List<(int First, int Fd)>();
        for (var g = 0; g < fds.Length; g++)
            if (g == 0 || fds[g] != fds[g - 1]) ranges.Add((g, fds[g]));
        var output = new List<byte> { 3, (byte)(ranges.Count >> 8), (byte)ranges.Count };
        foreach (var (first, fd) in ranges) { output.Add((byte)(first >> 8)); output.Add((byte)first); output.Add((byte)fd); }
        output.Add((byte)(fds.Length >> 8));
        output.Add((byte)fds.Length);
        return output.ToArray();
    }

    /// <summary>
    /// What an unused glyph looks like in this font, so an emptied one does not
    /// stand out: the most common charstring among glyphs the document never
    /// drew, when it is short; otherwise a bare <c>endchar</c>.
    /// </summary>
    private static byte[] EmptyCharString(Parsed p, HashSet<int> targets, IReadOnlySet<int> drawnCids)
    {
        var counts = new Dictionary<string, (int Count, byte[] Bytes)>();
        for (var g = 1; g < p.CharStrings.Count; g++)
        {
            if (targets.Contains(g) || drawnCids.Contains(p.GidToCid![g])) continue;
            var (off, len) = p.CharStrings[g];
            if (len > 4) continue;
            var bytes = p.Data.AsSpan(off, len).ToArray();
            if (bytes.Length == 0 || bytes[^1] != 14) continue;
            var key = Convert.ToHexString(bytes);
            counts[key] = counts.TryGetValue(key, out var c) ? (c.Count + 1, bytes) : (1, bytes);
        }
        return counts.Count == 0 ? new byte[] { 14 } : counts.Values.MaxBy(c => c.Count).Bytes;
    }

    private static bool HasLocalSubrs(Parsed p)
    {
        IEnumerable<(int Offset, Dict Dict)> privates()
        {
            if (p.Top.Ops.TryGetValue(OpPrivate, out var top) && top.Count >= 2)
                yield return (top[1].Value, ReadPrivate(p.Data, top[0].Value, top[1].Value));
            foreach (var (_, fd) in p.FdDicts)
                if (fd.Ops.TryGetValue(OpPrivate, out var priv) && priv.Count >= 2)
                    yield return (priv[1].Value, ReadPrivate(p.Data, priv[0].Value, priv[1].Value));
        }

        foreach (var (offset, priv) in privates())
        {
            // Subrs is an offset from the start of its Private DICT; an empty INDEX holds nothing.
            if (priv.Ops.TryGetValue(OpSubrs, out var subrs) && subrs.Count >= 1 &&
                ReadIndex(p.Data, offset + subrs[0].Value, out _).Count > 0)
                return true;
        }
        return false;
    }

    private static Dict ReadPrivate(byte[] data, int size, int offset)
    {
        if (offset < 0 || size < 0 || offset + size > data.Length)
            throw new InvalidOperationException("Private DICT out of range");
        return ReadDict(data, offset, offset + size);
    }

    private static Parsed? Parse(byte[] data)
    {
        if (data.Length < 4 || data[0] != 1) return null;
        var pos = (int)data[2];
        var nameStart = pos;
        var names = ReadIndex(data, pos, out pos);
        var topIndexStart = pos;
        var tops = ReadIndex(data, pos, out pos);
        if (names.Count != 1 || tops.Count != 1) return null;
        var stringStart = pos;
        ReadIndex(data, pos, out pos); // String INDEX
        var gsubrs = ReadIndex(data, pos, out var gsubrEnd);
        var (topStart, topLen) = tops[0];
        var top = ReadDict(data, topStart, topStart + topLen);
        if (!top.Ops.TryGetValue(OpCharStrings, out var cs) || cs.Count < 1) return null;
        var csStart = cs[0].Value;
        var charStrings = ReadIndex(data, csStart, out var csEnd);

        var fdDicts = new List<(int, Dict)>();
        var fdRanges = new List<(int, int)>();
        if (top.Ops.TryGetValue(OpFdArray, out var fda) && fda.Count >= 1)
            foreach (var (o, l) in ReadIndex(data, fda[0].Value, out _))
            {
                fdDicts.Add((o, ReadDict(data, o, o + l)));
                fdRanges.Add((o, o + l));
            }

        int[]? gidToCid = null;
        if (top.Ops.ContainsKey(OpRos))
        {
            var charsetOffset = top.Ops.TryGetValue(OpCharset, out var charset) && charset.Count >= 1 ? charset[0].Value : 0;
            gidToCid = ReadCharset(data, charsetOffset, charStrings.Count);
        }

        return new Parsed
        {
            Data = data,
            TopDictStart = topStart,
            TopDictEnd = topStart + topLen,
            NameIndexStart = nameStart,
            TopIndexStart = topIndexStart,
            StringIndexStart = stringStart,
            GsubrEnd = gsubrEnd,
            FdDictRanges = fdRanges,
            Top = top,
            GlobalSubrCount = gsubrs.Count,
            CharStrings = charStrings,
            CharStringsStart = csStart,
            CharStringsEnd = csEnd,
            FdDicts = fdDicts,
            GidToCid = gidToCid,
        };
    }

    private static int[] ReadCharset(byte[] d, int offset, int glyphs)
    {
        var map = new int[glyphs];
        if (offset <= 2)
        {
            // Predefined charsets are for name-keyed fonts; a CID font needs its own.
            throw new InvalidOperationException("CID-keyed CFF without a charset");
        }
        var format = d[offset];
        var p = offset + 1;
        var gid = 1;
        switch (format)
        {
            case 0:
                for (; gid < glyphs; gid++, p += 2) map[gid] = (d[p] << 8) | d[p + 1];
                break;
            case 1:
            case 2:
                while (gid < glyphs)
                {
                    var first = (d[p] << 8) | d[p + 1];
                    var left = format == 1 ? d[p + 2] : (d[p + 2] << 8) | d[p + 3];
                    p += format == 1 ? 3 : 4;
                    for (var k = 0; k <= left && gid < glyphs; k++) map[gid++] = first + k;
                }
                break;
            default:
                throw new InvalidOperationException($"CFF charset format {format}");
        }
        return map;
    }

    private static List<(int Offset, int Length)> ReadIndex(byte[] d, int pos, out int end)
    {
        var count = (d[pos] << 8) | d[pos + 1];
        var items = new List<(int, int)>(count);
        if (count == 0) { end = pos + 2; return items; }
        int offSize = d[pos + 2];
        if (offSize is < 1 or > 4) throw new InvalidOperationException("CFF INDEX offSize");
        int Off(int i)
        {
            var v = 0;
            for (var k = 0; k < offSize; k++) v = (v << 8) | d[pos + 3 + i * offSize + k];
            return v;
        }
        var dataStart = pos + 3 + (count + 1) * offSize - 1;
        for (var i = 0; i < count; i++)
        {
            int a = Off(i), b = Off(i + 1);
            if (b < a || dataStart + b > d.Length) throw new InvalidOperationException("CFF INDEX offsets");
            items.Add((dataStart + a, b - a));
        }
        end = dataStart + Off(count);
        return items;
    }

    private static byte[] BuildIndex(List<byte[]> items)
    {
        long total = 1;
        foreach (var item in items) total += item.Length;
        var offSize = total <= 0xFF ? 1 : total <= 0xFFFF ? 2 : total <= 0xFFFFFF ? 3 : 4;
        var output = new byte[3 + (items.Count + 1) * offSize + (total - 1)];
        output[0] = (byte)(items.Count >> 8);
        output[1] = (byte)items.Count;
        output[2] = (byte)offSize;
        var off = 1;
        var dataPos = 3 + (items.Count + 1) * offSize;
        for (var i = 0; i <= items.Count; i++)
        {
            for (var k = 0; k < offSize; k++)
                output[3 + i * offSize + k] = (byte)(off >> (8 * (offSize - 1 - k)));
            if (i == items.Count) break;
            Array.Copy(items[i], 0, output, dataPos, items[i].Length);
            dataPos += items[i].Length;
            off += items[i].Length;
        }
        return output;
    }

    /// <summary>
    /// The program with every subroutine that only <paramref name="removed"/> glyphs
    /// reach replaced by a <c>return</c> of the same length. Shared subroutines stay.
    /// Null when a charstring cannot be followed.
    /// </summary>
    private static byte[]? EmptyExclusiveSubroutines(byte[] cff, IReadOnlySet<int> removed, out string? refusal)
    {
        refusal = null;
        var p = Parse(cff);
        if (p == null) { refusal = "its CFF program could not be read"; return null; }

        var gsubrs = ReadIndexBytes(cff, GlobalSubrStart(p));
        var locals = LocalSubrSets(p, out refusal);
        if (locals == null) return null;
        var fdOf = FdOfGlyphs(p, out refusal);
        if (fdOf == null) return null;

        var keptLocal = locals.Select(_ => new HashSet<int>()).ToArray();
        var keptGlobal = new HashSet<int>();
        for (var g = 0; g < p.CharStrings.Count; g++)
        {
            if (removed.Contains(g)) continue;
            if (!CollectSubroutines(p, g, fdOf[g], locals, gsubrs, keptLocal, keptGlobal, out refusal))
                return null;
        }
        // A removed glyph whose charstring cannot be followed may still name a
        // subroutine; refuse rather than leave that subroutine's outline in place.
        var seenLocal = locals.Select(_ => new HashSet<int>()).ToArray();
        var seenGlobal = new HashSet<int>();
        foreach (var g in removed)
        {
            if (g <= 0 || g >= p.CharStrings.Count) continue;
            if (!CollectSubroutines(p, g, fdOf[g], locals, gsubrs, seenLocal, seenGlobal, out refusal))
                return null;
        }

        // Keep each emptied subroutine's length so the INDEX, and every offset after it, stays put.
        // A later reader stops at the return; the bytes after it are never run.
        static byte[] Emptied(byte[] body)
        {
            var emptied = new byte[Math.Max(1, body.Length)];
            Array.Fill(emptied, (byte)11);
            return emptied;
        }
        var newGsubrs = gsubrs.Select((body, i) => keptGlobal.Contains(i) ? body : Emptied(body)).ToList();
        var newLocals = locals.Select((set, fd) => set.Select((body, i) => keptLocal[fd].Contains(i) ? body : Emptied(body)).ToList()).ToList();
        var same = gsubrs.Count == newGsubrs.Count && gsubrs.Zip(newGsubrs).All(pair => pair.First.AsSpan().SequenceEqual(pair.Second))
            && locals.SelectMany(s => s).Count() == newLocals.SelectMany(s => s).Count()
            && locals.Zip(newLocals).All(pair => pair.First.Zip(pair.Second).All(b => b.First.AsSpan().SequenceEqual(b.Second)));
        if (same) return cff;

        return RewriteSubroutines(p, newGsubrs, newLocals, out refusal);
    }

    private static int GlobalSubrStart(Parsed p)
    {
        ReadIndex(p.Data, p.StringIndexStart, out var stringEnd);
        return stringEnd;
    }

    private static List<byte[]> ReadIndexBytes(byte[] d, int start)
    {
        var items = ReadIndex(d, start, out _);
        return items.Select(i => d.AsSpan(i.Offset, i.Length).ToArray()).ToList();
    }

    private static int[]? FdOfGlyphs(Parsed p, out string? refusal)
    {
        refusal = null;
        var fds = new int[p.CharStrings.Count];
        if (p.FdDicts.Count == 0) return fds;
        if (!p.Top.Ops.TryGetValue(OpFdSelect, out var sel) || sel.Count < 1)
        {
            refusal = "its CID-keyed CFF program has no FDSelect";
            return null;
        }
        return ReadFdSelect(p.Data, sel[0].Value, p.CharStrings.Count, out _);
    }

    private static List<List<byte[]>>? LocalSubrSets(Parsed p, out string? refusal)
    {
        refusal = null;
        var sets = new List<List<byte[]>>();
        IEnumerable<Dict> dicts = p.FdDicts.Count > 0 ? p.FdDicts.Select(f => f.Dict) : new[] { p.Top };
        foreach (var dict in dicts)
        {
            if (!dict.Ops.TryGetValue(OpPrivate, out var priv) || priv.Count < 2)
            {
                sets.Add(new List<byte[]>());
                continue;
            }
            var pd = ReadPrivate(p.Data, priv[0].Value, priv[1].Value);
            if (!pd.Ops.TryGetValue(OpSubrs, out var subrs) || subrs.Count < 1)
            {
                sets.Add(new List<byte[]>());
                continue;
            }
            if (subrs[0].Value != priv[0].Value)
            {
                refusal = "its CFF local Subrs INDEX does not follow its Private DICT";
                return null;
            }
            sets.Add(ReadIndexBytes(p.Data, priv[1].Value + subrs[0].Value));
        }
        if (sets.Count == 0) sets.Add(new List<byte[]>());
        return sets;
    }

    private static bool CollectSubroutines(Parsed p, int gid, int fd, List<List<byte[]>> locals, List<byte[]> gsubrs,
        HashSet<int>[] localSeen, HashSet<int> globalSeen, out string? refusal)
    {
        refusal = null;
        var local = fd >= 0 && fd < locals.Count ? locals[fd] : new List<byte[]>();
        var seenLocal = fd >= 0 && fd < localSeen.Length ? localSeen[fd] : new HashSet<int>();
        var (off, len) = p.CharStrings[gid];
        if (!WalkGlyph(p.Data.AsSpan(off, len), local, gsubrs, seenLocal, globalSeen, out _))
        {
            refusal = "its CFF program has a charstring that could not be followed";
            return false;
        }
        return true;
    }

    private static int SubrBias(int count) => count < 1240 ? 107 : count < 33900 ? 1131 : 32768;

    private sealed class Type2Walk
    {
        public List<double> Stack { get; } = new(48);
        public int Stems;
        public bool DrawnFromOthers;
        public bool Ended;
        public int Steps;
    }

    /// <summary>Walk one glyph, following the subroutines it calls. The stack and the stem count are shared with those subroutines.</summary>
    private static bool WalkGlyph(ReadOnlySpan<byte> code, List<byte[]> local, List<byte[]> global,
        HashSet<int> localSeen, HashSet<int> globalSeen, out bool drawnFromOthers)
    {
        var walk = new Type2Walk();
        var ok = WalkType2(code, local, global, localSeen, globalSeen, walk, depth: 0);
        drawnFromOthers = walk.DrawnFromOthers;
        return ok;
    }

    /// <summary>Walk a Type 2 charstring far enough to record every subroutine it calls.</summary>
    private static bool WalkType2(ReadOnlySpan<byte> code, List<byte[]> local, List<byte[]> global,
        HashSet<int> localSeen, HashSet<int> globalSeen, Type2Walk walk, int depth)
    {
        if (depth > 10) return false;
        var stack = walk.Stack;
        for (var i = 0; i < code.Length;)
        {
            if (walk.Ended) return true;
            if (++walk.Steps > 200_000) return false;
            int b = code[i++];
            if (b == 28)
            {
                if (i + 1 >= code.Length) return false;
                stack.Add((short)((code[i] << 8) | code[i + 1]));
                i += 2;
                continue;
            }
            if (b >= 32)
            {
                if (b <= 246) stack.Add(b - 139);
                else if (b <= 250) { if (i >= code.Length) return false; stack.Add((b - 247) * 256 + code[i++] + 108); }
                else if (b <= 254) { if (i >= code.Length) return false; stack.Add(-(b - 251) * 256 - code[i++] - 108); }
                else
                {
                    if (i + 3 >= code.Length) return false;
                    stack.Add(((code[i] << 24) | (code[i + 1] << 16) | (code[i + 2] << 8) | code[i + 3]) / 65536.0);
                    i += 4;
                }
                continue;
            }
            switch (b)
            {
                case 1 or 3 or 18 or 23:
                    walk.Stems += stack.Count / 2;
                    stack.Clear();
                    break;
                case 19 or 20:
                    // A hintmask straight after the stem declarations takes any
                    // vertical stems still on the stack (Technical Note #5177).
                    if (stack.Count > 0) walk.Stems += stack.Count / 2;
                    stack.Clear();
                    if (walk.Stems == 0) return false;
                    i += (walk.Stems + 7) / 8;
                    if (i > code.Length) return false;
                    break;
                case 10:
                    if (stack.Count == 0) return false;
                    var li = (int)stack[^1] + SubrBias(local.Count);
                    stack.RemoveAt(stack.Count - 1);
                    if ((uint)li >= (uint)local.Count) return false;
                    localSeen.Add(li);
                    if (!WalkType2(local[li], local, global, localSeen, globalSeen, walk, depth + 1))
                        return false;
                    break;
                case 29:
                    if (stack.Count == 0) return false;
                    var gi = (int)stack[^1] + SubrBias(global.Count);
                    stack.RemoveAt(stack.Count - 1);
                    if ((uint)gi >= (uint)global.Count) return false;
                    globalSeen.Add(gi);
                    if (!WalkType2(global[gi], local, global, localSeen, globalSeen, walk, depth + 1))
                        return false;
                    break;
                case 11:
                    return true;
                case 14:
                    if (stack.Count >= 4) walk.DrawnFromOthers = true;
                    walk.Ended = true;
                    return true;
                case 4 or 5 or 6 or 7 or 8 or 21 or 22 or 24 or 25 or 26 or 27 or 30 or 31:
                    stack.Clear();
                    break;
                case 12:
                    if (i >= code.Length) return false;
                    if (!WalkEscape(code[i++], stack)) return false;
                    break;
                default:
                    return false;
            }
        }
        return true;
    }

    private static bool WalkEscape(int op, List<double> stack)
    {
        switch (op)
        {
            case 34 or 35 or 36 or 37: // flex
                stack.Clear();
                return true;
            case 3 or 4 or 10 or 11 or 12 or 15 or 24: // and or add sub div eq mul
                if (stack.Count < 2) return false;
                stack.RemoveAt(stack.Count - 1);
                return true;
            case 5 or 9 or 14 or 26: // not abs neg sqrt
                return stack.Count >= 1;
            case 18: // drop
                if (stack.Count == 0) return false;
                stack.RemoveAt(stack.Count - 1);
                return true;
            case 27: // dup
                if (stack.Count == 0) return false;
                stack.Add(stack[^1]);
                return true;
            case 28: // exch
                if (stack.Count < 2) return false;
                (stack[^1], stack[^2]) = (stack[^2], stack[^1]);
                return true;
            case 22: // ifelse
                if (stack.Count < 4) return false;
                stack.RemoveRange(stack.Count - 3, 3);
                return true;
            case 23: // random
                stack.Add(0);
                return true;
            case 29: // index
                if (stack.Count < 1) return false;
                stack.RemoveAt(stack.Count - 1);
                return stack.Count >= 1;
            case 30: // roll
                if (stack.Count < 2) return false;
                stack.RemoveRange(stack.Count - 2, 2);
                return true;
            default:
                return false;
        }
    }

    private static byte[]? RewriteSubroutines(Parsed p, List<byte[]> gsubrs, List<List<byte[]>> locals, out string? refusal)
    {
        refusal = null;
        var d = p.Data;
        var replacements = new List<(int Start, int End, byte[] Bytes)>();
        var gsubrStart = GlobalSubrStart(p);
        ReadIndex(d, gsubrStart, out var gsubrEnd);
        replacements.Add((gsubrStart, gsubrEnd, BuildIndex(gsubrs)));

        var localIndex = 0;
        IEnumerable<Dict> dicts = p.FdDicts.Count > 0 ? p.FdDicts.Select(f => f.Dict) : new[] { p.Top };
        foreach (var dict in dicts)
        {
            if (localIndex >= locals.Count) break;
            if (dict.Ops.TryGetValue(OpPrivate, out var priv) && priv.Count >= 2)
            {
                var pd = ReadPrivate(d, priv[0].Value, priv[1].Value);
                if (pd.Ops.TryGetValue(OpSubrs, out var subrs) && subrs.Count >= 1)
                {
                    var start = priv[1].Value + subrs[0].Value;
                    ReadIndex(d, start, out var end);
                    replacements.Add((start, end, BuildIndex(locals[localIndex])));
                }
            }
            localIndex++;
        }

        replacements.Sort((a, b) => a.Start.CompareTo(b.Start));
        for (var i = 1; i < replacements.Count; i++)
            if (replacements[i].Start < replacements[i - 1].End)
            {
                refusal = "its CFF subroutine INDEXes overlap";
                return null;
            }

        var output = new List<byte>(d.Length);
        var cursor = 0;
        foreach (var (start, end, bytes) in replacements)
        {
            output.AddRange(d.AsSpan(cursor, start - cursor).ToArray());
            output.AddRange(bytes);
            cursor = end;
        }
        output.AddRange(d.AsSpan(cursor, d.Length - cursor).ToArray());
        var result = output.ToArray();

        int Map(int pos)
        {
            var delta = 0;
            foreach (var (start, end, bytes) in replacements)
            {
                if (pos >= end) delta += bytes.Length - (end - start);
                else if (pos > start) return -1;
            }
            return pos + delta;
        }

        var slots = AbsoluteOffsetSlots(p);
        foreach (var slot in slots)
        {
            if (slot.Value <= 1) continue;
            var mappedValue = Map(slot.Value);
            var mappedPos = Map(slot.Position);
            if (mappedValue < 0 || mappedPos < 0)
            {
                refusal = "a CFF offset pointed inside a subroutine INDEX";
                return null;
            }
            if (mappedValue == slot.Value && mappedPos == slot.Position) continue;
            if (slot.Length != 5)
            {
                refusal = "a CFF offset after a subroutine INDEX would move but is not encoded in five bytes";
                return null;
            }
            result[mappedPos] = 29;
            result[mappedPos + 1] = (byte)(mappedValue >> 24);
            result[mappedPos + 2] = (byte)(mappedValue >> 16);
            result[mappedPos + 3] = (byte)(mappedValue >> 8);
            result[mappedPos + 4] = (byte)mappedValue;
        }

        if (Parse(result) == null)
        {
            refusal = "its CFF program did not read back after emptying subroutines";
            return null;
        }
        return result;
    }

    private static List<DictOperand> AbsoluteOffsetSlots(Parsed p)
    {
        var slots = new List<DictOperand>();
        foreach (var op in new[] { OpCharset, OpEncoding, OpCharStrings, OpFdArray, OpFdSelect })
            if (p.Top.Ops.TryGetValue(op, out var operands) && operands.Count >= 1)
                slots.Add(operands[0]);
        if (p.Top.Ops.TryGetValue(OpPrivate, out var priv) && priv.Count >= 2) slots.Add(priv[1]);
        foreach (var (_, fd) in p.FdDicts)
            if (fd.Ops.TryGetValue(OpPrivate, out var fdPriv) && fdPriv.Count >= 2) slots.Add(fdPriv[1]);
        return slots;
    }

    private static bool CharStringsAreReadable(Parsed p, bool allowSubroutines, out bool drawnFromOthers)
    {
        drawnFromOthers = false;
        if (!allowSubroutines)
        {
            foreach (var c in p.CharStrings)
                if (!IsSelfContained(p.Data.AsSpan(c.Offset, c.Length))) return false;
            return true;
        }

        var gsubrs = ReadIndexBytes(p.Data, GlobalSubrStart(p));
        var locals = LocalSubrSets(p, out _);
        var fdOf = FdOfGlyphs(p, out _);
        if (locals == null || fdOf == null) return false;
        for (var g = 0; g < p.CharStrings.Count; g++)
        {
            var local = fdOf[g] >= 0 && fdOf[g] < locals.Count ? locals[fdOf[g]] : new List<byte[]>();
            var (off, len) = p.CharStrings[g];
            if (!WalkGlyph(p.Data.AsSpan(off, len), local, gsubrs, new HashSet<int>(), new HashSet<int>(), out var composite))
                return false;
            if (composite) drawnFromOthers = true;
        }
        return true;
    }

    /// <summary>True when the charstring is more than a blank glyph: a call, a path, or anything but a width and endchar.</summary>
    private static bool DrawsOutline(ReadOnlySpan<byte> cs)
    {
        if (cs.Length == 0) return false;
        var i = 0;
        var operands = 0;
        while (i < cs.Length)
        {
            int b = cs[i];
            if (b >= 32 || b == 28)
            {
                operands++;
                i += b switch { 28 => 3, 255 => 5, >= 247 => 2, _ => 1 };
                if (i > cs.Length) return true;
                continue;
            }
            if (b == 14) return operands > 1 || i + 1 != cs.Length;
            return true;
        }
        return true;
    }

    private static Dict ReadDict(byte[] d, int start, int end)
    {
        var dict = new Dict();
        var operands = new List<DictOperand>();
        var i = start;
        while (i < end)
        {
            int b = d[i];
            if (b <= 21)
            {
                var op = b == 12 ? 1200 + d[i + 1] : b;
                i += b == 12 ? 2 : 1;
                dict.Ops[op] = operands;
                operands = new List<DictOperand>();
            }
            else if (b == 28) { operands.Add(new DictOperand(i, 3, (short)((d[i + 1] << 8) | d[i + 2]))); i += 3; }
            else if (b == 29) { operands.Add(new DictOperand(i, 5, (d[i + 1] << 24) | (d[i + 2] << 16) | (d[i + 3] << 8) | d[i + 4])); i += 5; }
            else if (b == 30)
            {
                var s = i++;
                while (i < end && (d[i] & 0xF) != 0xF && (d[i] >> 4) != 0xF) i++;
                i++;
                operands.Add(new DictOperand(s, i - s, 0));
            }
            else if (b is >= 32 and <= 246) { operands.Add(new DictOperand(i, 1, b - 139)); i++; }
            else if (b is >= 247 and <= 250) { operands.Add(new DictOperand(i, 2, (b - 247) * 256 + d[i + 1] + 108)); i += 2; }
            else if (b is >= 251 and <= 254) { operands.Add(new DictOperand(i, 2, -(b - 251) * 256 - d[i + 1] - 108)); i += 2; }
            else throw new InvalidOperationException($"CFF DICT byte {b}");
        }
        return dict;
    }
}
