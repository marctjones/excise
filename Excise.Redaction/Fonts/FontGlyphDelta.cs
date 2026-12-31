using Excise.Core.Document;
using Excise.Objects.Primitives;

namespace Excise.Redaction.Fonts;

/// <summary>
/// Codes a font drew before the redaction and draws nowhere after, and that
/// no form field's value could still be drawn with. The scrub owns planning
/// and committing the carrier edits that follow.
/// </summary>
internal static class FontGlyphDelta
{
    internal static Dictionary<object, FontGlyphInfo> Collect(
        PdfDocument document, FontGlyphUsage before, FontGlyphUsage after)
    {
        var infos = new Dictionary<object, FontGlyphInfo>();
        foreach (var key in before.Fonts.Keys.Concat(after.Fonts.Keys).Distinct())
        {
            var font = FontGlyphSupport.Current(document, key, before, after);
            if (font == null) continue;
            var info = FontGlyphDescriptor.Describe(document, key, font);
            FontGlyphUsage.FontUse? b = null;
            if (before.Fonts.TryGetValue(key, out var beforeUse))
            {
                b = beforeUse;
                info.CodesBefore.UnionWith(b.Codes);
                info.CidsBefore.UnionWith(b.Cids);
                foreach (var (code, text) in b.Unicode) info.Unicode.TryAdd(code, text);
            }
            if (after.Fonts.TryGetValue(key, out var a))
            {
                info.CodesKept.UnionWith(a.Codes);
                info.CidsKept.UnionWith(a.Cids);
                foreach (var (code, text) in a.Unicode) info.Unicode.TryAdd(code, text);
            }
            info.Uncertain = before.Uncertain.Contains(key) || after.Uncertain.Contains(key);

            // A field value a viewer may draw with this font keeps its characters.
            after.FieldText.TryGetValue(key, out var fieldText);
            info.InField = fieldText != null;
            foreach (var code in info.CodesBefore)
            {
                if (info.CodesKept.Contains(code)) continue;
                if (fieldText != null && FontGlyphSupport.IsInFieldText(info.Unicode.GetValueOrDefault(code), fieldText))
                {
                    info.CodesKept.Add(code);
                    if (b != null && b.CodeToCid.TryGetValue(code, out var cid)) info.CidsKept.Add(cid);
                    continue;
                }
                info.RemovedCodes.Add(code);
            }
            if (b != null)
                foreach (var code in info.RemovedCodes)
                    if (b.CodeToCid.TryGetValue(code, out var cid) && !info.CidsKept.Contains(cid))
                        info.RemovedCids.Add(cid);
            infos[key] = info;
        }
        return infos;
    }
}
