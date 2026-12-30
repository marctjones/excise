using Excise.Core.Content;
using Excise.Core.Document;
using Excise.Core.Fonts;
using Excise.Core.Primitives;
using Excise.Core.Text;

namespace Excise.Core.Redaction;

/// <summary>
/// Some programs number the letters of an embedded font in the order in which the text first uses them, so the numbers
/// tell something about text that was there. After a redaction that took text out of such a font, this numbers its
/// letters by the alphabet: in the font program, in the lists of the font, and in every string shown with it.
/// </summary>
/// <remarks>
/// <para>Such a font is known by its numbers: they have hardly any gaps, and the program has hardly any glyph that is
/// not drawn. A font that keeps the numbers of the typeface it comes from has many gaps, says nothing by them, and
/// stays as it is.</para>
/// <para>Done for simple TrueType and Type 1 fonts with codes of their own, and for CID fonts with TrueType outlines
/// whose code is the glyph's number. Everything is worked out before anything is written, and a font that doesn't fit is
/// left alone: it still lost the removed letters.</para>
/// </remarks>
internal static class FontCodeRenumberer
{
    /// <summary>What becomes of one font. The commit can't fail.</summary>
    /// <param name="Codes">New codes by old ones.</param>
    private sealed record Plan(int BytesPerCode, IReadOnlyDictionary<int, int> Codes, Action Commit);

    public static void Renumber(PdfDocument document, FontGlyphUsage before, FontGlyphUsage after)
    {
        // By count: a letter that also stands elsewhere may have got its number from the removed text.
        var cut = before.Fonts.Where(f => f.Key is int && f.Value.Shown > (after.Fonts.GetValueOrDefault(f.Key)?.Shown ?? 0))
            .Select(f => f.Key).ToHashSet();
        if (cut.Count == 0) return;
        var infos = FontGlyphDelta.Collect(document, before, after);
        if (!cut.Any(key => infos.TryGetValue(key, out var info) && IsNumberedByUse(info))) return;

        var now = FontGlyphUsage.CollectWithPlaces(document, out var shows);
        infos = FontGlyphDelta.Collect(document, before, now);
        var plans = new Dictionary<object, Plan>();
        foreach (var key in cut.Where(key => !shows.Fixed.Contains(key)))
            if (infos.TryGetValue(key, out var info) && IsNumberedByUse(info)
                && !infos.Values.Any(other => other != info && SharesAStream(info, other)))
            {
                try
                {
                    if (PlanFor(document, info) is { } plan) plans[key] = plan;
                }
                catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex))
                {
                    // Harmless: nothing is searched here, and the removed letters are already out of the font.
                    // A damaged program keeps its numbers.
                }
            }
        if (plans.Count == 0) return;

        List<Action>? writes;
        try
        {
            writes = Rewrite(document, shows, plans);
        }
        catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex))
        {
            // Harmless, as above. Nothing is written yet, and FontGlyphUsage reports a stream that can't be read.
            return;
        }
        if (writes == null) return;
        foreach (var write in writes) write();
        foreach (var plan in plans.Values) plan.Commit();
        for (var number = 1; number <= document.PageCount; number++) document.GetPage(number).InvalidateTextExtractionCache();
    }

    private static bool SharesAStream(FontGlyphInfo a, FontGlyphInfo b) =>
        a.Program != null && ReferenceEquals(a.Program, b.Program)
        || a.ToUnicode != null && ReferenceEquals(a.ToUnicode, b.ToUnicode)
        || a.CidFont != null && ReferenceEquals(a.CidFont, b.CidFont);

    /// <summary>Cheap: whether the numbers have hardly any gaps. The plan looks at the program too.</summary>
    private static bool IsNumberedByUse(FontGlyphInfo info) =>
        info is { Key: int, Refusal: null, Uncertain: false, InField: false, Program: not null, CodesBefore.Count: > 0 }
        && info.CodesBefore.Max() - info.CodesBefore.Min() + 1 <= info.CodesBefore.Count * 5 / 4 + 2;

    private static bool HasFewOthers(int glyphs, FontGlyphInfo info) => glyphs <= info.CodesBefore.Count * 3 / 2 + 3;

    private static Plan? PlanFor(PdfDocument document, FontGlyphInfo info)
    {
        if (!FontGlyphSupport.Decoded(info.Program!, out var program)) return null;
        if (info.IsCid) return PlanCidFont(document, info, program);
        if (info.Font.ContainsKey("Encoding")) return null;
        if (info.Type1 != null) return info.ProgramIsBareCff ? null : PlanType1(document, info, program);
        return info.Font.ResolveName(document, "Subtype") == "TrueType" ? PlanTrueType(document, info, program) : null;
    }

    private static Plan? PlanTrueType(PdfDocument document, FontGlyphInfo info, byte[] program)
    {
        if (SfntRenumberer.GlyphCount(program) is not { } count || !HasFewOthers(count, info)
            || SfntRenumberer.SymbolCodes(program) is not { } glyphs || !info.CodesKept.All(glyphs.ContainsKey))
            return null;
        var codes = NewCodes(document, info, code => SfntRenumberer.Outline(program, glyphs[code]));
        if (codes == null) return null;
        var drawn = codes.OrderBy(c => c.Value).Select(c => glyphs[c.Key]).Where(g => g != 0).Distinct().ToList();
        var edited = SfntRenumberer.Renumber(program, drawn, codes.ToDictionary(c => c.Value, c => drawn.IndexOf(glyphs[c.Key]) + 1));
        return new Plan(1, codes, () => CommitSimple(document, info, codes, () => SetProgram(document, info, edited)));
    }

    private static Plan? PlanType1(PdfDocument document, FontGlyphInfo info, byte[] program)
    {
        if (!HasFewOthers(info.Type1!.Names.Count, info)) return null;
        // In the order of the names where the characters are the same: the outlines are in no other order here.
        var names = info.CodesKept.ToDictionary(code => code, code => info.GidsOf!(code, code).ToList());
        if (names.Values.Any(gids => gids.Count != 1)) return null;
        var codes = NewCodes(document, info, code => System.Text.Encoding.Latin1.GetBytes(info.Type1.Names[names[code][0]]));
        if (codes == null || Type1GlyphEditor.Renumber(program, info.Length1, info.Length2, codes) is not { } edit) return null;
        return new Plan(1, codes, () => CommitSimple(document, info, codes, () =>
        {
            info.Program!.DecodedData = edit.Data;
            info.Program.SetInt("Length1", edit.Length1);
            info.Program.SetInt("Length2", edit.Length2);
            info.Program.SetInt("Length3", edit.Length3);
            FontGlyphSupport.Register(document, info.Program);
        }));
    }

    private static Plan? PlanCidFont(PdfDocument document, FontGlyphInfo info, byte[] program)
    {
        if (info.CidFont is not { } cidFont || info.CidToGidMap != null || info.Font.ResolveName(document, "Encoding") != "Identity-H"
            || cidFont.ResolveName(document, "Subtype") != "CIDFontType2" || cidFont.ContainsKey("W2") || cidFont.ContainsKey("DW2")
            || FontGlyphDescriptor.DrawsThroughUnicodeCmap(document, info.Font)
            || SfntRenumberer.GlyphCount(program) is not { } count || !HasFewOthers(count, info) || info.CodesKept.Any(c => c >= count))
            return null;
        var codes = NewCodes(document, info, code => SfntRenumberer.Outline(program, code));
        if (codes == null || codes.ContainsKey(0)) return null;
        var edited = SfntRenumberer.Renumber(program, codes.OrderBy(c => c.Value).Select(c => c.Key).ToList(), null);
        var widths = new CidWidths(document, cidFont, codes);
        return new Plan(2, codes, () =>
        {
            SetProgram(document, info, edited);
            if (FontGlyphSupport.CidSetOf(document, info) is { } cidSet)
            {
                var glyphs = SfntRenumberer.GlyphCount(edited)!.Value;
                var bits = new byte[(glyphs + 7) / 8];
                for (var i = 0; i < glyphs; i++) bits[i / 8] |= (byte)(0x80 >> (i % 8));
                cidSet.DecodedData = bits;
                FontGlyphSupport.Register(document, cidSet);
            }
            var newCidFont = Copy(cidFont);
            if (widths.Value is { } w) newCidFont["W"] = w;
            var font = WithToUnicode(document, info, codes, 2);
            if (info.Font.ResolveArray(document, "DescendantFonts") is [PdfReference reference, ..])
                document.ReplaceIndirectObject(reference.ObjectNum, newCidFont);
            else
                font["DescendantFonts"] = new PdfArray { newCidFont };
            document.ReplaceIndirectObject((int)info.Key, font);
        });
    }

    /// <summary>The widths of a CID font for its new numbers.</summary>
    private sealed class CidWidths
    {
        public PdfArray? Value { get; }

        public CidWidths(PdfDocument document, PdfDictionary cidFont, IReadOnlyDictionary<int, int> codes)
        {
            if (FontGlyphWidthEditor.ReadW(document, cidFont) is { } widths)
                Value = FontGlyphWidthEditor.WriteW(codes.Where(c => widths.ContainsKey(c.Key))
                    .ToDictionary(c => c.Value, c => widths[c.Key]));
            else if (cidFont.ContainsKey("W"))
                throw new InvalidOperationException("the widths can't be read");
        }
    }

    private static void SetProgram(PdfDocument document, FontGlyphInfo info, byte[] program)
    {
        info.Program!.DecodedData = program;
        if (info.Program.ContainsKey("Length1")) info.Program.SetInt("Length1", program.Length);
        FontGlyphSupport.Register(document, info.Program);
    }

    /// <summary>
    /// New codes in the order of the characters, from the first code the font had on. Null when they don't fit or would be
    /// the old ones.
    /// </summary>
    /// <param name="shape">Tells characters apart that the font gives the same text, or none.</param>
    private static Dictionary<int, int>? NewCodes(PdfDocument document, FontGlyphInfo info, Func<int, byte[]> shape)
    {
        var text = TextOf(info);
        var keepsSpace = !info.IsCid && info.CodesKept.Contains(32) && text.GetValueOrDefault(32) == " ";
        var ordered = info.CodesKept.Where(code => !(keepsSpace && code == 32))
            .OrderBy(code => text.GetValueOrDefault(code, ""), StringComparer.Ordinal)
            .ThenBy(code => Convert.ToHexString(shape(code)), StringComparer.Ordinal).ToList();
        var codes = new Dictionary<int, int>();
        if (keepsSpace) codes[32] = 32;
        var next = info.IsCid ? 1 : Math.Max(1, info.CodesBefore.Min());
        foreach (var code in ordered)
        {
            // A reader widens each code 32 of a simple font by the word space.
            if (!info.IsCid && next == 32) next++;
            codes[code] = next++;
        }
        return next > (info.IsCid ? 0xFFFF : 0x100) ? null : codes;
    }

    private static Dictionary<int, string> TextOf(FontGlyphInfo info) =>
        info.ToUnicode != null && FontGlyphSupport.Decoded(info.ToUnicode, out var map) ? ToUnicodeCMapParser.Parse(map) : info.Unicode;

    private static void CommitSimple(PdfDocument document, FontGlyphInfo info, Dictionary<int, int> codes, Action setProgram)
    {
        setProgram();
        var font = WithToUnicode(document, info, codes, 1);
        if (info.Font.ResolveArray(document, "Widths") is { } widths)
        {
            var first = (int)info.Font.ResolveNumber(document, "FirstChar", 0);
            var (from, to) = codes.Count == 0 ? (0, 0) : (codes.Values.Min(), codes.Values.Max());
            var byNew = codes.ToDictionary(c => c.Value, c => c.Key - first);
            var list = new PdfArray();
            for (var code = from; code <= to; code++)
                list.Add(byNew.TryGetValue(code, out var i) && i >= 0 && i < widths.Count ? widths[i] : new PdfInteger(0));
            font["Widths"] = list;
            font.SetInt("FirstChar", from);
            font.SetInt("LastChar", to);
        }
        document.ReplaceIndirectObject((int)info.Key, font);
    }

    /// <summary>A copy of the font: what was read from the old dictionary and kept by it doesn't fit the new codes.</summary>
    private static PdfDictionary WithToUnicode(PdfDocument document, FontGlyphInfo info, IReadOnlyDictionary<int, int> codes, int bytesPerCode)
    {
        if (info.ToUnicode is { } toUnicode)
        {
            var text = TextOf(info);
            toUnicode.DecodedData = ToUnicodeCMapEditor.Write(codes.Where(c => text.ContainsKey(c.Key))
                .Select(c => KeyValuePair.Create(c.Value, text[c.Key])), bytesPerCode);
            FontGlyphSupport.Register(document, toUnicode);
        }
        return Copy(info.Font);
    }

    private static PdfDictionary Copy(PdfDictionary from)
    {
        var copy = new PdfDictionary();
        foreach (var (key, value) in from) copy[key] = value;
        return copy;
    }

    // ---- the text ----------------------------------------------------------------

    /// <summary>Every page and stream with its strings in the new codes; null when some string can't be written again.</summary>
    private static List<Action>? Rewrite(PdfDocument document, FontGlyphUsage.TextShows shows, Dictionary<object, Plan> plans)
    {
        var writes = new List<Action>();
        foreach (var (place, fonts) in shows.Places)
        {
            if (!fonts.Values.Any(plans.ContainsKey)) continue;
            var content = place is PdfPage page ? page.GetContentStream(trackSourceSpans: true, computeOperatorMetadata: false)
                : new ContentStreamParser(((PdfStream)place).DecodedData, null) { TrackSourceSpans = true, ComputeOperatorMetadata = false }.Parse();
            var found = 0;
            var operators = new List<ContentOperator>(content.Operators.Count);
            foreach (var op in content.Operators)
            {
                if (op.Category != OperatorCategory.TextShowing || !fonts.TryGetValue(op.SourceEnd, out var font))
                {
                    operators.Add(op);
                    continue;
                }
                found++;
                if (!plans.TryGetValue(font, out var plan))
                {
                    operators.Add(op);
                    continue;
                }
                var operands = new List<PdfObject>();
                foreach (var operand in op.Operands)
                {
                    if (Recoded(operand, plan) is not { } recoded) return null;
                    operands.Add(recoded);
                }
                operators.Add(new ContentOperator(op.Name, operands) { UnexecutedBefore = op.UnexecutedBefore });
            }
            if (found != fonts.Count) return null;
            var bytes = new ContentStreamWriter().Write(content.With(operators), content.SourceBytes!);
            writes.Add(place is PdfPage target ? () => target.SetContentStreamBytes(bytes) : () =>
            {
                ((PdfStream)place).DecodedData = bytes;
                FontGlyphSupport.Register(document, (PdfStream)place);
            });
        }
        return writes;
    }

    private static PdfObject? Recoded(PdfObject operand, Plan plan)
    {
        switch (operand)
        {
            case PdfArray array:
                var items = new PdfArray();
                foreach (var item in array)
                {
                    if (Recoded(item, plan) is not { } recoded) return null;
                    items.Add(recoded);
                }
                return items;
            case PdfString text:
                var bytes = (byte[])text.Bytes.Clone();
                if (bytes.Length % plan.BytesPerCode != 0) return null;
                for (var i = 0; i < bytes.Length; i += plan.BytesPerCode)
                {
                    var code = plan.BytesPerCode == 1 ? bytes[i] : bytes[i] << 8 | bytes[i + 1];
                    if (!plan.Codes.TryGetValue(code, out var recoded)) return null;
                    bytes[i + plan.BytesPerCode - 1] = (byte)recoded;
                    if (plan.BytesPerCode == 2) bytes[i] = (byte)(recoded >> 8);
                }
                return new PdfString(bytes, text.IsHex);
            default:
                return operand;
        }
    }
}
