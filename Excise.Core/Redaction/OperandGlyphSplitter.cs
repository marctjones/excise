using System;
using System.Collections.Generic;
using System.Linq;
using Excise.Core.Content;
using Excise.Core.Graphics;
using Excise.Core.Primitives;

namespace Excise.Core.Redaction;

/// <summary>
/// #1091 — the operand-level TJ-split, the target removal mechanism. It rewrites
/// the OPERAND of a text-showing operator, never the operator's place in the
/// stream:
///
/// <code>
/// (Louise Anne Farrar) Tj   ->   [(Louise Anne ) -2840 ()] TJ
/// </code>
///
/// <para>Same operator slot, same <c>BT</c>/<c>ET</c>, same <c>Tf</c>/<c>Tc</c>/
/// <c>Tw</c>, same positioning — everything Pitfall 2, #1038 and #1039 are about
/// is untouched, because the dangerous restructuring was never the operand, it
/// was removing operators and appending new blocks. Untouched bytes are spliced
/// through VERBATIM; only the matched glyphs' bytes are cut, located by the
/// #1092 per-glyph operand byte offset (so this is correct for Type0/CID, where
/// a decoded index is NOT a byte offset — exactly where <see cref="GlyphBlanker"/>
/// refuses).</para>
///
/// <para><b>#1045 width policy.</b> A removed contiguous run is replaced by ONE
/// advance adjustment equal to the run's TOTAL advance — layout does not shift,
/// but the PER-CHARACTER advances are gone, so the width side-channel a
/// de-redactor reconstructs a word from never leaks. Not per-glyph.</para>
///
/// <para>Under a width-closing policy the caller chooses each run's adjustment
/// instead: none (the gap closes), or a content-independent reserve such as a
/// FixedMarker's width (#1725) — never the removed run's own advance.</para>
///
/// <para>Returns null (the honest fallback) when it cannot safely split — a
/// match with no byte offset (a synthetic letter), an operator that is not a
/// text show, or an operand shape it does not model.</para>
/// </summary>
internal static class OperandGlyphSplitter
{
    /// <summary>
    /// #2249 — split a <c>'</c> or <c>"</c> show by writing it out as its
    /// §9.4.3 equivalent: <c>string '</c> is <c>T* string Tj</c>, and
    /// <c>aw ac string "</c> is <c>aw Tw ac Tc string '</c>. The <c>Tj</c> is
    /// then split like any other. The line move, the leading it uses, the
    /// <c>Tw</c>/<c>Tc</c> that persist, and the pen every later operator
    /// starts from are exactly the original's. Null where <see cref="TrySplit"/>
    /// refuses, or the operator is not a <c>'</c>/<c>"</c> with a string.
    /// Stray operands before the last one (or three) are dropped: they are
    /// not the ones drawn (#2252).
    /// </summary>
    public static IReadOnlyList<ContentOperator>? TrySplitQuote(
        ContentOperator op,
        IReadOnlyList<LetterMatch> toRemove,
        Func<Letter, double, double?>? runAdjustment = null)
    {
        var operands = op.ExecutedOperands;
        if (op.Name is not ("'" or "\"") || operands.Count == 0 || operands[^1] is not PdfString)
            return null;

        var show = new ContentOperator("Tj", new[] { operands[^1] }) { BoundingBox = op.BoundingBox };
        if (TrySplit(show, toRemove, runAdjustment) is not { } split) return null;

        var result = new List<ContentOperator>(4);
        if (op.Name == "\"")
            result.AddRange(SpacingOf(op));
        result.Add(new ContentOperator("T*"));
        result.Add(split);
        return result;
    }

    /// <summary>
    /// The <c>Tw</c> and <c>Tc</c> that a <c>"</c> sets. One that is missing or is not a number is 0,
    /// as <see cref="ContentStreamWalker"/> and MuPDF read it; Poppler and Ghostscript refuse to draw
    /// such an operator (#2943).
    /// </summary>
    internal static IEnumerable<ContentOperator> SpacingOf(ContentOperator quote)
    {
        var operands = quote.ExecutedOperands;
        return [new("Tw", [Number(operands.Count >= 2 ? operands[0] : null)]),
            new("Tc", [Number(operands.Count >= 3 ? operands[1] : null)])];

        static PdfObject Number(PdfObject? operand) =>
            operand != null && operand.TryGetNumber(out _) ? operand : new PdfInteger(0);
    }

    /// <param name="runAdjustment">The TJ number that replaces one contiguous
    /// removed run, given the run's first letter and its total advance in TJ
    /// units; null emits none. Null keeps the #1045 default: the run's advance.</param>
    public static ContentOperator? TrySplit(
        ContentOperator op,
        IReadOnlyList<LetterMatch> toRemove,
        Func<Letter, double, double?>? runAdjustment = null)
    {
        if (toRemove.Count == 0) return null;

        // Every match must know where its code lives (#1092). A synthetic letter
        // (AcroForm/annotation) has no backing operand byte and returns -1.
        foreach (var m in toRemove)
        {
            if (m.Letter.OperandByteOffset < 0) return null;
            if (m.Letter.CodeByteLength < 1) return null;
        }

        // The operator's string elements, in order. Tj is one element (index 0);
        // TJ is the array, where a string element keeps its own index and the
        // interleaved kerning numbers are passed through. Read from the operand
        // the walker drew and located the letters in; stray operands before it
        // are not written back (#2252).
        var operands = op.ExecutedOperands;
        List<PdfObject> sourceElements;
        switch (op.Name)
        {
            case "Tj" when operands.Count == 1 && operands[0] is PdfString:
                sourceElements = new List<PdfObject> { operands[0] };
                break;
            case "TJ" when operands.Count == 1 && operands[0] is PdfArray arr:
                sourceElements = arr.ToList();
                break;
            default:
                return null;   // ', " and anything else — not modelled
        }

        // Removals grouped by the element they land in. For a Tj the letters
        // carry TjElementIndex -1; map that onto the single element 0.
        var removalsByElement = new Dictionary<int, List<(int Start, int Len, double Disp, Letter Letter)>>();
        foreach (var m in toRemove)
        {
            var el = op.Name == "Tj" ? 0 : m.Letter.TjElementIndex;
            if (el < 0 || el >= sourceElements.Count) return null;   // offset we can't place
            if (sourceElements[el] is not PdfString) return null;    // a number element can't hold glyphs
            if (!removalsByElement.TryGetValue(el, out var list))
                removalsByElement[el] = list = new List<(int, int, double, Letter)>();
            list.Add((m.Letter.OperandByteOffset, m.Letter.CodeByteLength, m.Letter.DisplacementThousandths, m.Letter));
        }

        var outElements = new List<PdfObject>(sourceElements.Count + removalsByElement.Count);
        var anyRemoved = false;

        for (var el = 0; el < sourceElements.Count; el++)
        {
            if (sourceElements[el] is not PdfString str || !removalsByElement.TryGetValue(el, out var removals))
            {
                outElements.Add(sourceElements[el]);   // pass through unchanged (kerning number or untouched string)
                continue;
            }

            var bytes = str.Bytes;
            var sorted = removals.OrderBy(r => r.Start).ToList();

            // Validate the ranges sit inside the operand and don't overlap.
            var cursor = 0;
            var newParts = new List<PdfObject>();
            var i = 0;
            var elementRemoved = false;
            while (i < sorted.Count)
            {
                var start = sorted[i].Start;
                if (start < cursor || start + sorted[i].Len > bytes.Length) return null;   // corrupt offset — bail safe

                // Keep the untouched bytes before this removed run, verbatim.
                if (start > cursor)
                    newParts.Add(new PdfString(bytes.AsSpan(cursor, start - cursor).ToArray(), str.IsHex));

                // Gather the maximal CONTIGUOUS removed run (no kept byte between),
                // and sum its advance — #1045: one adjustment, not per glyph.
                double runDisp = 0;
                var runEnd = start;
                var runFirst = sorted[i].Letter;
                while (i < sorted.Count && sorted[i].Start == runEnd)
                {
                    runDisp += sorted[i].Disp;
                    runEnd = sorted[i].Start + sorted[i].Len;
                    i++;
                }

                // Default policy preserves layout by replaying the removed run's
                // advance. Width-closing replaces it with the caller's choice,
                // so neither the glyph gap nor a TJ operand encodes the removed
                // run's measured width (#1145).
                var adjustment = runAdjustment == null ? -runDisp : runAdjustment(runFirst, runDisp);
                if (adjustment is double a)
                    newParts.Add(new PdfInteger((int)Math.Round(a)));
                cursor = runEnd;
                elementRemoved = true;
            }

            if (!elementRemoved) { outElements.Add(str); continue; }

            // Trailing untouched bytes.
            if (cursor < bytes.Length)
                newParts.Add(new PdfString(bytes.AsSpan(cursor).ToArray(), str.IsHex));
            else
                newParts.Add(new PdfString(Array.Empty<byte>(), str.IsHex));   // the () the split leaves

            outElements.AddRange(newParts);
            anyRemoved = true;
        }

        if (!anyRemoved) return null;

        return new ContentOperator("TJ", new PdfObject[] { new PdfArray(outElements) })
        {
            BoundingBox = op.BoundingBox,
            TextContent = null,   // stale once the codes changed
        };
    }
}
