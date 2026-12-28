using System.Collections.Generic;
using Excise.Core.Content;

namespace Excise.Core.Redaction;

/// <summary>
/// A text object of a content stream, as a closed index range of its operators: a <c>BT…ET</c>
/// block, or one text-showing operator outside every block.
/// </summary>
internal sealed class TextObjectRange
{
    public required int BtIndex { get; init; }
    public required int EtIndex { get; init; }

    /// <summary>
    /// True when the block was closed by end-of-content rather than by an
    /// <c>ET</c> operator (#1039). The block's operators are copied
    /// unchanged either way, but a reconstructed block appended after this
    /// one must be preceded by an explicit <c>ET</c> — text objects cannot
    /// nest (§9.4), and emitting <c>BT</c> while one is still open would
    /// leave the output less valid than the input.
    /// </summary>
    public bool ImplicitEnd { get; init; }

    /// <summary>
    /// #2166: one text-showing operator outside every <c>BT…ET</c>. It is
    /// only ever split in place: a reconstructed <c>BT…ET</c> here would reset
    /// the text matrix that later operators outside a text object draw from,
    /// moving text nobody asked to move. A removal the split refuses is left
    /// in place and reported by verification as still present. <c>'</c> and
    /// <c>"</c> split as their §9.4.3 equivalent sequence (#2249).
    /// </summary>
    public bool Orphan { get; init; }

    /// <summary>The text blocks of <paramref name="ops"/>, in stream order. They never overlap.</summary>
    public static List<TextObjectRange> FindAll(IReadOnlyList<ContentOperator> ops)
    {
        var blocks = new List<TextObjectRange>();
        int? openBt = null;
        for (int i = 0; i < ops.Count; i++)
        {
            if (ops[i].Name == "BT")
            {
                // #2166: a BT while one is still open. Text objects cannot nest
                // (§9.4); the walker treats the second BT as a fresh text object,
                // so its letters still describe the first one's glyphs. Recording
                // no block for the first object copied its text through verbatim:
                // located, boxed, never removed. Close it here as an implicit end.
                if (openBt.HasValue && openBt.Value < i - 1)
                    blocks.Add(new TextObjectRange { BtIndex = openBt.Value, EtIndex = i - 1, ImplicitEnd = true });
                openBt = i;
            }
            else if (!openBt.HasValue && ops[i].Category == OperatorCategory.TextShowing)
            {
                // #2166: a text-showing operator outside every BT…ET (none yet,
                // or after ET). Readers draw it and extract it, so it must be
                // judged like any other; see TextObjectRange.Orphan for what may be done to it.
                blocks.Add(new TextObjectRange { BtIndex = i, EtIndex = i, Orphan = true });
            }
            else if (ops[i].Name == "ET" && openBt.HasValue)
            {
                blocks.Add(new TextObjectRange { BtIndex = openBt.Value, EtIndex = i });
                openBt = null;
            }
        }

        // #1039: a BT that is never closed used to record NO block at all, so
        // every glyph it drew was invisible to reconstruction — the match was
        // found, removal did nothing, and the resulting stall handed the page
        // to the whole-operator fallback, which destroyed the line (#1038).
        // Every real viewer treats end-of-content as an implicit ET (§9.4), so
        // the last operator closes the block here too.
        if (openBt.HasValue && openBt.Value < ops.Count - 1)
            blocks.Add(new TextObjectRange
            {
                BtIndex = openBt.Value,
                EtIndex = ops.Count - 1,
                ImplicitEnd = true,
            });

        return blocks;
    }
}
