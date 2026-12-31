using Excise.Core.Document;
using Excise.Fonts;
using Excise.Objects.Primitives;

namespace Excise.Redaction.Fonts;

/// <summary>Plans the font-program and /CIDSet edits of a glyph scrub, before anything is committed.</summary>
internal static class FontGlyphProgramPlan
{
    internal static void Plan(
        PdfDocument document,
        List<FontGlyphInfo> plans,
        Dictionary<object, FontGlyphInfo> infos,
        List<FontGlyphInfo> fieldOnly,
        Dictionary<FontGlyphInfo, string> refused,
        Dictionary<PdfStream, byte[]> programEdits,
        Dictionary<PdfStream, Type1GlyphEditor.Edit> type1Edits,
        Dictionary<PdfStream, List<(PdfStream CidSet, byte[] Data)>> cidSetEdits)
    {
        foreach (var program in plans.Where(p => p.Program != null && !refused.ContainsKey(p)).Select(p => p.Program!).Distinct(ReferenceEqualityComparer.Instance).Cast<PdfStream>())
        {
            var users = infos.Values.Where(i => ReferenceEquals(i.Program, program)).ToList();
            var why = users.Select(u => u.Refusal ?? (u.Uncertain ? "a stream that may draw with it could not be read" : null)).FirstOrDefault(r => r != null)
                ?? (fieldOnly.Any(f => ReferenceEquals(f.Program, program)) ? "a form field's font shares its program" : null);
            if (why != null) { FontGlyphSupport.RefuseUsers(users, plans, refused, why); continue; }

            var edit = FontGlyphProgramEditor.EditProgram(document, program, users, out var blanked, out var type1Edit, out var removedCids, out var refusal);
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
                if (type1Edit != null) type1Edits[program] = type1Edit;
            }
        }
    }
}
