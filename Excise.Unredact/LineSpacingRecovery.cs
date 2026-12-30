using System;
using System.Collections.Generic;
using System.Linq;
using Excise.Content;
using Excise.Content.Text;
using Excise.Core.Document;
using Excise.HiddenContent;
using Excise.Objects;
using Excise.Objects.Primitives;

namespace Excise.Unredact;

/// <summary>
/// What the spacing on a redacted line can tell about the text that is gone (#1689). Two things are
/// looked for: a gap that states the width of each piece the removed text was drawn in, and small
/// shifts between the letters that remain, which some programs compute from the whole line. Neither is
/// text, so both are reported as present and never as a value.
/// </summary>
internal static class LineSpacingRecovery
{
    /// <summary>Beyond this, in thousandths of an em, a distance is a word space or a gap.</summary>
    private const double SmallShift = 150;

    /// <summary>A shift differs from the usual one of its pair of letters when it is off by more than rounding.</summary>
    private const double Differs = 1.5;

    /// <summary>Fewer differing shifts than this on a line are left out: a hand-kerned heading has one or two.</summary>
    private const int LeastShifts = 3;

    /// <param name="PageNumber">1-based.</param>
    /// <param name="Rect">Where a gap in pieces is; null for shifts, which are not under a mark.</param>
    /// <param name="Description">What was found, for a person.</param>
    public readonly record struct Finding(int PageNumber, PdfRectangle? Rect, string Description);

    /// <param name="document">The document.</param>
    /// <param name="marks">Its redaction marks: only their lines are searched for shifts.</param>
    /// <param name="onIncomplete">Called once with why, when a page could not be read.</param>
    /// <param name="beforePage">Called with each 1-based page number, for progress and to stop by throwing.</param>
    public static IReadOnlyList<Finding> Scan(
        PdfDocument document, IReadOnlyList<RedactionMark> marks, Action<string>? onIncomplete = null,
        Action<int>? beforePage = null)
    {
        var found = new List<Finding>();
        var unread = new List<int>();
        for (var number = 1; number <= document.PageCount; number++)
        {
            beforePage?.Invoke(number);
            try
            {
                var page = document.GetPage(number);
                var gaps = GapsInPieces(page.GetContentStream().Operators);
                var onPage = marks.Where(m => m.PageNumber == number).Select(m => m.Rect.Normalize()).ToList();
                foreach (var (box, pieces) in gaps)
                    found.Add(new Finding(number, MarkOn(box) ?? box,
                        $"a gap that states the widths of {pieces} separate pieces of the removed text"));

                var lines = onPage.Concat(gaps.Select(g => g.Box)).ToList();
                if (lines.Count == 0) continue;
                foreach (var (y, shifts) in ShiftedLines(page.Letters, lines))
                    found.Add(new Finding(number, null,
                        $"page {number}, line at y={y:F1}: {shifts} small shifts between the letters that remain, which may depend on the removed text"));
            }
            catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex)) { unread.Add(number); }

            // A gap is known only by the text it is in, which is mostly the line. Its mark says where on it.
            PdfRectangle? MarkOn(PdfRectangle box)
            {
                var middle = (box.Bottom + box.Top) / 2;
                var over = marks.Where(m => m.PageNumber == number).Select(m => m.Rect.Normalize())
                    .Where(m => m.Bottom < middle && m.Top > middle && m.Left < box.Right && m.Right > box.Left).ToList();
                return over.Count == 1 ? over[0] : null;
            }
        }
        if (unread.Count > 0)
            onIncomplete?.Invoke($"{unread.Count} page(s) would not lay out (first: {unread[0]}); their spacing was not checked");
        return found;
    }

    /// <summary>
    /// A number and an empty string for each piece that was cut out of the text. Only that form is
    /// recognized: a number alone is how any program writes a gap.
    /// </summary>
    internal static List<(PdfRectangle Box, int Pieces)> GapsInPieces(IReadOnlyList<ContentOperator> operators)
    {
        var found = new List<(PdfRectangle, int)>();
        PdfRectangle? box = null;
        double baseline = 0;
        var pieces = 0;
        var marked = false;
        foreach (var op in operators)
        {
            if (op.Category != OperatorCategory.TextShowing) continue;
            if (TextAdvance.UnitOf(op) is not { } unit) { Close(); continue; }
            var start = op.TextTransform!.Value.Multiply(op.GraphicsTransform!.Value);
            if (Math.Abs(start.F - baseline) > 100 * unit) Close();
            baseline = start.F;

            if (op.ExecutedOperands is not [PdfArray array])
            {
                if (!TextAdvance.Is(op)) Close();
                continue;
            }

            var advance = -TextAdvance.NumberOf(op) * unit;
            var here = op.BoundingBox?.Normalize() ??
                       new PdfRectangle(start.E, start.F, start.E + Math.Max(advance, unit), start.F + 700 * unit);
            for (var i = 0; i < array.Count; i++)
            {
                if (array[i] is PdfString { Bytes.Length: > 0 })
                {
                    Close();
                    continue;
                }
                if (!array[i].TryGetNumber(out var number) || number > -SmallShift) continue;
                var emptyNext = i + 1 < array.Count && array[i + 1] is PdfString { Bytes.Length: 0 };
                // Before a kept string a number this small can be the word space there.
                if (!emptyNext && (!marked || number > -400)) continue;
                marked |= emptyNext;
                pieces++;
                box = box is { } b
                    ? new PdfRectangle(Math.Min(b.Left, here.Left), Math.Min(b.Bottom, here.Bottom),
                        Math.Max(b.Right, here.Right), Math.Max(b.Top, here.Top))
                    : here;
            }
        }
        Close();
        return found;

        void Close()
        {
            if (pieces > 1) found.Add((box!.Value, pieces));
            box = null;
            pieces = 0;
            marked = false;
        }
    }

    /// <summary>
    /// The lines beside <paramref name="gaps"/> on which the same two letters stand at other distances than
    /// elsewhere on the page. Kerning gives a pair one distance; tracking changes a whole line, so the
    /// line's median is taken out.
    /// </summary>
    internal static List<(double Y, int Shifts)> ShiftedLines(IReadOnlyList<Letter> letters, IReadOnlyList<PdfRectangle> gaps)
    {
        var pairs = new List<(double Y, (string, int, int) Pair, double Shift)>();
        for (var i = 0; i + 1 < letters.Count; i++)
        {
            Letter a = letters[i], b = letters[i + 1];
            if (string.IsNullOrWhiteSpace(a.Value) || string.IsNullOrWhiteSpace(b.Value)) continue;
            if (a.BaselineAngle != 0 || b.BaselineAngle != 0 || a.IsVerticalWriting || a.OperandByteOffset < 0) continue;
            if (a.FontName != b.FontName || a.Width <= 0) continue;
            var em = RecoveryGeometry.DrawnSizePt(a);
            if (!(em > 0) || Math.Abs(a.StartY - b.StartY) > 0.01 * em) continue;
            var shift = (b.StartX - a.StartX - a.Width) * 1000 / em;
            if (Math.Abs(shift) < SmallShift)
                pairs.Add((Math.Round(a.StartY, 1), (a.FontName, a.CharacterCode, b.CharacterCode), shift));
        }

        var lines = pairs.GroupBy(p => p.Y).Select(line =>
        {
            var usual = Median(line.Select(p => p.Shift));
            return (Y: line.Key, Pairs: line.Select(p => (p.Pair, Shift: p.Shift - usual)).ToList());
        }).ToList();
        var byPair = lines.SelectMany(line => line.Pairs).GroupBy(p => p.Pair)
            .ToDictionary(g => g.Key, g => Median(g.Select(p => p.Shift)));

        return lines
            .Where(line => gaps.Any(gap => gap.Normalize() is var g && line.Y >= g.Bottom - 0.3 * g.Height && line.Y < g.Top - 0.3 * g.Height))
            .Where(line => DifferentValues(line.Pairs.Select(p => p.Shift)) >= LeastShifts)
            .Select(line => (line.Y, line.Pairs.Count(p => Math.Abs(p.Shift - byPair[p.Pair]) > Differs)))
            .Where(line => line.Item2 >= LeastShifts)
            .OrderByDescending(line => line.Y)
            .ToList();
    }

    /// <summary>How many different values there are. Letters that were evened out have one or two.</summary>
    private static int DifferentValues(IEnumerable<double> shifts)
    {
        var count = 0;
        var last = double.NegativeInfinity;
        foreach (var shift in shifts.Order())
        {
            if (shift - last <= Differs) continue;
            count++;
            last = shift;
        }
        return count;
    }

    private static double Median(IEnumerable<double> values)
    {
        var sorted = values.Order().ToList();
        return sorted[sorted.Count / 2];
    }
}
