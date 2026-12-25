using System;
using System.Collections.Generic;
using System.Text;
using Excise.Core.Document;
using Excise.Core.Graphics;
using Excise.Core.Primitives;

namespace Excise.Core.Text;

/// <summary>Where each character of a page's joined text stands (#2782); see <see cref="PdfPage.GetTextWithPositions"/>.</summary>
/// <remarks>
/// The text is <see cref="TextSelectionEngine.JoinLineFaithful"/>'s own, never joined a second way, so
/// it cannot drift from <see cref="PdfPage.Text"/>, which redaction and search depend on.
/// </remarks>
internal static class TextPositions
{
    /// <param name="letters">The letters in reading order.</param>
    public static (string Text, IReadOnlyList<PdfRectangle?> Positions) Join(IReadOnlyList<Letter> letters)
    {
        if (letters.Count == 0)
            return (string.Empty, Array.Empty<PdfRectangle?>());

        letters = OverprintedGlyphs.Representatives(letters);
        var rawSources = new List<int>(letters.Count + 16);
        var raw = TextSelectionEngine.JoinLineFaithful(letters, rawSources);
        var text = LatinLigatures.Fold(raw);
        var sources = text.Length == raw.Length ? rawSources : Unfolded(raw, rawSources);

        // One entry per code point: the letter it comes from, or -1.
        var letterOf = new List<int>(text.Length);
        var isLineEnd = new List<bool>(text.Length);
        var at = 0;
        foreach (var rune in text.EnumerateRunes())
        {
            letterOf.Add(sources[at]);
            isLineEnd.Add(sources[at] < 0 && rune.Value == '\n');
            // A lone surrogate reads as U+FFFD, which like the surrogate is one char.
            at += rune.Utf16SequenceLength;
        }

        var positions = new PdfRectangle?[letterOf.Count];
        for (int start = 0, end; start < positions.Length; start = end + 1)
        {
            for (end = start; end < positions.Length && !isLineEnd[end];) end++;
            PlaceLine(letters, letterOf, positions, start, end);
        }
        return (text, positions);
    }

    /// <summary>The source of each <c>char</c> once the ligatures are spelled out.</summary>
    private static List<int> Unfolded(string raw, List<int> rawSources)
    {
        var sources = new List<int>(raw.Length + 16);
        for (int i = 0; i < raw.Length; i++)
        {
            var length = LatinLigatures.IsLigature(raw[i]) ? LatinLigatures.FoldChar(raw[i]).Length : 1;
            for (int n = 0; n < length; n++)
                sources.Add(rawSources[i]);
        }
        return sources;
    }

    /// <summary>
    /// Fill in <paramref name="positions"/> of one line. Worked out in the frame of the line, where x
    /// runs along it, so that turned lines and vertical columns are measured like any other.
    /// </summary>
    private static void PlaceLine(
        IReadOnlyList<Letter> letters, List<int> letterOf, PdfRectangle?[] positions, int start, int end)
    {
        double bottom = double.MaxValue, top = double.MinValue;
        for (int i = start; i < end; i++)
        {
            if (letterOf[i] < 0)
                continue;
            var box = LetterBox(letters, letterOf[i]);
            bottom = Math.Min(bottom, box.Bottom);
            top = Math.Max(top, box.Top);
        }

        for (int i = start, next; i < end; i = next)
        {
            next = i + 1;
            if (letterOf[i] < 0)
            {
                if (GapAround(letters, letterOf, i, start, end) is { } gap)
                    positions[i] = ToPage(letters[letterOf[i - 1]], gap.Left, gap.Right, bottom, top);
                continue;
            }

            while (next < end && letterOf[next] == letterOf[i]) next++;
            var letter = letters[letterOf[i]];
            var box = LetterBox(letters, letterOf[i]);
            var width = box.Width / (next - i);
            var fromRight = TextSelectionEngine.ContainsStrongRtl(letter.Value);
            for (int part = 0; part < next - i; part++)
            {
                var left = box.Left + width * (fromRight ? next - i - 1 - part : part);
                positions[i + part] = ToPage(letter, left, left + width, bottom, top);
            }
        }
    }

    /// <summary>The blank that a space put in at <paramref name="i"/> stands for; null when the letters leave none.</summary>
    private static (double Left, double Right)? GapAround(
        IReadOnlyList<Letter> letters, List<int> letterOf, int i, int start, int end)
    {
        if (i == start || i + 1 >= end || letterOf[i - 1] < 0 || letterOf[i + 1] < 0)
            return null;
        var before = LetterBox(letters, letterOf[i - 1]);
        var after = LetterBox(letters, letterOf[i + 1]);
        if (after.Left > before.Right) return (before.Right, after.Left);
        if (before.Left > after.Right) return (after.Right, before.Left); // right to left
        return null;
    }

    /// <summary>A letter's box in the frame of its line, with a real width where the font gives none (#833).</summary>
    private static PdfRectangle LetterBox(IReadOnlyList<Letter> letters, int index)
    {
        var letter = letters[index];
        return (letter.IsVerticalWriting || TextSelectionEngine.IsTurned(letter)
            ? TextSelectionEngine.Frame(letter)
            : TextSelectionEngine.EffectiveHighlightRect(letters, index)).Normalize();
    }

    /// <summary>The way back from <see cref="TextSelectionEngine.Frame"/>: a box around the turned one.</summary>
    private static PdfRectangle ToPage(Letter letter, double left, double right, double bottom, double top)
    {
        if (letter.IsVerticalWriting)
            return new PdfRectangle(bottom, -right, top, -left);
        if (!TextSelectionEngine.IsTurned(letter))
            return new PdfRectangle(left, bottom, right, top);

        var angle = -letter.BaselineAngle;
        var (x1, y1) = TextSelectionEngine.IntoLineFrame(angle, left, bottom);
        var (x2, y2) = TextSelectionEngine.IntoLineFrame(angle, right, bottom);
        var (x3, y3) = TextSelectionEngine.IntoLineFrame(angle, left, top);
        var (x4, y4) = TextSelectionEngine.IntoLineFrame(angle, right, top);
        return new PdfRectangle(
            Math.Min(Math.Min(x1, x2), Math.Min(x3, x4)), Math.Min(Math.Min(y1, y2), Math.Min(y3, y4)),
            Math.Max(Math.Max(x1, x2), Math.Max(x3, x4)), Math.Max(Math.Max(y1, y2), Math.Max(y3, y4)));
    }
}
