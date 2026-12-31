using System.Linq;
using Excise.Core.Document;

namespace Excise.Redaction.Fonts;

/// <summary>Clears removed CIDs from a /CIDToGIDMap stream.</summary>
internal static class FontGlyphCidToGidEditor
{
/// <summary>
/// #2167: the /CIDToGIDMap (two bytes per CID, §9.7.4.2) with the CIDs nothing
/// draws any more set to 0; null when nothing changes or the map lists mostly
/// CIDs the document never drew.
/// </summary>
internal static byte[]? EditCidToGidMap(PdfDocument document, byte[] map, List<FontGlyphInfo> users)
{
    var drop = users.SelectMany(u => u.RemovedCids).ToHashSet();
    drop.ExceptWith(users.SelectMany(u => u.CidsKept));
    drop.RemoveWhere(c => c < 0 || 2 * c + 1 >= map.Length || (map[2 * c] | map[2 * c + 1]) == 0);
    if (drop.Count == 0) return null;
    var mapped = Enumerable.Range(0, map.Length / 2).Where(c => (map[2 * c] | map[2 * c + 1]) != 0);
    if (FontStandingLetters.In(mapped, users.SelectMany(u => u.CidsBefore).ToHashSet(),
            wide => users.SelectMany(u => FontStandingLetters.CodesOf(document, u, wide))) is not { } plain) return null;
    drop.ExceptWith(plain);
    if (drop.Count == 0) return null;
    var edited = (byte[])map.Clone();
    foreach (var cid in drop) edited[2 * cid] = edited[2 * cid + 1] = 0;
    return edited;
}
}
