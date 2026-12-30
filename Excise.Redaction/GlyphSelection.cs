using System.Collections.Generic;
using System.Linq;
using Excise.Core.Content;
using Excise.Core.Document;
using Excise.Core.Graphics;
using Excise.Core.Text;

namespace Excise.Core.Redaction;

/// <summary>
/// A text-showing operator with glyphs to remove: where it is in the stream, the letters it
/// draws in its own glyph order, and which of them go.
/// </summary>
internal sealed record GlyphRemoval(
    int Index, ContentOperator Op, string Text, List<LetterMatch> Matches, List<LetterMatch> ToRemove);

/// <summary>
/// Which glyphs of a content stream a redaction removes. It is decided for the whole stream
/// before any operator is rewritten: a width-closing policy needs the whole page's removals
/// to know how far each line's remaining runs move (#1751).
/// </summary>
internal sealed class GlyphSelection
{
    private readonly LetterFinder _letterFinder;
    private readonly LetterFinder.PageText _pageText;
    private readonly List<GlyphRemoval> _removals = new();
    private readonly Dictionary<int, GlyphRemoval> _byIndex = new();

    /// <param name="operations">The content stream's operators.</param>
    /// <param name="blocks">Its text blocks.</param>
    /// <param name="letters">The page's letters.</param>
    /// <param name="areas">The areas to redact, in content-stream coordinates.</param>
    /// <param name="strategy">Which overlap rule decides glyph removal.</param>
    /// <param name="letterFinder">Finds the letters an operator draws.</param>
    public GlyphSelection(
        IReadOnlyList<ContentOperator> operations,
        IReadOnlyList<TextObjectRange> blocks,
        IReadOnlyList<Letter> letters,
        IReadOnlyList<GlyphArea> areas,
        GlyphRemovalStrategy strategy,
        LetterFinder letterFinder)
    {
        Areas = areas;
        Strategy = strategy;
        _letterFinder = letterFinder;
        _pageText = new LetterFinder.PageText(letters);
        foreach (var block in blocks)
            Select(operations, block);
    }

    public IReadOnlyList<GlyphArea> Areas { get; }

    public GlyphRemovalStrategy Strategy { get; }

    /// <summary>Every operator that loses glyphs, in stream order.</summary>
    public IReadOnlyList<GlyphRemoval> Removals => _removals;

    /// <summary>What the operator at <paramref name="index"/> loses, or null when it loses nothing.</summary>
    public GlyphRemoval? At(int index) => _byIndex.GetValueOrDefault(index);

    /// <summary>The page letters <paramref name="op"/> draws, one match per character.</summary>
    public List<LetterMatch> MatchesOf(ContentOperator op) =>
        _letterFinder.FindOperationLetters(TextOf(op), _pageText, op.BoundingBox);

    private static string TextOf(ContentOperator op) => op.TextContent ?? op.RawTextOperand ?? "";

    /// <summary>
    /// Classify each text-showing operator in the block: its letters intersect
    /// a redaction area (→ a <see cref="GlyphRemoval"/>) or they don't (→ kept as-is).
    /// </summary>
    private void Select(IReadOnlyList<ContentOperator> operations, TextObjectRange block)
    {
        for (int idx = block.BtIndex; idx <= block.EtIndex; idx++)
        {
            var op = operations[idx];
            if (op.Category != OperatorCategory.TextShowing)
                continue;

            var matches = MatchesOf(op);
            var matchesToRemove = matches
                .Where(m => Areas.Any(area => Strategy.Selects(m.Letter, area)))
                .ToList();
            if (matchesToRemove.Count == 0) continue;

            var removal = new GlyphRemoval(idx, op, TextOf(op), matches, matchesToRemove);
            _removals.Add(removal);
            _byIndex.Add(idx, removal);
        }
    }
}
