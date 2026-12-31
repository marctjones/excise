using System.Linq;
using Excise.Core.Document;
using Excise.Fonts;
using Excise.Objects.Primitives;

namespace Excise.Redaction.Fonts;

/// <summary>Edits a font program and the /CIDSet and /CharSet that list its glyphs.</summary>
internal static class FontGlyphProgramEditor
{
/// <summary>
/// #2167: each /CIDSet of <paramref name="users"/>' descriptors with the
/// bits of <paramref name="removedCids"/> cleared (§9.8.2: bit i, high bit
/// first, is CID i). Null and a refusal when one cannot be decoded or is
/// shared with a font that does not use this program.
/// </summary>
internal static List<(PdfStream CidSet, byte[] Data)>? EditCidSets(PdfDocument document, List<FontGlyphInfo> users,
    IEnumerable<FontGlyphInfo> allFonts, IReadOnlySet<int> removedCids, out string? refusal)
{
    refusal = null;
    var edits = new List<(PdfStream, byte[])>();
    foreach (var cidSet in users.Select(u => FontGlyphSupport.CidSetOf(document, u)).Where(c => c != null)
                 .Distinct(ReferenceEqualityComparer.Instance).Cast<PdfStream>())
    {
        if (allFonts.Any(f => !ReferenceEquals(f.Program, users[0].Program) && ReferenceEquals(FontGlyphSupport.CidSetOf(document, f), cidSet)))
        {
            refusal = "its /CIDSet is shared with a font that uses another program";
            return null;
        }
        if (!FontGlyphSupport.Decoded(cidSet, out var bits))
        {
            refusal = "its /CIDSet could not be decoded";
            return null;
        }
        var edited = (byte[])bits.Clone();
        foreach (var cid in removedCids)
            if (cid >= 0 && cid / 8 < edited.Length)
                edited[cid / 8] &= (byte)~(0x80 >> (cid % 8));
        if (!edited.AsSpan().SequenceEqual(bits)) edits.Add((cidSet, edited));
    }
    return edits;
}



// ---- the program -----------------------------------------------------------

internal static byte[]? EditProgram(PdfDocument document, PdfStream program, List<FontGlyphInfo> users, out IReadOnlySet<int>? blanked,
    out Type1GlyphEditor.Edit? type1Edit, out IReadOnlySet<int>? removedCids, out string? refusal)
{
    blanked = null;
    type1Edit = null;
    removedCids = null;
    refusal = null;
    if (!FontGlyphSupport.Decoded(program, out var data)) { refusal = "its font program could not be decoded"; return null; }
    if (users.Any(u => u.Type1 != null))
        return EditType1Program(data, users, out blanked, out type1Edit, out refusal);

    var candidates = new HashSet<int>();
    var keep = new HashSet<int> { 0 };
    var drawnBefore = new HashSet<int> { 0 };
    var drawnCids = new HashSet<int>();
    foreach (var u in users)
    {
        if (u.GidsOf == null) { refusal = "a font sharing its program could not be mapped to glyphs"; return null; }
        foreach (var code in u.RemovedCodes) candidates.UnionWith(Gids(u, code));
        foreach (var code in u.CodesKept) keep.UnionWith(Gids(u, code));
        foreach (var code in u.CodesBefore) drawnBefore.UnionWith(Gids(u, code));
        if (u.IsCid)
        {
            // A CID font's glyph follows the CID, which can differ from the code.
            foreach (var cid in u.RemovedCids) candidates.UnionWith(u.GidsOf(-1, cid));
            foreach (var cid in u.CidsKept) keep.UnionWith(u.GidsOf(-1, cid));
            foreach (var cid in u.CidsBefore) drawnBefore.UnionWith(u.GidsOf(-1, cid));
            drawnCids.UnionWith(u.CidsBefore);
        }
    }
    candidates.ExceptWith(keep);
    if (candidates.Count == 0) return null;

    var bareCff = users.Any(u => u.ProgramIsBareCff);
    var outlines = bareCff ? CffGlyphEditor.OutlineGids(data) : SfntGlyphEditor.OutlineGids(data);
    if (outlines == null) { refusal = "its font program could not be read"; return null; }
    outlines.Remove(0);
    // A fully embedded font: the removed glyphs are among many never drawn. So are the plain letters of one that has all of them.
    if (FontStandingLetters.In(outlines, drawnBefore, wide => users.SelectMany(u => PlainGids(u, wide))) is not { } plain) return null;
    candidates.ExceptWith(plain);
    if (candidates.Count == 0) return null;
    if (plain.Count > 0)
    {
        drawnBefore.UnionWith(plain);
        foreach (var u in users.Where(u => u.IsCid))
            drawnCids.UnionWith(FontStandingLetters.CodesOf(document, u, wide: true));
    }

    if (bareCff)
    {
        var edited = CffGlyphEditor.BlankOrDeleteGlyphs(data, candidates, drawnCids, out removedCids, out refusal);
        blanked = candidates;
        return edited == null || ReferenceEquals(edited, data) ? null : edited;
    }
    var result = SfntGlyphEditor.BlankGlyphs(data, candidates, drawnBefore, drawnCids, out refusal);
    if (result == null) return null;
    blanked = result.Blanked;
    return ReferenceEquals(result.Data, data) ? null : result.Data;

    IEnumerable<int> PlainGids(FontGlyphInfo u, bool wide) =>
        FontStandingLetters.CodesOf(document, u, wide).SelectMany(code => u.GidsOf!(u.IsCid ? -1 : code, code));

    IEnumerable<int> Gids(FontGlyphInfo u, int code) =>
        u.IsCid ? Array.Empty<int>() : u.GidsOf!(code, code);
}

/// <summary>#2167: a /FontFile or /Type1C program; glyphs are /CharStrings indices.</summary>
internal static byte[]? EditType1Program(byte[] data, List<FontGlyphInfo> users, out IReadOnlySet<int>? blanked,
    out Type1GlyphEditor.Edit? type1Edit, out string? refusal)
{
    blanked = null;
    type1Edit = null;
    refusal = null;
    if (users.Any(u => u.Type1 == null || u.GidsOf == null))
    {
        refusal = "a font sharing its Type1 program could not be mapped to glyphs";
        return null;
    }

    var glyphs = users[0].Type1!;
    var candidates = new HashSet<int>();
    var keep = new HashSet<int>();
    var drawnBefore = new HashSet<int>();
    foreach (var u in users)
    {
        foreach (var code in u.RemovedCodes) candidates.UnionWith(u.GidsOf!(code, code));
        foreach (var code in u.CodesKept) keep.UnionWith(u.GidsOf!(code, code));
        foreach (var code in u.CodesBefore) drawnBefore.UnionWith(u.GidsOf!(code, code));
    }
    candidates.ExceptWith(keep);
    if (candidates.Count == 0) return null;

    var outlines = new HashSet<int>(glyphs.Outlines);
    for (var i = 0; i < glyphs.Names.Count; i++)
        if (glyphs.Names[i] == ".notdef") outlines.Remove(i);
    // A fully embedded font: the removed glyphs are among many never drawn.
    if (!SfntGlyphEditor.TracksUsage(outlines, drawnBefore)) return null;

    var edit = users[0].ProgramIsBareCff
        ? CffGlyphEditor.RemoveNamedGlyphs(data, candidates, keep, out refusal)
        : Type1GlyphEditor.RemoveGlyphs(data, users[0].Length1, users[0].Length2, candidates, keep, drawnBefore, out refusal);
    if (edit == null) return null;
    blanked = edit.Removed;
    type1Edit = edit;
    return edit.Data;
}

/// <summary>The descriptor's /CharSet without <paramref name="removedNames"/>.</summary>
internal static void EditCharSet(PdfDocument document, FontGlyphInfo plan, IReadOnlyList<string> removedNames)
{
    if (plan.Font.ResolveDictionary(document, "FontDescriptor") is not { } descriptor
        || document.Resolve(descriptor.GetOptional("CharSet") ?? PdfNull.Instance) is not PdfString charSet)
        return;
    var drop = removedNames.ToHashSet(StringComparer.Ordinal);
    var names = System.Text.Encoding.Latin1.GetString(charSet.Bytes)
        .Split('/', StringSplitOptions.RemoveEmptyEntries).Select(n => n.Trim()).Where(n => n.Length > 0).ToList();
    var kept = names.Where(n => !drop.Contains(n)).ToList();
    if (kept.Count == names.Count) return;
    descriptor.Set("CharSet", new PdfString(System.Text.Encoding.Latin1.GetBytes(string.Concat(kept.Select(n => "/" + n)))));
    if (descriptor.IsIndirect) FontGlyphSupport.Register(document, descriptor);
}
}
