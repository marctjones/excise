using Excise.Content.Text;
using Excise.Content.Text.Search;
using Excise.Core.Document;
using Excise.Objects.Primitives;
using Excise.Redaction.Glyphs;

namespace Excise.Redaction.Matching;

/// <summary>One match as a person counts it: every overprinted copy of a word, or a whole field or comment.</summary>
internal sealed record TextOccurrence(List<Letter> Letters, List<List<Letter>> Lines, InteractiveOwner? Owner)
{
    /// <summary>The middle of its first line.</summary>
    public (double X, double Y) Centre => RedactionBoxes.CentreOf(Lines[0]);
}

/// <summary>
/// Finds the matches of a term on a page as a person counts them. The review before a redaction, the matches it
/// keeps and the check after it all count this way.
/// </summary>
internal static class TextOccurrences
{
    /// <summary>The page's matches as a person counts them, in the order the page is read.</summary>
    internal static List<TextOccurrence> On(
        PdfPage page, IReadOnlyList<Letter> letters, string term, RedactionOptions options)
    {
        var searched = options.IncludeHiddenLayers
            ? letters
            : letters.Where(l => !l.IsInHiddenOptionalContent).ToList();
        var matches = new PageTermSearch(searched).FindMatches(options.QueryFor(term));
        var occurrences = new List<TextOccurrence>(matches.Count);
        if (matches.Count == 0) return occurrences;

        var position = new Dictionary<Letter, int>(ReferenceEqualityComparer.Instance);
        for (var i = 0; i < searched.Count; i++) position[searched[i]] = i;
        var ownerOf = new InteractiveOwners(page, term, options);
        foreach (var (matched, lines) in matches.OrderBy(m => position[m.Letters[0]]))
        {
            var owner = ownerOf.Of(matched);
            var same = owner != null
                ? occurrences.Find(o => o.Owner != null && o.Owner.Keys[0].Equals(owner.Keys[0]))
                : occurrences.Find(o => o.Owner == null && MatchPlace.Near(o.Centre, RedactionBoxes.CentreOf(lines[0]), MatchPlace.OverprintTolerance)
                                        && o.Lines.Count == lines.Count);
            if (same == null)
            {
                occurrences.Add(new TextOccurrence([.. matched], [.. lines], owner));
                continue;
            }
            same.Letters.AddRange(matched);
            if (owner != null) same.Lines.AddRange(lines);
        }
        return occurrences;
    }
}
