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
/// </remarks>
internal static class FontGlyphScrubber
{
    private sealed class FontInfo
    {
        public required object Key;
        public required PdfDictionary Font;
        public required string Label;
        public PdfDictionary? CidFont;
        public PdfStream? Program;
        public bool ProgramIsBareCff;
        public PdfStream? CidToGidMap;
        public PdfDictionary? CharProcs;                  // a Type3 font's glyph procedures by name
        public Func<int, string?>? ProcName;              // code → its /CharProcs name
        public Type1GlyphEditor.Glyphs? Type1;            // a Type1 font's /FontFile or /Type1C program: glyphs by /CharStrings index
        public int? Length1, Length2;
        public PdfStream? ToUnicode;
        public bool IsCid;
        public string? Refusal;
        public Func<int, int, IEnumerable<int>>? GidsOf;   // (code, cid) → candidate gids

        public HashSet<int> CodesBefore = new(), CidsBefore = new(), CodesKept = new(), CidsKept = new();
        public HashSet<int> RemovedCodes = new(), RemovedCids = new();
        public Dictionary<int, string> Unicode = new();
        public bool Uncertain;
    }

    /// <summary>
    /// Remove from every font the codes <paramref name="before"/> drew and
    /// <paramref name="after"/> does not; return a refused row per font that
    /// lost codes and could not be edited.
    /// </summary>
    public static List<CarrierResult> Scrub(PdfDocument document, FontGlyphUsage before, FontGlyphUsage after)
    {
        var results = new List<CarrierResult>();
        var infos = new Dictionary<object, FontInfo>();

        foreach (var key in before.Fonts.Keys.Concat(after.Fonts.Keys).Distinct())
        {
            var font = Current(document, key, before, after);
            if (font == null) continue;
            var info = Describe(document, key, font);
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
                if (fieldText != null && IsInFieldText(info.Unicode.GetValueOrDefault(code), fieldText))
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
            .Select(k => (Key: k, Font: Current(document, k, before, after))).Where(x => x.Font != null)
            .Select(x => Describe(document, x.Key, x.Font!)).ToList();

        var refused = new Dictionary<FontInfo, string>();
        foreach (var plan in plans)
        {
            if (plan.Refusal != null) refused[plan] = plan.Refusal;
            else if (plan.Uncertain) refused[plan] = "a stream that may draw with it could not be read";
        }

        // Compute every carrier edit before committing any.
        var programEdits = new Dictionary<PdfStream, byte[]>(ReferenceEqualityComparer.Instance);
        var toUnicodeEdits = new Dictionary<PdfStream, byte[]>(ReferenceEqualityComparer.Instance);
        var widthEdits = new Dictionary<FontInfo, (PdfDictionary Owner, string Key, PdfArray Value)>();
        var blankedByProgram = new Dictionary<PdfStream, IReadOnlySet<int>>(ReferenceEqualityComparer.Instance);
        var type1Edits = new Dictionary<PdfStream, Type1GlyphEditor.Edit>(ReferenceEqualityComparer.Instance);
        var cidSetEdits = new Dictionary<PdfStream, List<(PdfStream CidSet, byte[] Data)>>(ReferenceEqualityComparer.Instance);

        foreach (var program in plans.Where(p => p.Program != null && !refused.ContainsKey(p)).Select(p => p.Program!).Distinct(ReferenceEqualityComparer.Instance).Cast<PdfStream>())
        {
            var users = infos.Values.Where(i => ReferenceEquals(i.Program, program)).ToList();
            var why = users.Select(u => u.Refusal ?? (u.Uncertain ? "a stream that may draw with it could not be read" : null)).FirstOrDefault(r => r != null)
                ?? (fieldOnly.Any(f => ReferenceEquals(f.Program, program)) ? "a form field's font shares its program" : null);
            if (why != null) { RefuseUsers(users, plans, refused, why); continue; }

            var edit = EditProgram(program, users, out var blanked, out var type1Edit, out var removedCids, out var refusal);
            if (refusal != null) { RefuseUsers(users, plans, refused, refusal); continue; }
            if (edit != null && removedCids is { Count: > 0 })
            {
                // #2167: the glyphs were deleted, so the descriptor's /CIDSet must not list them either.
                var cidSets = EditCidSets(document, users, infos.Values.Concat(fieldOnly), removedCids, out refusal);
                if (refusal != null) { RefuseUsers(users, plans, refused, refusal); continue; }
                cidSetEdits[program] = cidSets!;
            }
            if (edit != null)
            {
                programEdits[program] = edit;
                blankedByProgram[program] = blanked!;
                if (type1Edit != null) type1Edits[program] = type1Edit;
            }
        }

        foreach (var toUnicode in plans.Where(p => p.ToUnicode != null && !refused.ContainsKey(p)).Select(p => p.ToUnicode!).Distinct(ReferenceEqualityComparer.Instance).Cast<PdfStream>())
        {
            var users = infos.Values.Where(i => ReferenceEquals(i.ToUnicode, toUnicode)).ToList();
            if (fieldOnly.Any(f => ReferenceEquals(f.ToUnicode, toUnicode)))
            {
                RefuseUsers(users, plans, refused, "a form field's font shares its /ToUnicode");
                continue;
            }
            var drop = users.SelectMany(u => u.RemovedCodes).ToHashSet();
            drop.ExceptWith(users.SelectMany(u => u.CodesKept));
            if (drop.Count == 0) continue;
            if (!Decoded(toUnicode, out var data))
            {
                RefuseUsers(users, plans, refused, "its /ToUnicode CMap could not be decoded");
                continue;
            }
            var map = ToUnicodeCMapParser.ParseDetailed(data);
            if (map.IsTooLarge)
            {
                RefuseUsers(users, plans, refused, "its /ToUnicode CMap is too large to read");
                continue;
            }
            if (!SfntGlyphEditor.TracksUsage(map.Mapping.Keys, users.SelectMany(u => u.CodesBefore).ToHashSet()))
                continue;
            var edited = ToUnicodeCMapEditor.RemoveCodes(data, drop, out var refusal);
            if (edited == null) { RefuseUsers(users, plans, refused, refusal!); continue; }
            if (!ReferenceEquals(edited, data)) toUnicodeEdits[toUnicode] = edited;
        }

        // #2167: a /CIDToGIDMap stream lists the CIDs the font draws.
        var cidToGidEdits = new Dictionary<PdfStream, byte[]>(ReferenceEqualityComparer.Instance);
        foreach (var map in plans.Where(p => p.CidToGidMap != null && !refused.ContainsKey(p)).Select(p => p.CidToGidMap!).Distinct(ReferenceEqualityComparer.Instance).Cast<PdfStream>())
        {
            var users = infos.Values.Where(i => ReferenceEquals(i.CidToGidMap, map)).ToList();
            var why = SharedCarrierRefusal(users, fieldOnly.Any(f => ReferenceEquals(f.CidToGidMap, map)), "/CIDToGIDMap");
            if (why != null) { RefuseUsers(users, plans, refused, why); continue; }
            var edited = EditCidToGidMap(map.DecodedData, users);
            if (edited != null) cidToGidEdits[map] = edited;
        }

        // #2167: a Type3 font's glyph procedures, by name.
        var charProcEdits = new Dictionary<PdfDictionary, HashSet<string>>(ReferenceEqualityComparer.Instance);
        foreach (var procs in plans.Where(p => p.CharProcs != null && !refused.ContainsKey(p)).Select(p => p.CharProcs!).Distinct(ReferenceEqualityComparer.Instance).Cast<PdfDictionary>())
        {
            var users = infos.Values.Where(i => ReferenceEquals(i.CharProcs, procs)).ToList();
            var why = SharedCarrierRefusal(users, fieldOnly.Any(f => ReferenceEquals(f.CharProcs, procs)), "/CharProcs");
            var names = why == null ? RemovedCharProcs(document, procs, users, out why) : null;
            if (why != null) { RefuseUsers(users, plans, refused, why); continue; }
            if (names!.Count > 0) charProcEdits[procs] = names;
        }

        foreach (var plan in plans.Where(p => !refused.ContainsKey(p)))
        {
            var edit = plan.IsCid ? EditW(document, plan) : EditWidths(document, plan);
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
                RefuseUsers(users, plans, refused, "a form field's font shares its /Encoding");
                continue;
            }
            var drop = users.SelectMany(u => u.RemovedCodes).ToHashSet();
            drop.ExceptWith(users.SelectMany(u => u.CodesKept));
            var edited = EditDifferences(document, encoding, drop, users.SelectMany(u => u.CodesBefore).ToHashSet(), out var refusal);
            if (refusal != null) { RefuseUsers(users, plans, refused, refusal); continue; }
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
                    EditCharSet(document, plan, type1.RemovedNames);
                }
                else if (!plan.ProgramIsBareCff && plan.Program.ContainsKey("Length1"))
                    plan.Program.SetInt("Length1", program.Length);
                Register(document, plan.Program);
                if (cidSetEdits.Remove(plan.Program, out var cidSets))
                    foreach (var (cidSet, bits) in cidSets)
                    {
                        cidSet.DecodedData = bits;
                        Register(document, cidSet);
                    }
            }
            if (plan.CidToGidMap != null && cidToGidEdits.Remove(plan.CidToGidMap, out var gidMap))
            {
                plan.CidToGidMap.DecodedData = gidMap;
                Register(document, plan.CidToGidMap);
            }
            if (plan.CharProcs != null && charProcEdits.Remove(plan.CharProcs, out var procNames))
            {
                foreach (var name in procNames) plan.CharProcs.Remove(name);
                if (plan.CharProcs.IsIndirect) Register(document, plan.CharProcs);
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
                    if (encoding.IsIndirect) Register(document, encoding);
                    else if (plan.Key is int fontNumber) document.ReplaceIndirectObject(fontNumber, plan.Font);
                }
            }
            if (plan.ToUnicode != null && toUnicodeEdits.Remove(plan.ToUnicode, out var cmap))
            {
                plan.ToUnicode.DecodedData = cmap;
                Register(document, plan.ToUnicode);
            }
            if (widthEdits.TryGetValue(plan, out var w))
            {
                // An object read from an object stream carries no number and is
                // never evicted; a numbered one is re-registered.
                w.Owner.Set(w.Key, w.Value);
                if (ReferenceEquals(w.Owner, plan.Font)) document.ReplaceIndirectObject((int)plan.Key, plan.Font);
                else Register(document, w.Owner);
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

    /// <summary>
    /// #2167: each /CIDSet of <paramref name="users"/>' descriptors with the
    /// bits of <paramref name="removedCids"/> cleared (§9.8.2: bit i, high bit
    /// first, is CID i). Null and a refusal when one cannot be decoded or is
    /// shared with a font that does not use this program.
    /// </summary>
    private static List<(PdfStream CidSet, byte[] Data)>? EditCidSets(PdfDocument document, List<FontInfo> users,
        IEnumerable<FontInfo> allFonts, IReadOnlySet<int> removedCids, out string? refusal)
    {
        refusal = null;
        var edits = new List<(PdfStream, byte[])>();
        foreach (var cidSet in users.Select(u => CidSetOf(document, u)).Where(c => c != null)
                     .Distinct(ReferenceEqualityComparer.Instance).Cast<PdfStream>())
        {
            if (allFonts.Any(f => !ReferenceEquals(f.Program, users[0].Program) && ReferenceEquals(CidSetOf(document, f), cidSet)))
            {
                refusal = "its /CIDSet is shared with a font that uses another program";
                return null;
            }
            if (!Decoded(cidSet, out var bits))
            {
                refusal = "its /CIDSet could not be decoded";
                return null;
            }
            var edited = (byte[])bits.Clone();
            foreach (var cid in removedCids)
                if (cid >= 0 && cid / 8 < edited.Length)
                    edited[cid / 8] &= (byte)~(0x80 >> (cid % 8));
            if (!edited.AsSpan().SequenceEqual(bits)) edits.Add((cidSet, edited));
        }
        return edits;
    }

    /// <summary>Why a carrier <paramref name="users"/> share cannot be edited, or null.</summary>
    private static string? SharedCarrierRefusal(List<FontInfo> users, bool usedByFieldFont, string carrier) =>
        usedByFieldFont ? $"a form field's font shares its {carrier}"
        : users.Select(u => u.Refusal ?? (u.Uncertain ? "a stream that may draw with it could not be read" : null)).FirstOrDefault(r => r != null);

    /// <summary>
    /// #2167: the /CIDToGIDMap (two bytes per CID, §9.7.4.2) with the CIDs nothing
    /// draws any more set to 0; null when nothing changes or the map lists mostly
    /// CIDs the document never drew.
    /// </summary>
    private static byte[]? EditCidToGidMap(byte[] map, List<FontInfo> users)
    {
        var drop = users.SelectMany(u => u.RemovedCids).ToHashSet();
        drop.ExceptWith(users.SelectMany(u => u.CidsKept));
        drop.RemoveWhere(c => c < 0 || 2 * c + 1 >= map.Length || (map[2 * c] | map[2 * c + 1]) == 0);
        if (drop.Count == 0) return null;
        var mapped = Enumerable.Range(0, map.Length / 2).Where(c => (map[2 * c] | map[2 * c + 1]) != 0);
        if (!SfntGlyphEditor.TracksUsage(mapped, users.SelectMany(u => u.CidsBefore).ToHashSet())) return null;
        var edited = (byte[])map.Clone();
        foreach (var cid in drop) edited[2 * cid] = edited[2 * cid + 1] = 0;
        return edited;
    }

    /// <summary>A Type3 procedure that draws an XObject or shows text: what it draws lives outside it.</summary>
    private static readonly System.Text.RegularExpressions.Regex DrawsElsewhere =
        new(@"/[^\s/]+\s+(Do|[-+0-9.]+\s+Tf)\b", System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    /// <summary>
    /// #2167: the names in a Type3 font's <paramref name="procs"/> that no code
    /// still drawn selects. Empty when the font lists mostly glyphs never drawn.
    /// </summary>
    private static HashSet<string> RemovedCharProcs(PdfDocument document, PdfDictionary procs, List<FontInfo> users, out string? refusal)
    {
        refusal = null;
        HashSet<string> Names(Func<FontInfo, IEnumerable<int>> codes) =>
            users.SelectMany(u => codes(u).Select(u.ProcName!)).OfType<string>().Where(procs.ContainsKey).ToHashSet(StringComparer.Ordinal);

        var drop = Names(u => u.RemovedCodes);
        drop.ExceptWith(Names(u => u.CodesKept));
        if (drop.Count == 0) return drop;
        var drawn = Names(u => u.CodesBefore);
        if (procs.Count - drawn.Count > drawn.Count) return new HashSet<string>();
        foreach (var name in drop)
        {
            if (document.Resolve(procs.GetOptional(name)!) is not PdfStream proc) continue;
            if (!Decoded(proc, out var data))
                refusal = "one of its Type3 glyph procedures could not be decoded";
            else if (DrawsElsewhere.IsMatch(System.Text.Encoding.Latin1.GetString(data)))
                refusal = "one of its Type3 glyph procedures draws an XObject or text in another font";
            if (refusal != null) break;
        }
        return drop;
    }

    private static PdfStream? CidSetOf(PdfDocument document, FontInfo font) =>
        font.CidFont != null
        && document.Resolve(font.CidFont.GetOptional("FontDescriptor") ?? PdfNull.Instance) is PdfDictionary descriptor
            ? document.Resolve(descriptor.GetOptional("CIDSet") ?? PdfNull.Instance) as PdfStream
            : null;

    private static void RefuseUsers(List<FontInfo> users, List<FontInfo> plans, Dictionary<FontInfo, string> refused, string why)
    {
        foreach (var u in users)
            if (plans.Contains(u) && !refused.ContainsKey(u))
                refused[u] = why;
    }

    private static void Register(PdfDocument document, PdfDictionary obj)
    {
        if (obj.ObjectNumber is { } n) document.ReplaceIndirectObject(n, obj);
    }

    private static bool IsInFieldText(string? unicode, HashSet<int> fieldText)
    {
        if (string.IsNullOrEmpty(unicode)) return true;
        for (var i = 0; i < unicode.Length; i++)
        {
            var cp = char.IsHighSurrogate(unicode[i]) && i + 1 < unicode.Length && char.IsLowSurrogate(unicode[i + 1])
                ? char.ConvertToUtf32(unicode[i], unicode[++i]) : unicode[i];
            if (fieldText.Contains(cp)) return true;
        }
        return false;
    }

    private static PdfDictionary? Current(PdfDocument document, object key, FontGlyphUsage before, FontGlyphUsage after)
    {
        if (key is int number) return document.GetObject(number) as PdfDictionary;
        return key as PdfDictionary ?? after.Fonts.GetValueOrDefault(key)?.Font ?? before.Fonts.GetValueOrDefault(key)?.Font;
    }

    private static bool Decoded(PdfStream stream, out byte[] data)
    {
        data = Array.Empty<byte>();
        if (stream.IsFiltered && !stream.TryEnsureDecoded()) return false;
        data = stream.DecodedData;
        return true;
    }

    // ---- what a font is --------------------------------------------------------

    /// <summary>
    /// The renderer's <c>cidUseUnicodeCmap</c> condition for a CIDFontType2
    /// whose /CIDToGIDMap is identity: /ToUnicode is the name /Identity-H or
    /// /Identity-V and the /Encoding maps codes to CIDs as identity (#2261).
    /// </summary>
    private static bool DrawsThroughUnicodeCmap(PdfDocument document, PdfDictionary font)
        => font.GetNameOrNull("ToUnicode") is "Identity-H" or "Identity-V"
           && Fonts.Type0EncodingCMap.Resolve(document.Resolve(font.GetOptional("Encoding") ?? PdfNull.Instance)).CMap == null;

    /// <summary>Whether the sfnt table directory of <paramref name="data"/> lists <paramref name="tag"/>.</summary>
    private static bool HasSfntTable(byte[] data, string tag)
    {
        if (data.Length < 12) return false;
        var count = (data[4] << 8) | data[5];
        for (var i = 0; i < count && 12 + 16 * i + 4 <= data.Length; i++)
            if (System.Text.Encoding.ASCII.GetString(data, 12 + 16 * i, 4) == tag) return true;
        return false;
    }

    private static FontInfo Describe(PdfDocument document, object key, PdfDictionary font)
    {
        var name = font.GetNameOrNull("BaseFont") ?? "(unnamed)";
        var label = key is int n ? $"{name} ({n} 0 R)" : name;
        var info = new FontInfo { Key = key, Font = font, Label = label };
        info.ToUnicode = document.Resolve(font.GetOptional("ToUnicode") ?? PdfNull.Instance) as PdfStream;
        var subtype = font.GetNameOrNull("Subtype");
        if (key is not int)
        {
            // A direct font is tracked by instance: a re-parse of its owner between
            // the two snapshots would read as "draws nothing now", and an edit to it
            // cannot be re-registered.
            // One with no program, map, widths or names of its own holds nothing to remove.
            if (subtype is not ("Type1" or "TrueType") || font.ContainsKey("ToUnicode") || font.ContainsKey("Widths")
                || font.ContainsKey("FontDescriptor")
                || document.Resolve(font.GetOptional("Encoding") ?? PdfNull.Instance) is PdfDictionary)
                info.Refusal = "it is a direct object inside a resource dictionary";
            return info;
        }

        switch (subtype)
        {
            case "Type0":
                {
                    info.IsCid = true;
                    var descendants = document.Resolve(font.GetOptional("DescendantFonts") ?? PdfNull.Instance) as PdfArray;
                    var cidFont = descendants is { Count: > 0 } ? document.Resolve(descendants[0]) as PdfDictionary : null;
                    if (cidFont == null) { info.Refusal = "its descendant CIDFont could not be read"; return info; }
                    info.CidFont = cidFont;
                    var descriptor = document.Resolve(cidFont.GetOptional("FontDescriptor") ?? PdfNull.Instance) as PdfDictionary;
                    var cidSubtype = cidFont.GetNameOrNull("Subtype");
                    if (descriptor == null) { info.Refusal = "it has no font descriptor"; return info; }
                    if (cidSubtype == "CIDFontType2")
                    {
                        ushort[]? gidMap = null;
                        if (document.Resolve(cidFont.GetOptional("CIDToGIDMap") ?? PdfNull.Instance) is PdfStream mapStream)
                        {
                            info.CidToGidMap = mapStream;
                            if (!CidToGidMapPolicy.TryReadApplicableStreamMap(cidFont, document.Resolve, out gidMap) || gidMap == null)
                            {
                                info.Refusal = "its /CIDToGIDMap stream could not be read";
                                return info;
                            }
                        }
                        if (cidFont.GetNameOrNull("CIDToGIDMap") is { } map && map != "Identity")
                        {
                            info.Refusal = $"its /CIDToGIDMap is /{map}";
                            return info;
                        }
                        info.Program = document.Resolve(descriptor.GetOptional("FontFile2") ?? PdfNull.Instance) as PdfStream;
                        if (info.Program == null && HasOtherProgram(document, descriptor))
                        {
                            info.Refusal = "its CIDFontType2 program is not a /FontFile2";
                            return info;
                        }
                        if (gidMap != null)
                        {
                            // A CID past the end of the map draws its own glyph index, as the renderer has it (#515).
                            info.GidsOf = (_, cid) => new[] { cid >= 0 && cid < gidMap.Length ? gidMap[cid] : cid };
                        }
                        else if (info.Program != null && DrawsThroughUnicodeCmap(document, font))
                        {
                            // #2261: with /ToUnicode /Identity-H|V and identity code→CID
                            // and CID→GID, excise's renderer draws each CID through the
                            // program's Unicode cmap (SkiaRenderer cidUseUnicodeCmap),
                            // falling back to GID = CID, while the spec and other
                            // viewers (mutool) draw GID = CID. A CID's glyphs are both.
                            if (!Decoded(info.Program, out var program))
                            {
                                info.Refusal = "its TrueType program could not be read";
                                return info;
                            }

                            var unicodeCmap = (IReadOnlyDictionary<int, int>)new Dictionary<int, int>();
                            if (HasSfntTable(program, "cmap"))
                            {
                                TrueTypeFontFile parsed;
                                try
                                {
                                    parsed = TrueTypeFontFile.Parse(program);
                                }
                                catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex))
                                {
                                    info.Refusal = "its TrueType program could not be read";
                                    return info;
                                }
                                if (parsed.HasSymbolCmap)
                                {
                                    info.Refusal = "its glyphs are chosen through a symbol cmap under /ToUnicode /Identity";
                                    return info;
                                }
                                unicodeCmap = parsed.Cmap;
                            }

                            info.GidsOf = (_, cid) =>
                                unicodeCmap.TryGetValue(cid, out var gid) && gid != 0 && gid != cid ? new[] { gid, cid } : new[] { cid };
                        }
                        else
                        {
                            info.GidsOf = (_, cid) => new[] { cid };
                        }
                    }
                    else if (cidSubtype == "CIDFontType0")
                    {
                        info.Program = document.Resolve(descriptor.GetOptional("FontFile3") ?? PdfNull.Instance) as PdfStream;
                        if (info.Program == null)
                        {
                            if (HasOtherProgram(document, descriptor)) info.Refusal = "its CIDFontType0 program is not a /FontFile3";
                            return info;
                        }
                        var programSubtype = info.Program.GetNameOrNull("Subtype");
                        if (programSubtype is not ("CIDFontType0C" or "OpenType"))
                        {
                            info.Refusal = $"its /FontFile3 is /{programSubtype}";
                            return info;
                        }
                        info.ProgramIsBareCff = programSubtype == "CIDFontType0C";
                        if (!Decoded(info.Program, out var data) || SfntGlyphEditor.CffOf(data) is not { } cff ||
                            CffGlyphEditor.CidToGid(cff) is not { } cidToGid)
                        {
                            info.Refusal = "its CFF program is not CID-keyed or could not be read";
                            return info;
                        }
                        info.GidsOf = (_, cid) => cidToGid.TryGetValue(cid, out var g) ? new[] { g } : Array.Empty<int>();
                    }
                    else
                    {
                        info.Refusal = $"its descendant font is /{cidSubtype}";
                    }
                    return info;
                }
            case "TrueType":
                {
                    var descriptor = document.Resolve(font.GetOptional("FontDescriptor") ?? PdfNull.Instance) as PdfDictionary;
                    if (descriptor == null) return info;
                    info.Program = document.Resolve(descriptor.GetOptional("FontFile2") ?? PdfNull.Instance) as PdfStream;
                    if (info.Program == null)
                    {
                        if (HasOtherProgram(document, descriptor)) info.Refusal = "its TrueType program is not a /FontFile2";
                        return info;
                    }
                    if (!Decoded(info.Program, out var program))
                    {
                        info.Refusal = "its font program could not be decoded";
                        return info;
                    }
                    var attribution = SimpleTrueTypeAttribution.Build(document, font, program, info.Unicode);
                    if (attribution == null)
                    {
                        info.Refusal = "its font program's cmap could not be read";
                        return info;
                    }
                    info.GidsOf = (code, _) => attribution.GidsOf(code);
                    return info;
                }
            case "Type1":
            case "MMType1":
                {
                    var descriptor = document.Resolve(font.GetOptional("FontDescriptor") ?? PdfNull.Instance) as PdfDictionary;
                    if (descriptor == null) return info;
                    var fontFile = document.Resolve(descriptor.GetOptional("FontFile") ?? PdfNull.Instance) as PdfStream;
                    if (fontFile == null && document.Resolve(descriptor.GetOptional("FontFile3") ?? PdfNull.Instance) is PdfStream fontFile3
                        && fontFile3.GetNameOrNull("Subtype") == "Type1C")
                    {
                        fontFile = fontFile3;
                        info.ProgramIsBareCff = true;
                    }
                    if (fontFile == null)
                    {
                        if (HasOtherProgram(document, descriptor))
                            info.Refusal = $"its embedded {subtype} program is neither a /FontFile nor a /Type1C one";
                        return info;
                    }
                    if (subtype == "MMType1")
                    {
                        info.Refusal = "its embedded MMType1 program is not edited by the redaction";
                        return info;
                    }
                    info.Program = fontFile;
                    info.Length1 = IntOf(document, fontFile, "Length1");
                    info.Length2 = IntOf(document, fontFile, "Length2");
                    if (!Decoded(fontFile, out var program))
                    {
                        info.Refusal = "its font program could not be decoded";
                        return info;
                    }
                    string? why = null;
                    string?[]? builtIn;
                    Type1GlyphEditor.Glyphs? glyphs;
                    if (info.ProgramIsBareCff)
                    {
                        glyphs = CffGlyphEditor.ReadNamedGlyphs(program, out builtIn);
                        if (glyphs == null) why = "its CFF program is not name-keyed or could not be read";
                    }
                    else
                    {
                        glyphs = Type1GlyphEditor.ReadGlyphs(program, info.Length1, info.Length2, out why);
                        builtIn = Type1BuiltInEncoding.Parse(program);
                    }
                    var encoding = SimpleFontEncoding.Build(document.Resolve, font);
                    if (glyphs == null || encoding == null)
                    {
                        info.Refusal = why ?? "its encoding could not be read";
                        return info;
                    }
                    info.Type1 = glyphs;
                    var index = new Dictionary<string, int>(StringComparer.Ordinal);
                    for (var i = 0; i < glyphs.Names.Count; i++) index.TryAdd(glyphs.Names[i], i);
                    // A code's glyph is the one its effective encoding names; the
                    // program's own encoding is the other reading a viewer may use.
                    info.GidsOf = (code, _) =>
                        new[] { encoding.GlyphName(code), code is >= 0 and < 256 ? builtIn?[code] : null }
                            .Where(n => n != null && index.ContainsKey(n)).Select(n => index[n!]).Distinct().ToArray();
                    return info;
                }
            case "Type3":
                {
                    // The walker and renderer select a procedure by the code's /Encoding name.
                    var names = SimpleFontEncoding.Build(document.Resolve, font);
                    if (names == null || document.Resolve(font.GetOptional("CharProcs") ?? PdfNull.Instance) is not PdfDictionary procs)
                    {
                        info.Refusal = "its Type3 glyph procedures or encoding could not be read";
                        return info;
                    }
                    info.CharProcs = procs;
                    info.ProcName = names.GlyphName;
                    return info;
                }
            default:
                info.Refusal = $"its font type /{subtype} is not edited by the redaction";
                return info;
        }
    }

    private static readonly string[] FontFileKeys = { "FontFile", "FontFile2", "FontFile3" };

    private static bool HasOtherProgram(PdfDocument document, PdfDictionary descriptor) =>
        FontFileKeys.Any(k => document.Resolve(descriptor.GetOptional(k) ?? PdfNull.Instance) is PdfStream);

    // ---- the program -----------------------------------------------------------

    private static byte[]? EditProgram(PdfStream program, List<FontInfo> users, out IReadOnlySet<int>? blanked,
        out Type1GlyphEditor.Edit? type1Edit, out IReadOnlySet<int>? removedCids, out string? refusal)
    {
        blanked = null;
        type1Edit = null;
        removedCids = null;
        refusal = null;
        if (!Decoded(program, out var data)) { refusal = "its font program could not be decoded"; return null; }
        if (users.Any(u => u.Type1 != null))
            return EditType1Program(data, users, out blanked, out type1Edit, out refusal);

        var candidates = new HashSet<int>();
        var keep = new HashSet<int> { 0 };
        var drawnBefore = new HashSet<int> { 0 };
        var drawnCids = new HashSet<int>();
        foreach (var u in users)
        {
            if (u.GidsOf == null) { refusal = "a font sharing its program could not be mapped to glyphs"; return null; }
            foreach (var code in u.RemovedCodes) candidates.UnionWith(Gids(u, code));
            foreach (var code in u.CodesKept) keep.UnionWith(Gids(u, code));
            foreach (var code in u.CodesBefore) drawnBefore.UnionWith(Gids(u, code));
            if (u.IsCid)
            {
                // A CID font's glyph follows the CID, which can differ from the code.
                foreach (var cid in u.RemovedCids) candidates.UnionWith(u.GidsOf(-1, cid));
                foreach (var cid in u.CidsKept) keep.UnionWith(u.GidsOf(-1, cid));
                foreach (var cid in u.CidsBefore) drawnBefore.UnionWith(u.GidsOf(-1, cid));
                drawnCids.UnionWith(u.CidsBefore);
            }
        }
        candidates.ExceptWith(keep);
        if (candidates.Count == 0) return null;

        var bareCff = users.Any(u => u.ProgramIsBareCff);
        var outlines = bareCff ? CffGlyphEditor.OutlineGids(data) : SfntGlyphEditor.OutlineGids(data);
        if (outlines == null) { refusal = "its font program could not be read"; return null; }
        outlines.Remove(0);
        // A fully embedded font: the removed glyphs are among many never drawn.
        if (!SfntGlyphEditor.TracksUsage(outlines, drawnBefore)) return null;

        if (bareCff)
        {
            var edited = CffGlyphEditor.BlankOrDeleteGlyphs(data, candidates, drawnCids, out removedCids, out refusal);
            blanked = candidates;
            return edited == null || ReferenceEquals(edited, data) ? null : edited;
        }
        var result = SfntGlyphEditor.BlankGlyphs(data, candidates, drawnBefore, drawnCids, out refusal);
        if (result == null) return null;
        blanked = result.Blanked;
        return ReferenceEquals(result.Data, data) ? null : result.Data;

        IEnumerable<int> Gids(FontInfo u, int code) =>
            u.IsCid ? Array.Empty<int>() : u.GidsOf!(code, code);
    }

    /// <summary>#2167: a /FontFile or /Type1C program; glyphs are /CharStrings indices.</summary>
    private static byte[]? EditType1Program(byte[] data, List<FontInfo> users, out IReadOnlySet<int>? blanked,
        out Type1GlyphEditor.Edit? type1Edit, out string? refusal)
    {
        blanked = null;
        type1Edit = null;
        refusal = null;
        if (users.Any(u => u.Type1 == null || u.GidsOf == null))
        {
            refusal = "a font sharing its Type1 program could not be mapped to glyphs";
            return null;
        }

        var glyphs = users[0].Type1!;
        var candidates = new HashSet<int>();
        var keep = new HashSet<int>();
        var drawnBefore = new HashSet<int>();
        foreach (var u in users)
        {
            foreach (var code in u.RemovedCodes) candidates.UnionWith(u.GidsOf!(code, code));
            foreach (var code in u.CodesKept) keep.UnionWith(u.GidsOf!(code, code));
            foreach (var code in u.CodesBefore) drawnBefore.UnionWith(u.GidsOf!(code, code));
        }
        candidates.ExceptWith(keep);
        if (candidates.Count == 0) return null;

        var outlines = new HashSet<int>(glyphs.Outlines);
        for (var i = 0; i < glyphs.Names.Count; i++)
            if (glyphs.Names[i] == ".notdef") outlines.Remove(i);
        // A fully embedded font: the removed glyphs are among many never drawn.
        if (!SfntGlyphEditor.TracksUsage(outlines, drawnBefore)) return null;

        var edit = users[0].ProgramIsBareCff
            ? CffGlyphEditor.RemoveNamedGlyphs(data, candidates, out refusal)
            : Type1GlyphEditor.RemoveGlyphs(data, users[0].Length1, users[0].Length2, candidates, keep, drawnBefore, out refusal);
        if (edit == null) return null;
        blanked = edit.Removed;
        type1Edit = edit;
        return edit.Data;
    }

    /// <summary>The descriptor's /CharSet without <paramref name="removedNames"/>.</summary>
    private static void EditCharSet(PdfDocument document, FontInfo plan, IReadOnlyList<string> removedNames)
    {
        if (document.Resolve(plan.Font.GetOptional("FontDescriptor") ?? PdfNull.Instance) is not PdfDictionary descriptor
            || document.Resolve(descriptor.GetOptional("CharSet") ?? PdfNull.Instance) is not PdfString charSet)
            return;
        var drop = removedNames.ToHashSet(StringComparer.Ordinal);
        var names = System.Text.Encoding.Latin1.GetString(charSet.Bytes)
            .Split('/', StringSplitOptions.RemoveEmptyEntries).Select(n => n.Trim()).Where(n => n.Length > 0).ToList();
        var kept = names.Where(n => !drop.Contains(n)).ToList();
        if (kept.Count == names.Count) return;
        descriptor.Set("CharSet", new PdfString(System.Text.Encoding.Latin1.GetBytes(string.Concat(kept.Select(n => "/" + n)))));
        if (descriptor.IsIndirect) Register(document, descriptor);
    }

    /// <summary>
    /// <paramref name="encoding"/>'s /Differences without the entries of <paramref name="drop"/>;
    /// null when nothing changes or the array lists mostly codes never drawn.
    /// </summary>
    private static PdfArray? EditDifferences(PdfDocument document, PdfDictionary encoding, HashSet<int> drop,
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

    private static int? IntOf(PdfDocument document, PdfDictionary dict, string key) =>
        document.Resolve(dict.GetOptional(key) ?? PdfNull.Instance).TryGetNumber(out var n) && n is >= 0 and <= int.MaxValue ? (int)n : null;

    // ---- widths ----------------------------------------------------------------

    private static (PdfDictionary, string, PdfArray)? EditWidths(PdfDocument document, FontInfo plan)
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

    private static (PdfDictionary, string, PdfArray)? EditW(PdfDocument document, FontInfo plan)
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
