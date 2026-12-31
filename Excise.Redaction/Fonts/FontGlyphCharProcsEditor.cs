using System.Linq;
using Excise.Core.Document;
using Excise.Objects.Primitives;

namespace Excise.Redaction.Fonts;

/// <summary>Removes unused Type3 glyph procedures.</summary>
internal static class FontGlyphCharProcsEditor
{
/// <summary>
/// #2167: the names in a Type3 font's <paramref name="procs"/> that no code
/// still drawn selects, and what goes with them. Empty when the font lists mostly glyphs never drawn.
/// </summary>
internal static HashSet<string> RemovedCharProcs(PdfDocument document, PdfDictionary procs, List<FontGlyphInfo> users,
    out FontGlyphType3Drawings.Cut? drawings, out string? refusal)
{
    refusal = null;
    drawings = null;
    HashSet<string> Names(Func<FontGlyphInfo, IEnumerable<int>> codes) =>
        users.SelectMany(u => codes(u).Select(u.ProcName!)).OfType<string>().Where(procs.ContainsKey).ToHashSet(StringComparer.Ordinal);

    var drop = Names(u => u.RemovedCodes);
    drop.ExceptWith(Names(u => u.CodesKept));
    if (drop.Count == 0) return drop;
    var drawn = Names(u => u.CodesBefore);
    if (procs.Count - drawn.Count > drawn.Count) return new HashSet<string>();
    drawings = FontGlyphType3Drawings.Plan(document, procs, drop, users, out refusal);
    return drop;
}
}
