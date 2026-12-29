namespace Excise.XfaJavaScript;

/// <summary>
/// Matches a pattern against a text by trying one way after another, as ECMAScript 5.1 describes. A short pattern can have
/// more ways than there is time for (<c>(a+)+$</c>), so each step counts toward the script's limits and
/// what it keeps to go back to is bounded. It uses a list for that and not calls inside each other, so a
/// long text can't exhaust the stack.
/// </summary>
internal sealed class JsPatternMatcher(JsPattern pattern, string text, JsBudget budget)
{
    /// <summary>Most ways to go back to at one time, 12 bytes each.</summary>
    private const int MaxKept = 1_000_000;

    private readonly int[] _registers = new int[pattern.Registers];
    private readonly Stack<Kept> _kept = new();

    /// <param name="At">The step to go on with; or, below zero, ~ of a register to put back.</param>
    /// <param name="Value">The position to go on from, or what the register held.</param>
    /// <param name="Least">When not -1, positions down to this one are to be tried after it.</param>
    private readonly record struct Kept(int At, int Value, int Least);

    /// <summary>
    /// The first match that starts at <paramref name="from"/> or later: start and end of the match and then of each group,
    /// -1 for a group that took no part. Null when there is none.
    /// </summary>
    public int[]? Find(int from)
    {
        for (var start = from; start <= text.Length; start++)
        {
            budget.Work(_registers.Length);
            Array.Fill(_registers, -1);
            _kept.Clear();
            var end = Run(0, start);
            if (end < 0) continue;
            var found = _registers[..(2 * (pattern.Groups + 1))];
            (found[0], found[1]) = (start, end);
            for (var g = 2; g < found.Length; g += 2)
                if (found[g + 1] < 0) found[g] = -1;
            return found;
        }
        return null;
    }

    /// <summary>Follow the steps from <paramref name="at"/> to the next Done; the position there, or -1 when no way leads to it.</summary>
    private int Run(int at, int pos)
    {
        var bottom = _kept.Count;
        while (true)
        {
            budget.Step();
            var step = pattern.Steps[at];
            var goesOn = true;
            switch (step.Kind)
            {
                case JsPatternKind.Done:
                    return pos;
                case JsPatternKind.Char:
                    goesOn = pos < text.Length && (pattern.IgnoreCase ? JsCharSet.Fold(text[pos]) : text[pos]) == step.A;
                    pos++;
                    at++;
                    break;
                case JsPatternKind.Set:
                    goesOn = pos < text.Length && step.Set!.Has(text[pos], pattern.IgnoreCase);
                    pos++;
                    at++;
                    break;
                case JsPatternKind.Run:
                    var least = (long)pos + step.A;
                    var most = Math.Min(text.Length, (long)pos + step.B);
                    while (pos < most && step.Set!.Has(text[pos], pattern.IgnoreCase))
                        if ((++pos & 15) == 0) budget.Step();
                    goesOn = pos >= least;
                    at++;
                    if (pos > least) Keep(new Kept(at, pos - 1, (int)least));
                    break;
                case JsPatternKind.Try:
                    Keep(new Kept(step.A, pos, -1));
                    at++;
                    break;
                case JsPatternKind.GoTo:
                    at = step.A;
                    break;
                case JsPatternKind.Mark:
                    Set(step.A, pos);
                    at++;
                    break;
                case JsPatternKind.LineStart:
                    goesOn = pos == 0 || (pattern.Multiline && JsLexer.IsLineEnd(text[pos - 1]));
                    at++;
                    break;
                case JsPatternKind.LineEnd:
                    goesOn = pos == text.Length || (pattern.Multiline && JsLexer.IsLineEnd(text[pos]));
                    at++;
                    break;
                case JsPatternKind.WordEdge or JsPatternKind.NotWordEdge:
                    goesOn = (IsWord(pos - 1) != IsWord(pos)) == (step.Kind == JsPatternKind.WordEdge);
                    at++;
                    break;
                case JsPatternKind.Again:
                    goesOn = SameAgain(step.A, ref pos);
                    at++;
                    break;
                case JsPatternKind.Ahead or JsPatternKind.NotAhead:
                    goesOn = LookAhead(at + 1, pos, step.Kind == JsPatternKind.NotAhead);
                    at = step.A;
                    break;
                case JsPatternKind.LoopStart:
                    Set(step.A, 0);
                    at++;
                    break;
                case JsPatternKind.Loop:
                    at = Decide(step.Loop!, at + 1, pos);
                    break;
                case JsPatternKind.LoopEnter:
                    Enter(step.Loop!, pos);
                    at++;
                    break;
                case JsPatternKind.LoopEnd:
                    // A round that took nothing, beyond those the pattern asks for, would go on for ever.
                    goesOn = _registers[step.Loop!.Count] <= step.Loop.Min || pos != _registers[step.Loop.Count + 1];
                    at = step.A;
                    break;
            }
            if (!goesOn && !GoBack(bottom, ref at, ref pos)) return -1;
        }
    }

    private int Decide(JsPatternLoop loop, int inside, int pos)
    {
        var count = _registers[loop.Count];
        if (count < loop.Min) return inside;
        if (count >= loop.Max) return loop.Exit;
        Keep(new Kept(loop.Greedy ? loop.Exit : inside, pos, -1));
        return loop.Greedy ? inside : loop.Exit;
    }

    private void Enter(JsPatternLoop loop, int pos)
    {
        Set(loop.Count, _registers[loop.Count] + 1);
        Set(loop.Count + 1, pos);
        if (loop.LastGroup < loop.FirstGroup) return;
        budget.Work(loop.LastGroup - loop.FirstGroup);
        for (var r = 2 * loop.FirstGroup; r <= 2 * loop.LastGroup + 1; r++)
            if (_registers[r] != -1) Set(r, -1);
    }

    private bool SameAgain(int group, ref int pos)
    {
        var (from, to) = (_registers[2 * group], _registers[2 * group + 1]);
        if (to < 0) return true; // a group that has not matched is empty
        var length = to - from;
        if (length > text.Length - pos) return false;
        budget.Work(length);
        for (var i = 0; i < length; i++)
        {
            var (a, b) = (text[from + i], text[pos + i]);
            if (a != b && !(pattern.IgnoreCase && JsCharSet.Fold(a) == JsCharSet.Fold(b))) return false;
        }
        pos += length;
        return true;
    }

    /// <summary>Once a look-ahead has matched, no other way through it is tried; what its groups took stays.</summary>
    private bool LookAhead(int at, int pos, bool not)
    {
        var bottom = _kept.Count;
        if (Run(at, pos) < 0) return not;
        var marks = new Stack<Kept>();
        while (_kept.Count > bottom)
        {
            var kept = _kept.Pop();
            if (kept.At >= 0) continue;
            if (not) _registers[~kept.At] = kept.Value;
            else marks.Push(kept);
        }
        budget.Work(marks.Count);
        foreach (var mark in marks) _kept.Push(mark);
        return !not;
    }

    private bool GoBack(int bottom, ref int at, ref int pos)
    {
        while (_kept.Count > bottom)
        {
            var (to, value, least) = _kept.Pop();
            if (to < 0)
            {
                _registers[~to] = value;
                continue;
            }
            if (least >= 0 && value > least) _kept.Push(new Kept(to, value - 1, least));
            (at, pos) = (to, value);
            return true;
        }
        return false;
    }

    private void Set(int register, int value)
    {
        Keep(new Kept(~register, _registers[register], -1));
        _registers[register] = value;
    }

    private void Keep(Kept kept)
    {
        if (_kept.Count >= MaxKept)
            throw new JsRefuseException($"a pattern has more than {MaxKept} ways open", JsLimit.Memory);
        _kept.Push(kept);
    }

    private bool IsWord(int pos) => pos >= 0 && pos < text.Length && (char.IsAsciiLetterOrDigit(text[pos]) || text[pos] == '_');
}
