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

    public static Glyphs? ReadGlyphs(byte[] data, int? length1, int? length2, out string? refusal) => Try(() =>
    {
        var program = new Type1Program(data, length1, length2);
        var charStrings = ReadCharStrings(program);
        return new Glyphs(program.Glyphs.Select(g => g.Name).ToList(),
            Enumerable.Range(0, charStrings.Count).Where(i => charStrings[i].DrawsOutline).ToHashSet());
    }, out refusal);

    /// <summary>
    /// The program without the glyphs <paramref name="remove"/>, or null: with a
    /// <paramref name="refusal"/> when it cannot be edited safely, without one when
    /// nothing is left to remove after <paramref name="keep"/>. The built-in
    /// encoding is edited only when it lists mostly glyphs in <paramref name="drawnBefore"/>.
    /// </summary>
    public static Edit? RemoveGlyphs(byte[] data, int? length1, int? length2, IReadOnlySet<int> remove,
        IReadOnlySet<int> keep, IReadOnlySet<int> drawnBefore, out string? refusal) => Try(() =>
    {
        var program = new Type1Program(data, length1, length2);
        var charStrings = ReadCharStrings(program);
        var indexOf = new Dictionary<string, int>(StringComparer.Ordinal);
        for (var i = 0; i < program.Glyphs.Count; i++) indexOf.TryAdd(program.Glyphs[i].Name, i);

        var removed = WithComponents(remove, keep, charStrings, indexOf);
        return removed.Count == 0 ? null : Remove(program, removed, SubroutinesOnlyFor(removed, program, charStrings),
            EncodingEntriesOf(removed, program, indexOf, drawnBefore));
    }, out refusal);

    /// <summary>
    /// The program with its glyphs in the order of their new codes and the built-in encoding that goes with them; null
    /// when the encoding doesn't name each glyph but .notdef once, or it did not read back.
    /// </summary>
    /// <param name="codes">New codes by old ones.</param>
    public static Edit? Renumber(byte[] data, int? length1, int? length2, IReadOnlyDictionary<int, int> codes) => Try(() =>
    {
        var program = new Type1Program(data, length1, length2);
        var drawn = program.Glyphs.Where(g => g.Name != ".notdef").ToDictionary(g => g.Name, StringComparer.Ordinal);
        if (program.Encoding.Count != drawn.Count || program.Encoding.Count != codes.Count
            || !program.Encoding.All(e => codes.ContainsKey(e.Code) && drawn.ContainsKey(e.Name))
            || program.Encoding.DistinctBy(e => e.Name).Count() != drawn.Count
            || ReadCharStrings(program).Exists(c => c.Seac != null))
            return null;
        var encoding = program.Encoding.Select(e => (Code: codes[e.Code], e.Name)).OrderBy(e => e.Code).ToList();
        var order = program.Glyphs.Where(g => g.Name == ".notdef").Concat(encoding.Select(e => drawn[e.Name])).ToList();
        if (order.Count != program.Glyphs.Count) return null;
        var file = program.Write(program.ClearTextWithEncoding(encoding), program.PrivateInOrder(order));
        var back = new Type1Program(file.Data, file.Length1, file.Length2);
        return back.LenIV == program.LenIV && HasGlyphs(back, program, order) && HasSubroutines(back, program, [])
            && back.Encoding.Select(e => (e.Code, e.Name)).SequenceEqual(encoding)
            ? new Edit(file.Data, file.Length1, file.Length2, file.Length3, new HashSet<int>(), [], []) : null;
    }, out _);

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
            return null;
        }
    }

    private static List<Type1CharString> ReadCharStrings(Type1Program program) =>
        program.Glyphs.Select(glyph => Type1CharString.Read(program, program.CharString(glyph))
            ?? throw new FontEditRefusedException($"its Type1 glyph /{glyph.Name} could not be read")).ToList();

    /// <summary>
    /// The glyphs to remove. A seac glyph draws its base and accent: they are kept with a kept glyph, and removed
    /// with a removed one unless something kept draws them.
    /// </summary>
    private static HashSet<int> WithComponents(IReadOnlySet<int> remove, IReadOnlySet<int> keep,
        List<Type1CharString> charStrings, Dictionary<string, int> indexOf)
    {
        var kept = new HashSet<int>(keep);
        if (indexOf.TryGetValue(".notdef", out var notdef)) kept.Add(notdef);
        kept.UnionWith(kept.SelectMany(i => SeacComponents(charStrings[i], indexOf)).ToList());
        var removed = remove.Where(i => i >= 0 && i < charStrings.Count).ToHashSet();
        removed.UnionWith(removed.SelectMany(i => SeacComponents(charStrings[i], indexOf)).ToList());
        removed.ExceptWith(kept);
        return removed;
    }

    private static IEnumerable<int> SeacComponents(Type1CharString charString, Dictionary<string, int> indexOf)
    {
        if (charString.Seac is not { } seac) yield break;
        foreach (var code in new[] { seac.Base, seac.Accent })
            if (code is >= 0 and < 256 && StandardEncoding.Names[code] is { } name && indexOf.TryGetValue(name, out var c))
                yield return c;
    }

    /// <summary>The subroutines to empty: only removed glyphs reach them, and they hold more than a return.</summary>
    private static List<int> SubroutinesOnlyFor(HashSet<int> removed, Type1Program program, List<Type1CharString> charStrings)
    {
        var reachedByRemaining = charStrings.Where((_, i) => !removed.Contains(i)).SelectMany(c => c.Subroutines).ToHashSet();
        return removed.SelectMany(i => charStrings[i].Subroutines).Distinct()
            .Where(s => s > 3 && !reachedByRemaining.Contains(s) && !OnlyReturns(program, s)).Order().ToList();
    }

    private static bool OnlyReturns(Type1Program program, int subroutine) =>
        program.CharString(program.Subroutines[subroutine]) is [11];

    /// <summary>
    /// The lines of the built-in encoding that name a removed glyph; none when the encoding does not follow what
    /// the document draws.
    /// </summary>
    private static HashSet<Type1Program.EncodingEntry> EncodingEntriesOf(HashSet<int> removed, Type1Program program,
        Dictionary<string, int> indexOf, IReadOnlySet<int> drawnBefore)
    {
        var indices = program.Encoding.Select(e => indexOf.GetValueOrDefault(e.Name, -1)).ToList();
        if (!SfntGlyphEditor.TracksUsage(indices, drawnBefore)) return [];
        var names = removed.Select(i => program.Glyphs[i].Name).ToHashSet(StringComparer.Ordinal);
        return program.Encoding.Where(e => names.Contains(e.Name)).ToHashSet();
    }

    private static Edit Remove(Type1Program program, HashSet<int> removed, List<int> emptied,
        HashSet<Type1Program.EncodingEntry> encoding)
    {
        var privateSection = program.PrivateWithout(program.Glyphs.Where((_, i) => removed.Contains(i)),
            emptied.Select(s => program.Subroutines[s]));
        var file = program.Write(program.ClearTextWithout(program.Encoding.Where(encoding.Contains)), privateSection);

        // Read it back: everything kept is byte for byte what it was.
        var kept = program.Glyphs.Where((_, i) => !removed.Contains(i)).ToList();
        var back = Try(() => new Type1Program(file.Data, file.Length1, file.Length2), out _);
        if (back == null
            || !back.Private.AsSpan().SequenceEqual(privateSection)
            || back.LenIV != program.LenIV
            || !HasGlyphs(back, program, kept)
            || !HasSubroutines(back, program, emptied)
            || !back.Encoding.Select(e => (e.Code, e.Name)).SequenceEqual(
                program.Encoding.Where(e => !encoding.Contains(e)).Select(e => (e.Code, e.Name))))
            throw new FontEditRefusedException("its Type1 program did not read back unchanged after the edit");

        return new Edit(file.Data, file.Length1, file.Length2, file.Length3, removed,
            removed.Order().Select(i => program.Glyphs[i].Name).ToList(), emptied);
    }

    private static bool HasGlyphs(Type1Program after, Type1Program before, List<Type1Program.Glyph> kept) =>
        after.Glyphs.Count == kept.Count && after.Glyphs.Zip(kept).All(pair =>
            pair.First.Name == pair.Second.Name
            && after.CharString(pair.First).SequenceEqual(before.CharString(pair.Second)));

    private static bool HasSubroutines(Type1Program after, Type1Program before, List<int> emptied) =>
        after.Subroutines.Count == before.Subroutines.Count && after.Subroutines.All(s =>
            before.Subroutines.TryGetValue(s.Key, out var was)
            && (emptied.Contains(s.Key) ? OnlyReturns(after, s.Key) : after.StoredBody(s.Value).SequenceEqual(before.StoredBody(was))));
}
