namespace Excise.Fonts;

/// <summary>
/// How far the outlines of a CFF font reach above the baseline, by the points of the curves. The outer points of a
/// curve count, so it can be a little more than what is drawn, and never less.
/// </summary>
internal sealed class CffGlyphHeight
{
    private const int OpFontMatrix = 1207;

    private readonly CffProgram _program;
    private readonly int[] _fontDictOfGlyph;
    private readonly List<byte[]> _global;
    private readonly List<List<byte[]>> _local;

    private CffGlyphHeight(CffProgram program)
    {
        _program = program;
        _fontDictOfGlyph = program.FontDictOfGlyphs();
        _global = program.GlobalSubrs.Select(program.Bytes).ToList();
        _local = program.SubroutineOwners.Select(dict => program.LocalSubrsStart(dict) is { } start
            ? CffProgram.ReadIndex(program.Data, start, out _).Select(program.Bytes).ToList() : []).ToList();
    }

    /// <returns>Null when it is damaged, has other outlines, or its units aren't thousandths of an em.</returns>
    public static CffGlyphHeight? Read(byte[] cff)
    {
        try
        {
            if (CffProgram.Read(cff) is not { } program || program.FontDicts.Prepend(program.Top).Any(dict => dict.Has(OpFontMatrix))
                || (program.Top.Has(CffProgram.OpCharstringType) && program.Top.First(CffProgram.OpCharstringType)?.Value != 2))
                return null;
            return new CffGlyphHeight(program);
        }
        catch (Exception ex) when (ex is FontEditRefusedException || CffProgram.IsUnreadable(ex))
        {
            return null;
        }
    }

    /// <summary>The highest point of a glyph, in ems above the baseline; 0 for one that draws nothing.</summary>
    /// <returns>Null when it can't be told.</returns>
    public double? Of(int glyph)
    {
        if ((uint)glyph >= (uint)_program.CharStrings.Count || (uint)_fontDictOfGlyph[glyph] >= (uint)_local.Count) return null;
        var outline = new Outline(_local[_fontDictOfGlyph[glyph]], _global);
        return outline.Run(_program.CharString(glyph)) ? outline.Top / 1000 : null;
    }

    /// <summary>Follows the pen up and down. Which operand is a step up depends on the operator (Technical Note #5177 §4).</summary>
    private sealed class Outline(List<byte[]> local, List<byte[]> global) : Type2CharString(local, global)
    {
        private int _stems;
        private double _y;

        public double Top { get; private set; }

        protected override bool Operator(int op, ReadOnlySpan<byte> code, ref int next)
        {
            switch (op)
            {
                case 1 or 3 or 18 or 23:
                    _stems += Stack.Count / 2;
                    break;
                case 19 or 20:
                    _stems += Stack.Count / 2;
                    next += (_stems + 7) / 8;
                    if (_stems == 0 || next > code.Length) return false;
                    break;
                case 14:
                    // With more operands it puts an accent on a letter.
                    if (Stack.Count >= 4) return false;
                    Ended = true;
                    return true;
                case 12:
                    if (next >= code.Length || !Flex(code[next++])) return false;
                    break;
                default:
                    if (!Draw(op)) return false;
                    break;
            }
            Stack.Clear();
            return true;
        }

        private bool Draw(int op)
        {
            var count = Stack.Count;
            switch (op)
            {
                case 21 when count >= 2:                 // a move; an operand before it is the width
                case 4 when count >= 1:
                    Up(Stack[^1]);
                    return true;
                case 22 when count >= 1:
                    return true;
                case 5 when count % 2 == 0:              // lines
                    Every(2, from: 1, to: count);
                    return true;
                case 6 or 7:                             // lines across and up by turns
                    Every(2, from: op == 7 ? 0 : 1, to: count);
                    return true;
                case 8 when count % 6 == 0:              // curves
                case 24 when count % 6 == 2:             // and a line
                case 25 when count % 2 == 0:             // lines and a curve
                    Every(2, from: 1, to: count);
                    return true;
                case 26 when count % 4 <= 1:             // curves that start and end upright
                    for (var i = count % 4; i < count; i += 4) { Up(Stack[i]); Up(Stack[i + 2]); Up(Stack[i + 3]); }
                    return true;
                case 27 when count % 4 <= 1:             // and level
                    if (count % 4 == 1) Up(Stack[0]);
                    for (var i = count % 4; i < count; i += 4) Up(Stack[i + 2]);
                    return true;
                case 30 or 31 when count % 4 <= 1:       // from one to the other by turns
                    Turns(startsUpright: op == 30);
                    return true;
                default:
                    return false;
            }
        }

        /// <summary>
        /// Curves that start upright and end level, then the other way round. One operand more is the last curve's step
        /// in the direction it wouldn't take.
        /// </summary>
        private void Turns(bool startsUpright)
        {
            var upright = startsUpright;
            for (var i = 0; i + 4 <= Stack.Count; i += 4, upright = !upright)
            {
                var hasRest = Stack.Count - i == 5;
                if (upright)
                {
                    Up(Stack[i]);
                    Up(Stack[i + 2]);
                    if (hasRest) Up(Stack[i + 4]);
                }
                else
                {
                    Up(Stack[i + 2]);
                    Up(Stack[i + 3]);
                }
            }
        }

        private bool Flex(int op)
        {
            var start = _y;
            switch (op)
            {
                case 35 when Stack.Count == 13:          // flex
                    Every(2, from: 1, to: 12);
                    return true;
                case 34 when Stack.Count == 7:           // hflex
                    Up(Stack[2]);
                    _y = start;
                    return true;
                case 36 when Stack.Count == 9:           // hflex1
                    Up(Stack[1]);
                    Up(Stack[3]);
                    Up(Stack[7]);
                    _y = start;
                    return true;
                case 37 when Stack.Count == 11:          // flex1
                    Every(2, from: 1, to: 10);
                    var across = Stack[0] + Stack[2] + Stack[4] + Stack[6] + Stack[8];
                    if (Math.Abs(across) > Math.Abs(_y - start)) _y = start;
                    else Up(Stack[10]);
                    return true;
                case 0:                                  // a hint of old fonts
                    return true;
                default:
                    return false;
            }
        }

        private void Every(int step, int from, int to)
        {
            for (var i = from; i < to; i += step) Up(Stack[i]);
        }

        private void Up(double by)
        {
            _y += by;
            Top = Math.Max(Top, _y);
        }
    }
}
