using System;
using System.Collections.Generic;
using System.Linq;
using Excise.Core.Content;
using Excise.Core.Graphics;
using Excise.Core.Primitives;

namespace Excise.Core.Redaction;

/// <summary>
/// #1751 — writes the positioning and text-showing operators of one text object, keeping every
/// run where it belongs: where it was, or under a width-closing policy where the
/// <see cref="WidthClosureLedger"/> puts it. It tracks the page-space shift the line matrix
/// carries (<see cref="_lineShift"/>), the shift the pen chain carries (<see cref="_chain"/>),
/// and the positioning operators in the output that the next show starts from, if no show has
/// run since them.
/// </summary>
/// <remarks>
/// A shift is realised by REWRITING that positioning operator into an
/// absolute <c>Tm</c> at the shifted place, never by a correction after
/// it: a <c>[W] TJ</c> behind an untouched <c>Td</c> would leave the file
/// stating the removed width twice over, once in each operand. An
/// absolute <c>Tm</c> states only where the text now is. A relative
/// <c>Td</c> later in the block inherits the line shift, so the first show
/// after it is rewritten back to its original place the same way.
/// </remarks>
internal sealed class TextPen
{
    private readonly WidthClosureLedger? _ledger;
    private readonly List<ContentOperator> _output;
    private readonly ICollection<string> _notes;

    private double _lineShift;
    private double _chain;
    // Positioning operators (and the BT) in the output since the last show,
    // with their original operators.
    private readonly List<(int At, ContentOperator Op)> _pending = new();

    // The operators written since the last kept run, and whether text was removed among them.
    private int _gapStart;
    private bool _gapIsCut;
    private CutText.Scale? _lastScale;
    private readonly Dictionary<ContentOperator, CutText.Scale> _scales = new(ReferenceEqualityComparer.Instance);
    private readonly int _blockStart;
    private readonly ICollection<ContentOperator>? _moved;

    /// <summary>Whether the block still shows text of its own.</summary>
    public bool Shown { get; private set; }

    /// <summary>What the last <see cref="Show"/> wrote; null when it had no letters left.</summary>
    public ContentOperator? LastShow { get; private set; }

    /// <param name="ledger">Where each run goes when a width policy closes gaps; null moves nothing.</param>
    /// <param name="output">The operators written so far, which the pen adds to.</param>
    /// <param name="notes">Gets a row for each line the pen could not move cleanly.</param>
    /// <param name="moved">Gets each text matrix written to move text.</param>
    public TextPen(WidthClosureLedger? ledger, List<ContentOperator> output, ICollection<string> notes, ICollection<ContentOperator>? moved = null)
    {
        _moved = moved;
        _ledger = ledger;
        _output = output;
        _notes = notes;
        _gapStart = _blockStart = output.Count;
    }

    /// <summary>Whether <paramref name="op"/> moves the pen without showing text, so <see cref="Position"/> writes it.</summary>
    public static bool Positions(ContentOperator op) => op.Name is "BT" or "Td" or "TD" or "Tm" or "T*";

    /// <summary>Write BT (identity) or a positioning operator.</summary>
    public void Position(ContentOperator op)
    {
        _output.Add(op);
        if (op.Name is "BT" or "Tm") _lineShift = 0;
        if (op.Name == "BT")
        {
            _pending.Clear();
            _gapStart = _output.Count;
        }
        _chain = _lineShift;
        _pending.Add((_output.Count - 1, op));
    }

    /// <summary>
    /// #1751 — write a kept (or split) text-showing operator so its glyphs land
    /// at the ledger's target. <c>'</c> and <c>"</c> position themselves
    /// (their implicit T* restarts from the line matrix), so a shifted one is
    /// written out as its §9.4.3 equivalent with an absolute Tm in place of
    /// the T*.
    /// </summary>
    /// <param name="index">The operator's index in the source stream.</param>
    /// <param name="source">The operator as it was.</param>
    /// <param name="written">What it is written as, the show itself last.</param>
    /// <param name="cut">Whether glyphs were cut out of it.</param>
    public void Show(int index, ContentOperator source, IReadOnlyList<ContentOperator> written, bool cut = false)
    {
        var show = written[^1];
        if (_ledger == null)
            _output.AddRange(written.SkipLast(1));
        else if (source.Name is "'" or "\"")
        {
            _chain = _lineShift;   // its implicit T*
            if (TargetShift(source) is double target)
            {
                var operands = source.ExecutedOperands;   // #2252: not a stray before them
                if (source.Name == "\"")
                    _output.AddRange(OperandGlyphSplitter.SpacingOf(source));
                Position(new ContentOperator("T*"));
                Move(source, target);
                show = new ContentOperator("Tj", new[] { operands[^1] });
            }
            else
                _output.AddRange(written.SkipLast(1));
        }
        else
        {
            if (TargetShift(source) is double target)
                Move(source, target);
            _output.AddRange(written.SkipLast(1));
        }

        WriteShow(source, show, cut);
        _pending.Clear();
        if (_ledger != null) _chain += _ledger.InternalShift(index);
    }

    /// <summary>
    /// Write <paramref name="show"/>. Beside removed text, what the gap before it needs is one move,
    /// and the numbers at its ends belong to the gaps there.
    /// </summary>
    private void WriteShow(ContentOperator source, ContentOperator show, bool cut)
    {
        var scale = CutText.Scale.Of(source);
        LastShow = null;
        if (CutText.IsAdvance(show))
        {
            // Under a policy that closes gaps, a kerning number between removed pieces goes with them.
            if (_ledger != null && _gapIsCut && !cut && OperandGlyphSplitter.IsKerning(CutText.NumberOf(show))) return;
            _gapIsCut |= cut;
            AddAdvance(show, scale);
            return;
        }

        _gapIsCut |= cut;
        if (_gapIsCut)
        {
            if ((cut || _ledger == null) && scale != null && TakeNumbers(ref show, atEnd: false) is var before && before != 0)
                AddAdvance(CutText.Advance(before), scale);
            var number = CloseGap(show.Name is "'" or "\"" ? null : scale, blockEnds: false);
            if (Math.Abs(number) >= 0.5)
            {
                if (cut && show.ExecutedOperands is [PdfArray rest])
                    show = WithElements(show, rest.Prepend(CutText.Number(number)));
                else
                    _output.Add(CutText.Advance(number));
            }
        }

        var after = cut && scale != null ? TakeNumbers(ref show, atEnd: true) : 0;
        _output.Add(show);
        LastShow = show;
        Shown = true;
        _gapStart = _output.Count;
        _gapIsCut = cut;
        _lastScale = scale;
        if (after != 0) AddAdvance(CutText.Advance(after), scale);
    }

    /// <summary>End the text object. After removed text, no position in it matters any more.</summary>
    public void End()
    {
        if (_gapIsCut) CloseGap(null, blockEnds: true);
    }

    /// <summary>
    /// The block showed text, all of which is gone: take its BT and the positions out and leave
    /// <paramref name="standIn"/> there. False when it still shows some, or never lost any.
    /// </summary>
    public bool TryRemoveBlock(ContentOperator standIn)
    {
        if (Shown || !_gapIsCut || _output.Count <= _blockStart || _output[_blockStart].Name != "BT") return false;
        _output[_blockStart] = standIn;
        return true;
    }

    private double CloseGap(CutText.Scale? next, bool blockEnds)
    {
        // A number at the end of the run before fits it to the removed text.
        if (_ledger == null && Shown && _lastScale != null)
        {
            var last = _output[_gapStart - 1];
            if (TakeNumbers(ref last, atEnd: true) is var number && number != 0)
            {
                _output[_gapStart - 1] = last;
                var advance = CutText.Advance(number);
                _scales[advance] = _lastScale.Value;
                _output.Insert(_gapStart, advance);
            }
        }
        return CutText.Collapse(_output, _gapStart, _scales, next, blockEnds);
    }

    private void AddAdvance(ContentOperator advance, CutText.Scale? scale)
    {
        if (scale is { } known) _scales[advance] = known;
        _output.Add(advance);
    }

    /// <summary>Take the numbers off one end of a TJ array, and give their sum.</summary>
    private static double TakeNumbers(ref ContentOperator show, bool atEnd)
    {
        if (show.Name != "TJ" || show.ExecutedOperands is not [PdfArray array]) return 0;
        static bool IsNumber(PdfObject element) => element is not PdfString { Bytes.Length: > 0 };
        var taken = (atEnd ? array.Reverse() : array).TakeWhile(IsNumber).ToList();
        if (taken.Count == 0 || taken.Count == array.Count) return 0;
        show = WithElements(show, atEnd ? array.SkipLast(taken.Count) : array.Skip(taken.Count));
        return taken.Sum(element => element.TryGetNumber(out var number) ? number : 0);
    }

    private static ContentOperator WithElements(ContentOperator show, IEnumerable<PdfObject> elements) =>
        new("TJ", [new PdfArray(elements.ToList())]) { BoundingBox = show.BoundingBox };

    /// <summary>
    /// Replace a removed text-showing operator with the non-text side effects
    /// it had on the block (#758): the pen advance of the glyphs it drew, and
    /// for <c>'</c>/<c>"</c> the implicit next-line move (and <c>"</c>'s
    /// Tw/Tc settings) that later operators in the block depend on. The
    /// advance is replayed as a numeric-only TJ adjustment — under the same
    /// ambient Tf/Tz state (which the keep-as-is branch preserves) a TJ
    /// number of −advance reproduces the removed op's §9.4.4 displacement
    /// exactly, moves only the text matrix (not the line matrix), and draws
    /// nothing. The removed text itself is NEVER re-emitted in any form.
    /// </summary>
    /// <remarks>
    /// #1751: under a width-closing ledger the replayed advance leaves out the
    /// removed runs' own advance, as the operand split does. Replaying all of
    /// it kept every later run of the block where it was, so the gap the
    /// reconstructed runs had just closed reopened in front of them.
    /// </remarks>
    /// <param name="index">The operator's index in the source stream.</param>
    /// <param name="removed">The operator that is not written.</param>
    /// <param name="advanceMatters">Whether a later show starts where this one ended.</param>
    public void Skip(int index, ContentOperator removed, bool advanceMatters)
    {
        _gapIsCut = true;

        // " sets word spacing and character spacing before showing text
        // (§9.4.3) — text state that persists past the operator.
        if (removed.Name == "\"")
            _output.AddRange(OperandGlyphSplitter.SpacingOf(removed));

        // ' and " both move to the next line (equivalent to T*) before
        // showing text — a line-matrix move every subsequent operator in the
        // block builds on.
        if (removed.Name is "'" or "\"")
            Position(new ContentOperator("T*"));

        // #1751: the pen goes where the ledger puts this operator's start.
        if (TargetShift(removed) is double target)
            Move(removed, target);
        _pending.Clear();

        // Pen-advance compensation. Null means the parser couldn't express
        // the advance (metadata pass off, synthetic op, degenerate state) —
        // in that case fall back to today's behavior rather than guessing.
        if (removed.TextAdvanceThousandths is not double advance) return;
        var number = -advance;
        if (_ledger != null && WidthClosureLedger.UnitOf(removed) is double unit)
        {
            number -= _ledger.InternalShift(index) / unit;
            _chain += _ledger.InternalShift(index);
        }
        if (Math.Abs(number) < 1e-6 || !advanceMatters) return;

        AddAdvance(new ContentOperator("TJ", [new PdfArray([new PdfReal(number)])]), CutText.Scale.Of(removed));
    }

    /// <summary>
    /// The page-space shift <paramref name="source"/> must start at, when the
    /// pen does not already carry it. Text the ledger cannot place goes back
    /// to where it was.
    /// </summary>
    private double? TargetShift(ContentOperator source)
    {
        if (_ledger?.TargetOf(source) is not double target) return null;
        if (double.IsNaN(target)) target = 0;
        return Math.Abs(target - _chain) < 1e-3 ? null : target;
    }

    /// <summary>
    /// Bring the pen to <paramref name="target"/> by rewriting the positioning
    /// operator the show starts from. Where there is none, a numeric-only TJ
    /// does it — which states the shift in the file, so that line is reported.
    /// </summary>
    private void Move(ContentOperator source, double target)
    {
        if (RewritePositioning(source, target)) return;
        if (WidthClosureLedger.UnitOf(source) is null) return;

        AddAdvance(WidthClosureLedger.ShiftOperator(source, target - _chain), CutText.Scale.Of(source));
        _notes.Add($"line at y={source.TextTransform!.Value.Multiply(source.GraphicsTransform!.Value).F:F1}: " +
                   "a run with no positioning operator of its own was moved by a TJ number, " +
                   "which states the shift in the file");
        _chain = target;
    }

    /// <summary>
    /// Replace the positioning operators since the last show with one
    /// absolute Tm, so the show whose original text matrix is
    /// <paramref name="source"/>'s starts shifted by <paramref name="target"/>.
    /// None of them survives to state the place the text was moved from; a
    /// TD keeps its leading as a TL. False when there is nothing to rewrite
    /// or the shift cannot be expressed in the Tm's space.
    /// </summary>
    private bool RewritePositioning(ContentOperator source, double target)
    {
        if (_pending.Count == 0 || source.TextTransform is not { } tm || source.GraphicsTransform is not { } ctm)
            return false;
        var dx = 0.0;
        if (Math.Abs(target) > 1e-9)
        {
            if (!(ctm.A > 0) || Math.Abs(ctm.B) > 1e-6 * ctm.A) return false;
            dx = target / ctm.A;
        }

        var tmOp = ContentOperator.TextMatrix(tm.A, tm.B, tm.C, tm.D, tm.E + dx, tm.F);
        if (Math.Abs(target) > 1e-9) _moved?.Add(tmOp);
        for (var i = _pending.Count - 1; i >= 0; i--)
        {
            var (at, op) = _pending[i];
            var leading = op.Name == "TD" && op.Operands.Count == 2 && op.Operands[1].TryGetNumber(out var ty)
                ? new ContentOperator("TL", new PdfObject[] { new PdfReal(-ty) })
                : null;
            var replacement = new List<ContentOperator>();
            if (op.Name == "BT") replacement.Add(op);
            if (leading != null) replacement.Add(leading);
            if (i == 0) replacement.Add(tmOp);
            _output.RemoveAt(at);
            _output.InsertRange(at, replacement);
        }
        _pending.Clear();
        _lineShift = _chain = target;
        return true;
    }
}
