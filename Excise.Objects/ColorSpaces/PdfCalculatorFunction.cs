using System.Globalization;

namespace Excise.Objects.ColorSpaces;

/// <summary>
/// A compiled Type 4 (PostScript calculator) function program, ISO 32000-2 §7.10.5.
/// </summary>
/// <remarks>
/// <para>Compiling is where a program is judged usable: an unknown operator, an
/// unbalanced or missing brace, or a procedure that is not the operand of <c>if</c> /
/// <c>ifelse</c> makes <see cref="TryCompile"/> return null. mutool, Ghostscript and
/// pdftoppm all refuse such a function (#2239 probes), and the callers treat it as
/// unusable rather than evaluating it to some colour.</para>
/// <para>Run-time errors are tolerated instead, as mutool and pdftoppm do: an operator
/// that finds too few operands takes 0 for each missing one; <c>div</c> by zero gives
/// the largest real of the dividend's sign, which the function's /Range then clips
/// (all three references draw the Range maximum); an <c>index</c> past the bottom of
/// the stack pushes 0. A program has no loops, so it always terminates.</para>
/// <para>Operands keep their PostScript type (integer, real, boolean): <c>not</c>,
/// <c>and</c>, <c>or</c> and <c>xor</c> are logical on booleans and bitwise on
/// integers, and <c>idiv</c>, <c>mod</c>, <c>cvi</c> and <c>bitshift</c> work on
/// integers (PostScript Language Reference, 3rd ed., chapter 8).</para>
/// </remarks>
internal sealed class PdfCalculatorFunction
{
    // ISO 32000-2 Annex C lists 100 as the Type 4 operand-stack limit; a little
    // headroom is allowed, beyond that the evaluation fails rather than growing.
    private const int MaxStackDepth = 1000;
    private const int MaxNesting = 100;

    /// <summary>
    /// The longest program accepted, in tokens. It runs for every sample of a shading and every colour of an
    /// image, so its length multiplies (#2744). Real programs have a few thousand at most.
    /// </summary>
    internal const int MaxTokens = 100_000;

    private readonly Instruction[] _program;

    private PdfCalculatorFunction(Instruction[] program, int length)
    {
        _program = program;
        Length = length;
    }

    /// <summary>The program's length in tokens. One run takes at most as many steps.</summary>
    public int Length { get; }

    private enum Op
    {
        Push, If, IfElse,
        Abs, Add, Atan, Ceiling, Cos, Cvi, Cvr, Div, Exp, Floor, Idiv, Ln, Log, Mod, Mul,
        Neg, Round, Sin, Sqrt, Sub, Truncate,
        And, Bitshift, Eq, False, Ge, Gt, Le, Lt, Ne, Not, Or, True, Xor,
        Copy, Dup, Exch, Index, Pop, Roll
    }

    private static readonly Dictionary<string, Op> Operators = new(StringComparer.Ordinal)
    {
        ["abs"] = Op.Abs,
        ["add"] = Op.Add,
        ["atan"] = Op.Atan,
        ["ceiling"] = Op.Ceiling,
        ["cos"] = Op.Cos,
        ["cvi"] = Op.Cvi,
        ["cvr"] = Op.Cvr,
        ["div"] = Op.Div,
        ["exp"] = Op.Exp,
        ["floor"] = Op.Floor,
        ["idiv"] = Op.Idiv,
        ["ln"] = Op.Ln,
        ["log"] = Op.Log,
        ["mod"] = Op.Mod,
        ["mul"] = Op.Mul,
        ["neg"] = Op.Neg,
        ["round"] = Op.Round,
        ["sin"] = Op.Sin,
        ["sqrt"] = Op.Sqrt,
        ["sub"] = Op.Sub,
        ["truncate"] = Op.Truncate,
        ["and"] = Op.And,
        ["bitshift"] = Op.Bitshift,
        ["eq"] = Op.Eq,
        ["false"] = Op.False,
        ["ge"] = Op.Ge,
        ["gt"] = Op.Gt,
        ["le"] = Op.Le,
        ["lt"] = Op.Lt,
        ["ne"] = Op.Ne,
        ["not"] = Op.Not,
        ["or"] = Op.Or,
        ["true"] = Op.True,
        ["xor"] = Op.Xor,
        ["copy"] = Op.Copy,
        ["dup"] = Op.Dup,
        ["exch"] = Op.Exch,
        ["index"] = Op.Index,
        ["pop"] = Op.Pop,
        ["roll"] = Op.Roll,
    };

    private enum Kind : byte { Int, Real, Bool }

    private readonly record struct Value(Kind Kind, double Number)
    {
        public static Value Int(long v) => new(Kind.Int, v);
        public static Value Real(double v) => new(Kind.Real, v);
        public static Value Bool(bool v) => new(Kind.Bool, v ? 1 : 0);
        public bool IsTrue => Number != 0;
        public long AsLong => Kind == Kind.Int ? (long)Number : (long)Math.Truncate(Number);
    }

    private sealed record Instruction(Op Op, Value Literal = default, Instruction[]? Then = null, Instruction[]? Else = null);

    /// <summary>
    /// Compile a Type 4 program. Returns null when the program is not a valid
    /// calculator program (the function is then unusable).
    /// </summary>
    public static PdfCalculatorFunction? TryCompile(ReadOnlySpan<byte> data)
    {
        var tokens = Tokenize(System.Text.Encoding.Latin1.GetString(data));
        if (tokens.Count > MaxTokens)
            return null;
        var pos = 0;
        // §7.10.5: the program is one procedure. mutool, Ghostscript and pdftoppm
        // refuse a program without its braces, and Ghostscript and pdftoppm ignore
        // anything after the closing brace (#2239 probes x_nobraces, x_trailing).
        if (pos >= tokens.Count || tokens[pos] != "{")
            return null;
        pos++;
        var program = ParseProcedure(tokens, ref pos, depth: 0);
        if (program == null)
            return null;

        return new PdfCalculatorFunction(program, tokens.Count);
    }

    // Parses up to the matching "}" (consumed); null when there is none.
    private static Instruction[]? ParseProcedure(List<string> tokens, ref int pos, int depth)
    {
        if (depth > MaxNesting)
            return null;

        var body = new List<Instruction>();
        var pending = new List<Instruction[]>();   // procedures awaiting if / ifelse
        while (pos < tokens.Count)
        {
            var token = tokens[pos++];
            if (token == "}")
            {
                if (pending.Count > 0)
                    return null;
                return body.ToArray();
            }

            if (token == "{")
            {
                var proc = ParseProcedure(tokens, ref pos, depth + 1);
                if (proc == null)
                    return null;
                pending.Add(proc);
                if (pending.Count > 2)
                    return null;
                continue;
            }

            if (token == "if")
            {
                if (pending.Count != 1)
                    return null;
                body.Add(new Instruction(Op.If, Then: pending[0]));
                pending.Clear();
                continue;
            }

            if (token == "ifelse")
            {
                if (pending.Count != 2)
                    return null;
                body.Add(new Instruction(Op.IfElse, Then: pending[0], Else: pending[1]));
                pending.Clear();
                continue;
            }

            if (pending.Count > 0)
                return null;   // a procedure is only allowed as the operand of if / ifelse

            if (TryParseNumber(token, out var literal))
            {
                body.Add(new Instruction(Op.Push, literal));
                continue;
            }

            if (!Operators.TryGetValue(token, out var op))
                return null;   // unknown operator
            body.Add(new Instruction(op));
        }

        return null;   // ran out of tokens: unbalanced
    }

    private static bool TryParseNumber(string token, out Value value)
    {
        if (long.TryParse(token, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var integer) &&
            integer is >= int.MinValue and <= int.MaxValue)
        {
            value = Value.Int(integer);
            return true;
        }

        if (double.TryParse(token, NumberStyles.Float, CultureInfo.InvariantCulture, out var real) &&
            (char.IsDigit(token[0]) || token[0] is '-' or '+' or '.'))
        {
            value = Value.Real(real);
            return true;
        }

        value = default;
        return false;
    }

    private static List<string> Tokenize(string program)
    {
        var tokens = new List<string>();
        for (var i = 0; i < program.Length && tokens.Count <= MaxTokens;)
        {
            var c = program[i];
            if (char.IsWhiteSpace(c) || c == '\0')
            {
                i++;
                continue;
            }

            if (c == '%')
            {
                // PostScript comment to end of line.
                while (i < program.Length && program[i] is not ('\r' or '\n'))
                    i++;
                continue;
            }

            if (c is '{' or '}')
            {
                tokens.Add(c.ToString());
                i++;
                continue;
            }

            var start = i;
            while (i < program.Length && !char.IsWhiteSpace(program[i]) &&
                   program[i] is not ('{' or '}' or '%' or '\0'))
                i++;
            tokens.Add(program.Substring(start, i - start));
        }

        return tokens;
    }

    /// <summary>
    /// Run the program on <paramref name="inputs"/> and return the top
    /// <paramref name="outputCount"/> operands, bottom first. Missing outputs (the
    /// stack holds fewer) are 0. Returns null only when the stack overflows.
    /// </summary>
    public double[]? Run(double[] inputs, int outputCount)
    {
        var stack = new List<Value>(Math.Max(8, inputs.Length + outputCount));
        foreach (var input in inputs)
            stack.Add(Value.Real(input));

        if (!Execute(_program, stack))
            return null;

        if (outputCount < 0)
            outputCount = stack.Count;

        var result = new double[outputCount];
        for (var i = 0; i < outputCount; i++)
        {
            var stackIndex = stack.Count - outputCount + i;
            result[i] = stackIndex >= 0 ? stack[stackIndex].Number : 0;
        }

        return result;
    }

    private static bool Execute(Instruction[] program, List<Value> s)
    {
        foreach (var instruction in program)
        {
            if (s.Count > MaxStackDepth)
                return false;

            switch (instruction.Op)
            {
                case Op.Push: s.Add(instruction.Literal); break;
                case Op.True: s.Add(Value.Bool(true)); break;
                case Op.False: s.Add(Value.Bool(false)); break;

                case Op.If:
                    if (Pop(s).IsTrue && !Execute(instruction.Then!, s))
                        return false;
                    break;
                case Op.IfElse:
                    if (!Execute(Pop(s).IsTrue ? instruction.Then! : instruction.Else!, s))
                        return false;
                    break;

                // Arithmetic.
                case Op.Add: Arith(s, (a, b) => a + b); break;
                case Op.Sub: Arith(s, (a, b) => a - b); break;
                case Op.Mul: Arith(s, (a, b) => a * b); break;
                case Op.Div:
                    {
                        var b = Pop(s).Number;
                        var a = Pop(s).Number;
                        s.Add(Value.Real(b != 0 ? a / b
                            : (a < 0) != (b < 0 || double.IsNegative(b)) ? -double.MaxValue : double.MaxValue));
                        break;
                    }
                case Op.Idiv:
                    {
                        var b = Pop(s).AsLong;
                        var a = Pop(s).AsLong;
                        s.Add(Value.Int(b == 0 ? 0 : a / b));
                        break;
                    }
                case Op.Mod:
                    {
                        var b = Pop(s).AsLong;
                        var a = Pop(s).AsLong;
                        s.Add(Value.Int(b == 0 ? 0 : a % b));   // sign of the dividend, as PostScript
                        break;
                    }
                case Op.Abs: KeepType(s, Math.Abs); break;
                case Op.Neg: KeepType(s, x => -x); break;
                case Op.Ceiling: KeepType(s, Math.Ceiling); break;
                case Op.Floor: KeepType(s, Math.Floor); break;
                case Op.Round: KeepType(s, x => Math.Floor(x + 0.5)); break;   // PostScript rounds .5 up
                case Op.Truncate: KeepType(s, Math.Truncate); break;
                case Op.Sqrt: s.Add(Value.Real(Math.Sqrt(Math.Max(0, Pop(s).Number)))); break;
                case Op.Sin: s.Add(Value.Real(Math.Sin(Pop(s).Number * Math.PI / 180.0))); break;
                case Op.Cos: s.Add(Value.Real(Math.Cos(Pop(s).Number * Math.PI / 180.0))); break;
                case Op.Atan:
                    {
                        var den = Pop(s).Number;
                        var num = Pop(s).Number;
                        var degrees = num == 0 && den == 0 ? 0 : Math.Atan2(num, den) * 180.0 / Math.PI;
                        if (degrees < 0)
                            degrees += 360.0;
                        s.Add(Value.Real(degrees));
                        break;
                    }
                case Op.Exp:
                    {
                        var exponent = Pop(s).Number;
                        var @base = Pop(s).Number;
                        s.Add(Value.Real(Math.Pow(@base, exponent)));
                        break;
                    }
                case Op.Ln: s.Add(Value.Real(Math.Log(Pop(s).Number))); break;
                case Op.Log: s.Add(Value.Real(Math.Log10(Pop(s).Number))); break;
                case Op.Cvi: s.Add(Value.Int(Pop(s).AsLong)); break;
                case Op.Cvr: s.Add(Value.Real(Pop(s).Number)); break;

                // Relational, boolean and bitwise.
                case Op.Eq: s.Add(Value.Bool(Equal(s))); break;
                case Op.Ne: s.Add(Value.Bool(!Equal(s))); break;
                case Op.Gt: Compare(s, (a, b) => a > b); break;
                case Op.Ge: Compare(s, (a, b) => a >= b); break;
                case Op.Lt: Compare(s, (a, b) => a < b); break;
                case Op.Le: Compare(s, (a, b) => a <= b); break;
                case Op.And: Logical(s, (a, b) => a & b); break;
                case Op.Or: Logical(s, (a, b) => a | b); break;
                case Op.Xor: Logical(s, (a, b) => a ^ b); break;
                case Op.Not:
                    {
                        var v = Pop(s);
                        s.Add(v.Kind == Kind.Bool ? Value.Bool(!v.IsTrue) : Value.Int(~(int)v.AsLong));
                        break;
                    }
                case Op.Bitshift:
                    {
                        var shift = Pop(s).AsLong;
                        var v = (int)Pop(s).AsLong;
                        long shifted = shift >= 32 || shift <= -32 ? 0
                            : shift >= 0 ? v << (int)shift
                            : (int)((uint)v >> (int)-shift);
                        s.Add(Value.Int((int)shifted));
                        break;
                    }

                // Stack.
                case Op.Pop: Pop(s); break;
                case Op.Dup:
                    {
                        var v = Pop(s);
                        s.Add(v);
                        s.Add(v);
                        break;
                    }
                case Op.Exch:
                    {
                        var b = Pop(s);
                        var a = Pop(s);
                        s.Add(b);
                        s.Add(a);
                        break;
                    }
                case Op.Index:
                    {
                        var n = Pop(s).AsLong;
                        s.Add(n >= 0 && n < s.Count ? s[s.Count - 1 - (int)n] : Value.Int(0));
                        break;
                    }
                case Op.Copy:
                    {
                        var n = Pop(s).AsLong;
                        if (n < 0 || n > MaxStackDepth)
                            break;
                        for (var i = 0; i < n; i++)
                        {
                            var from = s.Count - (int)n;
                            s.Add(from >= 0 ? s[from] : Value.Int(0));
                        }
                        break;
                    }
                case Op.Roll:
                    {
                        var j = Pop(s).AsLong;
                        var n = Pop(s).AsLong;
                        if (n <= 0 || n > s.Count)
                            break;
                        // PLRM: n j roll moves the top n operands up j positions,
                        // circularly; a negative j moves them down.
                        var shift = (int)(((j % n) + n) % n);
                        if (shift == 0)
                            break;
                        var start = s.Count - (int)n;
                        var window = s.GetRange(start, (int)n);
                        for (var i = 0; i < n; i++)
                            s[start + (int)((i + shift) % n)] = window[i];
                        break;
                    }
            }
        }

        return true;
    }

    private static Value Pop(List<Value> s)
    {
        if (s.Count == 0)
            return Value.Int(0);
        var v = s[^1];
        s.RemoveAt(s.Count - 1);
        return v;
    }

    private static void Arith(List<Value> s, Func<double, double, double> op)
    {
        var b = Pop(s);
        var a = Pop(s);
        var r = op(a.Number, b.Number);
        s.Add(a.Kind == Kind.Int && b.Kind == Kind.Int && r is >= int.MinValue and <= int.MaxValue
            ? Value.Int((long)r)
            : Value.Real(r));
    }

    private static void KeepType(List<Value> s, Func<double, double> op)
    {
        var v = Pop(s);
        var r = op(v.Number);
        s.Add(v.Kind == Kind.Int && r is >= int.MinValue and <= int.MaxValue ? Value.Int((long)r) : Value.Real(r));
    }

    private static bool Equal(List<Value> s)
    {
        var b = Pop(s);
        var a = Pop(s);
        if ((a.Kind == Kind.Bool) != (b.Kind == Kind.Bool))
            return false;
        return a.Number == b.Number;
    }

    private static void Compare(List<Value> s, Func<double, double, bool> op)
    {
        var b = Pop(s).Number;
        var a = Pop(s).Number;
        s.Add(Value.Bool(op(a, b)));
    }

    private static void Logical(List<Value> s, Func<long, long, long> op)
    {
        var b = Pop(s);
        var a = Pop(s);
        if (a.Kind == Kind.Bool && b.Kind == Kind.Bool)
            s.Add(Value.Bool(op(a.IsTrue ? 1 : 0, b.IsTrue ? 1 : 0) != 0));
        else
            s.Add(Value.Int((int)op((int)a.AsLong, (int)b.AsLong)));
    }
}
