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
    if (drop.Count == 0) return null;
    var differences = EncodingDifferences.Read(document.Resolve, encoding);
    if (differences.IsDamaged) { refusal = "its /Differences could not be read"; return null; }
    var entries = differences.Entries;
    if (!entries.Any(e => drop.Contains(e.Code))) return null;
    if (!SfntGlyphEditor.TracksUsage(entries.Select(e => e.Code), drawnBefore)) return null;

    var output = new PdfArray();
    var next = -1;
    foreach (var (c, _, name) in entries.Where(e => !drop.Contains(e.Code)))
    {
        if (c != next) output.Add((PdfObject)new PdfInteger(c));
        output.Add(name);
        next = c + 1;
    }
    return output;
}
}
