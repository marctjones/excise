using System;
using System.Collections.Generic;
using System.Linq;
using Excise.Core.Document;
using Excise.Core.Graphics;
using Excise.Core.Primitives;
using Excise.Core.Text;

namespace Excise.Core.Redaction;

/// <summary>
/// Given the decoded text of a content-stream text operation, finds which
/// page-level extracted <see cref="Letter"/> objects correspond to each
/// character. This is the bridge between content-stream-level redaction
/// (which works with operator text) and pixel-space redaction (which needs
/// per-glyph bounding boxes).
/// </summary>
/// <remarks>
/// <para>
/// Matching is done by text-content search rather than spatial position.
/// Content-stream-parser positions drift from extracted letter positions by
/// a few points, so position-only matching misidentifies words. Text matching
/// is rotation-independent; the letter order <see cref="TextExtractor"/>
/// produces already corresponds to reading order even when the page is
/// rotated 90/180/270 degrees. When the same text appears multiple times
/// on a page we disambiguate by preferring the match whose letters form
/// the tightest spatial cluster.
/// </para>
/// <para>
/// Ported from Excise.App.Redaction.GlyphLevel.LetterFinder. The CJK /
/// per-glyph-byte tracking branches are deferred until
/// <see href="https://github.com/marctjones/excise/issues/281"/> lands a
/// richer text-operation representation; simple fonts with one byte per
/// character work with the current shape.
/// </para>
/// </remarks>
internal class LetterFinder
{
    /// <summary>
    /// Locate the letters that correspond to <paramref name="operationText"/>.
    /// </summary>
    /// <param name="operationText">The decoded text of a Tj/TJ/'/&quot; operation.</param>
    /// <param name="allLetters">All letters extracted from the page in reading order.</param>
    /// <returns>
    /// One <see cref="LetterMatch"/> per character in <paramref name="operationText"/>
    /// that could be matched to a letter. Empty when the text isn't present on the page.
    /// </returns>
    public List<LetterMatch> FindOperationLetters(
        string operationText,
        IReadOnlyList<Letter> allLetters)
        => FindOperationLetters(operationText, allLetters, preferredBounds: null);

    /// <summary>
    /// Locate an operation's letters, using the parser's bounds to distinguish
    /// repeated text runs on the same page.
    /// </summary>
    internal List<LetterMatch> FindOperationLetters(
        string operationText,
        IReadOnlyList<Letter> allLetters,
        PdfRectangle? preferredBounds)
        => FindOperationLetters(operationText, new PageText(allLetters), preferredBounds);

    /// <summary>
    /// A page's letters as one searchable string, with the letter each character
    /// came from. A pure function of the letter list: a caller that asks about
    /// many operators of one page builds it once instead of once per operator
    /// (#2075: on a 6-page form that was ~260 MB of index arrays).
    /// </summary>
    internal sealed class PageText
    {
        public PageText(IReadOnlyList<Letter> letters)
        {
            Letters = letters;
            // Reading-order letters from the extractor preserve the rotation-correct
            // sequence, so concatenating their .Value gives us a searchable string.
            var characterToLetter = new List<int>(letters.Count);
            var textBuilder = new System.Text.StringBuilder(letters.Count);
            for (var letterIndex = 0; letterIndex < letters.Count; letterIndex++)
            {
                // A mark of no width is not in the operator's text (#2611). Leaving it
                // in the page string kept the operator from pairing, so its glyphs stayed.
                if (BidiReorderer.IsCombiningMark(letters[letterIndex]))
                    continue;
                var value = letters[letterIndex].Value;
                textBuilder.Append(value);
                for (var charIndex = 0; charIndex < value.Length; charIndex++)
                    characterToLetter.Add(letterIndex);
            }
            Text = textBuilder.ToString();
            CharacterToLetter = characterToLetter;
        }

        public IReadOnlyList<Letter> Letters { get; }
        public string Text { get; }
        public IReadOnlyList<int> CharacterToLetter { get; }

        /// <summary>The same letters with right-to-left runs as they are drawn, from left to right.</summary>
        public PageText InVisualOrder => _inVisualOrder ??= new PageText(BidiReorderer.InVisualOrder(Letters));
        private PageText? _inVisualOrder;
    }

    /// <summary>As above, over a page's prebuilt <see cref="PageText"/>.</summary>
    internal List<LetterMatch> FindOperationLetters(
        string operationText,
        PageText page,
        PdfRectangle? preferredBounds)
    {
        var allLetters = page.Letters;
        var matches = new List<LetterMatch>();
        if (string.IsNullOrEmpty(operationText) || allLetters.Count == 0)
            return matches;

        var characterToLetter = page.CharacterToLetter;
        var fullPageText = page.Text;

        var foundIndices = FindAllTextOccurrences(fullPageText, operationText);

        // Fallback for form-field rows: the content stream often contains more or
        // fewer trailing fill chars (underscores, dashes) than the extractor sees
        // because TJ kerning collapses them differently. Strip to the meaningful
        // prefix and match on that.
        if (foundIndices.Count == 0 &&
            (operationText.Contains('_') || operationText.Contains('-')))
        {
            var meaningful = ExtractMeaningfulText(operationText);
            if (!string.IsNullOrEmpty(meaningful) && meaningful.Length >= 3)
            {
                foundIndices = FindAllTextOccurrences(fullPageText, meaningful);
                if (foundIndices.Count > 0)
                    operationText = meaningful;
            }
        }

        // #2609: where it is known where the operator drew its text, its place decides
        // which reading of right-to-left text is the right one. Typst draws the word لا
        // as alef, lam, which read as it stands is the article found all over the page,
        // so glyphs of another word were taken for it: they went and the word stayed.
        if (preferredBounds is { } place && BidiReorderer.ContainsStrongRtl(operationText)
            && FindRightToLeft(operationText, page, place) is { } placed)
            return placed;

        // RTL bridge (#632): the extractor reorders visual-order Arabic/Hebrew
        // runs into LOGICAL order, while the operator's decoded text stays in
        // raw content-stream (visual) order. When the raw text contains
        // strong-RTL characters and the direct search failed, search for the
        // logically-reordered form and pair each operation character with the
        // letter it moved to under the same permutation.
        int[]? rtlPermutation = null;
        if (foundIndices.Count == 0 && BidiReorderer.ContainsStrongRtl(operationText))
        {
            var permutation = BidiReorderer.BuildRtlRunPermutation(operationText);
            var logicalText = BidiReorderer.ReverseRtlRunsInString(operationText);
            foundIndices = FindAllTextOccurrences(fullPageText, logicalText);
            if (foundIndices.Count > 0)
            {
                rtlPermutation = permutation;
            }
            else
            {
                // The primary permutation joins digit islands to RTL runs
                // (#632); the letter-side reorder decides that from the WHOLE
                // line, which this operator's text alone cannot see (strong-
                // LTR in another operator on the same line, split operators).
                // Fall back to the digits-stay-put permutation.
                var conservative =
                    BidiReorderer.ReverseRtlRunsInStringWithoutDigitJoining(operationText);
                if (conservative != logicalText)
                {
                    foundIndices = FindAllTextOccurrences(fullPageText, conservative);
                    if (foundIndices.Count > 0)
                        rtlPermutation = BidiReorderer
                            .BuildRtlRunPermutationWithoutDigitJoining(operationText);
                }
            }
        }

        // #2607: a glyph can stand for several characters, such as the Arabic lam-alef.
        // Turning the operator's text round one character at a time swaps those too, so
        // no operator with such a glyph was found and its text stayed in the file. Turn
        // the page's letters round instead, where the glyph is one letter.
        if (foundIndices.Count == 0 && BidiReorderer.ContainsStrongRtl(operationText))
        {
            page = page.InVisualOrder;
            (allLetters, characterToLetter, fullPageText) = (page.Letters, page.CharacterToLetter, page.Text);
            foundIndices = FindAllTextOccurrences(fullPageText, operationText);
        }

        // #2611: LibreOffice draws a line's missing punctuation after the rest of the
        // line. Reading puts that mark where it stands, so the operator's own text is
        // no longer one run of the page. Pair the operator with the letters at its place,
        // skipping a mark or punctuation glyph it did not draw.
        if (foundIndices.Count == 0 && preferredBounds is { } drawn
            && MatchAtPlace(operationText, page, drawn) is { Count: > 0 } atPlace)
            return atPlace;

        if (foundIndices.Count == 0)
            return matches;

        // Repeated short runs are common in professionally generated PDFs.
        // Text-only coherence picks the same occurrence for every identical
        // operator (a one-character run is always an exact tie), so redacting
        // one occurrence can remove matching operators across the page (#942).
        // The content parser already knows this operator's bounds; use them to
        // select the occurrence nearest the operator that actually drew it.
        int matchIndex = foundIndices.Count == 1
            ? foundIndices[0]
            : preferredBounds is { } bounds
                ? FindBestMatchByBounds(
                    foundIndices, allLetters, characterToLetter, operationText.Length, bounds, out _)
                : FindBestMatchByCoherence(
                    foundIndices, allLetters, characterToLetter, operationText.Length);

        return MatchesAt(operationText, page, matchIndex, rtlPermutation);
    }

    /// <summary>
    /// Of every reading of an operator's right-to-left text and every place it occurs, the one
    /// that lies nearest to where the operator drew it (#2609); null when there is none.
    /// </summary>
    private static List<LetterMatch>? FindRightToLeft(string operationText, PageText page, PdfRectangle place)
    {
        (double Score, PageText Page, int Index, int[]? Permutation)? best = null;
        void Try(string text, PageText inPage, int[]? permutation)
        {
            var found = FindAllTextOccurrences(inPage.Text, text);
            if (found.Count == 0) return;
            var index = FindBestMatchByBounds(found, inPage.Letters, inPage.CharacterToLetter, text.Length, place, out var score);
            if (best is not { } held || score < held.Score - 1e-6) best = (score, inPage, index, permutation);
        }

        Try(operationText, page, null);
        Try(BidiReorderer.ReverseRtlRunsInString(operationText), page, BidiReorderer.BuildRtlRunPermutation(operationText));
        Try(BidiReorderer.ReverseRtlRunsInStringWithoutDigitJoining(operationText), page,
            BidiReorderer.BuildRtlRunPermutationWithoutDigitJoining(operationText));
        Try(operationText, page.InVisualOrder, null);
        return best is { } b ? MatchesAt(operationText, b.Page, b.Index, b.Permutation) : null;
    }

    /// <summary>The letters of <paramref name="operationText"/>, found at <paramref name="matchIndex"/> of the page's text.</summary>
    private static List<LetterMatch> MatchesAt(string operationText, PageText page, int matchIndex, int[]? rtlPermutation)
    {
        var (allLetters, characterToLetter) = (page.Letters, page.CharacterToLetter);
        var matches = new List<LetterMatch>();
        int count = Math.Min(operationText.Length, page.Text.Length - matchIndex);
        for (int i = 0; i < count; i++)
        {
            // Under an RTL permutation, operation character i landed at page-
            // letter offset permutation[i]; identity otherwise.
            int offset = rtlPermutation != null && rtlPermutation[i] < count
                ? rtlPermutation[i]
                : i;
            var pageCharacterIndex = matchIndex + offset;
            if (pageCharacterIndex < 0 || pageCharacterIndex >= characterToLetter.Count)
                continue;
            var letter = allLetters[characterToLetter[pageCharacterIndex]];
            matches.Add(new LetterMatch
            {
                CharacterIndex = i,
                Letter = letter,
                // Carry the glyph's original source bytes so a Type0/CID font's
                // kept text can be re-encoded with its real codes rather than
                // Unicode (which the font can't render). (Issue #353)
                RawBytes = EncodeCharacterCode(letter),
            });
        }
        return matches;
    }

    private static int FindBestMatchByBounds(
        List<int> candidates,
        IReadOnlyList<Letter> letters,
        IReadOnlyList<int> characterToLetter,
        int textLength,
        PdfRectangle preferredBounds,
        out double bestScore)
    {
        int best = candidates[0];
        bestScore = double.MaxValue;
        var target = preferredBounds.Normalize();

        foreach (var idx in candidates)
        {
            if (idx + textLength > characterToLetter.Count) continue;

            var firstLetter = characterToLetter[idx];
            var lastLetter = characterToLetter[idx + textLength - 1];
            var candidate = BoundsOf(letters, firstLetter, lastLetter - firstLetter + 1);
            var dx = CenterX(candidate) - CenterX(target);
            var dy = CenterY(candidate) - CenterY(target);
            var dw = candidate.Width - target.Width;
            var dh = candidate.Height - target.Height;
            var score = dx * dx + dy * dy + 0.25 * (dw * dw + dh * dh);

            if (score < bestScore)
            {
                bestScore = score;
                best = idx;
            }
        }

        return best;
    }

    private static PdfRectangle BoundsOf(
        IReadOnlyList<Letter> letters,
        int start,
        int count)
    {
        double left = double.MaxValue, bottom = double.MaxValue;
        double right = double.MinValue, top = double.MinValue;
        for (int i = start; i < start + count; i++)
        {
            var r = letters[i].GlyphRectangle.Normalize();
            left = Math.Min(left, r.Left);
            bottom = Math.Min(bottom, r.Bottom);
            right = Math.Max(right, r.Right);
            top = Math.Max(top, r.Top);
        }
        return new PdfRectangle(left, bottom, right, top);
    }

    private static double CenterX(PdfRectangle r) => (r.Left + r.Right) * 0.5;
    private static double CenterY(PdfRectangle r) => (r.Bottom + r.Top) * 0.5;

    /// <summary>
    /// Re-encode a letter's <see cref="Letter.CharacterCode"/> to its original
    /// source bytes (big-endian, <see cref="Letter.CodeByteLength"/> wide). For
    /// Identity-H/V CID fonts this is a 2-byte code; for simple fonts a single
    /// byte. Reconstruction preserves these bytes instead of guessing how to
    /// encode the decoded Unicode through a custom font.
    /// </summary>
    private static byte[] EncodeCharacterCode(Letter letter)
    {
        int len = letter.CodeByteLength < 1 ? 1 : letter.CodeByteLength;
        int code = letter.CharacterCode;
        var bytes = new byte[len];
        for (int b = len - 1; b >= 0; b--)
        {
            bytes[b] = (byte)(code & 0xFF);
            code >>= 8;
        }
        return bytes;
    }

    /// <summary>
    /// Pair <paramref name="operationText"/> with the letters drawn at <paramref name="place"/>,
    /// in visual or logical order, allowing a punctuation or mark letter the operator did not draw.
    /// </summary>
    private static List<LetterMatch>? MatchAtPlace(string operationText, PageText page, PdfRectangle place)
    {
        var near = new List<Letter>();
        foreach (var letter in page.Letters)
        {
            if (BidiReorderer.IsCombiningMark(letter)) continue;
            if (Overlaps(letter, place)) near.Add(letter);
        }
        if (near.Count == 0) return null;

        var visual = near.OrderBy(l => l.StartX).ThenBy(l => l.GlyphRectangle.Bottom).ToList();
        if (Walk(operationText, visual) is { } visualMatches) return visualMatches;

        if (BidiReorderer.ContainsStrongRtl(operationText))
        {
            var logical = near; // page.Letters is already reading order
            var reversed = BidiReorderer.ReverseRtlRunsInString(operationText);
            if (Walk(reversed, logical) is { } logicalMatches)
            {
                // Walk paired logical characters; map them back onto the operator's own order.
                var permutation = BidiReorderer.BuildRtlRunPermutation(operationText);
                var byLogical = new LetterMatch[logicalMatches.Count];
                for (var i = 0; i < logicalMatches.Count; i++)
                    byLogical[i] = logicalMatches[i];
                var mapped = new List<LetterMatch>(operationText.Length);
                for (var i = 0; i < operationText.Length && i < permutation.Length; i++)
                {
                    var at = permutation[i];
                    if (at < 0 || at >= byLogical.Length) continue;
                    mapped.Add(new LetterMatch
                    {
                        CharacterIndex = i,
                        Letter = byLogical[at].Letter,
                        RawBytes = byLogical[at].RawBytes,
                    });
                }
                if (mapped.Count > 0) return mapped;
            }
            if (Walk(operationText, logical) is { } asDrawn) return asDrawn;
        }
        return Walk(operationText, near);
    }

    private static bool Overlaps(Letter letter, PdfRectangle place)
    {
        const double pad = 2;
        var box = letter.GlyphRectangle.Normalize();
        var area = place.Normalize();
        return box.Right >= area.Left - pad && box.Left <= area.Right + pad
            && box.Top >= area.Bottom - pad && box.Bottom <= area.Top + pad;
    }

    private static bool CanSkip(Letter letter) =>
        letter.Value.Length > 0 && letter.Value.All(c => char.IsPunctuation(c) || char.IsSymbol(c));

    private static List<LetterMatch>? Walk(string needle, List<Letter> letters)
    {
        var matches = new List<LetterMatch>(needle.Length);
        var at = 0;
        for (var i = 0; i < letters.Count && at < needle.Length; i++)
        {
            var value = letters[i].Value;
            if (value.Length == 0) continue;
            if (at + value.Length <= needle.Length
                && string.CompareOrdinal(needle, at, value, 0, value.Length) == 0)
            {
                for (var c = 0; c < value.Length; c++)
                    matches.Add(new LetterMatch
                    {
                        CharacterIndex = at + c,
                        Letter = letters[i],
                        RawBytes = EncodeCharacterCode(letters[i]),
                    });
                at += value.Length;
                continue;
            }
            if (CanSkip(letters[i])) continue;
            // A space the operator drew must still match; a space it did not draw may stand
            // where a skipped mark left a gap in this reading.
            if (string.IsNullOrWhiteSpace(value) && (at >= needle.Length || !char.IsWhiteSpace(needle[at])))
                continue;
            return null;
        }
        return at == needle.Length ? matches : null;
    }

    private static List<int> FindAllTextOccurrences(string haystack, string needle)
    {
        var indices = new List<int>();
        int start = 0;
        while (true)
        {
            int idx = haystack.IndexOf(needle, start, StringComparison.Ordinal);
            if (idx < 0)
                idx = haystack.IndexOf(needle, start, StringComparison.OrdinalIgnoreCase);
            if (idx < 0) break;
            indices.Add(idx);
            start = idx + 1;
        }
        return indices;
    }

    /// <summary>
    /// Of several candidate start indices, returns the one whose letters form
    /// the tightest bounding box — a proxy for "these glyphs were drawn as a
    /// unit." The match with the smallest total spread wins, with Y-spread
    /// weighted ~10x to prefer same-baseline runs.
    /// </summary>
    private static int FindBestMatchByCoherence(
        List<int> candidates,
        IReadOnlyList<Letter> letters,
        IReadOnlyList<int> characterToLetter,
        int textLength)
    {
        int best = candidates[0];
        double bestScore = double.MaxValue;

        foreach (var idx in candidates)
        {
            if (idx + textLength > characterToLetter.Count) continue;

            var firstLetter = characterToLetter[idx];
            var lastLetter = characterToLetter[idx + textLength - 1];

            double minX = double.MaxValue, maxX = double.MinValue;
            double minY = double.MaxValue, maxY = double.MinValue;
            for (int i = firstLetter; i <= lastLetter; i++)
            {
                var r = letters[i].GlyphRectangle;
                // Normalize: rotated text can arrive with swapped Left/Right or Bottom/Top.
                var lx = Math.Min(r.Left, r.Right);
                var rx = Math.Max(r.Left, r.Right);
                var by = Math.Min(r.Bottom, r.Top);
                var ty = Math.Max(r.Bottom, r.Top);
                if (lx < minX) minX = lx;
                if (rx > maxX) maxX = rx;
                if (by < minY) minY = by;
                if (ty > maxY) maxY = ty;
            }

            var xSpread = maxX - minX;
            var ySpread = maxY - minY;
            var score = xSpread + ySpread * 11; // +1 so Y strictly dominates when equal
            if (score < bestScore)
            {
                bestScore = score;
                best = idx;
            }
        }
        return best;
    }

    /// <summary>
    /// For a form-field row like <c>FULL NAME AT BIRTH: ________________</c>,
    /// returns just <c>FULL NAME AT BIRTH:</c> — the part before the fill run.
    /// The extractor and parser frequently disagree on the underscore count
    /// because of TJ-kerning rounding, so the "meaningful prefix" gives us a
    /// robust secondary anchor.
    /// </summary>
    private static string ExtractMeaningfulText(string operationText)
    {
        if (string.IsNullOrEmpty(operationText))
            return operationText;

        // Find the first run of 3+ identical fill characters.
        for (int i = 0; i + 2 < operationText.Length; i++)
        {
            char c = operationText[i];
            if ((c == '_' || c == '-') &&
                operationText[i + 1] == c &&
                operationText[i + 2] == c)
            {
                return i == 0 ? operationText : operationText.Substring(0, i).TrimEnd();
            }
        }
        return operationText;
    }
}
