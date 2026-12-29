using Excise.Core.Document;
using Excise.Core.Primitives;

namespace Excise.Core.Redaction;

/// <summary>
/// Plans /CIDToGIDMap, Type3 /CharProcs, widths and /Differences edits of a
/// glyph scrub, before anything is committed.
/// </summary>
internal static class FontGlyphMapPlan
{
    internal static void Plan(
        PdfDocument document,
        List<FontGlyphInfo> plans,
        Dictionary<object, FontGlyphInfo> infos,
        List<FontGlyphInfo> fieldOnly,
        Dictionary<FontGlyphInfo, string> refused,
        Dictionary<PdfStream, byte[]> cidToGidEdits,
        Dictionary<PdfDictionary, (HashSet<string> Names, FontGlyphType3Drawings.Cut Drawings)> charProcEdits,
        Dictionary<FontGlyphInfo, (PdfDictionary Owner, string Key, PdfArray Value)> widthEdits,
        Dictionary<PdfDictionary, PdfArray> differencesEdits)
    {
        // #2167: a /CIDToGIDMap stream lists the CIDs the font draws.
        foreach (var map in plans.Where(p => p.CidToGidMap != null && !refused.ContainsKey(p)).Select(p => p.CidToGidMap!).Distinct(ReferenceEqualityComparer.Instance).Cast<PdfStream>())
        {
            var users = infos.Values.Where(i => ReferenceEquals(i.CidToGidMap, map)).ToList();
            var why = FontGlyphSupport.SharedCarrierRefusal(users, fieldOnly.Any(f => ReferenceEquals(f.CidToGidMap, map)), "/CIDToGIDMap");
            if (why != null) { FontGlyphSupport.RefuseUsers(users, plans, refused, why); continue; }
            var edited = FontGlyphCidToGidEditor.EditCidToGidMap(map.DecodedData, users);
            if (edited != null) cidToGidEdits[map] = edited;
        }

        // #2167: a Type3 font's glyph procedures, by name.
        foreach (var procs in plans.Where(p => p.CharProcs != null && !refused.ContainsKey(p)).Select(p => p.CharProcs!).Distinct(ReferenceEqualityComparer.Instance).Cast<PdfDictionary>())
        {
            var users = infos.Values.Where(i => ReferenceEquals(i.CharProcs, procs)).ToList();
            var why = FontGlyphSupport.SharedCarrierRefusal(users, fieldOnly.Any(f => ReferenceEquals(f.CharProcs, procs)), "/CharProcs");
            FontGlyphType3Drawings.Cut? drawings = null;
            var names = why == null ? FontGlyphCharProcsEditor.RemovedCharProcs(document, procs, users, out drawings, out why) : null;
            if (why != null) { FontGlyphSupport.RefuseUsers(users, plans, refused, why); continue; }
            if (names!.Count > 0) charProcEdits[procs] = (names, drawings!);
        }

        foreach (var plan in plans.Where(p => !refused.ContainsKey(p)))
        {
            var edit = plan.IsCid ? FontGlyphWidthEditor.EditW(document, plan) : FontGlyphWidthEditor.EditWidths(document, plan);
            if (edit != null) widthEdits[plan] = edit.Value;
        }

        // #2167: a Type1 or Type3 font's /Differences names the removed glyphs too.
        foreach (var encoding in plans.Where(p => (p.Type1 != null || p.CharProcs != null) && !refused.ContainsKey(p))
                     .Select(p => document.Resolve(p.Font.GetOptional("Encoding") ?? PdfNull.Instance) as PdfDictionary)
                     .Where(e => e != null).Distinct(ReferenceEqualityComparer.Instance).Cast<PdfDictionary>())
        {
            var users = infos.Values.Where(i => ReferenceEquals(document.Resolve(i.Font.GetOptional("Encoding") ?? PdfNull.Instance), encoding)).ToList();
            if (fieldOnly.Any(f => ReferenceEquals(document.Resolve(f.Font.GetOptional("Encoding") ?? PdfNull.Instance), encoding)))
            {
                FontGlyphSupport.RefuseUsers(users, plans, refused, "a form field's font shares its /Encoding");
                continue;
            }
            var drop = users.SelectMany(u => u.RemovedCodes).ToHashSet();
            drop.ExceptWith(users.SelectMany(u => u.CodesKept));
            var edited = FontGlyphDifferencesEditor.EditDifferences(document, encoding, drop, users.SelectMany(u => u.CodesBefore).ToHashSet(), out var refusal);
            if (refusal != null) { FontGlyphSupport.RefuseUsers(users, plans, refused, refusal); continue; }
            if (edited != null) differencesEdits[encoding] = edited;
        }
    }

    /// <summary>A refusal blocks every carrier its font owns, and so every font sharing one.</summary>
    internal static void Spread(List<FontGlyphInfo> plans, Dictionary<FontGlyphInfo, string> refused)
    {
        bool changed;
        do
        {
            changed = false;
            foreach (var plan in plans.Where(p => !refused.ContainsKey(p)))
            {
                var blocked = refused.Keys.FirstOrDefault(r =>
                    (r.Program != null && ReferenceEquals(r.Program, plan.Program)) ||
                    (r.CidToGidMap != null && ReferenceEquals(r.CidToGidMap, plan.CidToGidMap)) ||
                    (r.CharProcs != null && ReferenceEquals(r.CharProcs, plan.CharProcs)) ||
                    (r.ToUnicode != null && ReferenceEquals(r.ToUnicode, plan.ToUnicode)));
                if (blocked == null) continue;
                refused[plan] = $"it shares a font carrier with {blocked.Label}, which could not be edited";
                changed = true;
            }
        }
        while (changed);
    }
}
