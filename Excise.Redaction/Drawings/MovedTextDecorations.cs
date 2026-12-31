using System;
using System.Collections.Generic;
using System.Linq;
using Excise.Content;
using Excise.Core.Document;
using Excise.Objects.Primitives;
using Excise.Redaction.Glyphs;

namespace Excise.Redaction.Drawings;

/// <summary>
/// #1906 — once a width-closing policy moves the text after a removed run, the
/// decorations drawn for that text follow it. <see cref="WordDecorationRemover"/>
/// removes a decoration sized to the removed word; this moves the others on
/// the line: an underline, box, strike-through or highlight of a word that
/// moved, and one that spans the removed run and a neighbour (a link underline
/// under <c>IRS.gov/Forms</c> when <c>IRS.gov</c> goes). Left where it was, the
/// first stood off its word by the closed width and the second kept its old
/// length, and either stated the removed width.
/// </summary>
/// <remarks>
/// <para>Each x-edge moves by the line's shift at that edge
/// (<see cref="WidthClosureLedger.DecorationShift"/>), so a decoration that
/// spans the closed gap shrinks by the closed width and one of a moved word
/// moves with it. One taller than the line or reaching past its ink (a table
/// border, a highlight past the sentence) stays put.</para>
/// <para>A drawn decoration is moved by a <c>cm</c> around its path (a page-space
/// stretch along x, expressed in the path's own space), so its operands, which
/// state the old extent, are not rewritten into new numbers that still sit
/// next to it; a path that clips is left alone, as removing or moving it would
/// change what it clips. A decoration whose new extent is under half a point
/// covered only removed text and is dropped. An annotation's <c>/Rect</c> and
/// <c>/QuadPoints</c> are rewritten.</para>
/// </remarks>
internal static class MovedTextDecorations
{
    private const double MinWidth = 0.5;

    private static readonly HashSet<string> AnnotationDecorations = new(StringComparer.Ordinal)
    {
        "Link", "Highlight", "Underline", "StrikeOut", "Squiggly", "Square",
    };

    /// <summary>
    /// <paramref name="operations"/> with each painted path drawn for moved
    /// text moved with it, and the page's decoration annotations likewise.
    /// </summary>
    internal static IReadOnlyList<ContentOperator> Shift(
        PdfPage page, IReadOnlyList<ContentOperator> operations, WidthClosureLedger ledger)
    {
        ShiftAnnotations(page, ledger);
        return ShiftDrawn(operations, ledger);
    }

    internal static IReadOnlyList<ContentOperator> ShiftDrawn(
        IReadOnlyList<ContentOperator> operations, WidthClosureLedger ledger)
    {
        List<ContentOperator>? output = null;
        var path = new List<int>();
        var clips = false;
        for (var i = 0; i < operations.Count; i++)
        {
            var op = operations[i];
            switch (op.Name)
            {
                case "m" or "l" or "c" or "v" or "y" or "h" or "re":
                    path.Add(i);
                    continue;
                case "W" or "W*":
                    path.Add(i);
                    clips = true;
                    continue;
                case "S" or "s" or "f" or "F" or "f*" or "B" or "B*" or "b" or "b*"
                    when !clips && path.Count > 0 && op.BoundingBox is { } box
                         && op.GraphicsTransform is { } ctm
                         && ledger.DecorationShift(box) is var (alongY, shiftAt):
                    {
                        output ??= operations.Take(path[0]).ToList();
                        var b = box.Normalize();
                        var (lo, hi) = alongY ? (b.Bottom, b.Top) : (b.Left, b.Right);
                        var left = lo + shiftAt(lo);
                        var right = hi + shiftAt(hi);
                        if (right - left >= MinWidth && Stretch(ctm, alongY, lo, hi, left, right) is { } cm)
                        {
                            output.Add(new ContentOperator("q"));
                            output.Add(cm);
                            output.AddRange(path.Select(k => operations[k]));
                            output.Add(op);
                            output.Add(new ContentOperator("Q"));
                        }
                        else if (right - left >= MinWidth)
                        {
                            output.AddRange(path.Select(k => operations[k]));   // not invertible: drawn where it was
                            output.Add(op);
                        }
                        path.Clear();
                        clips = false;
                        continue;
                    }
            }
            if (output != null)
            {
                output.AddRange(path.Select(k => operations[k]));
                output.Add(op);
            }
            path.Clear();
            clips = false;
        }
        if (output == null) return operations;
        output.AddRange(path.Select(k => operations[k]));
        return output;
    }

    /// <summary>
    /// The <c>cm</c> that maps page-space x (or y, <paramref name="alongY"/>,
    /// for a quarter-turned line, #2062) from [<paramref name="from0"/>,
    /// <paramref name="from1"/>] onto [<paramref name="to0"/>, <paramref name="to1"/>]
    /// for a path drawn under <paramref name="ctm"/>: M with M·CTM = CTM·P.
    /// </summary>
    private static ContentOperator? Stretch(ContentTransform ctm, bool alongY, double from0, double from1, double to0, double to1)
    {
        if (!ctm.TryInvert(out var inverse)) return null;
        var k = from1 - from0 > 1e-6 ? (to1 - to0) / (from1 - from0) : 1.0;
        var page = alongY
            ? new ContentTransform(1, 0, 0, k, 0, to0 - k * from0)
            : new ContentTransform(k, 0, 0, 1, to0 - k * from0, 0);
        var m = ctm.Multiply(page).Multiply(inverse);
        return ContentOperator.Transform(m.A, m.B, m.C, m.D, m.E, m.F);
    }

    private static void ShiftAnnotations(PdfPage page, WidthClosureLedger ledger)
    {
        var document = page.Document;
        PdfObject? Resolve(PdfObject? value) => value == null ? null : document.Resolve(value);
        if (Resolve(page.Dictionary.GetOptional("Annots")) is not PdfArray annots) return;
        foreach (var entry in annots)
        {
            if (document.Resolve(entry) is not PdfDictionary annot) continue;
            if (annot.ResolveName(document, "Subtype") is not { } subtype || !AnnotationDecorations.Contains(subtype)) continue;
            if (Resolve(annot.GetOptional("Rect")) is not PdfArray rect || rect.Count < 4 ||
                !document.Resolve(rect[0]).TryGetNumber(out var x0) || !document.Resolve(rect[1]).TryGetNumber(out var y0) ||
                !document.Resolve(rect[2]).TryGetNumber(out var x1) || !document.Resolve(rect[3]).TryGetNumber(out var y1))
                continue;
            var box = new PdfRectangle(x0, y0, x1, y1).Normalize();
            if (ledger.DecorationShift(box) is not var (alongY, shiftAt)) continue;

            double Moved(double v) => v + shiftAt(v);
            annot.Set("Rect", alongY
                ? new PdfArray(new PdfReal(box.Left), new PdfReal(Moved(box.Bottom)),
                               new PdfReal(box.Right), new PdfReal(Math.Max(Moved(box.Top), Moved(box.Bottom))))
                : new PdfArray(new PdfReal(Moved(box.Left)), new PdfReal(box.Bottom),
                               new PdfReal(Math.Max(Moved(box.Right), Moved(box.Left))), new PdfReal(box.Top)));
            if (Resolve(annot.GetOptional("QuadPoints")) is PdfArray quads)
            {
                var moved = new List<PdfObject>(quads.Count);
                var axis = alongY ? 1 : 0;
                for (var k = 0; k < quads.Count; k++)
                    moved.Add(k % 2 == axis && document.Resolve(quads[k]).TryGetNumber(out var v) ? new PdfReal(Moved(v)) : quads[k]);
                annot.Set("QuadPoints", new PdfArray(moved));
            }
        }
    }
}
