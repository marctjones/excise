using AwesomeAssertions;
using Excise.Objects.ColorSpaces;
using Excise.Objects.Primitives;
using Xunit;
using static Excise.Objects.Tests.ColorSpaces.PdfCalculatorFunctionTests;

namespace Excise.Objects.Tests.ColorSpaces;

/// <summary>
/// #2238: any value in a function dictionary may be an indirect reference
/// (ISO 32000-2 §7.3.10). Before the fix a stitching function whose /Functions,
/// /Bounds or /Encode was indirect had no sub-functions and the shading drew
/// black. Expected values are §7.10.3 / §7.10.4 arithmetic.
/// </summary>
public class PdfFunctionIndirectObjectTests
{
    private readonly Dictionary<int, PdfObject> _objects = new();

    private PdfReference Indirect(int number, PdfObject value)
    {
        _objects[number] = value;
        return new PdfReference(number);
    }

    private PdfObject Resolve(PdfObject obj)
        => obj is PdfReference reference && _objects.TryGetValue(reference.ObjectNum, out var value) ? value : obj;

    private static PdfDictionary Exponential(double[] c0, double[] c1) => new()
    {
        ["FunctionType"] = new PdfInteger(2),
        ["Domain"] = Numbers(0, 1),
        ["C0"] = Numbers(c0),
        ["C1"] = Numbers(c1),
        ["N"] = new PdfInteger(1)
    };

    /// <summary>
    /// Two red-to-blue bands split at 0.5, each band encoded 0..1. At t = 0.25 the
    /// first band is at 0.5; at t = 0.875 the second band is at 0.75.
    /// </summary>
    [Fact]
    public void Stitching_IndirectFunctionsBoundsEncodeAndElements_Resolve()
    {
        var stitching = new PdfDictionary
        {
            ["FunctionType"] = new PdfInteger(3),
            ["Domain"] = Indirect(20, Numbers(0, 1)),
            ["Functions"] = Indirect(21, new PdfArray(
                Indirect(22, Exponential([1, 0, 0], [0, 0, 1])),
                Indirect(23, Exponential([1, 0, 0], [0, 0, 1])))),
            ["Bounds"] = Indirect(24, new PdfArray(Indirect(25, new PdfReal(0.5)))),
            ["Encode"] = Indirect(26, Numbers(0, 1, 0, 1)),
        };

        PdfFunctionEvaluator.IsUsable(stitching, Resolve).Should().BeTrue();
        AssertClose(PdfFunctionEvaluator.Evaluate(stitching, 0.25, Resolve), 0.5, 0, 0.5);
        AssertClose(PdfFunctionEvaluator.Evaluate(stitching, 0.875, Resolve), 0.25, 0, 0.75);
    }

    [Fact]
    public void Exponential_IndirectC0C1AndN_Resolve()
    {
        var function = new PdfDictionary
        {
            ["FunctionType"] = Indirect(30, new PdfInteger(2)),
            ["Domain"] = Numbers(0, 1),
            ["C0"] = Indirect(31, Numbers(0, 0, 0)),
            ["C1"] = Indirect(32, Numbers(1, 0.5, 0)),
            ["N"] = Indirect(33, new PdfInteger(2)),
        };

        AssertClose(PdfFunctionEvaluator.Evaluate(function, 0.5, Resolve), 0.25, 0.125, 0);
    }

    /// <summary>A Type 4 program's /Range (its output count) may be indirect too.</summary>
    [Fact]
    public void Calculator_IndirectRange_SetsOutputCountAndClips()
    {
        var function = Calculator("{ dup 2 mul }", domain: [0, 1], range: []);
        function["Range"] = Indirect(40, Numbers(0, 1, 0, 1));

        AssertClose(PdfFunctionEvaluator.Evaluate(function, 0.75, Resolve), 0.75, 1.0);
    }

    [Fact]
    public void FunctionArray_IndirectElements_Resolve()
    {
        var functions = new PdfArray(
            Indirect(50, Exponential([0], [1])),
            Indirect(51, Exponential([1], [0])));

        AssertClose(PdfFunctionEvaluator.Evaluate(Indirect(52, functions), 0.25, Resolve), 0.25, 0.75);
    }

    /// <summary>
    /// A stitching function that lists itself must end, not overflow the stack
    /// (an uncatchable crash).
    /// </summary>
    [Fact]
    public void SelfReferentialStitching_IsUnusableAndDoesNotRecurseForever()
    {
        var stitching = new PdfDictionary
        {
            ["FunctionType"] = new PdfInteger(3),
            ["Domain"] = Numbers(0, 1),
            ["Bounds"] = Numbers(),
            ["Encode"] = Numbers(0, 1),
        };
        stitching["Functions"] = new PdfArray(Indirect(60, stitching));

        PdfFunctionEvaluator.IsUsable(stitching, Resolve).Should().BeFalse();
        PdfFunctionEvaluator.Evaluate(stitching, 0.5, Resolve).Should().BeNull();
    }

    private static void AssertClose(double[]? actual, params double[] expected)
    {
        actual.Should().NotBeNull();
        actual!.Should().HaveCount(expected.Length);
        for (var i = 0; i < expected.Length; i++)
            actual[i].Should().BeApproximately(expected[i], 1e-9, $"component {i}");
    }
}
