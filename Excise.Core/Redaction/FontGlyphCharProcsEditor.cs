using System.Linq;
using Excise.Core.Document;
using Excise.Core.Primitives;

namespace Excise.Core.Redaction;

/// <summary>Removes unused Type3 glyph procedures.</summary>
internal static class FontGlyphCharProcsEditor
{
/// <summary>A Type3 procedure that draws an XObject or shows text: what it draws lives outside it.</summary>
internal static readonly System.Text.RegularExpressions.Regex DrawsElsewhere =
    new(@"/[^\s/]+\s+(Do|[-+0-9.]+\s+Tf)\b", System.Text.RegularExpressions.RegexOptions.CultureInvariant);

/// <summary>
/// #2167: the names in a Type3 font's <paramref name="procs"/> that no code
/// still drawn selects. Empty when the font lists mostly glyphs never drawn.
/// </summary>
internal static HashSet<string> RemovedCharProcs(PdfDocument document, PdfDictionary procs, List<FontGlyphInfo> users, out string? refusal)
{
    refusal = null;
    HashSet<string> Names(Func<FontGlyphInfo, IEnumerable<int>> codes) =>
        users.SelectMany(u => codes(u).Select(u.ProcName!)).OfType<string>().Where(procs.ContainsKey).ToHashSet(StringComparer.Ordinal);

    var drop = Names(u => u.RemovedCodes);
    drop.ExceptWith(Names(u => u.CodesKept));
    if (drop.Count == 0) return drop;
    var drawn = Names(u => u.CodesBefore);
    if (procs.Count - drawn.Count > drawn.Count) return new HashSet<string>();
    foreach (var name in drop)
    {
        if (document.Resolve(procs.GetOptional(name)!) is not PdfStream proc) continue;
        if (!FontGlyphSupport.Decoded(proc, out var data))
            refusal = "one of its Type3 glyph procedures could not be decoded";
        else if (DrawsElsewhere.IsMatch(System.Text.Encoding.Latin1.GetString(data)))
            refusal = "one of its Type3 glyph procedures draws an XObject or text in another font";
        if (refusal != null) break;
    }
    return drop;
}
}
