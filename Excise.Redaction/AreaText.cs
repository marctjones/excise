using Excise.Content;
using Excise.Content.Text;
using Excise.Core.Document;
using Excise.Fonts;
using Excise.Objects;
using Excise.Objects.Primitives;

namespace Excise.Redaction;

/// <summary>
/// The part of a marked area that chooses text. A letter's box is a whole em high, more than the letter: in a table
/// with tight rows, an area that stays inside its cell still reaches into the boxes of the row below, whose letters
/// end under it. There the area is taken to start above that row.
/// </summary>
/// <remarks>
/// Only when it is certain: each letter this leaves out is drawn by the page itself, upright and filled, with a
/// TrueType font whose outline ends below the area. Otherwise the area stays as it was marked, and takes the row too.
/// </remarks>
internal static class AreaText
{
    /// <summary>What a reader may draw above an outline when it fits it to the screen, in ems.</summary>
    private const double Margin = 0.02;

    /// <param name="page">The page.</param>
    /// <param name="areas">Marked areas, in content points.</param>
    /// <returns>As many areas, in the same order.</returns>
    public static List<PdfRectangle> Of(PdfPage page, IReadOnlyList<PdfRectangle> areas)
    {
        var result = areas.Select(a => a.Normalize()).ToList();
        var letters = page.Letters;
        // Only a letter whose lower half is outside can end below the area.
        var touched = result.ConvertAll(area => letters.Where(l => l.GlyphRectangle.IntersectsWith(area)).ToList());
        if (!touched.Where((_, i) => touched[i].Exists(l => IsLow(l.GlyphRectangle, result[i]))).Any()) return result;

        var heights = InkHeights(page);
        for (var i = 0; i < result.Count; i++)
        {
            var area = result[i];
            var under = touched[i].FindAll(l => IsLow(l.GlyphRectangle, area)
                && heights.TryGetValue(PlaceOf(l.StartX, l.StartY, l.CharacterCode), out var top) && top <= area.Bottom);
            if (under.Count == 0) continue;
            var bottom = under.Max(l => l.GlyphRectangle.Normalize().Top);
            if (bottom >= area.Top) continue;
            var above = new PdfRectangle(area.Left, bottom, area.Right, area.Top);
            var leftOut = under.ToHashSet(ReferenceEqualityComparer.Instance);
            if (touched[i].TrueForAll(l => leftOut.Contains(l) || l.GlyphRectangle.IntersectsWith(above))) result[i] = above;
        }
        return result;
    }

    private static bool IsLow(PdfRectangle letter, PdfRectangle area)
    {
        var box = letter.Normalize();
        return area.Bottom > (box.Bottom + box.Top) / 2;
    }

    private static (double X, double Y, int Code) PlaceOf(double x, double y, int code) => (x, y, code);

    /// <summary>Where the ink of each letter ends, for those it can be told of.</summary>
    private static Dictionary<(double X, double Y, int Code), double> InkHeights(PdfPage page)
    {
        var heights = new Dictionary<(double X, double Y, int Code), double>();
        try
        {
            if (!page.TryGetContentStreamBytes(out var content, out _)) return heights;
            var walker = new ContentStreamWalker(content, page);
            if (page.Resources is { } resources) walker.PushResources(resources);
            var sink = new Sink(page.Document, walker, heights);
            walker.Walk(ref sink);
        }
        catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex))
        {
            heights.Clear();
        }
        return heights;
    }

    private readonly struct Sink(
        PdfDocument document, ContentStreamWalker walker, Dictionary<(double X, double Y, int Code), double> heights) : IContentStreamSink
    {
        private readonly Dictionary<PdfDictionary, Func<int, int, double?>> _fonts = new(ReferenceEqualityComparer.Instance);

        public void OnGlyph(in WalkedGlyph glyph)
        {
            var place = PlaceOf(glyph.X, glyph.Y, glyph.CharCode);
            var top = double.PositiveInfinity;
            var box = glyph.Cell.Normalize();
            if (walker.CurrentFont is { } font && glyph is { TextRenderMode: 0, IsVerticalWriting: false }
                && Math.Abs(glyph.BaselineAngle) < 1e-6 && Math.Abs(box.Bottom - glyph.Y) < 1e-6)
            {
                if (!_fonts.TryGetValue(font, out var heightOf)) _fonts[font] = heightOf = HeightsOf(font);
                if (heightOf(glyph.CharCode, glyph.Cid) is { } ems) top = box.Bottom + (ems + Margin) * box.Height;
            }
            // Drawn twice in one place: the higher one counts.
            heights[place] = heights.TryGetValue(place, out var other) ? Math.Max(other, top) : top;
        }

        private Func<int, int, double?> HeightsOf(PdfDictionary font)
        {
            var info = FontGlyphDescriptor.Describe(document, font.ObjectNumber ?? 0, font);
            if (info is not { Refusal: null, GidsOf: { } glyphsOf, Program: { } program }
                || !FontGlyphSupport.Decoded(program, out var data) || TrueTypeGlyphHeight.Read(data) is not { } outlines)
                return (_, _) => null;
            return (code, cid) =>
            {
                double? highest = null;
                foreach (var glyph in info.IsCid ? glyphsOf(-1, cid) : glyphsOf(code, code))
                {
                    if (outlines.Of(glyph) is not { } top) return null;
                    highest = Math.Max(highest ?? 0, top);
                }
                return highest;
            };
        }

        public void OnOperator(string name, List<PdfObject> operands) { }
        public void OnInlineImage(PdfDictionary imageParams, byte[] imageData) { }
        public void OnTextShowBegin() { }
        public void OnStringBegin() { }
        public void OnStringEnd(int byteCount) { }
        public void OnTextShowEnd() { }
        public void OnTjAdjustment(double adjustment) { }
        public void OnUnexecutedOperands(string? keyword, List<PdfObject> operands) { }
        public void OnSkippedBytes(ReadOnlySpan<byte> skipped) { }
    }
}
