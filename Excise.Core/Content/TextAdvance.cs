using Excise.Core.Primitives;

namespace Excise.Core.Content;

/// <summary>How far a text-showing operator moves the pen without drawing.</summary>
internal static class TextAdvance
{
    /// <summary>A show without a glyph: it only moves the pen.</summary>
    public static bool Is(ContentOperator op) =>
        op.Name is "Tj" or "TJ" && op.ExecutedOperands is [var operand] && operand switch
        {
            PdfString text => text.Bytes.Length == 0,
            PdfArray array => array.All(e => e is not PdfString s || s.Bytes.Length == 0),
            _ => false,
        };

    /// <summary>The sum of its TJ numbers.</summary>
    public static double NumberOf(ContentOperator advance) =>
        advance.ExecutedOperands is [PdfArray array] ? array.Sum(e => e.TryGetNumber(out var n) ? n : 0) : 0;

    /// <summary>A TJ number, to a thousandth of the font size.</summary>
    public static PdfObject Number(double number) => new PdfInteger((int)Math.Round(number));

    /// <summary>
    /// Page-space length of one TJ unit (a thousandth of text space) for
    /// <paramref name="op"/>: Tfs × Th × the horizontal scale of Tm × CTM.
    /// Null for text that is not horizontal, left-to-right and axis-aligned in
    /// page space, or has no expressible size — a shift along x is not a shift
    /// along its baseline.
    /// </summary>
    public static double? UnitOf(ContentOperator op)
    {
        if (op.TextState is not { IsVerticalWriting: false } state) return null;
        if (op.TextTransform is not { } tm || op.GraphicsTransform is not { } ctm) return null;
        var m = tm.Multiply(ctm);
        if (!(m.A > 0) || Math.Abs(m.B) > 1e-6 * m.A || Math.Abs(m.C) > 1e-6 * Math.Abs(m.D)) return null;
        var unit = state.FontSize * (state.HorizontalScaling / 100.0) * m.A / 1000.0;
        return unit > 1e-9 && double.IsFinite(unit) ? unit : null;
    }
}
