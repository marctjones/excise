using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace Excise.Content.Text.Search;

/// <summary>
/// A page's letters as one searchable string (<see cref="Of"/>). It names letters by number and holds none of them, so
/// that Find can keep it for every page of a document.
/// </summary>
internal sealed class PageSearchText
{
    private readonly int[] _order;
    private readonly int[] _charToLetter;
    private readonly LetterStep[] _steps;
    private readonly bool _joinsWords;

    private PageSearchText(string text, int[] charToLetter, int[] order, LetterStep[] steps, bool joinsWords)
    {
        Text = text;
        _joinsWords = joinsWords;
        _charToLetter = charToLetter;
        _order = order;
        _steps = steps;
    }

    /// <summary>The string searched.</summary>
    public string Text { get; }

    /// <summary>Per character of <see cref="Text"/>, the place of its letter in the order that was read.</summary>
    public IReadOnlyList<int> CharToLetter => _charToLetter;

    /// <summary>How many letters were read.</summary>
    public int LetterCount => _order.Length;

    /// <summary>The view letter (<see cref="PageLines.View"/>) at <paramref name="place"/> of the order that was read.</summary>
    public int ViewLetter(int place) => _order[place];

    /// <summary>The place in the text of the first character of the letter at <paramref name="place"/>, looking from <paramref name="from"/>; -1 when there is none.</summary>
    public int CharacterOf(int place, int from = 0) => Array.IndexOf(_charToLetter, place, from);

    /// <summary>
    /// The place in <paramref name="other"/>, the same letters with other spaces, of the letter's character at
    /// <paramref name="at"/>.
    /// </summary>
    public int PlaceIn(PageSearchText other, int at)
    {
        var letter = _charToLetter[at];
        return other.FirstOf(letter) + at - FirstOf(letter);
    }

    private int FirstOf(int letter)
    {
        var at = Array.BinarySearch(_charToLetter, letter);
        while (at > 0 && _charToLetter[at - 1] == letter) at--;
        return at;
    }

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
    /// it. Text continuing anywhere but the next line of its block is not read as
    /// the same phrase; only the net (<see cref="PageTermSearch.FindWrapped"/>)
    /// joins there too. What happens to a line-end hyphen is up to
    /// <paramref name="lineEnds"/>: it can belong to the word or only split it, so
    /// the page is searched both ways.</para>
    ///
    /// <para>An inferred space maps to the PREVIOUS letter (it adds no real
    /// letter), so a match's removed slice is unchanged; a needle without that
    /// space simply cannot span the gap.</para>
    /// </remarks>
    /// <param name="lines">The page's line model.</param>
    /// <param name="order">The view letters to read, in order: the stream, or one block line after line (#1883).</param>
    /// <param name="lineEnds">How lines are joined.</param>
    /// <param name="spacing">The gaps to infer a space at.</param>
    public static PageSearchText Of(
        PageLines lines, IReadOnlyList<int> order, LineEnds lineEnds, WordSpacing spacing = WordSpacing.Fewest) =>
        Read(lines, order as int[] ?? order.ToArray(), lines.StepsOf(order), lineEnds, spacing);

    /// <summary>The same letters with a space at other gaps; null when that is the same text.</summary>
    public PageSearchText? With(PageLines lines, WordSpacing spacing) =>
        Read(lines, _order, _steps, _joinsWords ? LineEnds.WordsJoined : LineEnds.AsDrawn, spacing) is var text && text.Text != Text ? text : null;

    /// <summary>The same letters without the hyphens that split words at line ends; null when there are none.</summary>
    public PageSearchText? WithWordsJoined(PageLines lines) =>
        Read(lines, _order, _steps, LineEnds.WordsJoined, WordSpacing.Fewest) is var text && text._joinsWords ? text : null;

    private static PageSearchText Read(
        PageLines lines, int[] order, LetterStep[] steps, LineEnds lineEnds, WordSpacing spacing)
    {
        var view = new List<Letter>(order.Length);
        foreach (var v in order) view.Add(lines.View[v]);

        bool IsSpace(int at) => spacing switch
        {
            WordSpacing.Words => (steps[at] & (LetterStep.WordStart | LetterStep.OtherLine)) == LetterStep.WordStart
                && !string.IsNullOrWhiteSpace(view[at - 1].Value) && !string.IsNullOrWhiteSpace(view[at].Value),
            WordSpacing.Most => lines.IsLooseWordGapAt(order[at - 1], order[at]) || lines.IsRightToLeftWordGap(view, at),
            _ => lines.IsInferredWordGapAt(order[at - 1], order[at]),
        };

        var sb = new StringBuilder(view.Count);
        var characterToLetter = new List<int>(view.Count);
        var joinsWords = false;
        var everyLine = lineEnds is LineEnds.AllJoined or LineEnds.AllJoinedWithHyphens;
        for (var letterIndex = 0; letterIndex < view.Count; letterIndex++)
        {
            if (letterIndex > 0)
            {
                var previous = view[letterIndex - 1];
                var current = view[letterIndex];
                var lineChange = !string.IsNullOrWhiteSpace(previous.Value)
                    && !string.IsNullOrWhiteSpace(current.Value)
                    && (everyLine
                        ? (steps[letterIndex] & LetterStep.OtherLine) != 0
                        : (steps[letterIndex] & LetterStep.Wrap) != 0);
                if (lineEnds == LineEnds.WordsJoined && (steps[letterIndex] & LetterStep.Wrap) != 0 && EndsInHyphen(sb) is { } hyphen)
                {
                    sb.Length = hyphen;
                    characterToLetter.RemoveRange(hyphen, characterToLetter.Count - hyphen);
                    joinsWords = true;
                }
                else if (lineChange && IsHyphen(previous.Value))
                {
                    if (lineEnds == LineEnds.AllJoined)
                    {
                        sb.Length -= previous.Value.Length;
                        characterToLetter.RemoveRange(characterToLetter.Count - previous.Value.Length, previous.Value.Length);
                    }
                }
                else if (lineChange || IsSpace(letterIndex))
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

        return new PageSearchText(sb.ToString(), characterToLetter.ToArray(), order, steps, joinsWords);
    }

    /// <summary>Where the hyphen starts that a text ends in, with or without blanks after it (#1884).</summary>
    private static int? EndsInHyphen(StringBuilder text)
    {
        var at = text.Length - 1;
        while (at >= 0 && char.IsWhiteSpace(text[at])) at--;
        return at > 0 && IsHyphen(text[at].ToString()) ? at : null;
    }

    /// <summary>
    /// Every occurrence of <paramref name="query"/> whose letters read on from each other, as its first and last
    /// character. Non-overlapping, greedy left-to-right. In a text with words joined, only those over such a join.
    /// </summary>
    /// <param name="query">What to look for.</param>
    /// <param name="overOffStreamWrap">Take only an occurrence that crosses a wrap between lines the stream does not
    /// draw one after the other (#1883).</param>
    public IEnumerable<(int From, int To)> Matches(TermQuery query, bool overOffStreamWrap = false) =>
        Locate(query, (from, to) => ReadsOn(from, to, overOffStreamWrap)
            && (!_joinsWords || Enumerable.Range(from, to - from).Any(IsJoin)));

    /// <summary>Every occurrence of <paramref name="query"/>, over any change of line; for the wrap net.</summary>
    public IEnumerable<(int From, int To)> MatchesAnywhere(TermQuery query) =>
        Locate(query, (_, _) => true, formsCrossLines: true);

    private IEnumerable<(int From, int To)> Locate(TermQuery query, Func<int, int, bool> accept, bool formsCrossLines = false)
    {
        var matchEnd = MatchEnds(query, formsCrossLines);
        // A word form need not start as the term does.
        var needle = query.Rules.Separators.WordForms ? "" : TermMatch.Needle(query.Text, query.Rules);
        for (var i = 0; i < Text.Length; i++)
        {
            if (needle.Length > 0 && (i = TermMatch.NextStart(Text, i, needle, query.Rules)) == Text.Length) yield break;
            var end = matchEnd(i);
            if (end < i || end >= _charToLetter.Length || !accept(i, end)) continue;
            yield return (i, end);
            i = end;
        }
    }

    private bool ReadsOn(int from, int to, bool overOffStreamWrap)
    {
        var (inked, crossed) = (false, false);
        for (var place = _charToLetter[from]; place <= _charToLetter[to]; place++)
        {
            var step = _steps[place];
            if ((step & LetterStep.Blank) != 0) continue;
            if (inked && (step & LetterStep.Apart) != 0) return false;
            crossed |= inked && (step & LetterStep.OffStreamWrap) != 0;
            inked = true;
        }
        return crossed || !overOffStreamWrap;
    }

    /// <summary>
    /// The places of the letters from character <paramref name="from"/> to <paramref name="to"/>, one list for each
    /// line they are on. Letter by letter, never a range of the stream: a block read line after line (#1883) is not
    /// contiguous in it, and the range would sweep in the other column (#942). A line of whitespace alone is left
    /// out: there is nothing in it to remove.
    /// </summary>
    public List<List<int>> LinesOf(int from, int to)
    {
        var lines = new List<List<int>>();
        var (line, inked) = (new List<int>(), false);
        for (var place = _charToLetter[from]; place <= _charToLetter[to]; place++)
        {
            if (line.Count > 0 && (_steps[place] & LetterStep.NewLine) != 0)
            {
                if (inked) lines.Add(line);
                (line, inked) = (new List<int>(), false);
            }
            line.Add(place);
            inked |= (_steps[place] & LetterStep.Blank) == 0;
        }
        if (inked) lines.Add(line);
        return lines;
    }

    /// <summary>Whether the characters at <paramref name="at"/> and after it are on one line.</summary>
    public bool OnOneLine(int at)
    {
        for (var place = _charToLetter[at] + 1; place <= _charToLetter[at + 1]; place++)
            if ((_steps[place] & LetterStep.OtherLine) != 0) return false;
        return true;
    }

    /// <summary>Whether a hyphen was dropped between the character at <paramref name="at"/> and the one after it.</summary>
    private bool IsJoin(int at) =>
        _joinsWords && _charToLetter[at + 1] > _charToLetter[at] + 1 && (_steps[_charToLetter[at + 1]] & LetterStep.Wrap) != 0;

    /// <summary>Whether a word goes on from the character at <paramref name="at"/> to the one after it.</summary>
    public bool IsInsideWord(int at)
    {
        for (var place = _charToLetter[at] + 1; place <= _charToLetter[at + 1]; place++)
            if ((_steps[place] & LetterStep.WordStart) != 0) return false;
        return true;
    }

    /// <summary>
    /// For each position of <see cref="Text"/>, the last index of the match
    /// of <paramref name="query"/> that starts there, or -1.
    /// </summary>
    /// <param name="query">What to look for.</param>
    /// <param name="formsCrossLines">Whether a word form may continue on the next line.</param>
    internal Func<int, int> MatchEnds(TermQuery query, bool formsCrossLines)
    {
        var (searchText, rules) = query;

        // Trim only the caller's needle. Trimming each candidate source window
        // lets matching start on an unrelated whitespace glyph, whose geometry
        // may be on another line or column. The resulting bounding box can span
        // most of a page and destroy remote text (#942).
        // #1871 and the case and accent rules: the needle in the one matching
        // space search uses (TermMatch.MatchSpace), so a ß reads as ss here too.
        var needle = TermMatch.Needle(searchText, rules);
        if (needle.Length == 0) return _ => -1;
        // #2067: under word forms, a whole word that is a form of a one-word term matches
        // too. A word ends at a line change, as whole-word's boundary does (#1834), except
        // in the wrap net's text (formsCrossLines), which puts a space at every line change
        // and joins a line-end hyphen, so a form split by one is found there and reported.
        var formKeys = rules.Separators.WordForms ? TermMatch.FormKeys(searchText, rules.Separators) : null;
        bool JoinedWithNext(int at) =>
            formsCrossLines
            || (at + 1 < _charToLetter.Length && (OnOneLine(at) || IsJoin(at)));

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
        bool BoundedBefore(int at) => at == 0 || !TermMatch.IsWordChar(Text[at - 1]) || !OnOneLine(at - 1);
        bool BoundedAfter(int at) => at + 1 >= Text.Length || !TermMatch.IsWordChar(Text[at + 1]) || !OnOneLine(at);

        // NOTE: every position is tried, not `i <= Text.Length - needle.Length` —
        // normalization can EXPAND raw text (a lam-alef ligature is one raw char but
        // two needle chars), so a raw window shorter than the needle can still match.
        return i =>
        {
            var endIndex = TermMatch.MatchEnd(Text, i, needle, rules);
            if (endIndex >= 0 && rules.WholeWord && !(BoundedBefore(i) && BoundedAfter(endIndex)))
                endIndex = -1;
            if (formKeys != null)
            {
                var formEnd = TermMatch.FormEnd(Text, i, formKeys, rules.Separators, JoinedWithNext);
                if (formEnd > endIndex) endIndex = formEnd;
            }
            return endIndex;
        };
    }

    internal static bool IsHyphen(string value) =>
        value == "-" || value == "‐" || value == "­";
}
