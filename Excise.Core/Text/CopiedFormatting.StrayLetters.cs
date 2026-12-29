using Excise.Core.Graphics;

namespace Excise.Core.Text;

/// <summary>
/// Letters that a page draws after the line they start (#2928). InDesign can set a first letter on its own, outside the
/// tags. Upright text is read by where it stands, but turned text, such as a wide table on an upright page, in the order
/// it is drawn. Search and redaction read the page without this.
/// </summary>
internal static partial class CopiedFormatting
{
    /// <summary>Puts untagged letters of turned text before the tagged word that they touch.</summary>
    private static CopiedPart WithStrayLettersInPlace(CopiedPart part)
    {
        var letters = part.Letters;
        var strays = StrayRuns(letters);
        if (strays.Count == 0) return part;
        var starts = Enumerable.Range(0, letters.Count).Where(i => letters[i].MarkedContentId != null && LetterGeometry.IsTurned(letters[i])
            && !string.IsNullOrWhiteSpace(letters[i].Value) && (i == 0 || !Touches(letters[i - 1], letters[i]))).Select(i => letters[i]).ToList();

        var ordered = letters.ToList();
        var owners = Match(part.Text, letters);
        var text = part.Text.Select((c, i) => (Character: c, Owner: owners[i])).ToList();
        foreach (var stray in strays)
        {
            if (starts.Find(start => Touches(stray[^1], start)) is not { } word) continue;
            var from = text.FindIndex(c => c.Owner == stray[0]);
            var to = text.FindLastIndex(c => c.Owner == stray[^1]);
            if (from < 0 || to < from || !text.Exists(c => c.Owner == word)) continue;
            var moved = text.GetRange(from, to - from + 1);
            text.RemoveRange(from, moved.Count);
            // Only one of the breaks around it is left.
            if (from < text.Count && char.IsWhiteSpace(text[from].Character) && (from == 0 || char.IsWhiteSpace(text[from - 1].Character))) text.RemoveAt(from);
            text.InsertRange(text.FindIndex(c => c.Owner == word), moved);
            ordered.RemoveAll(stray.Contains);
            ordered.InsertRange(ordered.IndexOf(word), stray);
        }
        return part with { Text = string.Concat(text.Select(c => c.Character)), Letters = ordered };
    }

    /// <summary>Untagged letters of turned text that touch neither the letter before them nor the one after.</summary>
    private static List<List<Letter>> StrayRuns(IReadOnlyList<Letter> letters)
    {
        var runs = new List<List<Letter>>();
        for (var i = 0; i < letters.Count; i++)
        {
            if (!IsStray(letters[i])) continue;
            var start = i;
            while (i + 1 < letters.Count && IsStray(letters[i + 1]) && Touches(letters[i], letters[i + 1])) i++;
            if ((start == 0 || !Touches(letters[start - 1], letters[start])) && (i + 1 == letters.Count || !Touches(letters[i], letters[i + 1])))
                runs.Add(letters.Skip(start).Take(i - start + 1).ToList());
        }
        return runs;

        static bool IsStray(Letter letter) =>
            letter.MarkedContentId == null && LetterGeometry.IsTurned(letter) && !string.IsNullOrWhiteSpace(letter.Value);
    }

    /// <summary>Whether a letter goes on right after another on the same line, as inside a word.</summary>
    private static bool Touches(Letter letter, Letter next)
    {
        if (LetterGeometry.DirectionChanges(letter, next)) return false;
        var ((box, baseline), (nextBox, nextBaseline)) = (LetterGeometry.LineFrame(letter), LetterGeometry.LineFrame(next));
        var em = LetterGeometry.DrawnEm(letter);
        return Math.Abs(baseline - nextBaseline) < 0.1 * em && Math.Abs(nextBox.Left - box.Right) < 0.15 * em;
    }
}
