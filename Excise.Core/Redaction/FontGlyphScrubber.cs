using System;
using System.Collections.Generic;
using System.Linq;
using Excise.Core.Document;
using Excise.Core.Fonts;
using Excise.Core.Primitives;
using Excise.Core.Text;

namespace Excise.Core.Redaction;

/// <summary>
/// #1920: after a redaction, the embedded fonts still hold every removed
/// character: its outline in the font program, its entry in <c>/ToUnicode</c>,
/// and its width in <c>/W</c> or <c>/Widths</c>. A subset font whose script is
/// used nowhere else spells the term out (<c>mutool show</c> prints a Quartz
/// subset's /ToUnicode as the removed word). This removes, from each font, the
/// codes that the redaction stopped drawing and that nothing in the document
/// still draws, by editing the font objects in place.
/// </summary>
/// <remarks>
/// <para><b>Nothing that stays may change.</b> Glyph ids are kept (except in a
/// deleted CID-keyed CFF glyph's program, below); a kept glyph
/// keeps its outline bytes, its cmap entry, its name, its metrics, its width and
/// its /ToUnicode entry, so text that stays renders to the same pixels and
/// extracts to the same characters. Each edited carrier is read back and
/// compared before anything is committed.</para>
/// <para><b>Only the delta.</b> A code is removed from a font only when the
/// document drew it before the redaction (<see cref="FontGlyphUsage"/>, all
/// pages, forms, patterns, soft masks, Type3 procedures and every appearance
/// stream) and draws it nowhere after, and no form field's value could be
/// drawn with it by a viewer that regenerates appearances.</para>
/// <para><b>Blend in, do not punch holes.</b> A carrier that lists mostly
/// glyphs the document never drew (a fully embedded font, a /ToUnicode for
/// every code) does not single out the removed characters, and emptying their
/// entries would: such a carrier is left as it is.</para>
/// <para><b>/CIDToGIDMap (#2167).</b> A CIDFontType2 whose map is a stream
/// finds each glyph through it, and loses the removed CIDs' entries (they
/// become 0, .notdef) unless the map lists mostly CIDs never drawn.</para>
/// <para><b>Type3 (#2167).</b> A removed glyph's /CharProcs entry goes, with its
/// /Differences name and width; the procedure is then in no object the save writes.</para>
/// <para><b>Report, never skip.</b> A font this cannot edit safely (a Type3 glyph that draws an XObject or another font's text,
/// a CFF whose charstrings cannot be followed, an unknown sfnt table, a font some unreadable stream
/// may draw with...) is returned as a refused carrier and left entirely
/// unedited. A CFF subroutine only the removed glyphs call is emptied with them (#2167).</para>
/// <para><b>Type 1 (#2167).</b> A /FontFile program names its glyphs, so a
/// removed glyph's /CharStrings entry, built-in encoding line, /CharSet name
/// and /Differences entry are deleted (<see cref="Type1GlyphEditor"/>). So are
/// those of a /FontFile3 /Type1C program (<see cref="CffGlyphEditor.RemoveNamedGlyphs"/>).</para>
/// <para><b>CID-keyed CFF subsets (#2167).</b> A bare CIDFontType0C program
/// whose charset lists only the drawn CIDs would still name a removed CID next
/// to an emptied charstring, so there the glyph is deleted from the charset,
/// FDSelect and CharStrings, and its bit cleared in the descriptor's /CIDSet
/// (<see cref="CffGlyphEditor"/>). Glyph ids after it move; nothing outside
/// such a program addresses them. A subroutine only those glyphs called is
/// emptied first.</para>
/// <para>Every edited object is re-registered with the document so an
/// eviction cannot restore the original (F3, #1207).</para>
/// <para>Each font carrier has its own owner. This type orders those owners
/// and commits only when every carrier of a font can be edited.</para>
/// </remarks>
internal static class FontGlyphScrubber
{
    /// <summary>
    /// Remove from every font the codes <paramref name="before"/> drew and
    /// <paramref name="after"/> does not; return a refused row per font that
    /// lost codes and could not be edited.
    /// </summary>
    public static List<CarrierResult> Scrub(PdfDocument document, FontGlyphUsage before, FontGlyphUsage after)
    {
        var results = new List<CarrierResult>();
        var infos = new Dictionary<object, FontGlyphInfo>();

        foreach (var key in before.Fonts.Keys.Concat(after.Fonts.Keys).Distinct())
        {
            var font = FontGlyphSupport.Current(document, key, before, after);
            if (font == null) continue;
            var info = FontGlyphDescriptor.Describe(document, key, font);
            if (before.Fonts.TryGetValue(key, out var b))
            {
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

        var plans = infos.Values.Where(i => i.RemovedCodes.Count > 0).ToList();
        if (plans.Count == 0) return results;

        // A font a field names but nothing draws could still share a carrier: never edit one.
        var fieldOnly = after.FieldText.Keys.Where(k => !infos.ContainsKey(k))
            .Select(k => (Key: k, Font: FontGlyphSupport.Current(document, k, before, after))).Where(x => x.Font != null)
            .Select(x => FontGlyphDescriptor.Describe(document, x.Key, x.Font!)).ToList();

        var refused = new Dictionary<FontGlyphInfo, string>();
        foreach (var plan in plans)
        {
            if (plan.Refusal != null) refused[plan] = plan.Refusal;
            else if (plan.Uncertain) refused[plan] = "a stream that may draw with it could not be read";
        }

        // Compute every carrier edit before committing any.
        var programEdits = new Dictionary<PdfStream, byte[]>(ReferenceEqualityComparer.Instance);
        var toUnicodeEdits = new Dictionary<PdfStream, byte[]>(ReferenceEqualityComparer.Instance);
        var widthEdits = new Dictionary<FontGlyphInfo, (PdfDictionary Owner, string Key, PdfArray Value)>();
        var blankedByProgram = new Dictionary<PdfStream, IReadOnlySet<int>>(ReferenceEqualityComparer.Instance);
        var type1Edits = new Dictionary<PdfStream, Type1GlyphEditor.Edit>(ReferenceEqualityComparer.Instance);
        var cidSetEdits = new Dictionary<PdfStream, List<(PdfStream CidSet, byte[] Data)>>(ReferenceEqualityComparer.Instance);

        foreach (var program in plans.Where(p => p.Program != null && !refused.ContainsKey(p)).Select(p => p.Program!).Distinct(ReferenceEqualityComparer.Instance).Cast<PdfStream>())
        {
            var users = infos.Values.Where(i => ReferenceEquals(i.Program, program)).ToList();
            var why = users.Select(u => u.Refusal ?? (u.Uncertain ? "a stream that may draw with it could not be read" : null)).FirstOrDefault(r => r != null)
                ?? (fieldOnly.Any(f => ReferenceEquals(f.Program, program)) ? "a form field's font shares its program" : null);
            if (why != null) { FontGlyphSupport.RefuseUsers(users, plans, refused, why); continue; }

            var edit = FontGlyphProgramEditor.EditProgram(program, users, out var blanked, out var type1Edit, out var removedCids, out var refusal);
            if (refusal != null) { FontGlyphSupport.RefuseUsers(users, plans, refused, refusal); continue; }
            if (edit != null && removedCids is { Count: > 0 })
            {
                // #2167: the glyphs were deleted, so the descriptor's /CIDSet must not list them either.
                var cidSets = FontGlyphProgramEditor.EditCidSets(document, users, infos.Values.Concat(fieldOnly), removedCids, out refusal);
                if (refusal != null) { FontGlyphSupport.RefuseUsers(users, plans, refused, refusal); continue; }
                cidSetEdits[program] = cidSets!;
            }
            if (edit != null)
            {
                programEdits[program] = edit;
                blankedByProgram[program] = blanked!;
                if (type1Edit != null) type1Edits[program] = type1Edit;
            }
        }

        FontGlyphToUnicodeEditor.Plan(plans, infos, fieldOnly, refused, toUnicodeEdits);

        // #2167: a /CIDToGIDMap stream lists the CIDs the font draws.
        var cidToGidEdits = new Dictionary<PdfStream, byte[]>(ReferenceEqualityComparer.Instance);
        foreach (var map in plans.Where(p => p.CidToGidMap != null && !refused.ContainsKey(p)).Select(p => p.CidToGidMap!).Distinct(ReferenceEqualityComparer.Instance).Cast<PdfStream>())
        {
            var users = infos.Values.Where(i => ReferenceEquals(i.CidToGidMap, map)).ToList();
            var why = FontGlyphSupport.SharedCarrierRefusal(users, fieldOnly.Any(f => ReferenceEquals(f.CidToGidMap, map)), "/CIDToGIDMap");
            if (why != null) { FontGlyphSupport.RefuseUsers(users, plans, refused, why); continue; }
            var edited = FontGlyphCidToGidEditor.EditCidToGidMap(map.DecodedData, users);
            if (edited != null) cidToGidEdits[map] = edited;
        }

        // #2167: a Type3 font's glyph procedures, by name.
        var charProcEdits = new Dictionary<PdfDictionary, HashSet<string>>(ReferenceEqualityComparer.Instance);
        foreach (var procs in plans.Where(p => p.CharProcs != null && !refused.ContainsKey(p)).Select(p => p.CharProcs!).Distinct(ReferenceEqualityComparer.Instance).Cast<PdfDictionary>())
        {
            var users = infos.Values.Where(i => ReferenceEquals(i.CharProcs, procs)).ToList();
            var why = FontGlyphSupport.SharedCarrierRefusal(users, fieldOnly.Any(f => ReferenceEquals(f.CharProcs, procs)), "/CharProcs");
            var names = why == null ? FontGlyphCharProcsEditor.RemovedCharProcs(document, procs, users, out why) : null;
            if (why != null) { FontGlyphSupport.RefuseUsers(users, plans, refused, why); continue; }
            if (names!.Count > 0) charProcEdits[procs] = names;
        }

        foreach (var plan in plans.Where(p => !refused.ContainsKey(p)))
        {
            var edit = plan.IsCid ? FontGlyphWidthEditor.EditW(document, plan) : FontGlyphWidthEditor.EditWidths(document, plan);
            if (edit != null) widthEdits[plan] = edit.Value;
        }

        // #2167: a Type1 or Type3 font's /Differences names the removed glyphs too.
        var differencesEdits = new Dictionary<PdfDictionary, PdfArray>(ReferenceEqualityComparer.Instance);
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

        // A refusal blocks every carrier its font owns, and so every font sharing one.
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

        // Commit.
        foreach (var plan in plans.Where(p => !refused.ContainsKey(p)))
        {
            if (plan.Program != null && programEdits.Remove(plan.Program, out var program))
            {
                plan.Program.DecodedData = program;
                if (type1Edits.TryGetValue(plan.Program, out var type1))
                {
                    if (!plan.ProgramIsBareCff)
                    {
                        // A /FontFile's lengths are its three segments (§9.9 Table 125).
                        plan.Program.SetInt("Length1", type1.Length1);
                        plan.Program.SetInt("Length2", type1.Length2);
                        plan.Program.SetInt("Length3", type1.Length3);
                    }
                    FontGlyphProgramEditor.EditCharSet(document, plan, type1.RemovedNames);
                }
                else if (!plan.ProgramIsBareCff && plan.Program.ContainsKey("Length1"))
                    plan.Program.SetInt("Length1", program.Length);
                FontGlyphSupport.Register(document, plan.Program);
                if (cidSetEdits.Remove(plan.Program, out var cidSets))
                    foreach (var (cidSet, bits) in cidSets)
                    {
                        cidSet.DecodedData = bits;
                        FontGlyphSupport.Register(document, cidSet);
                    }
            }
            if (plan.CidToGidMap != null && cidToGidEdits.Remove(plan.CidToGidMap, out var gidMap))
            {
                plan.CidToGidMap.DecodedData = gidMap;
                FontGlyphSupport.Register(document, plan.CidToGidMap);
            }
            if (plan.CharProcs != null && charProcEdits.Remove(plan.CharProcs, out var procNames))
            {
                foreach (var name in procNames) plan.CharProcs.Remove(name);
                if (plan.CharProcs.IsIndirect) FontGlyphSupport.Register(document, plan.CharProcs);
                else document.ReplaceIndirectObject((int)plan.Key, plan.Font);
            }
            if (document.Resolve(plan.Font.GetOptional("Encoding") ?? PdfNull.Instance) is PdfDictionary encoding
                && differencesEdits.Remove(encoding, out var differences)
                && infos.Values.Where(i => ReferenceEquals(document.Resolve(i.Font.GetOptional("Encoding") ?? PdfNull.Instance), encoding))
                    .All(i => !refused.ContainsKey(i)))
            {
                // An indirect array is replaced in place, so the old names are not left in an orphan object.
                if (encoding.GetOptional("Differences") is PdfReference arrayRef)
                    document.ReplaceIndirectObject(arrayRef.ObjectNum, differences);
                else
                {
                    encoding.Set("Differences", differences);
                    if (encoding.IsIndirect) FontGlyphSupport.Register(document, encoding);
                    else if (plan.Key is int fontNumber) document.ReplaceIndirectObject(fontNumber, plan.Font);
                }
            }
            if (plan.ToUnicode != null && toUnicodeEdits.Remove(plan.ToUnicode, out var cmap))
            {
                plan.ToUnicode.DecodedData = cmap;
                FontGlyphSupport.Register(document, plan.ToUnicode);
            }
            if (widthEdits.TryGetValue(plan, out var w))
            {
                // An object read from an object stream carries no number and is
                // never evicted; a numbered one is re-registered.
                w.Owner.Set(w.Key, w.Value);
                if (ReferenceEquals(w.Owner, plan.Font)) document.ReplaceIndirectObject((int)plan.Key, plan.Font);
                else FontGlyphSupport.Register(document, w.Owner);
                if (!w.Owner.IsIndirect && plan.CidFont != null && ReferenceEquals(w.Owner, plan.CidFont))
                {
                    // A direct descendant lives inside the Type0 dictionary: re-register that.
                    plan.Font.Set("DescendantFonts", plan.Font.GetOptional("DescendantFonts")!);
                    document.ReplaceIndirectObject((int)plan.Key, plan.Font);
                }
            }
        }

        foreach (var (plan, why) in refused)
            results.Add(new CarrierResult($"font {plan.Label}", false,
                $"#1920: the removed characters' glyphs, widths and /ToUnicode entries remain in this font: {why}"));
        return results;
    }
}
