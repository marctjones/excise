using System.Linq;
using Excise.Core.Document;
using Excise.Core.Fonts;
using Excise.Core.Primitives;

namespace Excise.Core.Redaction;

/// <summary>Drops removed codes from a font's /Differences.</summary>
internal static class FontGlyphDifferencesEditor
{
/// <summary>
/// <paramref name="encoding"/>'s /Differences without the entries of <paramref name="drop"/>;
/// null when nothing changes or the array lists mostly codes never drawn.
/// </summary>
internal static PdfArray? EditDifferences(PdfDocument document, PdfDictionary encoding, HashSet<int> drop,
    HashSet<int> drawnBefore, out string? refusal)
{
    refusal = null;
    if (drop.Count == 0 || document.Resolve(encoding.GetOptional("Differences") ?? PdfNull.Instance) is not PdfArray differences)
        return null;
    var entries = new List<(int Code, PdfObject Name)>();
    var code = -1;
    foreach (var item in differences)
    {
        var value = document.Resolve(item);
        if (value.TryGetNumber(out var n)) { code = (int)n; continue; }
        if (value is not PdfName || code < 0) { refusal = "its /Differences could not be read"; return null; }
        entries.Add((code++, item));
    }
    if (!entries.Any(e => drop.Contains(e.Code))) return null;
    if (!SfntGlyphEditor.TracksUsage(entries.Select(e => e.Code), drawnBefore)) return null;

    var output = new PdfArray();
    var next = -1;
    foreach (var (c, name) in entries.Where(e => !drop.Contains(e.Code)))
    {
        if (c != next) output.Add((PdfObject)new PdfInteger(c));
        output.Add(name);
        next = c + 1;
    }
    return output;
}
}
