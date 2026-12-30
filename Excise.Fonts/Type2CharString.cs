namespace Excise.Core.Fonts;

/// <summary>
/// Follows one glyph's Type 2 outline (Technical Note #5177) through the subroutines it calls: the numbers it puts
/// on the stack, which subroutine a number means, and the limits that keep a hostile font from hanging. What an operator
/// means for the question asked is <see cref="Operator"/>'s. The stack is shared with the subroutines.
/// </summary>
internal abstract class Type2CharString(IReadOnlyList<byte[]> local, IReadOnlyList<byte[]> global)
{
    private const int MaxDepth = 10;
    private const int MaxSteps = 200_000;

    private int _steps;

    protected List<double> Stack { get; } = new(48);

    /// <summary>There is nothing more to follow.</summary>
    protected bool Ended { get; set; }

    /// <summary>Pass over a call of a subroutine that is not there or too deep, instead of giving up.</summary>
    protected virtual bool SkipsBadCalls => false;

    /// <summary>
    /// Do what an operator other than a call or a return does. <paramref name="next"/> is behind it, and is to be moved past what
    /// belongs to it. False when the outline can't be followed.
    /// </summary>
    protected abstract bool Operator(int op, ReadOnlySpan<byte> code, ref int next);

    /// <summary>The outline calls this subroutine.</summary>
    protected virtual void Calls(bool isGlobal, int index)
    {
    }

    /// <summary>Follow the outline to its end, or until <see cref="Ended"/>. False when it can't be followed.</summary>
    public bool Run(ReadOnlySpan<byte> code) => Run(code, depth: 0);

    private bool Run(ReadOnlySpan<byte> code, int depth)
    {
        for (var i = 0; i < code.Length;)
        {
            if (Ended) return true;
            if (++_steps > MaxSteps) return false;
            int b = code[i++];
            if (b == 11) return true;
            var followed = b switch
            {
                28 or >= 32 => Number(b, code, ref i),
                10 => Call(isGlobal: false, depth),
                29 => Call(isGlobal: true, depth),
                _ => Operator(b, code, ref i),
            };
            if (!followed) return false;
        }
        return true;
    }

    /// <summary>Put the number that starts with <paramref name="b"/> on the stack (§3.2).</summary>
    private bool Number(int b, ReadOnlySpan<byte> code, ref int i)
    {
        var more = b switch { 28 => 2, <= 246 => 0, <= 254 => 1, _ => 4 };
        if (more > code.Length - i) return false;
        Stack.Add(b switch
        {
            28 => (short)((code[i] << 8) | code[i + 1]),
            <= 246 => b - 139,
            <= 250 => (b - 247) * 256 + code[i] + 108,
            <= 254 => -(b - 251) * 256 - code[i] - 108,
            _ => ((code[i] << 24) | (code[i + 1] << 16) | (code[i + 2] << 8) | code[i + 3]) / 65536.0,
        });
        i += more;
        return true;
    }

    /// <summary>Follow the subroutine whose number is on the stack.</summary>
    private bool Call(bool isGlobal, int depth)
    {
        if (Stack.Count == 0) return false;
        var subroutines = isGlobal ? global : local;
        var index = (int)Stack[^1] + Bias(subroutines.Count);
        Stack.RemoveAt(Stack.Count - 1);
        if ((uint)index >= (uint)subroutines.Count || depth >= MaxDepth) return SkipsBadCalls;
        Calls(isGlobal, index);
        return Run(subroutines[index], depth + 1);
    }

    /// <summary>What is added to a subroutine number (§4.7).</summary>
    private static int Bias(int count) => count < 1240 ? 107 : count < 33900 ? 1131 : 32768;
}
