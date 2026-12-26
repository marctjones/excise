using System.Linq;
using Excise.Core.Document;
using Excise.Core.Fonts;
using Excise.Core.Primitives;

namespace Excise.Core.Redaction;

/// <summary>Zeros removed glyphs' /Widths and /W entries.</summary>
internal static class FontGlyphWidthEditor
{
// ---- widths ----------------------------------------------------------------

internal static (PdfDictionary, string, PdfArray)? EditWidths(PdfDocument document, FontGlyphInfo plan)
{
    if (document.Resolve(plan.Font.GetOptional("Widths") ?? PdfNull.Instance) is not PdfArray widths) return null;
    var first = (int)plan.Font.GetNumber("FirstChar", 0);
    var drop = plan.RemovedCodes.Where(c => c >= first && c < first + widths.Count).ToHashSet();
    if (drop.Count == 0) return null;
    var explicitCodes = Enumerable.Range(0, widths.Count)
        .Where(i => document.Resolve(widths[i]).TryGetNumber(out var w) && w != 0).Select(i => first + i);
    if (!SfntGlyphEditor.TracksUsage(explicitCodes, plan.CodesBefore)) return null;

    var copy = new PdfArray();
    for (var i = 0; i < widths.Count; i++)
        copy.Add(drop.Contains(first + i) ? new PdfInteger(0) : widths[i]);
    return (plan.Font, "Widths", copy);
}

internal static (PdfDictionary, string, PdfArray)? EditW(PdfDocument document, FontGlyphInfo plan)
{
    if (plan.CidFont == null || document.Resolve(plan.CidFont.GetOptional("W") ?? PdfNull.Instance) is not PdfArray w)
        return null;
    var drop = plan.RemovedCids;
    if (drop.Count == 0) return null;

    // Read /W as its entries: [c [w1 w2 ...]] runs and [c1 c2 w] ranges, in order.
    var runs = new List<(int First, List<PdfObject> Widths)>();
    var ranges = new List<(int Index, int First, int Last, PdfObject Width)>();
    var order = new List<(bool IsRun, int Index)>();
    var explicitCids = new HashSet<int>();
    for (var i = 0; i < w.Count;)
    {
        if (!document.Resolve(w[i]).TryGetNumber(out var a)) return null;
        if (i + 1 < w.Count && document.Resolve(w[i + 1]) is PdfArray run)
        {
            order.Add((true, runs.Count));
            runs.Add(((int)a, run.ToList()));
            for (var k = 0; k < run.Count; k++) explicitCids.Add((int)a + k);
            i += 2;
        }
        else if (i + 2 < w.Count && document.Resolve(w[i + 1]).TryGetNumber(out var b))
        {
            order.Add((false, ranges.Count));
            ranges.Add((ranges.Count, (int)a, (int)b, w[i + 2]));
            for (var c = (int)a; c <= (int)b && c - (int)a <= 0xFFFF; c++) explicitCids.Add(c);
            i += 3;
        }
        else return null;
    }
    if (!explicitCids.Overlaps(drop)) return null;
    if (!SfntGlyphEditor.TracksUsage(explicitCids, plan.CidsBefore)) return null;

    // Re-emit every entry, split around the dropped CIDs; each width object is the original.
    var output = new PdfArray();
    foreach (var (isRun, index) in order)
    {
        if (isRun)
        {
            var (first, widths) = runs[index];
            PdfArray? current = null;
            for (var k = 0; k < widths.Count; k++)
            {
                if (drop.Contains(first + k)) { current = null; continue; }
                if (current == null)
                {
                    current = new PdfArray();
                    output.Add((PdfObject)new PdfInteger(first + k));
                    output.Add(current);
                }
                current.Add(widths[k]);
            }
        }
        else
        {
            var (_, lo, hi, width) = ranges[index];
            var start = lo;
            foreach (var d in drop.Where(c => c >= lo && c <= hi).OrderBy(c => c).Append(hi + 1))
            {
                if (d > start)
                {
                    output.Add((PdfObject)new PdfInteger(start));
                    output.Add((PdfObject)new PdfInteger(d - 1));
                    output.Add(width);
                }
                start = d + 1;
            }
        }
    }
    return (plan.CidFont, "W", output);
}
}
