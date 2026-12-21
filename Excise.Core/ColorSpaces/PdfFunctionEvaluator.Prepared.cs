using Excise.Core.Primitives;

namespace Excise.Core.ColorSpaces;

internal static partial class PdfFunctionEvaluator
{
    /// <summary>
    /// Reads <paramref name="funcObj"/> once for evaluating it many times, as a
    /// shading grid does (#2358). The result gives the same values as
    /// <see cref="Evaluate(PdfObject?, double[], Func{PdfObject, PdfObject}?)"/>:
    /// Type 0 and Type 2 functions, and arrays of them, run the same arithmetic in
    /// the same order on arrays read here; anything else is evaluated by
    /// <c>Evaluate</c> itself. The dictionary is read when this is called, so
    /// prepare again after the function is edited.
    /// </summary>
    public static PreparedPdfFunction Prepare(PdfObject? funcObj, Func<PdfObject, PdfObject>? resolve)
    {
        var reader = new Reader(resolve);
        if (PrepareNode(funcObj, reader, depth: 0) is not { } root)
            return new PreparedPdfFunction(inputs => Evaluate(funcObj, inputs, reader, depth: 0), isPrepared: false);

        var outputs = new double[root.OutputCount];
        return new PreparedPdfFunction(
            inputs =>
            {
                root.Evaluate(inputs, outputs);
                return outputs;
            },
            isPrepared: true);
    }

    private static readonly double[] DefaultC0 = { 0.0 };
    private static readonly double[] DefaultC1 = { 1.0 };

    /// <summary>The prepared form, or null where only <c>Evaluate</c> itself will do.</summary>
    private static PreparedNode? PrepareNode(PdfObject? funcObj, Reader reader, int depth)
    {
        if (funcObj == null || depth > MaxFunctionNesting)
            return null;

        funcObj = reader.Resolve(funcObj);
        if (funcObj is PdfArray { Count: > 0 } arr)
        {
            var children = new PreparedNode[arr.Count];
            var outputs = 0;
            for (var i = 0; i < arr.Count; i++)
            {
                if (PrepareNode(arr[i], reader, depth + 1) is not { } child)
                    return null;
                children[i] = child;
                outputs += child.OutputCount;
            }

            return new ArrayNode(children, outputs);
        }

        if (funcObj is not PdfDictionary func)
            return null;

        var domain = reader.GetNumberArray(func, "Domain");
        var range = reader.GetNumberArray(func, "Range");
        switch (reader.GetInt(func, "FunctionType", -1))
        {
            case 0 when GetSampledFunctionData(func, reader) is { } sampled:
                return new SampledNode(domain, range, sampled);
            case 2:
                return new ExponentialNode(
                    domain,
                    range,
                    reader.GetNumber(func, "N", 1.0),
                    reader.GetNumberArray(func, "C0") ?? DefaultC0,
                    reader.GetNumberArray(func, "C1") ?? DefaultC1);
            default:
                return null;
        }
    }

    /// <summary>One prepared function, or one entry of a prepared array, with a fixed output count.</summary>
    private abstract class PreparedNode
    {
        public abstract int OutputCount { get; }

        /// <summary>Writes the outputs to <paramref name="outputs"/> (OutputCount long).
        /// A prepared Type 0 or Type 2 function has a value at every input.</summary>
        public abstract void Evaluate(double[] inputs, Span<double> outputs);
    }

    private sealed class ArrayNode(PreparedNode[] children, int outputs) : PreparedNode
    {
        public override int OutputCount => outputs;

        public override void Evaluate(double[] inputs, Span<double> result)
        {
            var offset = 0;
            foreach (var child in children)
            {
                child.Evaluate(inputs, result.Slice(offset, child.OutputCount));
                offset += child.OutputCount;
            }
        }
    }

    /// <summary>The steps <c>Evaluate</c> takes around every typed function: clip the
    /// inputs to /Domain, then NaN to the /Range minimum (or 0) and clip to /Range.</summary>
    private abstract class DictionaryNode(double[]? domain, double[]? range, int outputs) : PreparedNode
    {
        // Scratch for the clipped inputs. A prepared function is used by one caller
        // at a time (see PreparedPdfFunction).
        private double[] _clipped = Array.Empty<double>();

        public override int OutputCount => outputs;

        public override void Evaluate(double[] inputs, Span<double> result)
        {
            var clipped = inputs;
            if (domain is { Length: >= 2 })
            {
                if (_clipped.Length != inputs.Length)
                    _clipped = new double[inputs.Length];
                inputs.CopyTo(_clipped, 0);
                clipped = _clipped;
                for (var i = 0; i < clipped.Length && i * 2 + 1 < domain.Length; i++)
                {
                    var lo = Math.Min(domain[i * 2], domain[i * 2 + 1]);
                    var hi = Math.Max(domain[i * 2], domain[i * 2 + 1]);
                    clipped[i] = Math.Clamp(clipped[i], lo, hi);
                }
            }

            EvaluateTyped(clipped, result);
            for (var i = 0; i < result.Length; i++)
            {
                if (double.IsNaN(result[i]))
                    result[i] = range != null && i * 2 < range.Length ? range[i * 2] : 0;
            }

            if (range is { Length: >= 2 })
            {
                for (var i = 0; i < result.Length && i * 2 + 1 < range.Length; i++)
                {
                    var lo = Math.Min(range[i * 2], range[i * 2 + 1]);
                    var hi = Math.Max(range[i * 2], range[i * 2 + 1]);
                    result[i] = Math.Clamp(result[i], lo, hi);
                }
            }
        }

        protected abstract void EvaluateTyped(double[] inputs, Span<double> result);
    }

    /// <summary><see cref="EvaluateSampled"/> with its per-call arrays kept.</summary>
    private sealed class SampledNode : DictionaryNode
    {
        private readonly SampledFunctionData _sampled;
        private readonly int[] _lows;
        private readonly int[] _highs;
        private readonly double[] _fractions;

        public SampledNode(double[]? domain, double[]? range, SampledFunctionData sampled)
            : base(domain, range, sampled.OutputComponentCount)
        {
            _sampled = sampled;
            _lows = new int[sampled.Sizes.Length];
            _highs = new int[sampled.Sizes.Length];
            _fractions = new double[sampled.Sizes.Length];
        }

        protected override void EvaluateTyped(double[] inputs, Span<double> result)
        {
            var sampled = _sampled;
            var sizes = sampled.Sizes;
            var dims = sizes.Length;
            for (var dim = 0; dim < dims; dim++)
            {
                var coordinate = SampleCoordinate(sampled, inputs, dim);
                _lows[dim] = (int)Math.Floor(coordinate);
                _highs[dim] = Math.Min(_lows[dim] + 1, sizes[dim] - 1);
                _fractions[dim] = coordinate - _lows[dim];
            }

            var components = sampled.OutputComponentCount;
            result.Clear();
            var vertexCount = 1 << dims;
            for (var vertex = 0; vertex < vertexCount; vertex++)
            {
                double weight = 1.0;
                var index = 0;
                var stride = 1;
                for (var dim = 0; dim < dims; dim++)
                {
                    var high = ((vertex >> dim) & 1) != 0;
                    index += (high ? _highs[dim] : _lows[dim]) * stride;
                    stride *= sizes[dim];
                    weight *= high ? _fractions[dim] : 1 - _fractions[dim];
                }

                var sampleOffset = index * components;
                for (var c = 0; c < components; c++)
                {
                    var sampleIndex = sampleOffset + c;
                    var value = sampleIndex < sampled.Samples.Length ? sampled.Samples[sampleIndex] : 0;
                    result[c] += value * weight;
                }
            }

            for (var c = 0; c < components; c++)
            {
                if (c * 2 + 1 < sampled.Decode.Length)
                {
                    var min = sampled.Decode[c * 2];
                    var max = sampled.Decode[c * 2 + 1];
                    result[c] = result[c] * (max - min) + min;
                }
                if (c * 2 + 1 < sampled.Range.Length)
                    result[c] = Math.Clamp(result[c], sampled.Range[c * 2], sampled.Range[c * 2 + 1]);
            }
        }
    }

    /// <summary><see cref="EvaluateExponential"/> with /N, /C0 and /C1 read once.</summary>
    private sealed class ExponentialNode(double[]? domain, double[]? range, double n, double[] c0, double[] c1)
        : DictionaryNode(domain, range, Math.Max(c0.Length, c1.Length))
    {
        protected override void EvaluateTyped(double[] inputs, Span<double> result)
        {
            var t = inputs.Length > 0 ? inputs[0] : 0;
            for (var i = 0; i < result.Length; i++)
            {
                var v0 = i < c0.Length ? c0[i] : 0;
                var v1 = i < c1.Length ? c1[i] : 1;
                result[i] = v0 + Math.Pow(t, n) * (v1 - v0);
            }
        }
    }

    /// <summary>
    /// <see cref="ResolveSampleCoordinates"/> for one dimension: the input clipped to
    /// the sampled function's domain, encoded, and clipped to the sample grid.
    /// </summary>
    private static double SampleCoordinate(SampledFunctionData sampled, double[] inputs, int dim)
    {
        var input = dim < inputs.Length ? inputs[dim] : 0.0;
        var d0 = sampled.Domain.Length > dim * 2 ? sampled.Domain[dim * 2] : 0.0;
        var d1 = sampled.Domain.Length > dim * 2 + 1 ? sampled.Domain[dim * 2 + 1] : 1.0;
        var e0 = sampled.Encode.Length > dim * 2 ? sampled.Encode[dim * 2] : 0.0;
        var e1 = sampled.Encode.Length > dim * 2 + 1 ? sampled.Encode[dim * 2 + 1] : sampled.Sizes[dim] - 1;
        input = Math.Clamp(input, Math.Min(d0, d1), Math.Max(d0, d1));
        var encoded = Math.Abs(d1 - d0) > double.Epsilon
            ? e0 + (input - d0) * (e1 - e0) / (d1 - d0)
            : e0;
        return Math.Clamp(encoded, 0, sampled.Sizes[dim] - 1);
    }

    /// <summary>
    /// A function read once by <see cref="Prepare"/>. Not thread-safe: one caller
    /// evaluates it at a time.
    /// </summary>
    internal sealed class PreparedPdfFunction(Func<double[], double[]?> evaluate, bool isPrepared)
    {
        /// <summary>True when the function runs prepared, false when each call goes to <c>Evaluate</c> (tests).</summary>
        internal bool IsPrepared => isPrepared;

        /// <summary>
        /// The function's outputs at <paramref name="inputs"/>, or null where
        /// <c>Evaluate</c> gives null. The array may be reused by the next call:
        /// read it before calling again.
        /// </summary>
        public double[]? Evaluate(double[] inputs) => evaluate(inputs);
    }
}
