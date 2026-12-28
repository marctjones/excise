using System;
using System.Collections.Generic;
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

    /// <param name="ledger">Where each run goes when a width policy closes gaps; null moves nothing.</param>
    /// <param name="output">The operators written so far, which the pen adds to.</param>
    /// <param name="notes">Gets a row for each line the pen could not move cleanly.</param>
    public TextPen(WidthClosureLedger? ledger, List<ContentOperator> output, ICollection<string> notes)
    {
        _ledger = ledger;
        _output = output;
        _notes = notes;
    }

    /// <summary>Whether <paramref name="op"/> moves the pen without showing text, so <see cref="Position"/> writes it.</summary>
    public static bool Positions(ContentOperator op) => op.Name is "BT" or "Td" or "TD" or "Tm" or "T*";

    /// <summary>Write BT (identity) or a positioning operator.</summary>
    public void Position(ContentOperator op)
    {
        _output.Add(op);
        if (op.Name is "BT" or "Tm") _lineShift = 0;
        if (op.Name == "BT") _pending.Clear();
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
    /// <param name="written">What it is written as.</param>
    public void Show(int index, ContentOperator source, IReadOnlyList<ContentOperator> written)
    {
        if (_ledger == null)
        {
            _output.AddRange(written);
            return;
        }

        if (source.Name is "'" or "\"")
        {
            _chain = _lineShift;   // its implicit T*
            if (TargetShift(source) is not double target)
                _output.AddRange(written);
            else
            {
                var operands = source.ExecutedOperands;   // #2252: not a stray before them
                if (source.Name == "\"" && operands.Count >= 3)
                    WriteSpacing(operands);
                Position(new ContentOperator("T*"));
                Move(source, target);
                _output.Add(new ContentOperator("Tj", new[] { operands[^1] }));
            }
        }
        else
        {
            if (TargetShift(source) is double target)
                Move(source, target);
            _output.AddRange(written);
        }
        _pending.Clear();
        _chain += _ledger.InternalShift(index);
    }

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
        // " sets word spacing and character spacing before showing text
        // (§9.4.3) — text state that persists past the operator.
        // The executed operands, as the walker read them (#2252).
        var operands = removed.ExecutedOperands;
        if (removed.Name == "\"" && operands.Count >= 3)
            WriteSpacing(operands);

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

        _output.Add(new ContentOperator("TJ", new PdfObject[]
        {
            new PdfArray(new PdfObject[] { new PdfReal(number) }),
        }));
    }

    /// <summary>The <c>Tw</c> and <c>Tc</c> a <c>"</c> sets with its first two operands.</summary>
    private void WriteSpacing(IReadOnlyList<PdfObject> operands)
    {
        _output.Add(new ContentOperator("Tw", new[] { operands[0] }));
        _output.Add(new ContentOperator("Tc", new[] { operands[1] }));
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

        _output.Add(WidthClosureLedger.ShiftOperator(source, target - _chain));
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
