using System;
using System.Collections.Generic;
using System.Linq;
using Excise.Core.Content;
using Excise.Core.Document;
using Excise.Core.Graphics;
using Excise.Core.Primitives;
using Excise.Core.Text;

namespace Excise.Core.Redaction;

/// <summary>
/// Writes the text blocks of a content stream without the glyphs a <see cref="GlyphSelection"/>
/// removes. Each operator that loses glyphs is edited in place where that is safe, and rebuilt
/// after its block where it is not; a <see cref="TextPen"/> keeps the runs around it in place.
/// </summary>
internal sealed class TextObjectWriter
{
    private readonly IReadOnlyList<ContentOperator> _operations;
    private readonly GlyphSelection _selection;
    private readonly WidthClosureLedger? _ledger;
    private readonly TextSegmenter _textSegmenter;
    private readonly OperationReconstructor _reconstructor;
    private readonly bool _blankInPlace;
    private readonly List<ContentOperator> _output;
    private readonly ICollection<string> _notes;
    /// <summary>What stands in the output for each text object that lost all its text.</summary>
    private readonly HashSet<ContentOperator> _emptied = new(ReferenceEqualityComparer.Instance);
    /// <summary>The line of each show in the output that is on a line which lost text.</summary>
    private readonly Dictionary<ContentOperator, object> _shownOn = new(ReferenceEqualityComparer.Instance);
    /// <summary>The text matrices in the output that moved text to close a gap.</summary>
    private readonly HashSet<ContentOperator> _moved = new(ReferenceEqualityComparer.Instance);

    /// <summary>#1689: <see cref="RedactionOptions.EvenOutLetterShifts"/>.</summary>
    public bool EvenOutLetterShifts { get; init; }

    /// <param name="operations">The content stream's operators.</param>
    /// <param name="selection">The glyphs to remove from them.</param>
    /// <param name="ledger">Where text moves when a width policy closes gaps; null keeps the layout.</param>
    /// <param name="textSegmenter">Finds the runs of a rebuilt operator that stay.</param>
    /// <param name="reconstructor">Writes those runs.</param>
    /// <param name="blankInPlace">See <see cref="GlyphRemover.BlankInPlace"/>.</param>
    /// <param name="output">Gets the operators written.</param>
    /// <param name="notes">Gets a row for each line that could not be moved cleanly.</param>
    public TextObjectWriter(
        IReadOnlyList<ContentOperator> operations,
        GlyphSelection selection,
        WidthClosureLedger? ledger,
        TextSegmenter textSegmenter,
        OperationReconstructor reconstructor,
        bool blankInPlace,
        List<ContentOperator> output,
        ICollection<string> notes)
    {
        _operations = operations;
        _selection = selection;
        _ledger = ledger;
        _textSegmenter = textSegmenter;
        _reconstructor = reconstructor;
        _blankInPlace = blankInPlace;
        _output = output;
        _notes = notes;
    }

    /// <summary>After the last operator: take out what is left around text objects that lost all their text.</summary>
    public void Finish()
    {
        CutText.RemoveEmptyGroups(_output, _emptied);
        CutText.JoinOffsets(_output, _moved);
        CutText.EvenOut(_output, _shownOn);
    }

    /// <summary>Write the operator at <paramref name="index"/>, which is outside every text block.</summary>
    public void WriteOutside(int index) => _output.Add(WithNewWordSpacing(index));

    /// <summary>Write <paramref name="block"/> without its removed glyphs.</summary>
    public void Write(TextObjectRange block)
    {
        if (block.Orphan)
        {
            WriteOrphan(block.BtIndex);
            return;
        }

        // Keep the original block minus intersecting text. Even when every text
        // op was removed, its Tf/Tc/Tw/Tz state operators must survive: text
        // state persists across BT/ET and later blocks may inherit it (#942).
        // Positions are different: those of the removed text go with it.
        var toRebuild = new List<GlyphRemoval>();
        var pen = new TextPen(_ledger, _output, _notes, _moved);
        for (int idx = block.BtIndex; idx <= block.EtIndex; idx++)
        {
            var op = _operations[idx];
            if (TextPen.Positions(op))
                pen.Position(op);
            else if (_selection.At(idx) is { } removal)
            {
                if (EditedInPlace(block, removal) is { } edited)
                    {
                    pen.Show(idx, op, edited, cut: true);
                    NoteLine(op, pen);
                }
                else
                {
                    // #758: a removed text-op's pen advance (and, for '/",
                    // its line-move/spacing side effects) must still be
                    // consumed, or every later run in this block that relies
                    // on the accumulated §9.4.4 pen position collapses back
                    // to the last explicit positioning operator. Emits ONLY
                    // geometry/state operators — never text.
                    pen.Skip(idx, op, PenPositionMattersAfter(block, idx));
                    toRebuild.Add(removal);
                }
            }
            else if (op.Category == OperatorCategory.TextShowing)
            {
                pen.Show(idx, op, [op]);
                NoteLine(op, pen);
            }
            else if (op.Name == "ET")
            {
                pen.End();
                var standIn = new ContentOperator("BT");
                if (pen.TryRemoveBlock(standIn)) _emptied.Add(standIn);
                else _output.Add(op);
            }
            else
                _output.Add(WithNewWordSpacing(idx));
        }

        if (block.ImplicitEnd) pen.End();

        if (toRebuild.Count == 0) return;

        // #1039: the source block ran to end-of-content with no ET. Close it
        // before appending the reconstruction — text objects cannot nest
        // (§9.4), so emitting BT with one still open would make the output
        // less valid than the input we were handed.
        if (block.ImplicitEnd)
            _output.Add(ContentOperator.EndText());

        foreach (var removal in toRebuild)
            _output.AddRange(Rebuilt(removal));
    }

    /// <summary>
    /// A show outside every text object is split in place. One that can't be split goes whole, with the
    /// text beside the match, and only what it did to the pen stays (#2943); see <see cref="TextObjectRange.Orphan"/>.
    /// </summary>
    private void WriteOrphan(int index)
    {
        var orphan = _operations[index];
        if (_selection.At(index) is not { } removal)
        {
            _output.Add(orphan);
            return;
        }

        var adjustment = _ledger?.RunAdjustment(index);
        if (OperandGlyphSplitter.TrySplit(orphan, removal.ToRemove, adjustment) is { } split)
            _output.Add(split);
        // #2249: written out as T* (Tw Tc) + split Tj, which is exact (§9.4.3).
        else if (OperandGlyphSplitter.TrySplitQuote(orphan, removal.ToRemove, adjustment) is { } splitQuote)
            _output.AddRange(splitQuote);
        else
            // Under a policy that closes gaps the advance isn't replayed: it would state the removed width.
            new TextPen(null, _output, _notes, _moved).Skip(index, orphan, advanceMatters: _ledger == null);
    }

    /// <summary>
    /// The operators that take the place of <paramref name="removal"/>'s, with its glyphs cut out
    /// of its own operand; null when that is not safe and the operator has to be rebuilt.
    /// </summary>
    private IReadOnlyList<ContentOperator>? EditedInPlace(TextObjectRange block, GlyphRemoval removal)
    {
        // A malformed (implicitly-ended, no ET) block goes to reconstruction,
        // which REPAIRS it (§9.4 forbids an unterminated BT); the split keeps
        // operators in place and would leave the input's invalidity intact.
        if (!block.ImplicitEnd)
        {
            // #1091: operand-level TJ-split — the PRIMARY removal path. It
            // byte-splices the matched glyphs out of the operator's own operand
            // and replaces each removed run with ONE advance adjustment (#1045),
            // WITHOUT touching the operator's place in the stream, its BT/ET, or
            // its Tf state. Restructuring — where every known collateral defect
            // lives (#1038's 5-36% loss, #1039, Pitfall 2) — is confined to the
            // reported fallback. Correct for Type0/CID via the #1092 byte
            // offset. Returns null (falls back) where it can't safely split.
            if (OperandGlyphSplitter.TrySplit(
                    removal.Op, removal.ToRemove, _ledger?.RunAdjustment(removal.Index)) is { } split)
                return new[] { split };

            // #2249: a ' or " splits as T* (with " its Tw/Tc first) plus a split
            // Tj. Not under a width-closing ledger: its pen bookkeeping (TextPen.Show)
            // positions a quote from its source operand, so there the
            // reconstruction, with its compensation, keeps doing it.
            if (_ledger == null
                && OperandGlyphSplitter.TrySplitQuote(removal.Op, removal.ToRemove) is { } splitQuote)
                return splitQuote;
        }

        // #1044 SPIKE (now secondary to the split): blank the matched codes
        // in place. Refused (null) for anything where a decoded index is not
        // a byte offset; see GlyphBlanker. Blanking keeps the advance, so it
        // never runs under a width-closing ledger.
        if (_blankInPlace && _ledger == null
            && GlyphBlanker.TryBlank(removal.Op, removal.ToRemove) is { } blanked)
            return new[] { blanked };

        return null;
    }

    /// <summary>
    /// True when some Tj/TJ after <paramref name="removedIndex"/> in the
    /// block still depends on the accumulated pen position — i.e. appears
    /// before any operator that resets the pen from the line matrix
    /// (Td/TD/Tm/T*, or the implicit T* of '/").
    /// </summary>
    private bool PenPositionMattersAfter(TextObjectRange block, int removedIndex)
    {
        for (int i = removedIndex + 1; i <= block.EtIndex; i++)
        {
            var op = _operations[i];
            if (op.Name == "Tj" || op.Name == "TJ") return true;
            if (op.Category == OperatorCategory.TextPositioning) return false;
            if (op.Name == "'" || op.Name == "\"") return false;
        }
        return false;
    }

    /// <summary>
    /// <paramref name="removal"/>'s kept runs as text blocks of their own, drawn in the text state
    /// the parser stamped on the operator. Empty when nothing of it stays.
    /// </summary>
    private List<ContentOperator> Rebuilt(GlyphRemoval removal)
    {
        var bounds = GlyphRemover.BoundsOf(removal.Matches.Select(m => m.Letter).ToList());
        var segments = _textSegmenter.BuildSegments(
            removal.Text, bounds, removal.Matches, _selection.Areas, _selection.Strategy);

        if (segments.Count == 0) return []; // entire op fully redacted

        // #942: the EFFECTIVE size, not the Tf operand. Producers routinely
        // write `/F1 1 Tf` and carry the real scale in Tm (the W-9's fonts
        // are all size 1 by Tf, 7-12 by matrix). The stamped FontSize is the
        // Tf operand, so reconstructing with it drew kept text at 1pt — the
        // matched letters' transformed glyph heights are the ground truth
        // for what size this run actually renders at; 0 means none, and the
        // reconstructor falls back to the stamped size.
        var effectiveSize = MedianGlyphHeight(removal.Matches);
        return _reconstructor.ReconstructWithPositioning(
            segments, ReconstructionContext(removal.Op.TextState, removal.Index),
            removal.Op.GraphicsTransform, removal.Op.TextTransform, effectiveSize > 0.01 ? effectiveSize : 0);
    }

    /// <summary>
    /// The text state the parser stamped on the source operator (#1830). A
    /// synthetic operator carries none, so no text-state operator is emitted and
    /// the rebuilt run draws under the ambient state.
    /// </summary>
    private OperationReconstructor.Context ReconstructionContext(
        ContentStreamWalker.TextStateSnapshot? s, int index) =>
        s is null
            ? new() { FontName = "", FontSize = 0, Shift = _ledger == null ? null : _ledger.ShiftAt }
            : new()
            {
                FontName = s.FontName,
                FontExtGState = s.FontExtGState,
                FontSize = s.FontSize,
                CharacterSpacing = s.CharSpacing,
                // #1752: a re-justified line's rebuilt runs use its new spacing,
                // never restate the old one.
                WordSpacing = _ledger?.WordSpacingFor(index) ?? s.WordSpacing,
                HorizontalScaling = s.HorizontalScaling,
                TextRenderingMode = s.TextRenderMode,
                TextRise = s.TextRise,
                TextLeading = s.TextLeading,
                Shift = _ledger == null ? null : _ledger.ShiftAt,   // #1751
            };

    /// <summary>
    /// The run's effective rendered size, from the transformed glyph geometry.
    /// Median, so one clipped or superscripted glyph cannot skew the run.
    /// </summary>
    private static double MedianGlyphHeight(List<LetterMatch> matches)
    {
        var heights = matches.Select(m => m.Letter.GlyphRectangle.Normalize().Height)
                             .Where(h => h > 0)
                             .OrderBy(h => h)
                             .ToList();
        return heights.Count == 0 ? 0 : heights[heights.Count / 2];
    }

    /// <summary>Remember the show just written, if its line lost text and is to be evened out.</summary>
    private void NoteLine(ContentOperator source, TextPen pen)
    {
        if (EvenOutLetterShifts && pen.LastShow is { } show && _ledger?.LineThatLostText(source) is { } line)
            _shownOn[show] = line;
    }

    /// <summary>The operator at <paramref name="index"/>; #1752: a Tw the ledger rewrote to re-justify its line.</summary>
    private ContentOperator WithNewWordSpacing(int index) =>
        _ledger?.RewrittenWordSpacing(index) is double value
            ? new ContentOperator("Tw", new PdfObject[] { new PdfReal(value) })
            : _operations[index];
}
