using Excise.Objects.Primitives;
using System.Runtime.CompilerServices;

namespace Excise.Objects.ColorSpaces;

/// <summary>
/// Evaluates PDF functions (ISO 32000-2 §7.10): Types 0, 2, 3 and 4, and arrays of
/// 1-output functions.
/// </summary>
/// <remarks>
/// <para><b>Indirect objects.</b> Any value in a function dictionary may be an indirect
/// reference (§7.3.10), including /Functions, /Bounds, /Encode and the elements of
/// any array (#2238). Every read goes through <see cref="Reader"/>, which resolves
/// with the caller's resolver; there is no per-key resolution.</para>
/// <para><b>Unusable functions.</b> <see cref="IsUsable(PdfObject?, Func{PdfObject, PdfObject}?)"/>
/// is false for a function no reference renderer will evaluate: an unknown
/// /FunctionType, a Type 4 program that does not compile, a Type 0 without loadable
/// samples, a Type 3 without usable sub-functions, an array with an unusable entry.
/// Callers must not turn that into a colour. mutool, Ghostscript and pdftoppm leave a
/// shading built on one unpainted, and Ghostscript and pdftoppm ignore the
/// <c>cs</c>/<c>scn</c> that selects a colour space built on one, so the previous
/// colour stays (#2239 probes). <see cref="Evaluate(PdfObject?, double[], Func{PdfObject, PdfObject}?)"/>
/// returns null for an unusable function.</para>
/// <para>Inputs are clipped to /Domain and outputs to /Range for every type, as
/// §7.10.1 requires.</para>
/// </remarks>
internal static partial class PdfFunctionEvaluator
{
    private static readonly ConditionalWeakTable<PdfDictionary, CachedFunctionData> s_functionData = new();
    private const int MaxSampledFunctionInputDimensions = 16;

    // A Type 3 or an array may name itself (directly or through others); stop there
    // instead of overflowing the stack.
    private const int MaxFunctionNesting = 16;

    private sealed class CachedFunctionData
    {
        public bool SampledInitialized { get; set; }
        public SampledFunctionData? Sampled { get; set; }
        public bool CalculatorInitialized { get; set; }
        public PdfCalculatorFunction? Calculator { get; set; }
    }

    private sealed record SampledFunctionData(
        int[] Sizes,
        int OutputComponentCount,
        double[] Domain,
        double[] Encode,
        double[] Decode,
        double[] Range,
        double[] Samples);

    /// <summary>
    /// Resolves every value read from a function dictionary through one path.
    /// </summary>
    private readonly struct Reader(Func<PdfObject, PdfObject>? resolve)
    {
        public bool CanResolve => resolve != null;

        public PdfObject? Resolve(PdfObject? obj)
        {
            if (obj == null || resolve == null || obj is not PdfReference)
                return obj;
            return resolve(obj);
        }

        public PdfObject? Get(PdfDictionary dict, string key) => Resolve(dict.GetOptional(key));

        public int GetInt(PdfDictionary dict, string key, int fallback)
            => Get(dict, key) is { } value and (PdfInteger or PdfReal) ? value.GetInt() : fallback;

        public double GetNumber(PdfDictionary dict, string key, double fallback)
            => Get(dict, key) is { } value and (PdfInteger or PdfReal) ? value.GetNumber() : fallback;

        /// <summary>The array at <paramref name="key"/> as numbers, or null when it is
        /// absent, not an array, or holds a non-number.</summary>
        public double[]? GetNumberArray(PdfDictionary dict, string key)
        {
            if (Get(dict, key) is not PdfArray arr)
                return null;

            var result = new double[arr.Count];
            for (var i = 0; i < arr.Count; i++)
            {
                var element = Resolve(arr[i]);
                if (element is not (PdfInteger or PdfReal))
                    return null;
                result[i] = element.GetNumber();
            }

            return result;
        }
    }

    public static double[]? Evaluate(PdfObject? funcObj, double t)
        => Evaluate(funcObj, new[] { t });

    public static double[]? Evaluate(PdfObject? funcObj, double[] inputs)
        => Evaluate(funcObj, inputs, resolve: null);

    public static double[]? Evaluate(PdfObject? funcObj, double t, Func<PdfObject, PdfObject>? resolve)
        => Evaluate(funcObj, new[] { t }, resolve);

    /// <summary>
    /// Evaluate a function, or an array of 1-output functions whose results are
    /// concatenated. Null when the function is unusable (see the type remarks).
    /// </summary>
    public static double[]? Evaluate(PdfObject? funcObj, double[] inputs, Func<PdfObject, PdfObject>? resolve)
        => Evaluate(funcObj, inputs, new Reader(resolve), depth: 0);

    /// <summary>
    /// False when no reference renderer would evaluate this function; see the type
    /// remarks for what callers do instead.
    /// </summary>
    public static bool IsUsable(PdfObject? funcObj, Func<PdfObject, PdfObject>? resolve)
        => Examine(funcObj, resolve) != null;

    /// <summary>About how many steps one evaluation takes. 0 for a function that is not usable.</summary>
    public static long EvaluationCost(PdfObject? funcObj, Func<PdfObject, PdfObject>? resolve)
        => Examine(funcObj, resolve) ?? 0;

    // Functions can share parts, so a few that name each other several times stand for a huge tree (#2744).
    private const int MaxFunctionParts = 10_000;

    private static long? Examine(PdfObject? funcObj, Func<PdfObject, PdfObject>? resolve)
    {
        var parts = 0;
        long cost = 0;
        return IsUsable(funcObj, new Reader(resolve), depth: 0, ref parts, ref cost) ? cost : null;
    }

    private static bool IsUsable(PdfObject? funcObj, Reader reader, int depth, ref int parts, ref long cost)
    {
        if (depth > MaxFunctionNesting || ++parts > MaxFunctionParts)
            return false;

        funcObj = reader.Resolve(funcObj);
        if (funcObj is PdfArray arr)
        {
            if (arr.Count == 0)
                return false;
            foreach (var item in arr)
            {
                if (!IsUsable(item, reader, depth + 1, ref parts, ref cost))
                    return false;
            }
            return true;
        }

        if (funcObj is not PdfDictionary func)
            return false;

        cost++;
        switch (reader.GetInt(func, "FunctionType", -1))
        {
            case 0:
                return GetSampledFunctionData(func, reader) != null;
            case 2:
                return true;
            case 3:
                if (reader.Get(func, "Functions") is not PdfArray { Count: > 0 } functions)
                    return false;
                foreach (var function in functions)
                {
                    if (!IsUsable(function, reader, depth + 1, ref parts, ref cost))
                        return false;
                }
                return true;
            case 4:
                if (func is not PdfStream stream || GetCalculator(stream) is not { } calculator)
                    return false;
                cost += calculator.Length;
                return true;
            default:
                return false;
        }
    }

    private static double[]? Evaluate(PdfObject? funcObj, double[] inputs, Reader reader, int depth)
    {
        if (funcObj == null || depth > MaxFunctionNesting)
            return null;

        funcObj = reader.Resolve(funcObj);

        if (funcObj is PdfArray arr)
        {
            // §8.7.4.5: an array of n 1-output functions, one per colour component.
            // A component that cannot be evaluated makes the whole colour unusable;
            // skipping it would shift every later component.
            if (arr.Count == 0)
                return null;
            var results = new List<double>();
            foreach (var item in arr)
            {
                var r = Evaluate(item, inputs, reader, depth + 1);
                if (r == null)
                    return null;
                results.AddRange(r);
            }

            return results.ToArray();
        }

        if (funcObj is not PdfDictionary func)
            return null;

        var domain = reader.GetNumberArray(func, "Domain");
        if (!IsWithinPairs(inputs, domain))
        {
            inputs = (double[])inputs.Clone();
            ClipToPairs(inputs, domain);
        }

        var result = reader.GetInt(func, "FunctionType", -1) switch
        {
            0 => EvaluateSampled(func, inputs, reader),
            2 => EvaluateExponential(func, inputs, reader),
            3 => EvaluateStitching(func, inputs.Length > 0 ? inputs[0] : 0, domain, reader, depth),
            4 => EvaluateCalculator(func, inputs, domain, reader),
            _ => null
        };

        if (result == null)
            return null;

        FinishOutputs(result, reader.GetNumberArray(func, "Range"));
        return result;
    }

    /// <summary>What every function does with its results: NaN becomes the /Range minimum (or 0), and the rest is clipped to /Range.</summary>
    private static void FinishOutputs(Span<double> outputs, double[]? range)
    {
        for (var i = 0; i < outputs.Length; i++)
        {
            if (double.IsNaN(outputs[i]))
                outputs[i] = range != null && i * 2 < range.Length ? range[i * 2] : 0;
        }

        ClipToPairs(outputs, range);
    }

    private static bool IsWithinPairs(double[] values, double[]? pairs)
    {
        for (var i = 0; pairs != null && i < values.Length && i * 2 + 1 < pairs.Length; i++)
        {
            if (!(values[i] >= pairs[i * 2] && values[i] <= pairs[i * 2 + 1]))
                return false;
        }
        return true;
    }

    private static void ClipToPairs(Span<double> values, double[]? pairs)
    {
        if (pairs == null)
            return;
        for (var i = 0; i < values.Length && i * 2 + 1 < pairs.Length; i++)
        {
            var lo = Math.Min(pairs[i * 2], pairs[i * 2 + 1]);
            var hi = Math.Max(pairs[i * 2], pairs[i * 2 + 1]);
            values[i] = Math.Clamp(values[i], lo, hi);
        }
    }

    private static readonly double[] DefaultC0 = { 0.0 };
    private static readonly double[] DefaultC1 = { 1.0 };

    private static double[] EvaluateExponential(PdfDictionary func, double[] inputs, Reader reader)
    {
        var c0 = reader.GetNumberArray(func, "C0") ?? DefaultC0;
        var c1 = reader.GetNumberArray(func, "C1") ?? DefaultC1;
        var result = new double[Math.Max(c0.Length, c1.Length)];
        Interpolate(reader.GetNumber(func, "N", 1.0), c0, c1, inputs, result);
        return result;
    }

    /// <summary>Type 2 (§7.10.3): between <paramref name="c0"/> and <paramref name="c1"/> by the input to the power <paramref name="n"/>.</summary>
    private static void Interpolate(double n, double[] c0, double[] c1, double[] inputs, Span<double> result)
    {
        var weight = Math.Pow(inputs.Length > 0 ? inputs[0] : 0, n);
        for (var i = 0; i < result.Length; i++)
        {
            var v0 = i < c0.Length ? c0[i] : 0;
            var v1 = i < c1.Length ? c1[i] : 1;
            result[i] = v0 + weight * (v1 - v0);
        }
    }

    private static double[]? EvaluateStitching(PdfDictionary func, double t, double[]? domainArr, Reader reader, int depth)
    {
        var functions = reader.Get(func, "Functions") as PdfArray;
        var boundsArr = reader.GetNumberArray(func, "Bounds") ?? Array.Empty<double>();
        var encodeArr = reader.GetNumberArray(func, "Encode") ?? Array.Empty<double>();

        if (functions == null || functions.Count == 0)
            return null;

        var domainMin = domainArr is { Length: >= 2 } ? domainArr[0] : 0.0;
        var domainMax = domainArr is { Length: >= 2 } ? domainArr[1] : 1.0;
        t = Math.Clamp(t, Math.Min(domainMin, domainMax), Math.Max(domainMin, domainMax));

        int idx = 0;
        for (int i = 0; i < boundsArr.Length; i++)
        {
            if (t < boundsArr[i])
                break;
            idx = i + 1;
        }
        idx = Math.Clamp(idx, 0, functions.Count - 1);

        double tMin = idx == 0 ? domainMin : boundsArr[idx - 1];
        double tMax = idx < boundsArr.Length ? boundsArr[idx] : domainMax;
        double e0 = encodeArr.Length > idx * 2 ? encodeArr[idx * 2] : 0;
        double e1 = encodeArr.Length > idx * 2 + 1 ? encodeArr[idx * 2 + 1] : 1;
        double tEnc = tMax > tMin ? e0 + (t - tMin) / (tMax - tMin) * (e1 - e0) : e0;

        return Evaluate(functions[idx], new[] { tEnc }, reader, depth + 1);
    }

    private static double[]? EvaluateSampled(PdfDictionary func, double[] inputs, Reader reader)
    {
        if (GetSampledFunctionData(func, reader) is not { } sampled)
            return null;

        var result = new double[sampled.OutputComponentCount];
        Sample(sampled, inputs, result);
        return result;
    }

    /// <summary>
    /// Type 0 (§7.10.2): the samples around the input, each weighted by how near it is. A shading calls
    /// this for every pixel, so it allocates nothing.
    /// </summary>
    private static void Sample(SampledFunctionData sampled, double[] inputs, Span<double> result)
    {
        var sizes = sampled.Sizes;
        var dims = sizes.Length; // at most MaxSampledFunctionInputDimensions
        var components = sampled.OutputComponentCount;
        Span<int> lows = stackalloc int[dims], highs = stackalloc int[dims]; // where they are in Samples
        Span<double> fractions = stackalloc double[dims];
        var stride = components;
        for (var dim = 0; dim < dims; dim++)
        {
            var coordinate = SampleCoordinate(sampled, inputs, dim);
            var low = (int)Math.Floor(coordinate);
            lows[dim] = low * stride;
            highs[dim] = Math.Min(low + 1, sizes[dim] - 1) * stride;
            fractions[dim] = coordinate - low;
            stride *= sizes[dim];
        }

        result.Clear();
        var vertexCount = 1 << dims;
        for (var vertex = 0; vertex < vertexCount; vertex++)
        {
            double weight = 1.0;
            var sampleOffset = 0;
            for (var dim = 0; dim < dims; dim++)
            {
                var high = ((vertex >> dim) & 1) != 0;
                sampleOffset += high ? highs[dim] : lows[dim];
                weight *= high ? fractions[dim] : 1 - fractions[dim];
            }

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

    /// <summary>One input clipped to the function's domain, encoded, and clipped to the sample grid.</summary>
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

    private const int MaxMissingSamples = 1 << 20;

    private static SampledFunctionData? GetSampledFunctionData(PdfDictionary func, Reader reader)
    {
        var cached = s_functionData.GetOrCreateValue(func);
        if (cached.SampledInitialized)
            return cached.Sampled;

        lock (cached)
        {
            if (cached.SampledInitialized)
                return cached.Sampled;

            var sizeArr = reader.GetNumberArray(func, "Size");
            if (sizeArr == null || sizeArr.Length == 0)
            {
                // Without a resolver an indirect /Size reads as absent; leave the
                // cache open so a resolving caller can still load the samples.
                cached.SampledInitialized = reader.CanResolve;
                return null;
            }

            var sizes = sizeArr.Select(v => (int)v).ToArray();
            if (sizes.Length == 0 ||
                sizes.Length > MaxSampledFunctionInputDimensions ||
                sizes.Any(v => v <= 0))
            {
                cached.SampledInitialized = true;
                return null;
            }

            var bps = reader.GetInt(func, "BitsPerSample", 8);
            var rangeArr = reader.GetNumberArray(func, "Range");
            var decodeArr = reader.GetNumberArray(func, "Decode") ?? rangeArr ?? new[] { 0.0, 1.0 };
            var streamData = func is PdfStream program && (!program.IsFiltered || program.TryEnsureDecoded()) ? program.DecodedData : null;
            if (streamData == null)
            {
                cached.SampledInitialized = true;
                return null;
            }

            int outComps = decodeArr.Length >= 2 ? decodeArr.Length / 2 : 1;
            int sampleCount = 1;
            foreach (var size in sizes)
            {
                if (sampleCount > int.MaxValue / size)
                {
                    cached.SampledInitialized = true;
                    return null;
                }
                sampleCount *= size;
            }

            if (sampleCount > int.MaxValue / Math.Max(1, outComps))
            {
                cached.SampledInitialized = true;
                return null;
            }

            int totalSamples = sampleCount * outComps;
            // A few missing samples read as 0, but a table far larger than its stream
            // is a /Size nobody sampled: 1 KB of file asked for 4 GB of doubles.
            if (totalSamples > MaxMissingSamples && (long)totalSamples * Math.Max(1, bps) / 8 > streamData.Length + (long)MaxMissingSamples)
            {
                cached.SampledInitialized = true;
                return null;
            }

            cached.Sampled = new SampledFunctionData(
                sizes,
                outComps,
                reader.GetNumberArray(func, "Domain") ?? DefaultPairs(sizes.Length, 0.0, 1.0),
                reader.GetNumberArray(func, "Encode") ?? DefaultEncode(sizes),
                decodeArr,
                rangeArr ?? decodeArr,
                DecodeSamples(streamData, totalSamples, bps));
            cached.SampledInitialized = true;
            return cached.Sampled;
        }
    }

    private static double[] DefaultEncode(int[] sizes)
    {
        var encode = new double[sizes.Length * 2];
        for (var i = 0; i < sizes.Length; i++)
        {
            encode[i * 2] = 0.0;
            encode[i * 2 + 1] = sizes[i] - 1;
        }

        return encode;
    }

    private static double[] DefaultPairs(int count, double min, double max)
    {
        var values = new double[count * 2];
        for (var i = 0; i < count; i++)
        {
            values[i * 2] = min;
            values[i * 2 + 1] = max;
        }

        return values;
    }

    private static double[] DecodeSamples(byte[] streamData, int totalSamples, int bitsPerSample)
    {
        var samples = new double[totalSamples];
        if (bitsPerSample <= 0)
            return samples;

        double maxVal = (1L << Math.Min(bitsPerSample, 32)) - 1; // 24 and 32 bits are allowed too
        if (bitsPerSample == 8)
        {
            for (int i = 0; i < Math.Min(totalSamples, streamData.Length); i++)
                samples[i] = streamData[i] / maxVal;
            return samples;
        }

        if (bitsPerSample == 16)
        {
            var sampleIndex = 0;
            for (var i = 0; i + 1 < streamData.Length && sampleIndex < totalSamples; i += 2)
            {
                var value = (streamData[i] << 8) | streamData[i + 1];
                samples[sampleIndex++] = value / maxVal;
            }
            return samples;
        }

        var bitIndex = 0;
        for (var sampleIndex = 0; sampleIndex < totalSamples; sampleIndex++)
        {
            uint value = 0;
            for (var bit = 0; bit < bitsPerSample; bit++)
            {
                var byteIndex = bitIndex >> 3;
                if (byteIndex >= streamData.Length)
                    break;
                var bitOffset = 7 - (bitIndex & 7);
                var bitValue = (streamData[byteIndex] >> bitOffset) & 1;
                value = (value << 1) | (uint)bitValue;
                bitIndex++;
            }
            samples[sampleIndex] = value / maxVal;
        }

        return samples;
    }

    private static double[]? EvaluateCalculator(PdfDictionary func, double[] inputs, double[]? domain, Reader reader)
    {
        if (func is not PdfStream stream)
            return null;

        var program = GetCalculator(stream);
        if (program == null)
            return null;

        // §7.10.5: m inputs (one per /Domain pair) on the stack; n outputs (one per
        // /Range pair) taken from the top. /Range is required; without it every
        // operand left on the stack is an output.
        if (domain is { Length: >= 2 } && domain.Length / 2 != inputs.Length)
        {
            var sized = new double[domain.Length / 2];
            Array.Copy(inputs, sized, Math.Min(inputs.Length, sized.Length));
            inputs = sized;
        }

        var range = reader.GetNumberArray(func, "Range");
        var outputs = range is { Length: >= 2 } ? range.Length / 2 : -1;
        var result = program.Run(inputs, outputs);
        return result is { Length: > 0 } ? result : null;
    }

    private static PdfCalculatorFunction? GetCalculator(PdfStream stream)
    {
        var cached = s_functionData.GetOrCreateValue(stream);
        if (cached.CalculatorInitialized)
            return cached.Calculator;

        lock (cached)
        {
            if (cached.CalculatorInitialized)
                return cached.Calculator;

            byte[]? data;
            try
            {
                data = stream.DecodedData;
            }
            catch (InvalidOperationException)
            {
                data = null;   // undecodable program: the function is unusable
            }

            cached.Calculator = data == null ? null : PdfCalculatorFunction.TryCompile(data);
            cached.CalculatorInitialized = true;
            return cached.Calculator;
        }
    }
}
