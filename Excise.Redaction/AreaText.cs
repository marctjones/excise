using Excise.Content;
using Excise.Content.Text;
using Excise.Core.Document;
using Excise.Fonts;
using Excise.Objects;
using Excise.Objects.Primitives;
using Excise.Redaction.Fonts;

namespace Excise.Redaction;

/// <summary>
/// The part of a marked area that chooses text. A letter's box is a whole em high, more than the letter: in a table
/// with tight rows, an area that stays inside its cell still reaches into the boxes of the row below, whose letters
/// end under it. There the area is taken to start above that row. The same goes for text turned by a quarter or a half,
/// where "above" is the side its letters point to.
/// </summary>
/// <remarks>
/// Only when it is certain: each letter this leaves out is drawn by the page or a form on it, filled, with a font whose
/// outlines end below the area, or with one of the standard fonts that aren't in the file. Otherwise the area stays as
/// it was marked, and takes the row too.
/// </remarks>
internal static class AreaText
{
    /// <summary>What a reader may draw above an outline when it fits it to the screen, in ems.</summary>
    private const double Margin = 0.02;

    /// <summary>Nested forms that are followed, and forms in all.</summary>
    private const int MostDeep = 20, MostForms = 2000;

    /// <param name="page">The page.</param>
    /// <param name="areas">Marked areas, in content points.</param>
    /// <returns>As many areas, in the same order.</returns>
    public static List<PdfRectangle> Of(PdfPage page, IReadOnlyList<PdfRectangle> areas)
    {
        var result = areas.Select(a => a.Normalize()).ToList();
        var letters = page.Letters;
        // Only a letter whose lower half is outside can end below the area.
        var touched = result.ConvertAll(area => letters.Where(l => l.GlyphRectangle.IntersectsWith(area)).ToList());
        if (!touched.Where((_, i) => touched[i].Exists(l => QuarterOf(l.BaselineAngle) is { } turn && IsLow(l, result[i], turn))).Any())
            return result;

        var heights = InkHeights.Of(page);
        for (var i = 0; i < result.Count; i++)
            for (var turn = 0; turn < 4; turn++)
                result[i] = WithoutRowBelow(result[i], touched[i], turn, heights);
        return result;
    }

    /// <summary>The area without what it covers only of the boxes, not of the ink, of text turned by this many quarters.</summary>
    /// <param name="touched">The letters whose boxes the area touches. Those the new area leaves out are taken off it.</param>
    private static PdfRectangle WithoutRowBelow(
        PdfRectangle area, List<Letter> touched, int turn, Dictionary<(double X, double Y, int Code), double> heights)
    {
        var turned = Turned(area, turn);
        var under = touched.FindAll(l => QuarterOf(l.BaselineAngle) == turn && IsLow(l, area, turn)
            && heights.TryGetValue((l.StartX, l.StartY, l.CharacterCode), out var top) && top <= turned.Bottom);
        if (under.Count == 0) return area;
        var bottom = under.Max(l => Turned(l.GlyphRectangle, turn).Top);
        if (bottom >= turned.Top) return area;
        var above = Turned(new PdfRectangle(turned.Left, bottom, turned.Right, turned.Top), 4 - turn);
        var leftOut = under.ToHashSet(ReferenceEqualityComparer.Instance);
        if (!touched.TrueForAll(l => leftOut.Contains(l) || l.GlyphRectangle.IntersectsWith(above))) return area;
        touched.RemoveAll(leftOut.Contains);
        return above;
    }

    private static bool IsLow(Letter letter, PdfRectangle area, int turn)
    {
        var box = Turned(letter.GlyphRectangle, turn);
        return Turned(area, turn).Bottom > (box.Bottom + box.Top) / 2;
    }

    /// <summary>How many quarters counterclockwise text is turned; null for any other angle.</summary>
    private static int? QuarterOf(double angle)
    {
        var quarters = Math.Round(angle / (Math.PI / 2));
        return Math.Abs(angle - quarters * (Math.PI / 2)) < 1e-6 ? ((int)quarters % 4 + 4) % 4 : null;
    }

    /// <summary>A rectangle as it lies when the page is turned back by some quarters, so that such text is upright.</summary>
    private static PdfRectangle Turned(PdfRectangle rectangle, int quarters)
    {
        var r = rectangle.Normalize();
        return (quarters % 4) switch
        {
            1 => new PdfRectangle(r.Bottom, -r.Right, r.Top, -r.Left),
            2 => new PdfRectangle(-r.Right, -r.Top, -r.Left, -r.Bottom),
            3 => new PdfRectangle(-r.Top, r.Left, -r.Bottom, r.Right),
            _ => r,
        };
    }

    /// <summary>Where the ink of each letter ends, measured in the direction the letter points to.</summary>
    private sealed class InkHeights(PdfDocument document, ContentStreamWalker walker)
    {
        private readonly Dictionary<(double X, double Y, int Code), double> _heights = [];
        private readonly Dictionary<PdfDictionary, Func<int, int, double?>> _fonts = new(ReferenceEqualityComparer.Instance);
        private readonly HashSet<PdfStream> _open = new(ReferenceEqualityComparer.Instance);
        private int _forms;

        /// <summary>Whether every form was read. A letter in another one could be drawn in the same place.</summary>
        private bool _sawAll = true;

        /// <returns>The heights of all letters the page draws; none when something on it couldn't be read.</returns>
        public static Dictionary<(double X, double Y, int Code), double> Of(PdfPage page)
        {
            try
            {
                if (!page.TryGetContentStreamBytes(out var content, out _)) return [];
                var walker = new ContentStreamWalker(content, page);
                if (page.Resources is { } resources) walker.PushResources(resources);
                var ink = new InkHeights(page.Document, walker);
                var sink = new Sink(ink);
                walker.Walk(ref sink);
                return ink._sawAll ? ink._heights : [];
            }
            catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex))
            {
                return [];
            }
        }

        public void Add(in WalkedGlyph glyph)
        {
            var place = (glyph.X, glyph.Y, glyph.CharCode);
            var top = double.PositiveInfinity;
            if (walker.CurrentFont is { } font && glyph is { TextRenderMode: 0, IsVerticalWriting: false }
                && QuarterOf(glyph.BaselineAngle) is { } turn)
            {
                var box = Turned(glyph.Cell, turn);
                var baseline = Turned(new PdfRectangle(glyph.X, glyph.Y, glyph.X, glyph.Y), turn).Bottom;
                if (!_fonts.TryGetValue(font, out var heightOf)) _fonts[font] = heightOf = HeightsOf(font);
                if (Math.Abs(box.Bottom - baseline) < 1e-6 && heightOf(glyph.CharCode, glyph.Cid) is { } ems)
                    top = box.Bottom + (ems + Margin) * box.Height;
            }
            // Drawn twice in one place: the higher one counts.
            _heights[place] = _heights.TryGetValue(place, out var other) ? Math.Max(other, top) : top;
        }

        public void Draw(string name)
        {
            if (walker.ResolveXObject(name) is not PdfStream form || form.ResolveName(document, "Subtype") != "Form") return;
            if (_open.Count >= MostDeep || ++_forms > MostForms || (form.IsFiltered && !form.TryEnsureDecoded()) || !_open.Add(form))
            {
                _sawAll = false;
                return;
            }
            try
            {
                var sink = new Sink(this);
                walker.RunNested(form.DecodedData, form.ResolveDictionary(document, "Resources"),
                    form.ResolveArray(document, "Matrix").TryGetNumbers(document, 6, out var matrix) ? matrix : null,
                    fromIdentityCtm: false, ref sink);
            }
            finally
            {
                _open.Remove(form);
            }
        }

        /// <summary>How high a font draws a code or CID, in ems, or null where it isn't known.</summary>
        private Func<int, int, double?> HeightsOf(PdfDictionary font)
        {
            var info = FontGlyphDescriptor.Describe(document, font.ObjectNumber ?? (object)font, font);
            if (info.Refusal != null) return (_, _) => null;
            if (info.Program == null) return HeightsOfStandardFont(font);
            if (info.GidsOf is not { } glyphsOf || !FontGlyphSupport.Decoded(info.Program, out var data)
                || OutlinesOf(info, data) is not { } heightOf)
                return (_, _) => null;
            return (code, cid) =>
            {
                double? highest = null;
                foreach (var glyph in info.IsCid ? glyphsOf(-1, cid) : glyphsOf(code, code))
                {
                    if (heightOf(glyph) is not { } top) return null;
                    highest = Math.Max(highest ?? 0, top);
                }
                return highest;
            };
        }

        private static Func<int, double?>? OutlinesOf(FontGlyphInfo info, byte[] program)
        {
            if (info is { Type1: { } type1, ProgramIsBareCff: false })
                return Type1GlyphHeight.Read(program, info.Length1, info.Length2) is { } named ? glyph => named.Of(type1.Names[glyph]) : null;
            if (TrueTypeGlyphHeight.Read(program) is { } outlines) return outlines.Of;
            return SfntGlyphEditor.CffOf(program) is { } cff && CffGlyphHeight.Read(cff) is { } curves ? curves.Of : null;
        }

        private Func<int, int, double?> HeightsOfStandardFont(PdfDictionary font)
        {
            if (font.ResolveName(document, "Subtype") is not ("Type1" or "TrueType")
                || SimpleFontEncoding.Build(document.Resolve, font) is not { } encoding)
                return (_, _) => null;
            var name = font.ResolveName(document, "BaseFont");
            return (code, _) => StandardFontHeight.Of(name, encoding.Unicode(code));
        }
    }

    private readonly struct Sink(InkHeights ink) : IContentStreamSink
    {
        public void OnGlyph(in WalkedGlyph glyph) => ink.Add(in glyph);

        public void OnOperator(string name, List<PdfObject> operands)
        {
            if (name == "Do" && operands is [.., PdfName form]) ink.Draw(form.Value);
        }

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
