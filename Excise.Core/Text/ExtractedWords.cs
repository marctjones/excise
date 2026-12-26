using Excise.Core.Graphics;

namespace Excise.Core.Text;

/// <summary>
/// Words from a letter run: sequences of letters separated by whitespace,
/// a line break, or a large gap. Extraction of the page walk stays on
/// <see cref="TextExtractor"/>; this owner groups the letters that walk produced.
/// </summary>
internal static class ExtractedWords
{
    internal static IReadOnlyList<Word> Build(IReadOnlyList<Letter> letters)
    {
        if (letters.Count == 0)
            return Array.Empty<Word>();

        // #1047: a stack of overprinted copies of one glyph (faux bold) is one
        // letter of the word, so "Test" stamped three times per glyph reads
        // "Test", as MuPDF reads it, and search finds it. The page's letters
        // keep every stamp; only the words read the stack once.
        letters = OverprintedGlyphs.Representatives(letters);

        var words = new List<Word>();
        var currentWordLetters = new List<Letter>();

        // Threshold for word separation (in points)
        // Typical space width is ~3-4 points at 12pt font
        const double wordGapThreshold = 3.0;
        const double lineGapThreshold = 5.0;

        Letter? prevLetter = null;

        for (var index = 0; index < letters.Count; index++)
        {
            var letter = letters[index];
            bool startNewWord = false;

            if (prevLetter != null)
            {
                // #2008: measured in the frame of the line each glyph is written
                // along. An upright glyph's frame is its user-space box and
                // baseline, unchanged; a line a matrix turns would otherwise
                // break between every glyph, its baseline running along y.
                var (prevBox, prevBaseline) = TextSelectionEngine.LineFrame(prevLetter);
                var (box, baseline) = TextSelectionEngine.LineFrame(letter);

                // Check for line break
                var yDiff = Math.Abs(baseline - prevBaseline);
                if (TextSelectionEngine.DirectionChanges(prevLetter, letter) || yDiff > lineGapThreshold)
                {
                    startNewWord = true;
                }
                else
                {
                    // Check for horizontal gap
                    var gap = box.Left - prevBox.Right;
                    if (gap > wordGapThreshold || TextSelectionEngine.IsRightToLeftWordGap(letters, index))
                    {
                        startNewWord = true;
                    }
                }
            }

            // Check if letter is whitespace
            if (letter.Value.Length == 1 && char.IsWhiteSpace(letter.Value[0]))
            {
                // Don't add whitespace to words, but end current word
                if (currentWordLetters.Count > 0)
                {
                    words.Add(new Word(currentWordLetters.ToArray()));
                    currentWordLetters.Clear();
                }
                prevLetter = letter;
                continue;
            }

            if (startNewWord && currentWordLetters.Count > 0)
            {
                words.Add(new Word(currentWordLetters.ToArray()));
                currentWordLetters.Clear();
            }

            currentWordLetters.Add(letter);
            prevLetter = letter;
        }

        // Don't forget the last word
        if (currentWordLetters.Count > 0)
        {
            words.Add(new Word(currentWordLetters.ToArray()));
        }

        return words;
    }
}
