using System;
using System.Collections.Generic;
using System.Linq;
using AwesomeAssertions;
using Excise.Objects.ColorSpaces;
using Excise.Objects.Primitives;
using Xunit;

namespace Excise.Objects.Tests.ColorSpaces;

/// <summary>
/// #2358: <see cref="PdfFunctionEvaluator.Prepare"/> reads a function once for a
/// shading grid. It must give exactly the values
/// <see cref="PdfFunctionEvaluator.Evaluate(PdfObject?, double[], Func{PdfObject, PdfObject}?)"/>
/// gives, bit for bit, at every input, inside and outside /Domain.
/// </summary>
public class PreparedPdfFunctionTests
{
    public static TheoryData<string> Functions => new(Catalogue().Keys);

    [Theory]
    [MemberData(nameof(Functions))]
    public void Prepared_GivesExactlyWhatEvaluateGives(string name)
    {
        var (function, resolve, inputCount, prepared) = Catalogue()[name];
        var preparedFunction = PdfFunctionEvaluator.Prepare(function, resolve);
        preparedFunction.IsPrepared.Should().Be(prepared, $"{name} {(prepared ? "runs prepared" : "goes to Evaluate")}");

        var random = new Random(2358);
        var values = new[] { -0.5, 0.0, 0.25, 0.5, 0.999, 1.0, 1.5 };
        for (var trial = 0; trial < 400; trial++)
        {
            var inputs = new double[inputCount];
            for (var i = 0; i < inputCount; i++)
                inputs[i] = trial < 49 ? values[(trial / (i == 0 ? 1 : 7)) % 7] : (random.NextDouble() * 1.6) - 0.3;

            var expected = PdfFunctionEvaluator.Evaluate(function, (double[])inputs.Clone(), resolve);
            var actual = preparedFunction.Evaluate(inputs);
            if (expected == null)
            {
                actual.Should().BeNull($"{name} at ({string.Join(", ", inputs)})");
                continue;
            }

            actual.Should().NotBeNull($"{name} at ({string.Join(", ", inputs)})");
            actual!.Select(BitConverter.DoubleToInt64Bits).Should().Equal(
                expected.Select(BitConverter.DoubleToInt64Bits),
                $"{name} at ({string.Join(", ", inputs)}) must be bit-identical to Evaluate");
        }
    }

    [Fact]
    public void Prepared_ReusesItsOutputArray()
    {
        var prepared = PdfFunctionEvaluator.Prepare(Exponential(n: 1), resolve: null);

        var first = prepared.Evaluate(new[] { 0.25 });
        var second = prepared.Evaluate(new[] { 0.75 });

        second.Should().BeSameAs(first, "a shading grid reads each result before the next call, so nothing is allocated per sample");
        second![0].Should().Be(0.75);
    }

    private static Dictionary<string, (PdfObject? Function, Func<PdfObject, PdfObject>? Resolve, int Inputs, bool Prepared)> Catalogue()
    {
        var indirectSampled = Sampled(new byte[] { 0, 255, 128, 64 }, sizes: new[] { 2, 2 }, bps: 8, range: new[] { 0.0, 1.0 });
        var indirect = new PdfReference(7);
        PdfObject Resolve(PdfObject o) => o is PdfReference { ObjectNum: 7 } ? indirectSampled : o;

        return new()
        {
            ["sampled 2-in 1-bit 3-out (Altona)"] = (
                Sampled(new byte[] { 0x67, 0xD0 }, sizes: new[] { 2, 2 }, bps: 1, range: new[] { 0.0, 1, 0, 1, 0, 1 }),
                null, 2, true),
            ["sampled 2-in 8-bit, encode, decode, clipping range"] = (
                Sampled(
                    new byte[] { 0, 40, 80, 120, 160, 200, 240, 255, 10, 20, 30, 40 },
                    sizes: new[] { 3, 2 },
                    bps: 8,
                    range: new[] { 0.1, 0.9, -1, 1 },
                    domain: new[] { 0.2, 0.8, 0, 1 },
                    encode: new[] { 2, 0.0, 0, 1 },
                    decode: new[] { 0.0, 1, -1, 1 }),
                null, 2, true),
            ["sampled 1-in 16-bit, inverted domain"] = (
                Sampled(new byte[] { 0, 0, 0x80, 0, 0xFF, 0xFF }, sizes: new[] { 3 }, bps: 16, range: new[] { 0.0, 1 }, domain: new[] { 1.0, 0 }),
                null, 1, true),
            ["sampled 3-in 4-bit, one sample wide"] = (
                Sampled(new byte[] { 0x1F, 0x3C, 0x5A, 0x78 }, sizes: new[] { 1, 2, 2 }, bps: 4, range: new[] { 0.0, 1, 0, 1 }),
                null, 3, true),
            ["sampled with too few samples"] = (
                Sampled(new byte[] { 200 }, sizes: new[] { 2, 2 }, bps: 8, range: new[] { 0.0, 1 }),
                null, 2, true),
            ["sampled with too few inputs given"] = (
                Sampled(new byte[] { 0, 85, 170, 255 }, sizes: new[] { 2, 2 }, bps: 8, range: new[] { 0.0, 1 }),
                null, 1, true),
            ["sampled through a reference"] = (indirect, Resolve, 2, true),
            ["exponential linear"] = (Exponential(n: 1), null, 1, true),
            ["exponential N=2.2, domain and range"] = (
                Exponential(n: 2.2, c0: new[] { 0.0, 1, 0.5 }, c1: new[] { 1.0, 0 }, domain: new[] { 0.0, 1 }, range: new[] { 0.0, 1, 0.2, 0.8, 0, 1 }),
                null, 1, true),
            ["exponential N=0.5 with no domain (NaN below 0 goes to range)"] = (
                Exponential(n: 0.5, range: new[] { 0.25, 1 }), null, 1, true),
            ["exponential N=0.5, NaN with no range"] = (Exponential(n: 0.5), null, 1, true),
            ["exponential given two inputs"] = (Exponential(n: 3), null, 2, true),
            ["array of sampled and exponential"] = (
                new PdfArray(
                    Sampled(new byte[] { 0, 255, 128, 64 }, sizes: new[] { 2, 2 }, bps: 8, range: new[] { 0.0, 1 }),
                    Exponential(n: 1)),
                null, 2, true),
            ["array with a calculator entry"] = (
                new PdfArray(Exponential(n: 1), Calculator("{ 2 mul }", 1)), null, 1, false),
            ["empty array"] = (new PdfArray(), null, 1, false),
            ["calculator"] = (Calculator("{ 1 index 720 mul sin 0.5 mul 0.5 add exch dup mul }", 3, inputs: 2), null, 2, false),
            ["stitching"] = (Stitching(), null, 1, false),
            ["unknown type"] = (new PdfDictionary { ["FunctionType"] = new PdfInteger(9) }, null, 1, false),
            ["sampled without samples"] = (
                new PdfDictionary { ["FunctionType"] = new PdfInteger(0), ["Size"] = Numbers(2) }, null, 1, false),
            ["not a function"] = (new PdfInteger(3), null, 1, false),
            ["null"] = (null, null, 1, false),
        };
    }

    private static PdfStream Sampled(
        byte[] data,
        int[] sizes,
        int bps,
        double[] range,
        double[]? domain = null,
        double[]? encode = null,
        double[]? decode = null)
    {
        var function = new PdfStream(data)
        {
            ["FunctionType"] = new PdfInteger(0),
            ["Size"] = Numbers(sizes.Select(s => (double)s).ToArray()),
            ["BitsPerSample"] = new PdfInteger(bps),
            ["Range"] = Numbers(range),
            ["Domain"] = Numbers(domain ?? Enumerable.Range(0, sizes.Length).SelectMany(_ => new[] { 0.0, 1.0 }).ToArray()),
        };
        if (encode != null)
            function["Encode"] = Numbers(encode);
        if (decode != null)
            function["Decode"] = Numbers(decode);
        return function;
    }

    private static PdfDictionary Exponential(
        double n,
        double[]? c0 = null,
        double[]? c1 = null,
        double[]? domain = null,
        double[]? range = null)
    {
        var function = new PdfDictionary
        {
            ["FunctionType"] = new PdfInteger(2),
            ["N"] = new PdfReal(n),
        };
        if (c0 != null)
            function["C0"] = Numbers(c0);
        if (c1 != null)
            function["C1"] = Numbers(c1);
        if (domain != null)
            function["Domain"] = Numbers(domain);
        if (range != null)
            function["Range"] = Numbers(range);
        return function;
    }

    private static PdfStream Calculator(string program, int outputs, int inputs = 1) => new(System.Text.Encoding.Latin1.GetBytes(program))
    {
        ["FunctionType"] = new PdfInteger(4),
        ["Domain"] = Numbers(Enumerable.Range(0, inputs).SelectMany(_ => new[] { 0.0, 1.0 }).ToArray()),
        ["Range"] = Numbers(Enumerable.Range(0, outputs).SelectMany(_ => new[] { 0.0, 1.0 }).ToArray()),
    };

    private static PdfDictionary Stitching() => new()
    {
        ["FunctionType"] = new PdfInteger(3),
        ["Domain"] = Numbers(0, 1),
        ["Functions"] = new PdfArray(Exponential(n: 1), Exponential(n: 2)),
        ["Bounds"] = Numbers(0.5),
        ["Encode"] = Numbers(0, 1, 0, 1),
    };

    private static PdfArray Numbers(params double[] values)
    {
        var array = new PdfArray();
        foreach (var value in values)
            array.Add(value);
        return array;
    }
}
