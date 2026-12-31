using Excise.Core.Document;

namespace Excise.Redaction.Fonts;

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
/// deleted CID-keyed CFF glyph's program, below, and in a font whose numbers follow the
/// text, which <see cref="FontCodeRenumberer"/> numbers again at the end); a kept glyph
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
/// <para>A font that holds every plain letter beside the special ones it uses blends in only the plain ones
/// (<see cref="FontStandingLetters"/>).</para>
/// <para><b>/CIDToGIDMap (#2167).</b> A CIDFontType2 whose map is a stream
/// finds each glyph through it, and loses the removed CIDs' entries (they
/// become 0, .notdef) unless the map lists mostly CIDs never drawn.</para>
/// <para><b>Type3 (#2167).</b> A removed glyph's /CharProcs entry goes, with its
/// /Differences name and width; the procedure is then in no object the save writes. So do the pictures and the letters of other fonts that only it drew
/// (<see cref="FontGlyphType3Drawings"/>, #2944).</para>
/// <para><b>Report, never skip.</b> A font this cannot edit safely (a Type3 glyph that draws a picture other content may use,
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
        while (true)
        {
            var infos = FontGlyphDelta.Collect(document, before, after);
            var planned = FontGlyphCarrierPlan.Compute(document, before, after, infos);
            if (planned == null) return Finished([]);
            var again = planned.CharProcEdits.Values.Any(edit => edit.Drawings.DrawsElsewhere);
            var refused = FontGlyphCommit.Apply(document, planned);
            if (!again) return Finished(refused);

            // #2944: a removed Type3 glyph drew text in another font, which may now have letters that nothing draws.
            var now = FontGlyphUsage.Collect(document);
            if (CodesDrawn(now) >= CodesDrawn(after)) return Finished(refused);
            after = now;
        }

        List<CarrierResult> Finished(List<CarrierResult> refused)
        {
            FontCodeRenumberer.Renumber(document, before, after);
            return refused;
        }
    }

    private static int CodesDrawn(FontGlyphUsage usage) => usage.Fonts.Values.Sum(font => font.Codes.Count);
}
