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
/// instead (<see cref="Delete"/>): charset, FDSelect and CharStrings lose it, later
/// glyph ids move down, and the program is written out again. Only a bare
/// CIDFontType0C program may take that, since nothing outside it addresses a
/// glyph id; the OpenType route never reaches it.</para>
/// </remarks>
internal static class CffGlyphEditor
{
    /// <summary>CID → GID through the charset of a CID-keyed CFF; null when it is not one or cannot be read.</summary>
    public static Dictionary<int, int>? CidToGid(byte[] cff)
    {
        if (Try(() => CffProgram.Read(cff), out _)?.GidToCid is not { } gidToCid) return null;
        var map = new Dictionary<int, int>();
        for (var gid = 0; gid < gidToCid.Length; gid++)
            map.TryAdd(gidToCid[gid], gid);
        return map;
    }

    /// <summary>Glyphs whose charstring draws a mark; null when unreadable. A glyph that only calls a subroutine is two bytes and still draws.</summary>
    public static HashSet<int>? OutlineGids(byte[] cff) =>
        Try(() => CffProgram.Read(cff) is { } p
            ? Enumerable.Range(0, p.CharStrings.Count).Where(g => DrawsOutline(p.CharString(g))).ToHashSet() : null, out _);

    /// <summary>
    /// The program with <paramref name="blank"/> glyphs emptied, or null and a
    /// <paramref name="refusal"/>. <paramref name="drawnCids"/> are the CIDs the
    /// document drew before the redaction: the charset is refused when it lists
    /// mostly those (it would still name the removed CIDs).
    /// </summary>
    public static byte[]? BlankGlyphs(byte[] cff, IReadOnlySet<int> blank, IReadOnlySet<int> drawnCids, out string? refusal) =>
        Try(() => BlankOrDelete(cff, blank, drawnCids, mayDelete: false).Program, out refusal);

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
    {
        IReadOnlySet<int>? removed = null;
        var edited = Try(() =>
        {
            (var program, removed) = BlankOrDelete(cff, blank, drawnCids, mayDelete: true);
            return program;
        }, out refusal);
        removedCids = removed;
        return edited;
    }

    /// <summary>What <paramref name="work"/> gives, or null and why it was refused.</summary>
    private static T? Try<T>(Func<T?> work, out string? refusal) where T : class
    {
        try
        {
            refusal = null;
            return work();
        }
        catch (FontEditRefusedException ex)
        {
            refusal = ex.Message;
        }
        catch (Exception ex) when (CffProgram.IsUnreadable(ex))
        {
            refusal = "its CFF program could not be read (" + ex.Message + ")";
        }
        return null;
    }

    private static (byte[] Program, IReadOnlySet<int>? RemovedCids) BlankOrDelete(
        byte[] cff, IReadOnlySet<int> blank, IReadOnlySet<int> drawnCids, bool mayDelete)
    {
        var p = CffProgram.Read(cff) ?? throw new FontEditRefusedException("its CFF program could not be read");
        if (p.GidToCid is not { } gidToCid)
            throw new FontEditRefusedException("its CFF program is name-keyed (the charset names each glyph)");
        var targets = Existing(blank, p);
        if (targets.Count == 0) return (cff, null);
        p = CffSubroutines.EmptyExclusive(p, targets);

        // #2167: a charset that lists the drawn CIDs only would still name the
        // removed ones next to an emptied charstring, so there the glyph is
        // deleted (charset, FDSelect and CharStrings), not emptied.
        var listed = new HashSet<int>(gidToCid[1..]);
        if (listed.Count(c => !drawnCids.Contains(c)) * 2 >= listed.Count)
            return (Blank(p, targets, drawnCids), null);
        if (!mayDelete)
            throw new FontEditRefusedException("its CFF charset lists the drawn CIDs only, so it would still list the removed ones");
        return (Delete(p, targets), targets.Select(g => gidToCid[g]).ToHashSet());
    }

    /// <summary>The glyphs the program has, without .notdef, which every font keeps.</summary>
    private static HashSet<int> Existing(IReadOnlySet<int> glyphs, CffProgram p) =>
        glyphs.Where(g => g > 0 && g < p.CharStrings.Count).ToHashSet();

    private static byte[] Blank(CffProgram p, HashSet<int> targets, IReadOnlySet<int> drawnCids)
    {
        var empty = EmptyCharString(p, targets, drawnCids);
        var charStrings = p.CharStrings.Select((item, g) => targets.Contains(g) ? empty : p.Bytes(item)).ToList();
        var index = CffProgram.BuildIndex(charStrings);
        // Zeros behind the INDEX, which nothing reads, keep what follows it in its place where an offset can't change.
        if (!p.OffsetsCanMove) Array.Resize(ref index, Math.Max(index.Length, p.CharStringsEnd - p.CharStringsStart));
        var result = p.Replace([(p.CharStringsStart, p.CharStringsEnd, index)], "the CharStrings", refuseInside: false);

        // Read the result back: every kept charstring and the charset unchanged.
        return CffProgram.Read(result) is { GidToCid: { } cids } check && cids.AsSpan().SequenceEqual(p.GidToCid)
            && check.HasCharStrings(charStrings)
            ? result : throw new FontEditRefusedException("its CFF program did not read back unchanged after the edit");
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
    private static byte[] Delete(CffProgram p, HashSet<int> targets)
    {
        if (p.Top.Has(CffProgram.OpEncoding))
            throw new FontEditRefusedException("its CID-keyed CFF program has an /Encoding offset the editor does not move");
        if (p.Top.First(CffProgram.OpFdSelect) is not { } select || p.FontDicts.Count == 0)
            throw new FontEditRefusedException("its CID-keyed CFF program has no FDSelect or FDArray");
        var fontDictOfGlyph = CffProgram.ReadFdSelect(p.Data, select.Value, p.CharStrings.Count, out var fdSelectFormat);
        var charsetFormat = p.Data[p.Top.First(CffProgram.OpCharset)!.Value];
        // The shapes a real font has needed so far (#2167 corpus: charset 0 or 1,
        // FDSelect 0 or 3, up to 15 FDs). Another is refused until a font needs it
        // and a test covers it.
        if (charsetFormat is not (0 or 1) || fdSelectFormat is not (0 or 3))
            throw new FontEditRefusedException($"its CFF charset format {charsetFormat}, FDSelect format {fdSelectFormat} is not one the editor deletes glyphs from");

        var kept = KeptGlyphs(p, targets);
        var cids = kept.Select(g => p.GidToCid![g]).ToArray();
        var fontDicts = kept.Select(g => fontDictOfGlyph[g]).ToArray();
        var charStrings = kept.Select(g => p.CharString(g).ToArray()).ToList();
        var result = p.WriteOut(p.Data[p.StringIndexStart..p.GlobalSubrsStart],
        [
            (CffProgram.OpCharset, CffProgram.WriteCharset(cids, charsetFormat)),
            (CffProgram.OpFdSelect, CffProgram.WriteFdSelect(fontDicts, fdSelectFormat)),
            (CffProgram.OpCharStrings, CffProgram.BuildIndex(charStrings)),
        ]);

        // Read it back: every kept CID keeps its charstring, FD and Private DICT; the removed CIDs are gone.
        return CffProgram.Read(result) is { GidToCid: { } readCids } check && readCids.AsSpan().SequenceEqual(cids)
            && check.HasCharStrings(charStrings) && check.FontDictOfGlyphs().AsSpan().SequenceEqual(fontDicts)
            && check.HasPrivateDictsOf(p)
            ? result : throw new FontEditRefusedException("its CFF program did not read back as expected after the edit");
    }

    private static List<int> KeptGlyphs(CffProgram p, HashSet<int> removed) =>
        Enumerable.Range(0, p.CharStrings.Count).Where(g => !removed.Contains(g)).ToList();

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
    /// <param name="keep">
    /// The glyphs something still draws. An accented letter can be drawn from two others: those go with it unless they
    /// are here, and stay while any glyph that stays is drawn from them.
    /// </param>
    public static Type1GlyphEditor.Edit? RemoveNamedGlyphs(byte[] cff, IReadOnlySet<int> remove, IReadOnlySet<int> keep, out string? refusal) =>
        Try(() => RemoveNamed(cff, remove, keep), out refusal);

    private static Type1GlyphEditor.Edit? RemoveNamed(byte[] cff, IReadOnlySet<int> remove, IReadOnlySet<int> keep)
    {
        var p = CffProgram.Read(cff);
        if (p is not { GidToCid: null } || CffParser.Parse(cff) is not { } font
            || font.GlyphNames.Length != p.CharStrings.Count)
            throw new FontEditRefusedException("its CFF program is not name-keyed or could not be read");
        if (p.Top.Has(CffProgram.OpCharstringType) && p.Top.First(CffProgram.OpCharstringType)?.Value != 2)
            throw new FontEditRefusedException("its CFF program does not hold Type 2 charstrings");

        var removed = Existing(remove, p);
        if (removed.Count == 0) return null;
        // An FDArray belongs to a CID-keyed program, and nothing here would keep its FDSelect right.
        if (p.FontDicts.Count > 0)
            throw new FontEditRefusedException("its CFF program is name-keyed but has an FDArray");
        removed = WithComponents(removed, keep, CffSubroutines.Accented(p), font.GlyphNames);
        if (removed.Count == 0) return null;
        p = CffSubroutines.EmptyExclusive(p, removed);

        var charsetOffset = p.Top.First(CffProgram.OpCharset)?.Value ?? 0;
        if (charsetOffset <= 2 || p.Data[charsetOffset] is not (0 or 1))
            throw new FontEditRefusedException("its CFF charset is predefined or in a format the editor does not delete glyphs from");
        var sids = CffProgram.ReadCharset(p.Data, charsetOffset, p.CharStrings.Count);
        var kept = KeptGlyphs(p, removed);
        var charStrings = kept.Select(g => p.CharString(g).ToArray()).ToList();
        var encoding = EncodingWithout(p, removed, sids);

        var tables = new List<(int, byte[])>
        {
            (CffProgram.OpCharset, CffProgram.WriteCharset(kept.Select(g => sids[g]).ToArray(), p.Data[charsetOffset])),
            (CffProgram.OpCharStrings, CffProgram.BuildIndex(charStrings)),
        };
        if (encoding != null) tables.Insert(1, (CffProgram.OpEncoding, encoding));
        var result = p.WriteOut(StringsWithout(p, removed, sids), tables);

        // Read it back: every kept glyph has its name, charstring and code; the removed names are gone.
        var names = font.GlyphNames;
        var keptNames = kept.Select(g => names[g]).ToArray();
        var removedNames = removed.Select(g => names[g]).Where(n => n != null && !keptNames.Contains(n)).ToHashSet();
        var codes = font.BuiltInEncodingNames ?? [];
        if (encoding != null) codes = codes.Select(n => n != null && removedNames.Contains(n) ? null : n).ToArray();
        if (CffProgram.Read(result) is not { } check || !check.HasCharStrings(charStrings) || !check.HasPrivateDictsOf(p)
            || CffParser.Parse(result) is not { } readBack || !readBack.GlyphNames.SequenceEqual(keptNames)
            || !codes.SequenceEqual(readBack.BuiltInEncodingNames ?? []))
            throw new FontEditRefusedException("its CFF program did not read back as expected after the edit");
        return new Type1GlyphEditor.Edit(result, 0, 0, 0, removed, removedNames.ToList(), []);
    }

    /// <summary>The glyphs to remove, once the letters and accents that accented glyphs are drawn from are counted.</summary>
    private static HashSet<int> WithComponents(HashSet<int> remove, IReadOnlySet<int> keep,
        IReadOnlyDictionary<int, (int Base, int Accent)> accented, IReadOnlyList<string?> names)
    {
        if (accented.Count == 0) return remove;
        var indexOf = new Dictionary<string, int>(StringComparer.Ordinal);
        for (var g = 0; g < names.Count; g++)
            if (names[g] is { } name) indexOf.TryAdd(name, g);
        var parts = accented.ToDictionary(a => a.Key, a => new[] { a.Value.Base, a.Value.Accent }
            .Select(code => code is >= 0 and < 256 && StandardEncoding.Names[code] is { } name ? indexOf.GetValueOrDefault(name) : 0)
            .Where(g => g > 0).ToArray());

        var removed = remove.Concat(remove.SelectMany(g => parts.GetValueOrDefault(g) ?? [])).Where(g => !keep.Contains(g)).ToHashSet();
        // What stays keeps its parts, and one of those can be an accented glyph itself.
        while (parts.Where(a => !removed.Contains(a.Key)).SelectMany(a => a.Value).Where(removed.Contains).ToList() is { Count: > 0 } needed)
            removed.ExceptWith(needed);
        return removed;
    }

    /// <summary>
    /// The program's own encoding without the removed glyphs. It gives the codes of glyphs 1, 2, ... (§12), one by one
    /// or in ranges, and then further codes by glyph name. Null for a predefined one, 0 or 1, which stays.
    /// </summary>
    private static byte[]? EncodingWithout(CffProgram p, HashSet<int> removed, int[] sids)
    {
        if (p.Top.First(CffProgram.OpEncoding) is not { Value: > 1 and var offset }) return null;
        var format = p.Data[offset];
        var count = p.Data[offset + 1];
        var at = offset + 2;
        var codes = new List<int>();   // of glyph 1, 2, ...
        switch (format & 0x7F)
        {
            case 0:
                for (var i = 0; i < count; i++) codes.Add(p.Data[at++]);
                break;
            case 1:
                for (var i = 0; i < count; i++, at += 2) codes.AddRange(Enumerable.Range(p.Data[at], p.Data[at + 1] + 1));
                break;
            default:
                throw new FontEditRefusedException($"its CFF encoding format {format} is not one the editor deletes glyphs from");
        }
        var kept = codes.Where((_, i) => !removed.Contains(i + 1)).ToList();
        var output = new List<byte> { format };
        if ((format & 0x7F) == 0)
        {
            output.Add((byte)kept.Count);
            output.AddRange(kept.Select(code => (byte)code));
        }
        else
        {
            var ranges = new List<(int First, int Left)>();
            foreach (var code in kept)
                if (ranges.Count > 0 && ranges[^1] is var (first, left) && code == first + left + 1) ranges[^1] = (first, left + 1);
                else ranges.Add((code, 0));
            if (ranges.Count > 255) throw new FontEditRefusedException("its CFF encoding would need more than 255 ranges");
            output.Add((byte)ranges.Count);
            foreach (var (first, left) in ranges) output.AddRange([(byte)first, (byte)left]);
        }
        if ((format & 0x80) == 0) return output.ToArray();

        var further = new List<byte>();
        var removedSids = removed.Select(g => sids[g]).Except(KeptGlyphs(p, removed).Select(g => sids[g])).ToHashSet();
        for (int i = 0, supplements = p.Data[at++]; i < supplements; i++, at += 3)
            if (!removedSids.Contains((p.Data[at + 1] << 8) | p.Data[at + 2])) further.AddRange(p.Data.AsSpan(at, 3));
        return [.. output, (byte)(further.Count / 3), .. further];
    }

    /// <summary>
    /// The String INDEX with the removed glyphs' own names emptied. They are not taken out, so the other string ids
    /// stay. A name that a kept glyph or the Top DICT uses is kept.
    /// </summary>
    private static byte[] StringsWithout(CffProgram p, HashSet<int> removed, int[] sids)
    {
        var used = KeptGlyphs(p, removed).Select(g => sids[g])
            .Concat(StringOperators.SelectMany(p.Top.Operands).Select(o => o.Value)).ToHashSet();
        var dropped = removed.Select(g => sids[g]).Where(s => s >= StandardStringCount && !used.Contains(s)).ToHashSet();
        return dropped.Count == 0
            ? p.Data[p.StringIndexStart..p.GlobalSubrsStart]
            : CffProgram.BuildIndex(p.Strings.Select((s, i) => dropped.Contains(StandardStringCount + i) ? [] : p.Bytes(s)).ToList());
    }

    /// <summary>
    /// What an unused glyph looks like in this font, so an emptied one does not
    /// stand out: the most common charstring among glyphs the document never
    /// drew, when it is short; otherwise a bare <c>endchar</c>.
    /// </summary>
    private static byte[] EmptyCharString(CffProgram p, HashSet<int> targets, IReadOnlySet<int> drawnCids)
    {
        var counts = new Dictionary<string, (int Count, byte[] Bytes)>();
        for (var g = 1; g < p.CharStrings.Count; g++)
        {
            if (targets.Contains(g) || drawnCids.Contains(p.GidToCid![g])) continue;
            if (p.CharStrings[g].Length > 4) continue;
            var bytes = p.CharString(g).ToArray();
            if (bytes.Length == 0 || bytes[^1] != 14) continue;
            var key = Convert.ToHexString(bytes);
            counts[key] = counts.TryGetValue(key, out var c) ? (c.Count + 1, bytes) : (1, bytes);
        }
        return counts.Count == 0 ? new byte[] { 14 } : counts.Values.MaxBy(c => c.Count).Bytes;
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
}
