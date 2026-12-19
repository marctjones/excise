using Excise.Core.ColorSpaces;

namespace Excise.Rendering;

/// <summary>
/// Cached, context-free color conversion for raw image samples. The cache is
/// weakly keyed by the resolved PDF color-space instance, so it cannot extend
/// a document lifetime.
/// </summary>
internal sealed class ImageColorConverter
{
    private const int LatticeSize = 17;
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<PdfColorSpace, ConverterBox>
        Converters = new();

    private readonly PdfColorSpace _colorSpace;
    private readonly byte[]? _byteTable;
    private readonly float[]? _lattice;
    private readonly int _components;

    // #2231: exact conversions of byte-quantised sample tuples, for the
    // tinted spaces that do not go through the lattice. Shared by the
    // parallel row bands (#1208), so concurrent; bounded so a 16-bit or
    // photographic image cannot grow it without limit.
    private const int MaxExactCacheEntries = 1 << 18;
    private readonly System.Collections.Concurrent.ConcurrentDictionary<uint, int>? _exactCache;
    private int _exactCacheCount;

    private ImageColorConverter(
        PdfColorSpace colorSpace,
        string strategy,
        int components,
        byte[]? byteTable,
        float[]? lattice)
    {
        _colorSpace = colorSpace;
        Strategy = strategy;
        _components = components;
        _byteTable = byteTable;
        _lattice = lattice;
        if (byteTable == null && lattice == null)
            _exactCache = new System.Collections.Concurrent.ConcurrentDictionary<uint, int>();
    }

    internal string Strategy { get; }

    // #2070: ConditionalWeakTable.GetValue runs the factory OUTSIDE its lock,
    // so every thread that misses builds its own lattice and all but one are
    // thrown away. Opening Altona in the viewer had five render threads each
    // building the same 17^4 OutputIntent lattice at once, serialised on the
    // ICC profile's per-call lock: ~1 s of CPU for one ~200 ms build. The box
    // is cheap and races harmlessly; the lock inside it builds exactly once
    // and makes the other callers wait for that one result.
    internal static ImageColorConverter? For(PdfColorSpace colorSpace)
        => Converters.GetValue(
            colorSpace,
            static cs => new ConverterBox(cs)).Converter;

    internal (byte R, byte G, byte B) ToRgb(ReadOnlySpan<double> values)
    {
        if (_byteTable != null)
        {
            var sample = _colorSpace.Type == PdfColorSpaceType.Indexed
                ? (int)Math.Round(values.Length > 0 ? values[0] : 0)
                : UnitToByte(values.Length > 0 ? values[0] : 0);
            return LookupByteTable(_byteTable, sample);
        }

        if (_lattice != null)
            return LatticeToRgb(_lattice, _components, values);

        if (_exactCache != null && TryByteKey(values, out var key))
        {
            if (_exactCache.TryGetValue(key, out var packed))
                return ((byte)(packed >> 16), (byte)(packed >> 8), (byte)packed);

            var exact = ExactToRgb(values);
            // ConcurrentDictionary.Count takes every bucket lock; count the adds instead.
            if (Volatile.Read(ref _exactCacheCount) < MaxExactCacheEntries &&
                _exactCache.TryAdd(key, (exact.R << 16) | (exact.G << 8) | exact.B))
            {
                Interlocked.Increment(ref _exactCacheCount);
            }
            return exact;
        }

        return ExactToRgb(values);
    }

    // The tint transform exactly, then the alternate through its own cached
    // converter (a CMYK alternate gets the CMYK lattice, as a CMYK image does),
    // which takes no lock; ToRgb's tint cache would serialise the row bands.
    private (byte R, byte G, byte B) ExactToRgb(ReadOnlySpan<double> values)
    {
        var input = values.ToArray();
        var alternate = _colorSpace.AlternateSpace;
        if (alternate != null &&
            _colorSpace.EvaluateTintTransform(input) is { } tint &&
            tint.Length >= alternate.Components)
        {
            var alternateValues = tint.AsSpan(0, alternate.Components);
            var alternateConverter = For(alternate);
            if (alternateConverter != null)
                return alternateConverter.ToRgb(alternateValues);

            var (ar, ag, ab) = alternate.ToRgb(alternateValues.ToArray());
            return ToByteRgb(ar, ag, ab);
        }

        var (r, g, b) = _colorSpace.ToRgb(input);
        return ToByteRgb(r, g, b);
    }

    // A tuple of at most four values that are each exactly n/255 (what an
    // 8-bit sample decodes to) packs into one key without losing anything.
    private static bool TryByteKey(ReadOnlySpan<double> values, out uint key)
    {
        key = 0;
        if (values.Length is 0 or > 4)
            return false;

        foreach (var value in values)
        {
            var scaled = value * 255;
            var rounded = Math.Round(scaled);
            if (rounded < 0 || rounded > 255 || rounded / 255 != value)
                return false;
            key = (key << 8) | (uint)rounded;
        }

        return true;
    }

    internal (byte R, byte G, byte B) ToRgb(int sample)
    {
        if (_byteTable != null)
            return LookupByteTable(_byteTable, sample);

        return ToRgb([sample / 255.0]);
    }

    internal (byte R, byte G, byte B) ToRgb(
        byte first,
        byte second,
        byte third,
        byte fourth)
    {
        Span<double> values = stackalloc double[4]
        {
            first / 255.0,
            second / 255.0,
            third / 255.0,
            fourth / 255.0
        };
        return ToRgb(values);
    }

    private static ImageColorConverter? Create(PdfColorSpace colorSpace)
    {
        if (colorSpace.Type == PdfColorSpaceType.Lab)
            return null;

        if (colorSpace.Type == PdfColorSpaceType.Indexed)
        {
            return new ImageColorConverter(
                colorSpace,
                "IndexedExactByteTable",
                1,
                BuildIndexedByteTable(colorSpace),
                null);
        }

        // #2231: a Separation/DeviceN tint transform is an arbitrary function (a
        // PostScript calculator, a sampled or stitched table), not necessarily
        // smooth. A 17-point lattice loses whatever varies between its nodes: an
        // 8-period sine across one axis samples to a flat grey. Keep the lattice
        // when it reproduces the tint transform (CMYK + spot mixes do); otherwise
        // evaluate the transform per pixel and convert the alternate through its
        // own converter. One-component spaces already use an exact 256-entry table.
        if (colorSpace.Type is PdfColorSpaceType.Separation or PdfColorSpaceType.DeviceN &&
            colorSpace.Components is 3 or 4)
        {
            var components = colorSpace.Components;
            var lattice = BuildTintLattice(colorSpace, components, out var smooth);
            if (smooth)
            {
                return new ImageColorConverter(
                    colorSpace,
                    components == 3 ? "Continuous3DLattice" : "Continuous4DLattice",
                    components,
                    null,
                    lattice);
            }

            return new ImageColorConverter(
                colorSpace,
                "ExactTintTransform",
                components,
                null,
                null);
        }

        return colorSpace.Components switch
        {
            1 => new ImageColorConverter(
                colorSpace,
                "OneComponentExactByteTable",
                1,
                BuildOneComponentByteTable(colorSpace),
                null),
            3 => new ImageColorConverter(
                colorSpace,
                "Continuous3DLattice",
                3,
                null,
                BuildContinuousLattice(colorSpace, 3)),
            4 => new ImageColorConverter(
                colorSpace,
                "Continuous4DLattice",
                4,
                null,
                BuildContinuousLattice(colorSpace, 4)),
            _ => null
        };
    }

    private static byte[] BuildIndexedByteTable(PdfColorSpace colorSpace)
    {
        var table = new byte[256 * 3];
        var destination = 0;
        for (var i = 0; i < 256; i++)
        {
            var (r, g, b) = colorSpace.LookupIndexed(i);
            var rgb = ToByteRgb(r, g, b);
            table[destination++] = rgb.R;
            table[destination++] = rgb.G;
            table[destination++] = rgb.B;
        }

        return table;
    }

    private static byte[] BuildOneComponentByteTable(PdfColorSpace colorSpace)
    {
        var table = new byte[256 * 3];
        var values = new double[1];
        var destination = 0;
        for (var i = 0; i < 256; i++)
        {
            values[0] = colorSpace.DecodeSampleByte(0, (byte)i);
            var (r, g, b) = colorSpace.ToRgb(values);
            var rgb = ToByteRgb(r, g, b);
            table[destination++] = rgb.R;
            table[destination++] = rgb.G;
            table[destination++] = rgb.B;
        }

        return table;
    }

    // How far, in 8-bit levels of the alternate space, interpolating the tint
    // transform between lattice nodes may miss its exact value.
    private const double TintProbeTolerance = 4 / 255.0;

    /// <summary>
    /// #2231: the RGB lattice of a 3- or 4-colorant tint space, and whether it is
    /// <paramref name="smooth"/>: whether multilinear interpolation of the tint
    /// transform between the nodes matches the transform at the cell centres, where
    /// interpolation is furthest from the nodes (every cell in 3D, every other cell
    /// along each axis in 4D: 4096 probes). The tint transform is judged alone, in
    /// alternate-space units: a DeviceCMYK alternate's own lattice error is the same
    /// as for any CMYK image. The lattice is built from the same node evaluations.
    /// </summary>
    internal static float[] BuildTintLattice(PdfColorSpace colorSpace, int components, out bool smooth)
    {
        smooth = false;
        var alternate = colorSpace.AlternateSpace;
        var outputs = alternate?.Components ?? 0;
        var count = 1;
        for (var i = 0; i < components; i++)
            count *= LatticeSize;

        var tints = outputs > 0 ? new double[count * outputs] : null;
        var values = new double[components];
        var alternateValues = new double[Math.Max(1, outputs)];
        var lattice = new float[count * 3];
        for (var i = 0; i < count; i++)
        {
            NodeValues(i, values);
            var tint = tints == null ? null : colorSpace.EvaluateTintTransform(values);
            if (tint == null || tint.Length < outputs)
            {
                // Not evaluable at a node: convert as ToRgb does, keep the lattice.
                smooth = true;
                return BuildContinuousLattice(colorSpace, components);
            }

            Array.Copy(tint, 0, tints!, i * outputs, outputs);
            Array.Copy(tint, alternateValues, outputs);
            var (r, g, b) = alternate!.ToRgb(alternateValues);
            lattice[(i * 3) + 0] = (float)r;
            lattice[(i * 3) + 1] = (float)g;
            lattice[(i * 3) + 2] = (float)b;
        }

        smooth = TintInterpolationHolds(colorSpace, tints!, components, outputs);
        return lattice;
    }

    private static void NodeValues(int node, double[] values)
    {
        var remainder = node;
        for (var component = values.Length - 1; component >= 0; component--)
        {
            values[component] = (remainder % LatticeSize) / (double)(LatticeSize - 1);
            remainder /= LatticeSize;
        }
    }

    private static bool TintInterpolationHolds(PdfColorSpace colorSpace, double[] tints, int components, int outputs)
    {
        var stride = components == 3 ? 1 : 2;
        var perAxis = (LatticeSize - 1) / stride;
        var probes = 1;
        for (var i = 0; i < components; i++)
            probes *= perAxis;

        var cells = new int[components];
        var values = new double[components];
        var interpolated = new double[outputs];
        for (var probe = 0; probe < probes; probe++)
        {
            var remainder = probe;
            for (var component = components - 1; component >= 0; component--)
            {
                cells[component] = (remainder % perAxis) * stride;
                remainder /= perAxis;
                values[component] = (cells[component] + 0.5) / (LatticeSize - 1);
            }

            var exact = colorSpace.EvaluateTintTransform(values);
            if (exact == null || exact.Length < outputs)
                return false;

            // At a cell centre every corner weighs the same.
            Array.Clear(interpolated);
            var corners = 1 << components;
            for (var corner = 0; corner < corners; corner++)
            {
                var node = 0;
                for (var component = 0; component < components; component++)
                    node = (node * LatticeSize) + cells[component] + ((corner >> (components - 1 - component)) & 1);
                for (var output = 0; output < outputs; output++)
                    interpolated[output] += tints[(node * outputs) + output];
            }

            for (var output = 0; output < outputs; output++)
            {
                if (Math.Abs((interpolated[output] / corners) - exact[output]) > TintProbeTolerance)
                    return false;
            }
        }

        return true;
    }

    internal static float[] BuildContinuousLattice(PdfColorSpace colorSpace, int components)
    {
        var count = 1;
        for (var i = 0; i < components; i++)
            count *= LatticeSize;

        var lattice = new float[count * 3];
        var values = new double[components];
        var destination = 0;
        for (var i = 0; i < count; i++)
        {
            var remainder = i;
            for (var component = components - 1; component >= 0; component--)
            {
                values[component] = (remainder % LatticeSize) / (double)(LatticeSize - 1);
                remainder /= LatticeSize;
            }

            var (r, g, b) = colorSpace.ToRgb(values);
            lattice[destination++] = (float)r;
            lattice[destination++] = (float)g;
            lattice[destination++] = (float)b;
        }

        return lattice;
    }

    // Dispatches to a fixed-arity specialization for the two shapes Create() ever builds
    // (RGB-like 3-component and CMYK-like 4-component lattices) so the corner loop below is
    // unrolled by the JIT against a compile-time-constant trip count instead of the runtime
    // `components` value. This is the per-pixel image color-conversion hot path (#1350):
    // profiled at 38% of the Altona render's wall time. The specializations compute the exact
    // same weight products and lattice offsets, in the exact same order, as the generic
    // fallback below — only the arity is fixed, not the arithmetic.
    private static (byte R, byte G, byte B) LatticeToRgb(
        float[] lattice,
        int components,
        ReadOnlySpan<double> values)
        => components switch
        {
            3 => Lattice3DToRgb(lattice, values),
            4 => Lattice4DToRgb(lattice, values),
            _ => LatticeGenericToRgb(lattice, components, values)
        };

    private static (int Lower, double Fraction) LatticeAxis(double raw)
    {
        var value = Math.Clamp(raw, 0, 1);
        var scaled = value * (LatticeSize - 1);
        var lower = (int)scaled;
        var fraction = scaled - lower;
        if (lower >= LatticeSize - 1)
        {
            lower = LatticeSize - 2;
            fraction = 1;
        }

        return (lower, fraction);
    }

    // Visits corners in the same mask-ascending order (component 0 = bit 0, fastest-varying)
    // and computes each corner's weight as the same left-to-right product axis0*axis1*...
    // that the original flat loop produced via `weight *= term` in component order. Both of
    // those orderings are load-bearing for floating-point reproducibility, NOT just style:
    // an earlier draft of this method shared partial products/corner traversal across a
    // differently-nested loop (axis0 outermost for the weight chain, but that made axis0 the
    // slowest-varying corner instead of the fastest, reversing the summation order for r/g/b)
    // and it rendered 30 pixels of the Altona fixture one level off from the original — found
    // only by diffing actual PNG output, not by a synthetic random-lattice equivalence test.
    // Do not restructure this into nested per-axis loops without re-proving pixel equality
    // against the original on a real fixture, not just a fuzzed harness.
    internal static (byte R, byte G, byte B) Lattice3DToRgb(float[] lattice, ReadOnlySpan<double> values)
    {
        var (i0, f0) = LatticeAxis(values.Length > 0 ? values[0] : 0);
        var (i1, f1) = LatticeAxis(values.Length > 1 ? values[1] : 0);
        var (i2, f2) = LatticeAxis(values.Length > 2 ? values[2] : 0);

        Span<double> w0 = [1 - f0, f0];
        Span<double> w1 = [1 - f1, f1];
        Span<double> w2 = [1 - f2, f2];

        double r = 0, g = 0, b = 0;
        for (var mask = 0; mask < 8; mask++)
        {
            var c0 = mask & 1;
            var c1 = (mask >> 1) & 1;
            var c2 = (mask >> 2) & 1;

            var weight = w0[c0] * w1[c1] * w2[c2];
            if (weight == 0)
                continue;

            var offset = (((i0 + c0) * LatticeSize + i1 + c1) * LatticeSize + i2 + c2) * 3;
            r += weight * lattice[offset];
            g += weight * lattice[offset + 1];
            b += weight * lattice[offset + 2];
        }

        return ToByteRgb(r, g, b);
    }

    internal static (byte R, byte G, byte B) Lattice4DToRgb(float[] lattice, ReadOnlySpan<double> values)
    {
        var (i0, f0) = LatticeAxis(values.Length > 0 ? values[0] : 0);
        var (i1, f1) = LatticeAxis(values.Length > 1 ? values[1] : 0);
        var (i2, f2) = LatticeAxis(values.Length > 2 ? values[2] : 0);
        var (i3, f3) = LatticeAxis(values.Length > 3 ? values[3] : 0);

        Span<double> w0 = [1 - f0, f0];
        Span<double> w1 = [1 - f1, f1];
        Span<double> w2 = [1 - f2, f2];
        Span<double> w3 = [1 - f3, f3];

        double r = 0, g = 0, b = 0;
        for (var mask = 0; mask < 16; mask++)
        {
            var c0 = mask & 1;
            var c1 = (mask >> 1) & 1;
            var c2 = (mask >> 2) & 1;
            var c3 = (mask >> 3) & 1;

            var weight = w0[c0] * w1[c1] * w2[c2] * w3[c3];
            if (weight == 0)
                continue;

            var offset = ((((i0 + c0) * LatticeSize + i1 + c1) * LatticeSize
                + i2 + c2) * LatticeSize
                + i3 + c3) * 3;
            r += weight * lattice[offset];
            g += weight * lattice[offset + 1];
            b += weight * lattice[offset + 2];
        }

        return ToByteRgb(r, g, b);
    }

    // Generic N-dimensional fallback. Create() only ever builds 3- and 4-component lattices
    // today, so this path is not currently reachable from production code, but ToRgb's
    // `components` is a runtime value and this keeps arbitrary arities correct rather than
    // throwing.
    internal static (byte R, byte G, byte B) LatticeGenericToRgb(
        float[] lattice,
        int components,
        ReadOnlySpan<double> values)
    {
        Span<int> index = stackalloc int[components];
        Span<double> fractions = stackalloc double[components];
        for (var component = 0; component < components; component++)
        {
            var (lower, fraction) = LatticeAxis(component < values.Length ? values[component] : 0);
            index[component] = lower;
            fractions[component] = fraction;
        }

        double r = 0, g = 0, b = 0;
        var corners = 1 << components;
        for (var mask = 0; mask < corners; mask++)
        {
            var weight = 1.0;
            var offset = 0;
            for (var component = 0; component < components; component++)
            {
                var high = (mask & (1 << component)) != 0;
                weight *= high ? fractions[component] : 1 - fractions[component];
                offset = (offset * LatticeSize) + index[component] + (high ? 1 : 0);
            }

            if (weight == 0)
                continue;

            offset *= 3;
            r += weight * lattice[offset];
            g += weight * lattice[offset + 1];
            b += weight * lattice[offset + 2];
        }

        return ToByteRgb(r, g, b);
    }

    private static (byte R, byte G, byte B) LookupByteTable(byte[] table, int sample)
    {
        var offset = Math.Clamp(sample, 0, 255) * 3;
        return (table[offset], table[offset + 1], table[offset + 2]);
    }

    private static byte UnitToByte(double value)
        => (byte)Math.Clamp((int)Math.Round(value * 255), 0, 255);

    private static (byte R, byte G, byte B) ToByteRgb(double r, double g, double b)
        => ((byte)Math.Clamp(r * 255, 0, 255),
            (byte)Math.Clamp(g * 255, 0, 255),
            (byte)Math.Clamp(b * 255, 0, 255));

    /// <summary>
    /// #2269: whether a DCTDecode image decoded as the JPEG's own grey or RGB must
    /// still go through its <c>/ColorSpace</c>. DCTDecode is a filter (§7.4.8): its
    /// output is component samples, and the image dictionary's colour space
    /// interprets them as it does a Flate image's. Only DeviceGray and DeviceRGB
    /// samples are already the colour drawn; an ICCBased, CalGray, CalRGB or Lab
    /// space is not. CMYK and the colorant spaces (Indexed, Separation, DeviceN)
    /// are converted on their own decode paths.
    /// </summary>
    internal static bool DecodedJpegNeedsConversion(PdfColorSpace colorSpace)
        => colorSpace.Components is 1 or 3 &&
           colorSpace.Type is not (PdfColorSpaceType.DeviceGray or PdfColorSpaceType.DeviceRGB or
               PdfColorSpaceType.Indexed or PdfColorSpaceType.Separation or PdfColorSpaceType.DeviceN);

    /// <summary>
    /// #2269: converts a decoded JPEG's samples, read as grey (one component, the
    /// red channel) or RGB, through <paramref name="colorSpace"/>, in place. A bitmap
    /// in another colour type is replaced by an RGBA copy, which is returned; the
    /// caller owns whichever bitmap comes back. Partly transparent pixels are
    /// unpremultiplied first; a decoded JPEG has none.
    /// </summary>
    internal static unsafe SkiaSharp.SKBitmap ConvertDecodedPixels(
        SkiaSharp.SKBitmap bitmap,
        PdfColorSpace colorSpace,
        CancellationToken cancellationToken)
    {
        if (bitmap.ColorType is not (SkiaSharp.SKColorType.Rgba8888 or SkiaSharp.SKColorType.Bgra8888))
        {
            var copy = bitmap.Copy(SkiaSharp.SKColorType.Rgba8888);
            if (copy == null)
                return bitmap;
            bitmap.Dispose();
            bitmap = copy;
        }

        var address = bitmap.GetPixels();
        if (address == IntPtr.Zero)
            return bitmap;

        var converter = For(colorSpace);
        var components = colorSpace.Components;
        var redOffset = bitmap.ColorType == SkiaSharp.SKColorType.Rgba8888 ? 0 : 2;
        var premultiplied = bitmap.AlphaType == SkiaSharp.SKAlphaType.Premul;
        var width = bitmap.Width;
        var rowBytes = bitmap.RowBytes;

        void ConvertRow(int y)
        {
            Span<double> values = stackalloc double[3];
            var row = (byte*)address + (long)y * rowBytes;
            for (var x = 0; x < width; x++)
            {
                var pixel = row + x * 4;
                var alpha = pixel[3];
                if (alpha == 0)
                    continue;

                var red = pixel[redOffset];
                var green = pixel[1];
                var blue = pixel[2 - redOffset];
                if (premultiplied && alpha != 255)
                {
                    red = (byte)Math.Min(255, (red * 255 + alpha / 2) / alpha);
                    green = (byte)Math.Min(255, (green * 255 + alpha / 2) / alpha);
                    blue = (byte)Math.Min(255, (blue * 255 + alpha / 2) / alpha);
                }

                // #2281: samples, not unit values. Lab maps L* to 0..100 and a*/b*
                // through /Range; ICCBased, CalGray and CalRGB take sample/255.
                values[0] = colorSpace.DecodeSampleByte(0, red);
                values[1] = colorSpace.DecodeSampleByte(1, green);
                values[2] = colorSpace.DecodeSampleByte(2, blue);
                var input = values[..components];
                (byte R, byte G, byte B) rgb;
                if (converter != null)
                {
                    rgb = converter.ToRgb(input);
                }
                else
                {
                    var (r, g, b) = colorSpace.ToRgb(input.ToArray());
                    rgb = ToByteRgb(r, g, b);
                }

                if (premultiplied && alpha != 255)
                {
                    rgb = (
                        (byte)((rgb.R * alpha + 127) / 255),
                        (byte)((rgb.G * alpha + 127) / 255),
                        (byte)((rgb.B * alpha + 127) / 255));
                }

                pixel[redOffset] = rgb.R;
                pixel[1] = rgb.G;
                pixel[2 - redOffset] = rgb.B;
            }
        }

        // The lattice and byte tables are read-only, so rows convert in parallel;
        // without a converter (Lab) PdfColorSpace.ToRgb locks per call.
        if (converter != null && bitmap.Height >= 64)
        {
            Parallel.For(
                0,
                bitmap.Height,
                new ParallelOptions { CancellationToken = cancellationToken },
                ConvertRow);
        }
        else
        {
            for (var y = 0; y < bitmap.Height; y++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                ConvertRow(y);
            }
        }

        bitmap.NotifyPixelsChanged();
        return bitmap;
    }

    private sealed class ConverterBox
    {
        // A lock, not Lazy<T>: Lazy caches a factory exception, and an
        // OutOfMemoryException while allocating the lattice would then stick to
        // the process-lifetime DeviceCMYK/DeviceRGB statics. Here a failed build
        // propagates and the next caller tries again, as before #2070.
        private readonly PdfColorSpace _colorSpace;
        private readonly object _gate = new();
        private volatile bool _built;
        private ImageColorConverter? _converter;

        internal ConverterBox(PdfColorSpace colorSpace) => _colorSpace = colorSpace;

        internal ImageColorConverter? Converter
        {
            get
            {
                if (_built)
                    return _converter;

                lock (_gate)
                {
                    if (!_built)
                    {
                        _converter = Create(_colorSpace);
                        _built = true;
                    }

                    return _converter;
                }
            }
        }
    }
}
