using System.Text;
using Excise.Core.Document;
using Excise.Objects.Primitives;
using SkiaSharp;

namespace Excise.Rendering.Fonts;

/// <summary>
/// Names the fonts that a page needs and that neither the PDF nor the system has (#2940). Their characters are
/// drawn blank or as boxes, which nothing in the picture tells apart from what the PDF asked for.
/// </summary>
internal static class MissingGlyphs
{
    /// <summary>Text in a font of one byte a character.</summary>
    internal static void Report(ICollection<string>? sink, PdfDocument document, ResolvedRenderFont font, string text, SKFont drawnWith)
    {
        if (sink == null || font.HasEmbeddedProgram)
            return;
        foreach (var rune in text.EnumerateRunes())
        {
            if (IsSeen(rune) && drawnWith.GetGlyph(rune.Value) == 0)
            {
                Add(sink, document, font);
                return;
            }
        }
    }

    /// <summary>Text in a composite font. A code whose character is not known says nothing about the font.</summary>
    internal static void Report(
        ICollection<string>? sink,
        PdfDocument document,
        ResolvedRenderFont font,
        int[] cids,
        IReadOnlyList<(int Code, int Cid, int ByteLength)>? decoded,
        ushort[] glyphs)
    {
        if (sink == null || font.SubstituteDecoder is not { } decoder)
            return;
        for (var i = 0; i < glyphs.Length; i++)
        {
            if (glyphs[i] == 0
                && decoder.Decode(decoded != null ? decoded[i].Code : cids[i], cids[i], font.SubstituteOrderingMap) is { Length: > 0 } text
                && Rune.TryGetRuneAt(text, 0, out var rune) && IsSeen(rune))
            {
                Add(sink, document, font);
                return;
            }
        }
    }

    private static bool IsSeen(Rune rune) =>
        !Rune.IsWhiteSpace(rune) && !Rune.IsControl(rune) && rune != Rune.ReplacementChar
        && Rune.GetUnicodeCategory(rune) != System.Globalization.UnicodeCategory.Format;

    private static void Add(ICollection<string> sink, PdfDocument document, ResolvedRenderFont font)
    {
        // Not Pdf.BaseFont, which gives a font without a name Helvetica's.
        var name = SubstituteTypefaces.StripSubsetPrefix(font.Dictionary?.ResolveName(document, "BaseFont") ?? "");
        if (name.Length > 0 && !sink.Contains(name))
            sink.Add(name);
    }
}
