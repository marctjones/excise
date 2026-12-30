using System.Text;
using AwesomeAssertions;
using Excise.Objects.ColorSpaces;
using Excise.Objects.Primitives;
using Xunit;

namespace Excise.Objects.Tests.ColorSpaces;

/// <summary>
/// Type 4 (PostScript calculator) functions, ISO 32000-2 §7.10.5. Expected values
/// come from the PostScript Language Reference (3rd ed., chapter 8) operator
/// definitions, or from what mutool, Ghostscript and pdftoppm draw where the
/// language leaves an error case open (#2239).
/// </summary>
public class PdfCalculatorFunctionTests
{
    /// <summary>
    /// Acrobat's process-colorant tint transform for DeviceN [/Yellow /Black] into
    /// DeviceCMYK, verbatim from safedocs 0082167.pdf object 98 (#2239). It puts each
    /// input in its CMYK slot (Y, K) with 0 for C and M, then clamps each to 1. It
    /// uses <c>roll</c> with a negative count, <c>index</c>, <c>gt</c> and <c>if</c>;
    /// before #2239 the missing <c>gt</c> made it fail and the fill drew black.
    /// </summary>
    private const string AcrobatYellowBlack =
        "{0 0 0 0 6 4 roll 1 index 5 -1 roll add 4 1 roll 0 index 4 -1 roll add 3 1 roll pop pop " +
        "dup 1 gt {pop 1} if 4 1 roll dup 1 gt {pop 1} if 4 1 roll dup 1 gt {pop 1} if 4 1 roll " +
        "dup 1 gt {pop 1} if 4 1 roll}";

    [Theory]
    [InlineData(0.02, 0.09, 0, 0, 0.02, 0.09)]
    [InlineData(0.0, 1.0, 0, 0, 0, 1)]
    [InlineData(0.5, 0.25, 0, 0, 0.5, 0.25)]
    public void AcrobatProcessTintTransform_PlacesYellowAndBlack(
        double yellow, double black, double c, double m, double y, double k)
    {
        var function = Calculator(AcrobatYellowBlack, domain: [0, 1, 0, 1], range: [0, 1, 0, 1, 0, 1, 0, 1]);

        PdfFunctionEvaluator.IsUsable(function, resolve: null).Should().BeTrue();
        var result = PdfFunctionEvaluator.Evaluate(function, [yellow, black])!;
        result.Should().HaveCount(4);
        result[0].Should().BeApproximately(c, 1e-9);
        result[1].Should().BeApproximately(m, 1e-9);
        result[2].Should().BeApproximately(y, 1e-9);
        result[3].Should().BeApproximately(k, 1e-9);
    }

    /// <summary>
    /// Every operator of §7.10.5 Table 42 that is not otherwise exercised, with its
    /// PLRM result. Booleans come out as 1 / 0.
    /// </summary>
    [Theory]
    // Relational: each returns a boolean.
    [InlineData("3 2 gt", 1)]
    [InlineData("2 3 gt", 0)]
    [InlineData("2 2 ge", 1)]
    [InlineData("3 2 le", 0)]
    [InlineData("2 2 le", 1)]
    [InlineData("2 3 lt", 1)]
    [InlineData("2 2.0 eq", 1)]          // integer and real compare numerically
    [InlineData("2 3 ne", 1)]
    [InlineData("true 1 eq", 0)]         // a boolean never equals a number
    // Boolean on booleans, bitwise on integers.
    [InlineData("true not", 0)]
    [InlineData("5 not", -6)]
    [InlineData("12 10 and", 8)]
    [InlineData("12 10 or", 14)]
    [InlineData("12 10 xor", 6)]
    [InlineData("true false or", 1)]
    [InlineData("true false and", 0)]
    [InlineData("true true xor", 0)]
    [InlineData("1 3 bitshift", 8)]
    [InlineData("8 -3 bitshift", 1)]
    // Arithmetic.
    [InlineData("7 neg", -7)]
    [InlineData("3.2 ceiling", 4)]
    [InlineData("-3.2 ceiling", -3)]
    [InlineData("-3.2 floor", -4)]
    [InlineData("6.5 round", 7)]          // .5 rounds up, not to even
    [InlineData("-6.5 round", -6)]
    [InlineData("2.5 round", 3)]
    [InlineData("-3.7 truncate", -3)]
    [InlineData("3.7 cvi", 3)]
    [InlineData("-3.7 cvi", -3)]
    [InlineData("7 2 idiv", 3)]
    [InlineData("-7 2 idiv", -3)]
    [InlineData("-7 3 mod", -1)]          // sign of the dividend
    [InlineData("2 10 exp", 1024)]
    [InlineData("100 log", 2)]
    [InlineData("1 ln", 0)]
    [InlineData("-4 abs", 4)]
    [InlineData("9 sqrt", 3)]
    [InlineData("30 sin", 0.5)]           // degrees
    [InlineData("60 cos", 0.5)]
    [InlineData("1 -1 atan", 135)]        // degrees, 0..360
    [InlineData("0 -1 atan", 180)]
    [InlineData("7 2 div", 3.5)]
    [InlineData("5 3 sub", 2)]
    // Conditionals and stack.
    [InlineData("1 2 lt {5} {6} ifelse", 5)]
    [InlineData("2 1 lt {5} {6} ifelse", 6)]
    [InlineData("1 2 lt {5} if", 5)]
    [InlineData("9 2 1 lt {pop 5} if", 9)]
    [InlineData("3 lt {1} {0} ifelse", 1, 2.0)]   // input 2: 2 < 3
    [InlineData("1 2 3 2 index", 1)]
    [InlineData("1 2 3 3 -1 roll", 1)]
    [InlineData("1 2 exch", 1)]
    public void Operator_MatchesPostScriptDefinition(string program, double expected, double? input = null)
    {
        var function = input is { } value
            ? Calculator($"{{ {program} }}", domain: [-1000, 1000], range: [-2000, 2000])
            : Calculator($"{{ {program} }}", domain: [], range: [-2000, 2000]);

        var result = PdfFunctionEvaluator.Evaluate(function, input is { } v ? [v] : [])!;

        result.Should().HaveCount(1);
        result[0].Should().BeApproximately(expected, 1e-9, program);
    }

    /// <summary>
    /// A program that is not a calculator program is unusable: mutool, Ghostscript
    /// and pdftoppm all refuse it (#2239 probes), so <c>IsUsable</c> is false and
    /// Evaluate returns no colour.
    /// </summary>
    [Theory]
    [InlineData("{ foo 0 0 }")]               // unknown operator
    [InlineData("{ dup dup")]                  // unbalanced
    [InlineData("{ {1} }")]                    // a procedure that is not an if operand
    [InlineData("{ {1} {2} {3} ifelse }")]     // three procedures
    [InlineData("dup dup")]                    // no braces (all three references refuse it)
    public void InvalidProgram_IsUnusable(string program)
    {
        var function = Calculator(program, domain: [0, 1], range: [0, 1, 0, 1, 0, 1]);

        PdfFunctionEvaluator.IsUsable(function, resolve: null).Should().BeFalse();
        PdfFunctionEvaluator.Evaluate(function, 0.5).Should().BeNull();
    }

    /// <summary>
    /// Run-time errors are tolerated, as mutool and pdftoppm do: three pops of two
    /// inputs, then four 0.5s, draws CMYK (0.5,0.5,0.5,0.5) in both (#2239 probe
    /// dn_underflow), not nothing.
    /// </summary>
    [Fact]
    public void StackUnderflow_TakesZeroAndContinues()
    {
        var function = Calculator("{pop pop pop 0.5 0.5 0.5 0.5}", domain: [0, 1, 0, 1], range: [0, 1, 0, 1, 0, 1, 0, 1]);

        PdfFunctionEvaluator.IsUsable(function, resolve: null).Should().BeTrue();
        PdfFunctionEvaluator.Evaluate(function, [0.02, 0.09]).Should().Equal(0.5, 0.5, 0.5, 0.5);
    }

    /// <summary>
    /// Fewer operands than /Range outputs: the stack top is the last output and the
    /// missing ones are 0. mutool and pdftoppm draw {pop} on (0.02, 0.09) into
    /// DeviceCMYK as K = 0.02 (249,249,250 / 251,251,251; probe dn_tooshort).
    /// </summary>
    [Fact]
    public void FewerOperandsThanOutputs_MissingLowerOutputsAreZero()
    {
        var function = Calculator("{pop}", domain: [0, 1, 0, 1], range: [0, 1, 0, 1, 0, 1, 0, 1]);

        PdfFunctionEvaluator.Evaluate(function, [0.02, 0.09]).Should().Equal(0, 0, 0, 0.02);
    }

    /// <summary>
    /// <c>x 0 div</c>: all three references draw the /Range maximum (white, probe
    /// sep_divzero). Before #2239 excise pushed 0, i.e. black.
    /// </summary>
    [Fact]
    public void DivideByZero_ClipsToRangeBySign()
    {
        var positive = Calculator("{0 div}", domain: [0, 1], range: [0, 1]);
        PdfFunctionEvaluator.Evaluate(positive, 0.2).Should().Equal(1.0);

        var negative = Calculator("{neg 0 div}", domain: [0, 1], range: [0, 1]);
        PdfFunctionEvaluator.Evaluate(negative, 0.2).Should().Equal(0.0);
    }

    /// <summary>§7.10.1: inputs outside /Domain are clipped before the program runs.</summary>
    [Fact]
    public void InputsAreClippedToDomain()
    {
        var function = Calculator("{ }", domain: [0, 0.5], range: [0, 10]);

        PdfFunctionEvaluator.Evaluate(function, 3.0).Should().Equal(0.5);
    }

    /// <summary>
    /// Ghostscript and pdftoppm evaluate <c>{dup dup} 2</c> as <c>{dup dup}</c>
    /// (probe x_trailing); pdfium's bug_440028542.pdf has <c>{ dup } % comment</c>.
    /// </summary>
    [Theory]
    [InlineData("{ 2 mul } 2")]
    [InlineData("{ 2 mul } % double it")]
    public void TextAfterTheClosingBrace_IsIgnored(string program)
    {
        var function = Calculator(program, domain: [0, 1], range: [0, 1]);

        PdfFunctionEvaluator.Evaluate(function, 0.25).Should().Equal(0.5);
    }

    [Fact]
    public void CommentsAreIgnored()
    {
        var function = Calculator("{ % double it\n 2 mul }", domain: [0, 1], range: [0, 1]);

        PdfFunctionEvaluator.Evaluate(function, 0.25).Should().Equal(0.5);
    }

    internal static PdfStream Calculator(string program, double[] domain, double[] range)
        => new(Encoding.Latin1.GetBytes(program))
        {
            ["FunctionType"] = new PdfInteger(4),
            ["Domain"] = Numbers(domain),
            ["Range"] = Numbers(range)
        };

    internal static PdfArray Numbers(params double[] values)
    {
        var array = new PdfArray();
        foreach (var value in values)
            array.Add(value);
        return array;
    }
}
