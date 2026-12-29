using System;
using System.Collections.Generic;
using System.Linq;
using Excise.Core.Content;
using Excise.Core.Graphics;
using Excise.Core.Primitives;

namespace Excise.Core.Redaction;

/// <summary>
/// Makes one move of the operators left between two kept runs of text when the text between them
/// was removed. A page may draw a word in pieces, each with a position, a kerning number or
/// spacing of its own; what is left says only where the next kept run starts.
/// </summary>
internal static class CutText
{
    /// <summary>What a TJ number is scaled by: the font size, and across the page the horizontal scaling.</summary>
    internal readonly record struct Scale(double Size, bool Vertical)
    {
        public static Scale? Of(ContentOperator op) =>
            op.TextState is { } state
                ? new(state.IsVerticalWriting ? state.FontSize : state.FontSize * state.HorizontalScaling / 100.0,
                    state.IsVerticalWriting)
                : null;
    }

    /// <summary>
    /// Rewrite <paramref name="output"/> from <paramref name="from"/> to its end.
    /// </summary>
    /// <param name="output">The operators written so far.</param>
    /// <param name="from">The first operator after the last kept run.</param>
    /// <param name="scales">The scale of each numeric <c>TJ</c> among them.</param>
    /// <param name="next">The scale of the kept run that follows; null when unknown.</param>
    /// <param name="blockEnds">Whether the text object ends here, so that no position matters any more.</param>
    /// <returns>The TJ number, in the next run's scale, that has to be written before it.</returns>
    public static double Collapse(
        List<ContentOperator> output, int from, IReadOnlyDictionary<ContentOperator, Scale> scales, Scale? next, bool blockEnds)
    {
        var gap = output.GetRange(from, output.Count - from);
        var moves = gap.Where(op => op.Name is "Td" or "TD").ToList();
        if (moves.Any(op => !TryOffset(op, out _, out _))) return 0;

        var lastTm = gap.FindLastIndex(op => op.Name == "Tm");
        if (lastTm >= 0 && !TryMatrix(gap[lastTm], out _)) return 0;
        var lastPosition = blockEnds ? gap.Count : gap.FindLastIndex(op => op.Name is "Td" or "TD" or "T*" or "Tm");
        var live = Enumerable.Range(lastTm + 1, gap.Count - lastTm - 1).Where(i => gap[i].Name is "Td" or "TD").ToList();
        double dx = 0, dy = 0;
        foreach (var i in live)
        {
            TryOffset(gap[i], out var x, out var y);
            dx += x;
            dy += y;
        }

        var numbers = gap.Skip(lastPosition + 1).Where(IsAdvance).ToList();
        var merge = numbers.All(op => scales.TryGetValue(op, out var scale) &&
                                      next is { } n && n.Vertical == scale.Vertical && Math.Abs(n.Size) > 1e-9);
        var number = merge ? numbers.Sum(op => NumberOf(op) * scales[op].Size / next!.Value.Size) : 0;

        var result = new List<ContentOperator>(gap.Count);
        for (var i = 0; i < gap.Count; i++)
        {
            var op = gap[i];
            var dead = blockEnds || i < lastTm;
            switch (op.Name)
            {
                case "Tm":
                    if (dead) break;
                    TryMatrix(op, out var m);
                    result.Add(live.Count == 0
                        ? op
                        : ContentOperator.TextMatrix(m[0], m[1], m[2], m[3],
                            Tidy(dx * m[0] + dy * m[2] + m[4]), Tidy(dx * m[1] + dy * m[3] + m[5])));
                    break;
                case "Td" or "TD":
                    var alone = !dead && lastTm < 0 && live.Count == 1;
                    if (alone)
                    {
                        result.Add(op);
                        break;
                    }
                    if (op.Name == "TD")
                    {
                        // §9.4.2: it sets the leading too.
                        TryOffset(op, out _, out var down);
                        result.Add(new ContentOperator("TL", [new PdfReal(-down)]));
                    }
                    if (!dead && lastTm < 0 && i == live[^1])
                        result.Add(new ContentOperator("Td", [new PdfReal(Tidy(dx)), new PdfReal(Tidy(dy))]));
                    break;
                case "T*":
                    if (!dead) result.Add(op);
                    break;
                default:
                    if (IsAdvance(op) && (i < lastPosition || merge)) break;
                    if (merge && IsReplacedLater(gap, i)) break;
                    result.Add(op);
                    break;
            }
        }

        output.RemoveRange(from, output.Count - from);
        output.AddRange(result);
        return number;
    }

    /// <summary>
    /// Take out the save and restore around a text object that lost all its text, when nothing else
    /// between them draws: the matrix or clip in there was that text's place.
    /// </summary>
    /// <param name="output">The operators written.</param>
    /// <param name="emptied">Stand-ins in <paramref name="output"/> for the text objects that are gone. They are taken out.</param>
    public static void RemoveEmptyGroups(List<ContentOperator> output, HashSet<ContentOperator> emptied)
    {
        if (emptied.Count == 0) return;
        var gone = new bool[output.Count];
        for (var i = 0; i < output.Count; i++)
        {
            if (!emptied.Contains(output[i])) continue;
            var alreadyGone = gone[i];
            gone[i] = true;
            if (alreadyGone) continue;
            int low = i, high = i;
            while (true)
            {
                do low--; while (low >= 0 && (gone[low] || DrawsNothing(output[low])));
                do high++; while (high < output.Count && (gone[high] || emptied.Contains(output[high]) || DrawsNothing(output[high])));
                if (low < 0 || high >= output.Count || output[low].Name != "q" || output[high].Name != "Q") break;
                Array.Fill(gone, true, low, high - low + 1);
            }
        }

        var kept = 0;
        for (var i = 0; i < gone.Length; i++)
            if (!gone[i]) output[kept++] = output[i];
        output.RemoveRange(kept, output.Count - kept);
    }

    /// <summary>
    /// Text moved to close a gap, in a group whose matrix places only that text: put the matrix's
    /// offset into the text matrices. Side by side, the two would say how far the text moved.
    /// </summary>
    /// <param name="output">The operators written.</param>
    /// <param name="moved">The <c>Tm</c> operators in <paramref name="output"/> that moved text.</param>
    public static void JoinOffsets(List<ContentOperator> output, HashSet<ContentOperator> moved)
    {
        if (moved.Count == 0) return;
        for (var i = 0; i < output.Count; i++)
        {
            if (!moved.Contains(output[i])) continue;
            int low = i, high = i;
            do low--; while (low >= 0 && IsTextOrState(output[low]));
            do high++; while (high < output.Count && IsTextOrState(output[high]));
            if (low < 0 || high >= output.Count || output[low].Name != "q" || output[high].Name != "Q") continue;
            high = JoinOffset(output, low, high);
            i = high;
        }
    }

    /// <summary>As <see cref="JoinOffsets"/>, for the group from <paramref name="low"/> to <paramref name="high"/>. Returns its new end.</summary>
    private static int JoinOffset(List<ContentOperator> output, int low, int high)
    {
        var group = output.GetRange(low, high - low + 1);
        double dx = 0, dy = 0;
        var firstText = group.FindIndex(op => op.Name == "BT");
        for (var i = 0; i < group.Count; i++)
        {
            if (group[i].Name == "Tm" && !TryMatrix(group[i], out _)) return high;
            if (group[i].Name != "cm") continue;
            if (i > firstText || !TryMatrix(group[i], out var m) || m is not [1, 0, 0, 1, _, _]) return high;
            dx += m[4];
            dy += m[5];
        }
        if (dx == 0 && dy == 0) return high;

        var joined = new List<ContentOperator>(group.Count);
        for (var i = 0; i < group.Count; i++)
        {
            switch (group[i].Name)
            {
                case "cm":
                    break;
                case "Tm":
                    TryMatrix(group[i], out var m);
                    joined.Add(ContentOperator.TextMatrix(m[0], m[1], m[2], m[3], Tidy(m[4] + dx), Tidy(m[5] + dy)));
                    break;
                case "BT":
                    joined.Add(group[i]);
                    // A text object starts at the origin, which the matrix no longer moves.
                    if (group.Skip(i + 1).First(op => op.Name is "Tm" or "Td" or "TD" or "T*" or "ET" or "Q" ||
                                                      op.Category == OperatorCategory.TextShowing).Name != "Tm")
                        joined.Add(ContentOperator.TextMatrix(1, 0, 0, 1, dx, dy));
                    break;
                default:
                    joined.Add(group[i]);
                    break;
            }
        }
        output.RemoveRange(low, group.Count);
        output.InsertRange(low, joined);
        return low + joined.Count - 1;
    }

    private static bool IsTextOrState(ContentOperator op) =>
        op.Name is "BT" or "ET" or "Td" or "TD" or "Tm" or "T*" or "BMC" or "BDC" or "EMC" ||
        op.Category == OperatorCategory.TextShowing ||
        (DrawsNothing(op) && op.Name is not ("m" or "l" or "c" or "v" or "y" or "h" or "re" or "W" or "W*" or "n"));

    /// <summary>State, and paths that only clip: undone by the Q after them.</summary>
    private static bool DrawsNothing(ContentOperator op) => op.Name is
        "cm" or "w" or "J" or "j" or "M" or "d" or "ri" or "i" or "gs" or
        "Tc" or "Tw" or "Tz" or "TL" or "Tf" or "Tr" or "Ts" or
        "CS" or "cs" or "SC" or "SCN" or "sc" or "scn" or "G" or "g" or "RG" or "rg" or "K" or "k" or
        "m" or "l" or "c" or "v" or "y" or "h" or "re" or "W" or "W*" or "n";

    /// <summary>
    /// Give the kerning numbers between the letters of one line their average (#1689), so they no longer
    /// differ from letter to letter and the line still ends where it did.
    /// </summary>
    /// <param name="output">The operators written.</param>
    /// <param name="lineOf">The line of each show in <paramref name="output"/> whose line lost text.</param>
    public static void EvenOut(List<ContentOperator> output, IReadOnlyDictionary<ContentOperator, object> lineOf)
    {
        if (lineOf.Count == 0) return;
        var averages = lineOf
            .SelectMany(show => KerningIn(show.Key).Select(at => (Line: show.Value, Number: NumberAt(show.Key, at))))
            .GroupBy(n => n.Line, n => n.Number, ReferenceEqualityComparer.Instance)
            .ToDictionary(g => g.Key!, g => Number(g.Average()), ReferenceEqualityComparer.Instance);
        for (var i = 0; i < output.Count; i++)
        {
            var show = output[i];
            if (!lineOf.TryGetValue(show, out var line) || KerningIn(show) is not { Count: > 0 } between) continue;
            var elements = ((PdfArray)show.ExecutedOperands[0]).ToList();
            foreach (var at in between) elements[at] = averages[line];
            output[i] = new ContentOperator("TJ", [new PdfArray(elements)]) { BoundingBox = show.BoundingBox };
        }
    }

    private static double NumberAt(ContentOperator show, int at) =>
        ((PdfArray)show.ExecutedOperands[0])[at].TryGetNumber(out var number) ? number : 0;

    /// <summary>Where a TJ array has a kerning number between two strings.</summary>
    private static List<int> KerningIn(ContentOperator show)
    {
        var between = new List<int>();
        if (show.Name != "TJ" || show.ExecutedOperands is not [PdfArray array]) return between;
        for (var i = 1; i + 1 < array.Count; i++)
            if (array[i].TryGetNumber(out var n) && n != 0 && OperandGlyphSplitter.IsKerning(n) &&
                array[i - 1] is PdfString { Bytes.Length: > 0 } && array[i + 1] is PdfString { Bytes.Length: > 0 })
                between.Add(i);
        return between;
    }

    /// <summary>A show without a glyph: it only moves the pen.</summary>
    public static bool IsAdvance(ContentOperator op) =>
        op.Name is "Tj" or "TJ" && op.ExecutedOperands is [var operand] && operand switch
        {
            PdfString text => text.Bytes.Length == 0,
            PdfArray array => array.All(e => e is not PdfString s || s.Bytes.Length == 0),
            _ => false,
        };

    public static double NumberOf(ContentOperator advance) =>
        advance.ExecutedOperands is [PdfArray array] ? array.Sum(e => e.TryGetNumber(out var n) ? n : 0) : 0;

    /// <summary>A numeric-only <c>TJ</c>.</summary>
    public static ContentOperator Advance(double number) => new("TJ", [new PdfArray([Number(number)])]);

    /// <summary>A TJ number, to a thousandth of the font size.</summary>
    public static PdfObject Number(double number) => new PdfInteger((int)Math.Round(number));

    /// <summary>Whether the same text state is set again before any text is shown.</summary>
    private static bool IsReplacedLater(List<ContentOperator> gap, int index)
    {
        var name = gap[index].Name;
        if (name is not ("Tc" or "Tw" or "Tz" or "Tf" or "Tr" or "Ts")) return false;
        for (var i = index + 1; i < gap.Count; i++)
        {
            if (gap[i].Name == name) return true;
            if (gap[i].Name is "q" or "Q" or "gs" or "Do") return false;
        }
        return false;
    }

    private static bool TryOffset(ContentOperator op, out double x, out double y)
    {
        x = y = 0;
        return op.ExecutedOperands is [var first, var second] && first.TryGetNumber(out x) && second.TryGetNumber(out y);
    }

    private static bool TryMatrix(ContentOperator op, out double[] matrix)
    {
        matrix = new double[6];
        if (op.ExecutedOperands.Count != 6) return false;
        for (var i = 0; i < 6; i++)
            if (!op.ExecutedOperands[i].TryGetNumber(out matrix[i])) return false;
        return true;
    }

    /// <summary>Sums of decimal numbers without the rounding noise of adding them.</summary>
    private static double Tidy(double value) => Math.Round(value, 5);
}
