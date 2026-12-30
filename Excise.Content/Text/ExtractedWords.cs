using System;
using System.Collections.Generic;
using System.Linq;
using Excise.Core.Graphics;

namespace Excise.Core.Text;

/// <summary>
/// Words from a letter run: letters up to a blank, a change of line, or a gap that <see cref="WordSpaces"/> reads as a
/// word space. Extraction of the page walk stays on <see cref="TextExtractor"/>; this owner groups the letters that
/// walk produced.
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
        return Group(letters, WordSpaces.WordStarts(letters));
    }

    /// <summary>The words of <paramref name="letters"/>, each up to a blank or to a letter that starts one.</summary>
    internal static IReadOnlyList<Word> Group(IReadOnlyList<Letter> letters, bool[] startsWord)
    {
        var words = new List<Word>();
        var word = new List<Letter>();
        for (var i = 0; i < letters.Count; i++)
        {
            var isBlank = letters[i].Value.Length == 1 && char.IsWhiteSpace(letters[i].Value[0]);
            if (word.Count > 0 && (isBlank || startsWord[i]))
            {
                words.Add(new Word(word.ToArray()));
                word.Clear();
            }
            if (!isBlank) word.Add(letters[i]);
        }
        if (word.Count > 0) words.Add(new Word(word.ToArray()));
        return words;
    }
}
