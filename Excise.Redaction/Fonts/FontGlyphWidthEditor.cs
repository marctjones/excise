using System.Linq;
using Excise.Core.Document;
using Excise.Fonts;
using Excise.Objects.Primitives;

namespace Excise.Redaction.Fonts;

/// <param name="Owner">The font, or the CID font of a Type0 font.</param>
/// <param name="FirstChar">The code of the first width, for a simple font.</param>
internal sealed record FontWidthEdit(PdfDictionary Owner, PdfArray Widths, int? FirstChar = null);

/// <summary>
/// Takes removed glyphs out of /Widths and /W. The list is written again from the codes that are still drawn, always in
/// the same form, so it looks as if the removed ones had never been in it: an entry cut out of the producer's own runs
/// and ranges would show where it was.
/// </summary>
internal static class FontGlyphWidthEditor
{
    internal static FontWidthEdit? EditWidths(PdfDocument document, FontGlyphInfo plan)
    {
        if (plan.Font.ResolveArray(document, "Widths") is not { } widths) return null;
        var first = (int)plan.Font.ResolveNumber(document, "FirstChar", 0);
        if (!plan.RemovedCodes.Any(c => c >= first && c < first + widths.Count)) return null;
        var explicitCodes = Enumerable.Range(0, widths.Count)
            .Where(i => document.Resolve(widths[i]).TryGetNumber(out var w) && w != 0).Select(i => first + i).ToList();
        if (FontStandingLetters.In(explicitCodes, plan.CodesBefore, wide => FontStandingLetters.CodesOf(document, plan, wide)) is not { } plain
            || !plan.RemovedCodes.Any(c => !plain.Contains(c))) return null;

        var kept = Kept(plan, explicitCodes, plan.CodesKept, plan.RemovedCodes).Union(explicitCodes.Where(plain.Contains))
            .Where(c => c >= first && c < first + widths.Count).ToHashSet();
        var (from, to) = kept.Count == 0 ? (0, 0) : (kept.Min(), kept.Max());
        var copy = new PdfArray();
        for (var code = from; code <= to; code++)
            copy.Add(kept.Contains(code) ? widths[code - first] : new PdfInteger(0));
        return new FontWidthEdit(plan.Font, copy, from);
    }

    internal static FontWidthEdit? EditW(PdfDocument document, FontGlyphInfo plan)
    {
        if (plan.CidFont == null || plan.RemovedCids.Count == 0 || ReadW(document, plan.CidFont) is not { } widths
            || !plan.RemovedCids.Any(widths.ContainsKey)
            || FontStandingLetters.In(widths.Keys, plan.CidsBefore, wide => FontStandingLetters.CodesOf(document, plan, wide)) is not { } plain
            || !plan.RemovedCids.Any(c => !plain.Contains(c)))
            return null;
        var kept = Kept(plan, widths.Keys, plan.CidsKept, plan.RemovedCids).Union(plain).ToHashSet();
        return new FontWidthEdit(plan.CidFont, WriteW(widths.Where(entry => kept.Contains(entry.Key))));
    }

    /// <summary>The width of each CID that /W lists, as it stands there; null when there is no /W or it can't be read.</summary>
    internal static Dictionary<int, PdfObject>? ReadW(PdfDocument document, PdfDictionary cidFont)
    {
        if (cidFont.ResolveArray(document, "W") is not { } w) return null;
        var widths = new Dictionary<int, PdfObject>();
        for (var i = 0; i < w.Count;)
        {
            if (!document.Resolve(w[i]).TryGetNumber(out var a)) return null;
            if (i + 1 < w.Count && document.Resolve(w[i + 1]) is PdfArray run)
            {
                for (var k = 0; k < run.Count; k++) widths[(int)a + k] = run[k];
                i += 2;
            }
            else if (i + 2 < w.Count && document.Resolve(w[i + 1]).TryGetNumber(out var b))
            {
                for (var c = (int)a; c <= (int)b && c - (int)a <= 0xFFFF; c++) widths[c] = w[i + 2];
                i += 3;
            }
            else return null;
        }
        return widths;
    }

    /// <summary>A /W of one run for each row of CIDs without a gap.</summary>
    internal static PdfArray WriteW(IEnumerable<KeyValuePair<int, PdfObject>> widths)
    {
        var output = new PdfArray();
        PdfArray? current = null;
        var next = -1;
        foreach (var (cid, width) in widths.OrderBy(entry => entry.Key))
        {
            if (current == null || cid != next)
            {
                output.Add((PdfObject)new PdfInteger(cid));
                output.Add(current = new PdfArray());
            }
            current.Add(width);
            next = cid + 1;
        }
        return output;
    }

    /// <summary>
    /// What keeps its width: the drawn codes. A width of a code nothing ever drew would tell it apart from a removed
    /// one, unless a form field may still draw it.
    /// </summary>
    private static HashSet<int> Kept(FontGlyphInfo plan, IEnumerable<int> listed, HashSet<int> drawn, HashSet<int> removed) =>
        plan.InField ? listed.Where(c => !removed.Contains(c)).Concat(drawn).ToHashSet() : drawn;
}
