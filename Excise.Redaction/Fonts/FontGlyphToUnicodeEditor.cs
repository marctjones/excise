using Excise.Fonts;
using Excise.Objects.Primitives;

namespace Excise.Redaction.Fonts;

/// <summary>Drops removed codes from a shared /ToUnicode CMap.</summary>
internal static class FontGlyphToUnicodeEditor
{
    internal static void Plan(
        List<FontGlyphInfo> plans,
        Dictionary<object, FontGlyphInfo> infos,
        List<FontGlyphInfo> fieldOnly,
        Dictionary<FontGlyphInfo, string> refused,
        Dictionary<PdfStream, byte[]> toUnicodeEdits)
    {
        foreach (var toUnicode in plans.Where(p => p.ToUnicode != null && !refused.ContainsKey(p)).Select(p => p.ToUnicode!).Distinct(ReferenceEqualityComparer.Instance).Cast<PdfStream>())
        {
            var users = infos.Values.Where(i => ReferenceEquals(i.ToUnicode, toUnicode)).ToList();
            if (fieldOnly.Any(f => ReferenceEquals(f.ToUnicode, toUnicode)))
            {
                FontGlyphSupport.RefuseUsers(users, plans, refused, "a form field's font shares its /ToUnicode");
                continue;
            }
            var drop = users.SelectMany(u => u.RemovedCodes).ToHashSet();
            drop.ExceptWith(users.SelectMany(u => u.CodesKept));
            if (drop.Count == 0) continue;
            if (!FontGlyphSupport.Decoded(toUnicode, out var data))
            {
                FontGlyphSupport.RefuseUsers(users, plans, refused, "its /ToUnicode CMap could not be decoded");
                continue;
            }
            var map = ToUnicodeCMapParser.ParseDetailed(data);
            if (map.IsTooLarge)
            {
                FontGlyphSupport.RefuseUsers(users, plans, refused, "its /ToUnicode CMap is too large to read");
                continue;
            }
            if (FontStandingLetters.In(map.Mapping.Keys, users.SelectMany(u => u.CodesBefore).ToHashSet(),
                    wide => map.Mapping.Where(entry => FontStandingLetters.IsPlain(entry.Value, wide)).Select(entry => entry.Key)) is not { } plain)
                continue;
            drop.ExceptWith(plain);
            if (drop.Count == 0) continue;
            var edited = ToUnicodeCMapEditor.RemoveCodes(data, drop, out var refusal);
            if (edited == null) { FontGlyphSupport.RefuseUsers(users, plans, refused, refusal!); continue; }
            if (!ReferenceEquals(edited, data)) toUnicodeEdits[toUnicode] = edited;
        }
    }
}
