using System.Text;
using Excise.Objects.Primitives;
using SkiaSharp;

namespace Excise.Rendering.Fonts;

/// <summary>
/// One line of text as the outlines of its letters, for text the standard PDF fonts cannot write
/// (#2557): any script an installed font covers, joined and ordered as it is read. It is a drawing, so
/// nothing in it can be searched or copied.
/// </summary>
/// <param name="Operators">
/// Path construction operators, without a painting one, at <see cref="UnitsPerEm"/> units to the font
/// size. The line starts at the origin, on its baseline, y up.
/// </param>
/// <param name="Width">In font sizes.</param>
internal sealed record TextOutline(string Operators, double Width)
{
    internal const int UnitsPerEm = 1000;

    /// <summary>Null when a character has no installed font, as <see cref="AnnotationTypesetter"/> fails closed.</summary>
    internal static TextOutline? Of(string line)
    {
        var primary = SystemFont.Value;
        var typeset = AnnotationTypesetter.Typeset(
            line, primary, UnitsPerEm, float.MaxValue,
            codepoint => SKFontManager.Default.MatchCharacter(primary.FamilyName, codepoint), out _);
        if (typeset is not [var only])
            return null;

        var operators = new StringBuilder();
        foreach (var run in only.Runs)
        {
            using var font = new SKFont(run.Typeface, UnitsPerEm) { Hinting = SKFontHinting.None };
            for (var i = 0; i < run.Glyphs.Length; i++)
            {
                using var glyph = font.GetGlyphPath(run.Glyphs[i]);
                if (glyph is { IsEmpty: false })
                    Append(operators, glyph, run.Positions[i]);
                else if (font.GetGlyphWidths([run.Glyphs[i]], out var bounds) != null && bounds[0].Width > 0)
                    return null; // A face of pictures (emoji) has no outline, and a gap would be wrong text.
            }
        }
        return new TextOutline(operators.ToString(), only.Width / UnitsPerEm);
    }

    private static readonly Lazy<SKTypeface> SystemFont = new(() =>
    {
        lock (FontManagerLock.Instance)
            return SKTypeface.FromFamilyName("Helvetica") ?? SubstituteTypefaces.AnyFace(SKFontStyle.Normal);
    });

    private static void Append(StringBuilder operators, SKPath glyph, SKPoint at)
    {
        var points = new SKPoint[4];
        using var segments = glyph.CreateRawIterator();
        while (true)
        {
            switch (segments.Next(points))
            {
                case SKPathVerb.Move:
                    Write("m", points[0]);
                    break;
                case SKPathVerb.Line:
                    Write("l", points[1]);
                    break;
                case SKPathVerb.Quad:
                    // PDF has cubic curves only: the same curve, one degree up.
                    Write("c", Toward(points[0], points[1]), Toward(points[2], points[1]), points[2]);
                    break;
                case SKPathVerb.Cubic:
                    Write("c", points[1], points[2], points[3]);
                    break;
                case SKPathVerb.Conic:
                    // Fonts have none; a straight line keeps the shape closed.
                    Write("l", points[2]);
                    break;
                case SKPathVerb.Close:
                    operators.Append("h\n");
                    break;
                default:
                    return;
            }
        }

        static SKPoint Toward(SKPoint end, SKPoint control) =>
            new(end.X + (control.X - end.X) * 2 / 3, end.Y + (control.Y - end.Y) * 2 / 3);

        void Write(string op, params ReadOnlySpan<SKPoint> to)
        {
            foreach (var point in to)
                operators.Append(PdfNumberFormatter.Format((double)(point.X + at.X))).Append(' ')
                    .Append(PdfNumberFormatter.Format((double)(-(point.Y + at.Y)))).Append(' ');
            operators.Append(op).Append('\n');
        }
    }
}
