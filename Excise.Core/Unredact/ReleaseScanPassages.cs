using System;
using System.Collections.Generic;
using System.Linq;
using Excise.Core.Primitives;
using Excise.Core.Text;

namespace Excise.Core.Redaction.Recovery;

/// <summary>
/// Long hidden passages on a scan: blacked-out paragraphs, or a whole page with little but its header left. Few words
/// around them match, because the edges of a box and stamps are read as words of their own.
/// </summary>
internal sealed partial class ReleaseScan
{
    /// <summary>A missing passage of this many words is no accident of reading.</summary>
    internal const int LongPassage = 8;

    /// <summary>A missing passage of this many words is reported when the words on one side of it match.</summary>
    private const int ShortPassage = 4;

    /// <summary>So many of them need four letters, because drawings are read as rows of single letters and numbers.</summary>
    private const int FewestLongWords = 3;

    /// <summary>So many words read from box edges and specks may stand between two hidden ones.</summary>
    private const int MostStrayWords = 3;

    private const double SmallestHiddenShare = 0.75;

    /// <summary>With this share of its longer words elsewhere on the page, a passage was moved, as stamps are.</summary>
    private const double MovedShare = 0.5;

    internal const string Unplaced = "a long passage of the other release is missing here and could not be placed";

    /// <summary>Reports the long passages and returns their words, which need no other look.</summary>
    private HashSet<int> FindPassages(int pageNumber, int otherNumber, List<string> doubts, List<Word> onlyHere)
    {
        var found = new HashSet<int>();
        for (var start = 0; start < _words.Count; start++)
        {
            if (!IsHidden(start)) continue;
            var end = EndOfPassage(start);
            var words = Enumerable.Range(start, end - start + 1).ToList();
            start = end;
            var hidden = words.Count(IsHidden);
            var before = HasSameWords(words[0] - 1, -1);
            var after = HasSameWords(end + 1, 1);
            var isShort = hidden >= ShortPassage && (before || after) && LongWords(words).Count >= FewestLongWords;
            if (hidden < LongPassage && !isShort || IsMoved(words, onlyHere)) continue;
            if (hidden < words.Count * SmallestHiddenShare)
            {
                if (hidden >= LongPassage) NotCompared = Unplaced;
                continue;
            }

            found.UnionWith(words);
            foreach (var line in Lines(words.Where(index => _states[index] != State.Ignored)))
            {
                var text = string.Join(' ', line.Select(index => _words[index].Text));
                if (!HasWord(text) || line.Count > 1 && IsMoved(line, onlyHere)) continue;
                Findings.Add(new OtherReleaseText(
                    pageNumber, Union(line.ConvertAll(index => _places[index])), text, otherNumber,
                    line.Any(index => _states[index] == State.Marked) ? HiddenPlace.Mark : HiddenPlace.Gap,
                    before && after ? doubts : [.. doubts, "too few words around it match"]));
            }
        }
        return found;
    }

    /// <summary>The last hidden word before the text that both pages show goes on.</summary>
    private int EndOfPassage(int start)
    {
        var end = start;
        for (var next = start + 1; next < _words.Count && next - end <= MostStrayWords + 1; next++)
        {
            if (IsHidden(next)) end = next;
            // One word alone can be the same by accident, such as "a" or "I".
            else if (_states[next] == State.Same && _states[next - 1] == State.Same) break;
        }
        return end;
    }

    private bool IsMoved(List<int> passage, List<Word> onlyHere)
    {
        var words = LongWords(passage);
        return words.Count(text => onlyHere.Any(word => IsSimilar(text, word.Text))) >= Math.Max(1, words.Count * MovedShare);
    }

    private List<string> LongWords(List<int> passage) =>
        passage.Select(index => _words[index].Text).Where(text => LettersOf(text).Length >= 4).ToList();

    /// <summary>The words line by line, from left to right.</summary>
    private List<List<int>> Lines(IEnumerable<int> words)
    {
        var lines = new List<List<int>>();
        foreach (var index in words)
        {
            var line = lines.Find(line => IsBeside(_places[line[^1]], _places[index]));
            if (line == null) lines.Add([index]);
            else line.Add(index);
        }
        foreach (var line in lines) line.Sort((a, b) => _places[a].Left.CompareTo(_places[b].Left));
        return lines;
    }
}
