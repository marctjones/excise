using Excise.Core.Document;
using Excise.Objects.Primitives;

namespace Excise.Redaction.Fonts;

/// <summary>
/// Writes a planned glyph-scrub edit into the font objects, and reports a
/// font that lost codes and could not be edited. The scrub owns the pass
/// that produced the plan.
/// </summary>
internal static class FontGlyphCommit
{
    internal static List<CarrierResult> Apply(PdfDocument document, FontGlyphCarrierPlan planned)
    {
        var results = new List<CarrierResult>();
        foreach (var plan in planned.Plans.Where(p => !planned.Refused.ContainsKey(p)))
        {
            if (plan.Program != null && planned.ProgramEdits.Remove(plan.Program, out var program))
            {
                plan.Program.DecodedData = program;
                if (planned.Type1Edits.TryGetValue(plan.Program, out var type1))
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
                if (planned.CidSetEdits.Remove(plan.Program, out var cidSets))
                    foreach (var (cidSet, bits) in cidSets)
                    {
                        cidSet.DecodedData = bits;
                        FontGlyphSupport.Register(document, cidSet);
                    }
            }
            if (plan.CidToGidMap != null && planned.CidToGidEdits.Remove(plan.CidToGidMap, out var gidMap))
            {
                plan.CidToGidMap.DecodedData = gidMap;
                FontGlyphSupport.Register(document, plan.CidToGidMap);
            }
            if (plan.CharProcs != null && planned.CharProcEdits.Remove(plan.CharProcs, out var procEdit))
            {
                FontGlyphType3Drawings.Commit(document, procEdit.Drawings);
                foreach (var name in procEdit.Names) plan.CharProcs.Remove(name);
                if (plan.CharProcs.IsIndirect) FontGlyphSupport.Register(document, plan.CharProcs);
                else document.ReplaceIndirectObject((int)plan.Key, plan.Font);
            }
            if (plan.Font.ResolveDictionary(document, "Encoding") is { } encoding
                && planned.DifferencesEdits.Remove(encoding, out var differences)
                && planned.Infos.Values.Where(i => ReferenceEquals(document.Resolve(i.Font.GetOptional("Encoding") ?? PdfNull.Instance), encoding))
                    .All(i => !planned.Refused.ContainsKey(i)))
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
            if (plan.ToUnicode != null && planned.ToUnicodeEdits.Remove(plan.ToUnicode, out var cmap))
            {
                plan.ToUnicode.DecodedData = cmap;
                FontGlyphSupport.Register(document, plan.ToUnicode);
            }
            if (planned.WidthEdits.TryGetValue(plan, out var w))
            {
                // An object read from an object stream carries no number and is
                // never evicted; a numbered one is re-registered.
                w.Owner.Set(plan.IsCid ? "W" : "Widths", w.Widths);
                if (w.FirstChar is { } first)
                {
                    w.Owner.SetInt("FirstChar", first);
                    w.Owner.SetInt("LastChar", first + w.Widths.Count - 1);
                }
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

        foreach (var (plan, why) in planned.Refused)
            results.Add(new CarrierResult($"font {plan.Label}", false,
                $"#1920: the removed characters' glyphs, widths and /ToUnicode entries remain in this font: {why}"));
        return results;
    }
}
