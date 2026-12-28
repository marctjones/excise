using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Excise.Core.Graphics;
using Excise.Core.Document;
using Excise.Core.Text;

namespace Excise.Core.Redaction;

/// <summary>A page's letters as one searchable string (<see cref="Of"/>).</summary>
internal sealed class PageSearchText
{
    private PageSearchText(
        List<Letter> view, List<int> spanStart, List<int> spanEnd, string text, List<int> charToLetter, PageLines lines)
    {
        View = view;
        SpanStart = spanStart;
        SpanEnd = spanEnd;
        Text = text;
        CharToLetter = charToLetter;
        Lines = lines;
    }

    /// <summary>The letters searched, in order, with overprinted copies collapsed (#1047).</summary>
    public List<Letter> View { get; }

    /// <summary>Per view letter, the first original letter it stands for.</summary>
    public List<int> SpanStart { get; }

    /// <summary>Per view letter, the last original letter it stands for.</summary>
    public List<int> SpanEnd { get; }

    /// <summary>The string searched.</summary>
    public string Text { get; }

    /// <summary>Per character of <see cref="Text"/>, its view letter.</summary>
    public List<int> CharToLetter { get; }

    /// <summary>The page's line model.</summary>
    public PageLines Lines { get; }

    /// <summary>
    /// The page's letters as the one string both the matcher and the wrap net
    /// search, each character mapped back to its letter.
    /// </summary>
    /// <remarks>
    /// <para>#1047: overprinted duplicates are collapsed. Faux-bold is drawn by
    /// stamping the same run several times at sub-point offsets; excise's letter
    /// model faithfully records every copy, so a 4x-stamped "Test test" reads as
    /// "TTTTeeeesssstttt" and a search for "test" matches NOTHING. The term then
    /// survives and RedactText reports success — Limitations #1, exactly.</para>
    ///
    /// <para>#1177: a space is INFERRED where a horizontal gap separates two
    /// same-line glyphs, exactly as JoinText does. Without it the search runs over
    /// the SPACELESS glyph concatenation, so "your software" reads as
    /// "yoursoftware" and a search for "yours" matches across the word boundary —
    /// foss-primer reported 29 "yours" (your+software/server/self) where the page
    /// shows 7.</para>
    ///
    /// <para>#1791: a space is also inferred at a line WRAP
    /// (<see cref="PageLines.IsWrap"/>), which stands in for the space a producer does
    /// not draw at the end of a line, so a phrase of any length matches across
    /// it. A line-end hyphen joins nothing there: it stays, as it reads. Any
    /// other line change joins nothing either: text continuing anywhere but the
    /// next line of its block is not read as the same phrase. With
    /// <paramref name="joinEveryLineChange"/> (the net,
    /// <see cref="PageTermSearch.FindWrapped"/>) every line change is joined, a
    /// line-end hyphen by dropping it.</para>
    ///
    /// <para>An inferred space maps to the PREVIOUS letter (it adds no real
    /// letter), so a match's removed slice is unchanged; a needle without that
    /// space simply cannot span the gap.</para>
    /// </remarks>
    /// <param name="lines">The page's line model.</param>
    /// <param name="order">The view letters to read, in order: the stream, or one block line after line (#1883).</param>
    /// <param name="joinEveryLineChange">Join every line change (the net) rather than only a wrap.</param>
    /// <param name="keepLineEndHyphen">With <paramref name="joinEveryLineChange"/>, keep a line-end hyphen
    /// as the matcher reads it instead of dropping it.</param>
    /// <param name="looseWordGaps">Infer a space at every gap <see cref="PageLines.IsLooseWordGapAt"/>
    /// takes, not only at <see cref="PageLines.IsInferredWordGapAt"/>'s (#2242).</param>
    public static PageSearchText Of(
        PageLines lines, IReadOnlyList<int> order, bool joinEveryLineChange, bool keepLineEndHyphen = false,
        bool looseWordGaps = false)
    {
        var view = new List<Letter>(order.Count);
        var spanStart = new List<int>(order.Count);
        var spanEnd = new List<int>(order.Count);
        foreach (var v in order)
        {
            view.Add(lines.View[v]);
            spanStart.Add(lines.SpanStart[v]);
            spanEnd.Add(lines.SpanEnd[v]);
        }

        var sb = new StringBuilder(view.Count);
        var characterToLetter = new List<int>(view.Count);
        for (var letterIndex = 0; letterIndex < view.Count; letterIndex++)
        {
            if (letterIndex > 0)
            {
                var previous = view[letterIndex - 1];
                var current = view[letterIndex];
                var lineChange = !string.IsNullOrWhiteSpace(previous.Value)
                    && !string.IsNullOrWhiteSpace(current.Value)
                    && (joinEveryLineChange
                        ? !lines.SameLineAt(order[letterIndex - 1], order[letterIndex])
                        : lines.IsWrap(previous, current));
                if (lineChange && IsHyphen(previous.Value))
                {
                    if (joinEveryLineChange && !keepLineEndHyphen)
                    {
                        sb.Length -= previous.Value.Length;
                        characterToLetter.RemoveRange(characterToLetter.Count - previous.Value.Length, previous.Value.Length);
                    }
                }
                else if (lineChange
                         || (looseWordGaps
                             ? lines.IsLooseWordGapAt(order[letterIndex - 1], order[letterIndex])
                               || lines.IsRightToLeftWordGap(view, letterIndex)
                             : lines.IsInferredWordGapAt(order[letterIndex - 1], order[letterIndex])))
                {
                    sb.Append(' ');
                    characterToLetter.Add(letterIndex - 1);
                }
            }
            var value = view[letterIndex].Value;
            sb.Append(value);
            for (var charIndex = 0; charIndex < value.Length; charIndex++)
                characterToLetter.Add(letterIndex);
        }

        return new PageSearchText(view, spanStart, spanEnd, sb.ToString(), characterToLetter, lines);
    }

    /// <summary>
    /// Every occurrence of <paramref name="query"/> that <paramref name="accept"/>
    /// takes, as the original letters it covers and its character span.
    /// Non-overlapping, greedy left-to-right.
    /// </summary>
    public List<(List<Letter> Letters, int From, int To)> Locate(
        TermQuery query, Func<List<Letter>, bool> accept, bool formsCrossLines = false)
    {
        var matches = new List<(List<Letter> Letters, int From, int To)>();
        var matchEnd = MatchEnds(query, formsCrossLines);
        int i = 0;
        while (i < Text.Length)
        {
            var endIndex = matchEnd(i);
            if (endIndex >= i && endIndex < CharToLetter.Count)
            {
                var firstLetter = CharToLetter[i];
                var lastLetter = CharToLetter[endIndex];

                // Expand back to EVERY original letter the matched view
                // covers, so all overprinted copies are removed. Removing
                // only the representative would leave the other stamps
                // drawn and extractable — a redaction that looks done.
                // Letter by letter, never a range of the stream: a block
                // read line after line (#1883) is not contiguous in it, and
                // the range would sweep in the other column (#942).
                var slice = new List<Letter>();
                for (var position = firstLetter; position <= lastLetter; position++)
                    for (var letterIndex = SpanStart[position]; letterIndex <= SpanEnd[position]; letterIndex++)
                        slice.Add(Lines.Letters[letterIndex]);
                if (accept(slice))
                {
                    matches.Add((slice, i, endIndex));
                    i = endIndex + 1;
                    continue;
                }
            }

            i++;
        }

        return matches;
    }

    /// <summary>
    /// For each position of <see cref="Text"/>, the last index of the match
    /// of <paramref name="query"/> that starts there, or -1.
    /// </summary>
    /// <param name="query">What to look for.</param>
    /// <param name="formsCrossLines">Whether a word form may continue on the next line.</param>
    public Func<int, int> MatchEnds(TermQuery query, bool formsCrossLines)
    {
        var (searchText, caseSensitive, wholeWord, separators) = query;

        // Trim only the caller's needle. Trimming each candidate source window
        // lets matching start on an unrelated whitespace glyph, whose geometry
        // may be on another line or column. The resulting bounding box can span
        // most of a page and destroy remote text (#942).
        // #1871 and the case and accent rules: the needle in the one matching
        // space search uses (TermMatch.MatchSpace), so a ß reads as ss here too.
        var needle = TermMatch.Needle(searchText, caseSensitive, separators);
        if (needle.Length == 0) return _ => -1;
        // #2067: under word forms, a whole word that is a form of a one-word term matches
        // too. A word ends at a line change, as whole-word's boundary does (#1834), except
        // in the wrap net's text (formsCrossLines), which puts a space at every line change
        // and joins a line-end hyphen, so a form split by one is found there and reported.
        var formKeys = separators.WordForms ? TermMatch.FormKeys(searchText, separators) : null;
        bool JoinedWithNext(int at) =>
            formsCrossLines
            || (at + 1 < CharToLetter.Count
                && Lines.SameLine(View[CharToLetter[at]], View[CharToLetter[at + 1]]));

        // #1052: whole-word matching, when the user asked for it. #1000
        // decided substring stays the DEFAULT — it is right for a case
        // number inside a longer citation — precisely because the
        // alternative would be an explicit choice rather than a silent
        // global rule. This is that choice: a match must be bounded by a
        // non-word character (or the start/end of the run) on BOTH sides,
        // so redacting "Lee" no longer guts "Sleeman". #1834: a
        // neighbour on another line bounds it too. Text has no
        // separator at a line change that is not a wrap (#1791), so
        // without this "Lee" ending one line reads as "Leetop".
        bool BoundedBy(int neighbour, int inside) =>
            neighbour < 0 || neighbour >= Text.Length
            || !TermMatch.IsWordChar(Text[neighbour])
            || !Lines.SameLine(View[CharToLetter[neighbour]], View[CharToLetter[inside]]);

        // NOTE: every position is tried, not `i <= Text.Length - needle.Length` —
        // normalization can EXPAND raw text (a lam-alef ligature is one raw char but
        // two needle chars), so a raw window shorter than the needle can still match.
        return i =>
        {
            var endIndex = TermMatch.MatchEnd(Text, i, needle, caseSensitive, separators);
            if (endIndex >= 0 && wholeWord && !(BoundedBy(i - 1, i) && BoundedBy(endIndex + 1, endIndex)))
                endIndex = -1;
            if (formKeys != null)
            {
                var formEnd = TermMatch.FormEnd(Text, i, formKeys, separators, JoinedWithNext);
                if (formEnd > endIndex) endIndex = formEnd;
            }
            return endIndex;
        };
    }

    internal static bool IsHyphen(string value) =>
        value == "-" || value == "‐" || value == "­";
}
