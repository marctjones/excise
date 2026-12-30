using Excise.Objects.Primitives;

namespace Excise.Objects.ColorSpaces;

internal static partial class PdfFunctionEvaluator
{
    /// <summary>
    /// Reads <paramref name="funcObj"/> once for evaluating it many times, as a
    /// shading grid does (#2358). The result gives the same values as
    /// <see cref="Evaluate(PdfObject?, double[], Func{PdfObject, PdfObject}?)"/>:
    /// Type 0 and Type 2 functions, and arrays of them, run the same code on arrays
    /// read here; anything else is evaluated by <c>Evaluate</c> itself. The dictionary is read when this is called, so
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
    /// inputs to /Domain, then finish the outputs.</summary>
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
                ClipToPairs(clipped, domain);
            }

            EvaluateTyped(clipped, result);
            FinishOutputs(result, range);
        }

        protected abstract void EvaluateTyped(double[] inputs, Span<double> result);
    }

    private sealed class SampledNode(double[]? domain, double[]? range, SampledFunctionData sampled)
        : DictionaryNode(domain, range, sampled.OutputComponentCount)
    {
        protected override void EvaluateTyped(double[] inputs, Span<double> result) => Sample(sampled, inputs, result);
    }

    private sealed class ExponentialNode(double[]? domain, double[]? range, double n, double[] c0, double[] c1)
        : DictionaryNode(domain, range, Math.Max(c0.Length, c1.Length))
    {
        protected override void EvaluateTyped(double[] inputs, Span<double> result) => Interpolate(n, c0, c1, inputs, result);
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
