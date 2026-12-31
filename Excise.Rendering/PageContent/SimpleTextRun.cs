using SkiaSharp;
using Excise.Rendering.Fonts;

namespace Excise.Rendering.PageContent;

/// <summary>
/// How a simple font's text becomes glyphs: letter by letter at the PDF's /Widths for a substitute
/// font, as glyph ids for an embedded one, or as a plain string when nothing places the glyphs.
/// <see cref="TextRunPaint"/> paints them.
/// </summary>
internal static class SimpleTextRun
{
    internal static void Paint(TextRunPaint run, string text, byte[]? sourceBytes)
    {
        var pdfFont = run.PdfFont;
        if (!pdfFont.HasEmbeddedProgram && pdfFont.ByteToGlyph == null && pdfFont.Widths != null
            && sourceBytes != null && text.Length == sourceBytes.Length)
        {
            PaintLetters(run, text, sourceBytes);
            return;
        }

        var ids = GlyphIds(run, text, sourceBytes);
        if (ids == null)
        {
            using var unplaced = new UnplacedString(run, text.Replace("\0", ""));
            run.Paint(unplaced);
        }
        else if (ids.Length > 0)
        {
            var positions = TextRunLayout.BuildSimpleGlyphPositions(run.Context, sourceBytes!, ids.Length, pdfFont, run.Spacing);
            using var glyphs = new GlyphIdRun(run, ids, positions);
            run.Paint(glyphs);
        }
    }

    /// <summary>One glyph id per source byte, or null when the text can only be drawn as a string.</summary>
    private static ushort[]? GlyphIds(TextRunPaint run, string text, byte[]? sourceBytes)
    {
        if (run.PdfFont.ByteToGlyph is { } byteToGlyph)
            return sourceBytes != null ? RenderContext.BuildGlyphIds(sourceBytes, byteToGlyph) : null;

        // Embedded and looked up by Unicode, with /Widths: glyph ids to place at /Widths (#2195).
        if (RenderContext.TryGetGlyphIdsForPdfWidths(text, sourceBytes, run.PdfFont, run.Font) is { } ids)
            return ids;

        // A font with no /Widths drew the string at its own advances. When the walker laid
        // it out glyph for glyph, draw the glyphs at the walker's pens instead (#2386).
        return sourceBytes != null && run.Context.WalkedOffsets?.Length == text.Length && text.Length == sourceBytes.Length
            ? RenderContext.GlyphsOf(text, run.Font)
            : null;
    }

    private static void PaintLetters(TextRunPaint run, string text, byte[] sourceBytes)
    {
        // Walk the bytes in lock-step with the decoded characters,
        // drawing each glyph at the cumulative PDF-/Widths position
        // *plus* the character/word spacing the PDF asked for.
        var context = run.Context;
        var pdfFont = run.PdfFont;
        var font = run.Font;
        var spacing = run.Spacing;
        using var measurePaint = new SKPaint { IsAntialias = context.DrawOptions.AntiAlias };
        using var letter = new SubstituteLetter(run, sourceBytes.Length);
        float cursor = 0f;
        for (int i = 0; i < sourceBytes.Length; i++)
        {
            if (context.TryWalkedCursor(i, sourceBytes.Length, spacing.SizeSign, out var walkedCursor))
                cursor = walkedCursor;
            float w = TextRunLayout.PdfWidthThousandths(pdfFont, sourceBytes[i]);
            // #2208: a code that names no glyph decodes to a control
            // character or U+FFFD. It is .notdef, and the substitute's
            // .notdef (a box in macOS Times) is not the PDF's: mutool,
            // Ghostscript and pdftocairo draw nothing. Advance only.
            if (!RenderContext.IsNotdefText(text[i]))
            {
                var glyphText = text[i].ToString();
                var pdfGlyphWidth = Math.Max(0f, (w / 1000f) * spacing.EffectiveSize);
                var naturalAdvanceWidth = font.MeasureText(glyphText, measurePaint);
                // #2196: never the WIDER of the two.
                var naturalGlyphWidth = context.GetCachedGlyphOutline(font, pdfFont.Typeface!, glyphText) is { IsEmpty: false } outline
                    ? Math.Min(outline.TightBounds.Width, naturalAdvanceWidth > 0f ? naturalAdvanceWidth : float.MaxValue)
                    : naturalAdvanceWidth;
                var scale = RenderContext.SubstituteGlyphScale(
                    pdfGlyphWidth, naturalAdvanceWidth, naturalGlyphWidth, pdfFont.FitGlyphsToWidths);

                letter.MoveTo(glyphText, i, cursor, scale);
                run.Paint(letter);
            }

            cursor = TextRunLayout.AdvancePdfWidthCursor(cursor, w, sourceBytes[i], spacing);
        }
    }
}
