using System;
using System.Collections.Generic;
using System.Linq;

namespace Excise.Core.Fonts;

/// <summary>
/// The subroutines of a CFF program and which glyphs call them. An outline can live in one, so removing a glyph
/// has to look there too.
/// </summary>
internal sealed class CffSubroutines
{
    /// <summary>The subroutines some glyphs call, by index.</summary>
    /// <param name="Local">One set for each of <see cref="CffProgram.SubroutineOwners"/>.</param>
    private sealed record Calls(HashSet<int>[] Local, HashSet<int> Global);

    private readonly CffProgram _program;
    private readonly List<byte[]> _global;
    private readonly List<List<byte[]>> _local;
    private readonly int[] _fontDictOfGlyph;

    private CffSubroutines(CffProgram program)
    {
        _program = program;
        _global = program.GlobalSubrs.Select(program.Bytes).ToList();
        _local = program.SubroutineOwners.Select(dict => program.AdjacentLocalSubrsStart(dict) is { } start
            ? CffProgram.ReadIndex(program.Data, start, out _).Select(program.Bytes).ToList() : []).ToList();
        _fontDictOfGlyph = program.FontDictOfGlyphs();
    }

    /// <summary>
    /// The program with every subroutine that only <paramref name="removed"/> glyphs
    /// reach replaced by a <c>return</c> of the same length. Shared subroutines stay.
    /// The same program when there is none.
    /// </summary>
    internal static CffProgram EmptyExclusive(CffProgram program, IReadOnlySet<int> removed)
    {
        if (program.GlobalSubrs.Count == 0 && !HasLocal(program)) return program;
        var subroutines = new CffSubroutines(program);
        var kept = subroutines.CallsOf(Enumerable.Range(0, program.CharStrings.Count).Where(g => !removed.Contains(g)));
        // A removed glyph whose charstring cannot be followed may still name a
        // subroutine; refuse rather than leave that subroutine's outline in place.
        subroutines.CallsOf(removed);
        return subroutines.EmptyAllBut(kept);
    }

    /// <summary>
    /// The accented glyphs that are drawn from two others, and the codes in the standard encoding of the letter and the
    /// accent, which their endchar names (Technical Note #5177, appendix C). Refused when a glyph cannot be followed.
    /// </summary>
    internal static Dictionary<int, (int Base, int Accent)> Accented(CffProgram program)
    {
        var subroutines = new CffSubroutines(program);
        var calls = subroutines.NoCalls();
        var accented = new Dictionary<int, (int, int)>();
        for (var gid = 0; gid < program.CharStrings.Count; gid++)
        {
            var walk = subroutines.Follow(gid, calls)
                ?? throw new FontEditRefusedException("its CFF program has a charstring that could not be followed");
            if (walk.DrawnFrom is { } parts) accented[gid] = parts;
        }
        return accented;
    }

    private static bool HasLocal(CffProgram program) =>
        program.FontDicts.Prepend(program.Top).Any(dict => program.LocalSubrsStart(dict) is { } start
            && CffProgram.ReadIndex(program.Data, start, out _).Count > 0);

    private Calls NoCalls() => new(_local.Select(_ => new HashSet<int>()).ToArray(), []);

    private Calls CallsOf(IEnumerable<int> glyphs)
    {
        var calls = NoCalls();
        foreach (var gid in glyphs)
            if (Follow(gid, calls) == null)
                throw new FontEditRefusedException("its CFF program has a charstring that could not be followed");
        return calls;
    }

    /// <summary>Follow a glyph's charstring and note the subroutines it calls; null when it cannot be followed.</summary>
    private Walk? Follow(int gid, Calls calls)
    {
        var fontDict = _fontDictOfGlyph[gid];
        var known = fontDict < _local.Count;
        var walk = new Walk(known ? _local[fontDict] : [], _global, new(known ? calls.Local[fontDict] : [], calls.Global));
        return walk.Run(_program.CharString(gid), depth: 0) ? walk : null;
    }

    private CffProgram EmptyAllBut(Calls kept)
    {
        // Keep each emptied subroutine's length so the INDEX, and every offset after it, stays put.
        // A later reader stops at the return; the bytes after it are never run.
        static byte[] Emptied(byte[] body)
        {
            var emptied = new byte[body.Length];
            Array.Fill(emptied, (byte)11);
            return emptied;
        }
        static List<byte[]> AllBut(List<byte[]> bodies, HashSet<int> kept) =>
            bodies.Select((body, i) => kept.Contains(i) ? body : Emptied(body)).ToList();
        static bool Same(List<byte[]> a, List<byte[]> b) => a.Zip(b).All(pair => pair.First.AsSpan().SequenceEqual(pair.Second));

        var global = AllBut(_global, kept.Global);
        var local = _local.Select((bodies, i) => AllBut(bodies, kept.Local[i])).ToList();
        if (Same(_global, global) && _local.Zip(local).All(pair => Same(pair.First, pair.Second))) return _program;

        var replacements = new List<(int Start, int End, byte[] With)>
        {
            (_program.GlobalSubrsStart, _program.GlobalSubrsEnd, IndexAsBefore(_program.GlobalSubrsStart, global)),
        };
        for (var i = 0; i < local.Count; i++)
        {
            if (_program.LocalSubrsStart(_program.SubroutineOwners[i]) is not { } start) continue;
            CffProgram.ReadIndex(_program.Data, start, out var end);
            replacements.Add((start, end, IndexAsBefore(start, local[i])));
        }
        return CffProgram.Read(_program.Replace(replacements, "a subroutine INDEX", refuseInside: true))
            ?? throw new FontEditRefusedException("its CFF program did not read back after emptying subroutines");
    }

    /// <summary>With offsets as wide as in the INDEX it replaces, so nothing behind it moves.</summary>
    private byte[] IndexAsBefore(int start, List<byte[]> bodies) =>
        CffProgram.BuildIndex(bodies, bodies.Count == 0 ? 0 : _program.Data[start + 2]);

    /// <summary>Where one glyph's walk notes its calls.</summary>
    private readonly record struct Called(HashSet<int> Local, HashSet<int> Global);

    /// <summary>
    /// One glyph's charstring, followed far enough to note every subroutine it calls. The stack and the stem count
    /// are shared with those subroutines.
    /// </summary>
    private sealed class Walk(List<byte[]> local, List<byte[]> global, Called called)
    {
        private readonly List<double> _stack = new(48);
        private int _stems, _steps;
        private bool _ended;

        /// <summary>For an accented glyph drawn from a letter and an accent, their codes in the standard encoding.</summary>
        internal (int Base, int Accent)? DrawnFrom { get; private set; }

        /// <summary>False when the charstring cannot be followed.</summary>
        internal bool Run(ReadOnlySpan<byte> code, int depth)
        {
            if (depth > 10) return false;
            var stack = _stack;
            for (var i = 0; i < code.Length;)
            {
                if (_ended) return true;
                if (++_steps > 200_000) return false;
                int b = code[i++];
                if (b == 28)
                {
                    if (i + 1 >= code.Length) return false;
                    stack.Add((short)((code[i] << 8) | code[i + 1]));
                    i += 2;
                    continue;
                }
                if (b >= 32)
                {
                    if (b <= 246) stack.Add(b - 139);
                    else if (b <= 250) { if (i >= code.Length) return false; stack.Add((b - 247) * 256 + code[i++] + 108); }
                    else if (b <= 254) { if (i >= code.Length) return false; stack.Add(-(b - 251) * 256 - code[i++] - 108); }
                    else
                    {
                        if (i + 3 >= code.Length) return false;
                        stack.Add(((code[i] << 24) | (code[i + 1] << 16) | (code[i + 2] << 8) | code[i + 3]) / 65536.0);
                        i += 4;
                    }
                    continue;
                }
                switch (b)
                {
                    case 1 or 3 or 18 or 23:
                        _stems += stack.Count / 2;
                        stack.Clear();
                        break;
                    case 19 or 20:
                        // A hintmask straight after the stem declarations takes any
                        // vertical stems still on the stack (Technical Note #5177).
                        if (stack.Count > 0) _stems += stack.Count / 2;
                        stack.Clear();
                        if (_stems == 0) return false;
                        i += (_stems + 7) / 8;
                        if (i > code.Length) return false;
                        break;
                    case 10:
                        if (!Call(local, called.Local, depth)) return false;
                        break;
                    case 29:
                        if (!Call(global, called.Global, depth)) return false;
                        break;
                    case 11:
                        return true;
                    case 14:
                        if (stack.Count >= 4) DrawnFrom = ((int)stack[^2], (int)stack[^1]);
                        _ended = true;
                        return true;
                    case 4 or 5 or 6 or 7 or 8 or 21 or 22 or 24 or 25 or 26 or 27 or 30 or 31:
                        stack.Clear();
                        break;
                    case 12:
                        if (i >= code.Length) return false;
                        if (!Escape(code[i++], stack)) return false;
                        break;
                    default:
                        return false;
                }
            }
            return true;
        }

        /// <summary>Run the subroutine whose number is on the stack.</summary>
        private bool Call(List<byte[]> subroutines, HashSet<int> noted, int depth)
        {
            if (_stack.Count == 0) return false;
            var index = (int)_stack[^1] + Bias(subroutines.Count);
            _stack.RemoveAt(_stack.Count - 1);
            if ((uint)index >= (uint)subroutines.Count) return false;
            noted.Add(index);
            return Run(subroutines[index], depth + 1);
        }

        /// <summary>What is added to a subroutine number (Technical Note #5177 §4.7).</summary>
        private static int Bias(int count) => count < 1240 ? 107 : count < 33900 ? 1131 : 32768;

        private static bool Escape(int op, List<double> stack)
        {
            switch (op)
            {
                case 0 or 34 or 35 or 36 or 37: // dotsection, a hint of old fonts that does nothing, and flex
                    stack.Clear();
                    return true;
                case 3 or 4 or 10 or 11 or 12 or 15 or 24: // and or add sub div eq mul
                    if (stack.Count < 2) return false;
                    stack.RemoveAt(stack.Count - 1);
                    return true;
                case 5 or 9 or 14 or 26: // not abs neg sqrt
                    return stack.Count >= 1;
                case 18: // drop
                    if (stack.Count == 0) return false;
                    stack.RemoveAt(stack.Count - 1);
                    return true;
                case 27: // dup
                    if (stack.Count == 0) return false;
                    stack.Add(stack[^1]);
                    return true;
                case 28: // exch
                    if (stack.Count < 2) return false;
                    (stack[^1], stack[^2]) = (stack[^2], stack[^1]);
                    return true;
                case 22: // ifelse
                    if (stack.Count < 4) return false;
                    stack.RemoveRange(stack.Count - 3, 3);
                    return true;
                case 23: // random
                    stack.Add(0);
                    return true;
                case 29: // index
                    if (stack.Count < 1) return false;
                    stack.RemoveAt(stack.Count - 1);
                    return stack.Count >= 1;
                case 30: // roll
                    if (stack.Count < 2) return false;
                    stack.RemoveRange(stack.Count - 2, 2);
                    return true;
                default:
                    return false;
            }
        }
    }
}
