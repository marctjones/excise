namespace Excise.Core.Fonts;

/// <summary>What running a glyph's charstring does.</summary>
/// <param name="HasPath">It draws, itself or in a subroutine.</param>
/// <param name="Subroutines">Every subroutine it reaches.</param>
/// <param name="Seac">The base and the accent of an accented glyph, as codes of the standard encoding.</param>
internal sealed record Type1CharString(bool HasPath, IReadOnlySet<int> Subroutines, (int Base, int Accent)? Seac)
{
    internal bool DrawsOutline => HasPath || Seac != null;

    /// <summary>
    /// Run a charstring (Type 1 Font Format §6) far enough to know whether it
    /// draws a path, whether any of that path is drawn inside a subroutine,
    /// and its seac components. A <c>callsubr</c> runs the subroutine on the
    /// caller's stack, as an interpreter does: hint replacement's subroutine 4
    /// (<c>1 3 callothersubr pop callsubr</c>) calls the subroutine number the
    /// glyph pushed. Null for an operator this does not know, a missing or too
    /// deeply nested subroutine, or a malformed number.
    /// </summary>
    internal static Type1CharString? Read(Type1Program program, ReadOnlySpan<byte> charString)
    {
        var state = new RunState();
        return Run(program, charString, state, depth: 0) == RunEnd.Failed ? null
            : new Type1CharString(state.HasPath, state.Called, state.Seac);
    }

    private sealed class RunState
    {
        public readonly List<int> Stack = new();
        public readonly Stack<int> Ps = new();
        public bool HasPath;
        public readonly HashSet<int> Called = new();
        public (int, int)? Seac;

        public int Pop()
        {
            if (Stack.Count == 0) return 0;
            var v = Stack[^1];
            Stack.RemoveAt(Stack.Count - 1);
            return v;
        }
    }

    private enum RunEnd { Return, EndChar, Failed }

    private static RunEnd Run(Type1Program program, ReadOnlySpan<byte> cs, RunState st, int depth)
    {
        for (var i = 0; i < cs.Length; i++)
        {
            int b = cs[i];
            if (b >= 32)
            {
                if (b <= 246) st.Stack.Add(b - 139);
                else if (b <= 250) { if (++i >= cs.Length) return RunEnd.Failed; st.Stack.Add((b - 247) * 256 + cs[i] + 108); }
                else if (b <= 254) { if (++i >= cs.Length) return RunEnd.Failed; st.Stack.Add(-(b - 251) * 256 - cs[i] - 108); }
                else { if (i + 4 >= cs.Length) return RunEnd.Failed; st.Stack.Add((cs[i + 1] << 24) | (cs[i + 2] << 16) | (cs[i + 3] << 8) | cs[i + 4]); i += 4; }
                continue;
            }
            if (b == 12)
            {
                if (++i >= cs.Length || !RunEscape(cs[i], st)) return RunEnd.Failed;
                continue;
            }
            switch (b)
            {
                case 10: // callsubr
                    var end = CallSubroutine(program, st, depth);
                    if (end != RunEnd.Return) return end;
                    break;
                case 11: return RunEnd.Return;                       // return
                case 14: return RunEnd.EndChar;                      // endchar
                case 4:
                case 5:
                case 6:
                case 7:
                case 8:
                case 9:
                case 21:
                case 22:
                case 30:
                case 31:
                    st.HasPath = true; st.Stack.Clear(); break;      // path construction
                case 1: case 3: case 13: st.Stack.Clear(); break;    // hstem vstem hsbw
                // 15: undocumented, used by some old fonts as an absolute moveto
                // before the outline; FreeType pops its operands and draws nothing.
                case 15: st.Stack.Clear(); break;
                default: return RunEnd.Failed;
            }
        }
        return RunEnd.Return;
    }

    /// <summary>An operator of two bytes, the first 12; false for one this does not know or that has too few operands.</summary>
    private static bool RunEscape(int op, RunState st)
    {
        switch (op)
        {
            case 6: // seac: asb adx ady bchar achar
                if (st.Stack.Count < 5) return false;
                st.Seac = (st.Stack[^2], st.Stack[^1]);
                st.Stack.Clear();
                break;
            case 16: // callothersubr: args... n othersubr
                {
                    st.Pop();
                    var n = st.Pop();
                    if (n < 0 || n > st.Stack.Count) return false;
                    var args = st.Stack.GetRange(st.Stack.Count - n, n);
                    st.Stack.RemoveRange(st.Stack.Count - n, n);
                    for (var k = args.Count - 1; k >= 0; k--) st.Ps.Push(args[k]);
                    break;
                }
            case 17: st.Stack.Add(st.Ps.Count > 0 ? st.Ps.Pop() : 0); break; // pop
            case 12: { var d = st.Pop(); var a = st.Pop(); st.Stack.Add(d == 0 ? 0 : a / d); break; } // div
            case 0: case 1: case 2: case 7: case 33: st.Stack.Clear(); break; // dotsection vstem3 hstem3 sbw setcurrentpoint
            default: return false;
        }
        return true;
    }

    /// <summary>Run the subroutine whose number is on the stack.</summary>
    private static RunEnd CallSubroutine(Type1Program program, RunState st, int depth)
    {
        var index = st.Pop();
        if (depth >= 10 || !program.Subroutines.TryGetValue(index, out var subroutine)) return RunEnd.Failed;
        st.Called.Add(index);
        return Run(program, program.CharString(subroutine), st, depth + 1);
    }
}
