using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Runtime.ExceptionServices;
using Excise.Core.ColorSpaces;
using SkiaSharp;

namespace Excise.Rendering;

/// <summary>
/// Context-free conversion of decoded PDF image samples. The renderer resolves
/// indirect objects and image-mask paint state before constructing the request;
/// this type owns sample unpacking, Decode arrays, colour-key masking, and
/// colour-space conversion.
/// </summary>
internal static partial class RawSampleImageDecoder
{
    // #1208: below either bound the per-row conversion stays serial, where the
    // cost of scheduling bands would dominate the work they split.
    private const int MinimumParallelRows = 256;
    private const long MinimumParallelPixels = 1_000_000;
    private const int BandsPerProcessor = 4;

    // A reduced target row reads every source row it covers (#2228), so far
    // fewer of them are worth a band; the pixel-count threshold still applies.
    private const int MinimumParallelReducedRows = 16;

    // #2070: per-band colour cache for ConvertCmykRows (4096 entries, 32 KiB).
    private const int CmykCacheBits = 12;
    private const int CmykCacheSize = 1 << CmykCacheBits;
    private const ulong CmykCacheValid = 1UL << 24;

    // Tests only: counts the 8-bpc colour conversions SourcePixelReader runs (its
    // cache misses) in the calling flow, Parallel.For bands included.
    private static readonly AsyncLocal<StrongBox<long>?> ConversionCounter = new();

    internal static StrongBox<long> CountReaderConversions()
    {
        var counter = new StrongBox<long>();
        ConversionCounter.Value = counter;
        return counter;
    }

    public static SKBitmap? Decode(RawSampleImageDecodeRequest request)
    {
        request.CancellationToken.ThrowIfCancellationRequested();
        if (request.ColorSpace == null || request.Width <= 0 || request.Height <= 0)
        {
            return null;
        }

        // #1470: an Indexed /Decode of exactly [0, 2^bpc - 1] is the spec
        // default and a provable no-op here: DecodeImageSample maps it to
        // 0 + sample * ((2^bpc - 1) / (2^bpc - 1)), and that quotient is
        // exactly 1.0 in IEEE-754, so the decoded value IS the sample. Its mere
        // presence used to disable the 256-entry palette table below (the
        // converter is only built when DecodeArray == null), sending every
        // pixel through PdfColorSpace.ToRgb instead. Both routes resolve
        // LookupIndexed((int)Math.Round(sample)) and truncate x*255 the same
        // way, so dropping the array cannot change a pixel.
        //
        // Indexed ONLY. For continuous spaces the default path normalizes via
        // sample * (255.0 / maxSample) and DecodeSampleByte, while the Decode
        // path computes sample * (1.0 / maxSample) — those can differ in the
        // last bit, so an identity array there is NOT provably a no-op.
        if (IsIdentityIndexedDecodeArray(request.ColorSpace, request.BitsPerComponent, request.DecodeArray))
        {
            request = request with { DecodeArray = null };
        }

        // #1403: decode cost is otherwise proportional to the SOURCE pixel
        // grid, not to what the target device space can actually show. A
        // caller (SkiaRenderer.Images.cs) that knows the device-space draw
        // size passes it as TargetWidth/TargetHeight; when that is smaller
        // than the source grid, DecodeGeneral decodes straight to that size,
        // averaging each target pixel's footprint (#2228, bounded taps). The
        // request-side clamp (EstimateImageDecodeSize) never asks for a
        // target larger than the source, so upscaling always sees full
        // source detail via the unclamped `subsample = false` path below.
        var targetWidth = request.TargetWidth is > 0 ? Math.Min(request.TargetWidth.Value, request.Width) : request.Width;
        var targetHeight = request.TargetHeight is > 0 ? Math.Min(request.TargetHeight.Value, request.Height) : request.Height;
        var subsample = targetWidth < request.Width || targetHeight < request.Height;

        try
        {
            if (!subsample && request.DecodeArray == null && request.ColorKeyMask == null)
            {
                var fastBitmap = TryDecodeFast(request);
                if (fastBitmap != null)
                    return fastBitmap;
            }

            return DecodeGeneral(request, targetWidth, targetHeight, subsample);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (Excise.Core.ExceptionPolicy.IsRecoverable(ex))
        {
            return null;
        }
    }

    /// <summary>
    /// True when <paramref name="decodeArray"/> is exactly the §8.9.5.2 default
    /// for an Indexed image, <c>[0, 2^bpc - 1]</c>, with bpc ≤ 8 (#1470). Exact
    /// comparison and exact length: any other array keeps the general path.
    /// </summary>
    internal static bool IsIdentityIndexedDecodeArray(
        PdfColorSpace? colorSpace,
        int bitsPerComponent,
        double[]? decodeArray)
    {
        if (decodeArray is not { Length: 2 } ||
            colorSpace?.Type != PdfColorSpaceType.Indexed ||
            bitsPerComponent is < 1 or > 8)
        {
            return false;
        }

        return decodeArray[0] == 0.0 && decodeArray[1] == (1 << bitsPerComponent) - 1;
    }

    private static SKBitmap? TryDecodeFast(RawSampleImageDecodeRequest request)
    {
        if (request.BitsPerComponent != 8)
            return null;

        var expectedPixels = checked((long)request.Width * request.Height);
        var requiredBytes = checked(expectedPixels * request.ComponentsPerPixel);
        if (requiredBytes > request.Samples.LongLength)
            return null;

        return request.ColorSpace!.Type switch
        {
            PdfColorSpaceType.DeviceGray when request.ComponentsPerPixel == 1 =>
                CreateGrayBitmap(request.Samples, request.Width, request.Height),
            PdfColorSpaceType.DeviceRGB when request.ComponentsPerPixel == 3 =>
                CreateRgbBitmap(request.Samples, request.Width, request.Height),
            PdfColorSpaceType.DeviceCMYK when request.ComponentsPerPixel == 4 =>
                CreateCmykBitmap(request.Samples, request.Width, request.Height, request.ColorSpace, request.CancellationToken),
            // #1208: ICCBased N=4 reaches exactly the same converter call here
            // as in DecodeGeneral. There, at 8 bpc with no /Decode, a sample
            // is normalised as (byte)Round(sample * (255.0 / 255.0)) — the
            // quotient is exactly 1.0, so that is the sample itself — and
            // DecodeSampleByte returns sample / 255.0 for every non-Lab space.
            // CreateCmykBitmap computes byte / 255.0 directly. Both then call
            // ImageColorConverter.ToRgb(ReadOnlySpan<double>) on the same
            // four doubles, which for a 4-component non-Lab space is always the
            // Continuous4DLattice (never null), so the bytes cannot differ.
            PdfColorSpaceType.ICCBased when request.ColorSpace.Components == 4 && request.ComponentsPerPixel == 4 =>
                CreateCmykBitmap(request.Samples, request.Width, request.Height, request.ColorSpace, request.CancellationToken),
            _ => null
        };
    }

    /// <summary>
    /// Decodes into a <paramref name="targetWidth"/> x <paramref name="targetHeight"/>
    /// bitmap. When <paramref name="subsample"/> is true, that target is smaller
    /// than the source sample grid (<see cref="RawSampleImageDecodeRequest.Width"/> x
    /// <see cref="RawSampleImageDecodeRequest.Height"/>) and each target pixel is the
    /// AREA AVERAGE of the source pixels it covers (#2228), not one picked sample.
    /// Picking one sample (#1403's first version) dropped whole rows and columns, so
    /// thin lines vanished and scanned text broke up, where mutool, pdftocairo and
    /// pdfium average.
    /// <para>
    /// The average is taken AFTER each source pixel has gone through /Decode, the
    /// colour space and the colour key, in premultiplied RGBA. Raw samples cannot be
    /// averaged: an Indexed sample is a palette index, and the mean of two indices is
    /// an unrelated colour. The cost stays bounded (#1403): a footprint wider than
    /// <see cref="MaxAreaTapsPerAxis"/> source pixels on an axis is sampled at that
    /// many jittered points, so a target pixel reads at most 256 source pixels
    /// however large the source is. Up to 16:1 (a 1200 dpi scan at 75 dpi) the
    /// average is an exact box filter.
    /// </para>
    /// </summary>
    private static unsafe SKBitmap? DecodeGeneral(
        RawSampleImageDecodeRequest request,
        int targetWidth,
        int targetHeight,
        bool subsample)
    {
        var colorSpace = request.ColorSpace!;
        var componentsPerPixel = request.ComponentsPerPixel;
        if (componentsPerPixel <= 0)
            return null;

        var bitmap = new SKBitmap(
            targetWidth,
            targetHeight,
            SKColorType.Rgba8888,
            SKAlphaType.Premul);
        var pixels = SkiaBitmapPixelBuffer.GetWritableSpan(bitmap);
        if (pixels.IsEmpty)
        {
            bitmap.Dispose();
            return null;
        }

        try
        {
            var imageColorConverter = request.DecodeArray == null
                ? ImageColorConverter.For(colorSpace)
                : null;
            var layout = SourceRowLayout.For(request.Width, componentsPerPixel, request.BitsPerComponent);
            var columnTaps = subsample ? AreaTaps.Build(targetWidth, request.Width) : null;
            var rowTaps = subsample ? AreaTaps.Build(targetHeight, request.Height) : null;
            var samples = request.Samples;

            // #2352: a reduction fills only the target pixels the band can show. The
            // window's own column taps are the whole grid's, so each pixel it fills
            // has the bytes it always had; the rest stays transparent.
            var window = subsample ? FilledWindow(request, targetWidth, targetHeight) : new SKRectI(0, 0, targetWidth, targetHeight);
            var windowed = window.Width != targetWidth || window.Height != targetHeight;
            if (windowed)
            {
                pixels.Clear();
                if (window.IsEmpty)
                    return bitmap;
                columnTaps = columnTaps!.Slice(window.Left, window.Width);
            }

            // #1208: rows only in parallel when every pixel converts through the
            // cached ImageColorConverter (a byte table or lattice, read-only
            // after construction). Without it ConvertPixel falls back to
            // PdfColorSpace.ToRgb, whose ICC profile and tint caches take a
            // lock per call, so parallel rows would serialise on it at best.
            var pixelAddress = bitmap.GetPixels();
            var pixelLength = pixels.Length;
            ForEachRowBand(
                window.Height,
                subsample ? ReductionWorkPerRow(columnTaps!, rowTaps!, targetHeight) : targetWidth,
                allowParallel: imageColorConverter != null,
                request.CancellationToken,
                (startRow, endRow) =>
                {
                    var output = new Span<byte>((void*)pixelAddress, pixelLength);
                    var reader = new SourcePixelReader(request, colorSpace, imageColorConverter);
                    if (!subsample)
                    {
                        var destinationIndex = startRow * targetWidth * 4;
                        for (var ty = startRow; ty < endRow; ty++)
                        {
                            request.CancellationToken.ThrowIfCancellationRequested();
                            var rowStart = layout.RowStart(ty);
                            for (var tx = 0; tx < targetWidth; tx++)
                            {
                                // Unmasked colour with alpha 0 for a colour-keyed
                                // pixel, as this path always wrote it.
                                var keyed = reader.Read(samples, rowStart, tx, out var red, out var green, out var blue);
                                output[destinationIndex++] = red;
                                output[destinationIndex++] = green;
                                output[destinationIndex++] = blue;
                                output[destinationIndex++] = keyed ? (byte)0 : (byte)255;
                            }
                        }

                        return;
                    }

                    ReduceTargetRows(
                        new ReductionPlan(
                            request, colorSpace, imageColorConverter, layout, columnTaps!, rowTaps!, window.Width,
                            OutputStride: targetWidth, OutputColumn: window.Left),
                        reader, samples, rowsOrigin: 0, output, window.Top + startRow, window.Top + endRow);
                },
                subsample ? MinimumParallelReducedRows : MinimumParallelRows);
        }
        catch (OperationCanceledException)
        {
            bitmap.Dispose();
            throw;
        }
        catch (Exception ex) when (Excise.Core.ExceptionPolicy.IsRecoverable(ex))
        {
            bitmap.Dispose();
            return null;
        }

        return bitmap;
    }

    /// <summary>Source bytes the streamed decode buffers at a time (F2 keeps the whole source out of memory).</summary>
    private const int StreamedChunkBytes = 8 * 1024 * 1024;

    /// <summary>
    /// Source pixels one reduced target row reads, which is what the parallel
    /// threshold must weigh: a reduction's work scales with the source, not the
    /// target (#2228).
    /// </summary>
    private static int ReductionWorkPerRow(AreaTaps columnTaps, AreaTaps rowTaps, int targetHeight)
        => (int)Math.Min(int.MaxValue, (long)columnTaps.Taps.Length * Math.Max(1, rowTaps.Taps.Length / Math.Max(1, targetHeight)));

    private sealed record ReductionPlan(
        RawSampleImageDecodeRequest Request,
        PdfColorSpace ColorSpace,
        ImageColorConverter? Converter,
        SourceRowLayout Layout,
        AreaTaps ColumnTaps,
        AreaTaps RowTaps,
        int TargetWidth,
        int OutputStride,
        int OutputColumn);

    /// <summary>
    /// Box-filters target rows [<paramref name="startRow"/>, <paramref name="endRow"/>)
    /// into <paramref name="output"/> (the whole bitmap): <c>TargetWidth</c> pixels
    /// from column <c>OutputColumn</c> of rows <c>OutputStride</c> pixels wide. Source row sy is read from
    /// <paramref name="rows"/> at <c>Layout.RowStart(sy) - rowsOrigin</c>: the whole
    /// sample array for the materialised decode, a chunk of rows for the streamed one.
    /// Owns its accumulator; the reader must be this call's own.
    /// </summary>
    private static void ReduceTargetRows(
        ReductionPlan plan, SourcePixelReader reader, byte[] rows, long rowsOrigin, Span<byte> output, int startRow, int endRow)
    {
        var targetWidth = plan.TargetWidth;
        var rowTaps = plan.RowTaps;
        if (AveragesInSourceSpace(plan))
        {
            var sourceAccumulator = new SourceSpaceAccumulator(targetWidth, plan.Request.ComponentsPerPixel, plan.ColumnTaps);
            for (var ty = startRow; ty < endRow; ty++)
            {
                plan.Request.CancellationToken.ThrowIfCancellationRequested();
                sourceAccumulator.Clear();
                for (var tap = rowTaps.Offsets[ty]; tap < rowTaps.Offsets[ty + 1]; tap++)
                {
                    sourceAccumulator.AddRow(
                        rows, plan.Layout.RowStart(rowTaps.Taps[tap]) - rowsOrigin, plan.ColumnTaps, rowTaps.Weights[tap]);
                }

                sourceAccumulator.WriteRow(reader, OutputRow(plan, output, ty));
            }

            return;
        }

        var accumulator = new AreaAccumulator(targetWidth, plan.ColumnTaps);
        for (var ty = startRow; ty < endRow; ty++)
        {
            plan.Request.CancellationToken.ThrowIfCancellationRequested();
            accumulator.Clear();
            for (var tap = rowTaps.Offsets[ty]; tap < rowTaps.Offsets[ty + 1]; tap++)
            {
                accumulator.AddRow(
                    reader, rows, plan.Layout.RowStart(rowTaps.Taps[tap]) - rowsOrigin, plan.ColumnTaps, rowTaps.Weights[tap]);
            }

            accumulator.WriteRow(OutputRow(plan, output, ty));
        }
    }

    private static Span<byte> OutputRow(ReductionPlan plan, Span<byte> output, int targetRow)
        => output.Slice(((targetRow * plan.OutputStride) + plan.OutputColumn) * 4, plan.TargetWidth * 4);

    /// <summary>
    /// The target rows and columns <paramref name="request"/> fills (#2352): its
    /// <c>TargetWindow</c> clamped to the grid, or the whole grid. Empty when the
    /// window misses it.
    /// </summary>
    internal static SKRectI FilledWindow(RawSampleImageDecodeRequest request, int targetWidth, int targetHeight)
    {
        var whole = new SKRectI(0, 0, targetWidth, targetHeight);
        if (request.TargetWindow is not { } window)
            return whole;
        var clamped = SKRectI.Intersect(whole, window);
        return clamped.Width > 0 && clamped.Height > 0 ? clamped : SKRectI.Empty;
    }

    /// <summary>
    /// #2306: a reduction of an 8-bpc, 3- or 4-component image in a continuous
    /// colour space (DeviceCMYK, ICCBased, CalRGB, Lab) with no /Decode and no
    /// colour key averages the raw samples over each footprint and converts the
    /// average once, as mutool's fz_subsample_pixmap does, instead of converting
    /// every source pixel and averaging the RGB. The conversion is not linear, so
    /// the pixels move slightly where colours mix; the reference renderers were
    /// checked on the #2306 pages. Indexed, Separation and DeviceN keep the RGB
    /// average: an Indexed sample is a palette index, and a tint transform may
    /// be anything. DeviceRGB is excluded too, because its conversion is the
    /// identity and the RGB average already is the source average.
    /// </summary>
    private static bool AveragesInSourceSpace(ReductionPlan plan)
    {
        var request = plan.Request;
        return plan.Converter != null &&
            request.BitsPerComponent == 8 &&
            request.DecodeArray == null &&
            request.ColorKeyMask == null &&
            request.ComponentsPerPixel is 3 or 4 &&
            request.ComponentsPerPixel == plan.ColorSpace.Components &&
            plan.ColorSpace.Type is PdfColorSpaceType.DeviceCMYK or PdfColorSpaceType.ICCBased or
                PdfColorSpaceType.CalRGB or PdfColorSpaceType.Lab;
    }

    /// <summary>
    /// One target row's weighted sums of raw 8-bit samples per component (#2306).
    /// A tap past the end of the data adds nothing, and its weight is missing from
    /// <c>_present</c>; the row writes it as opaque black, as the RGB path does.
    /// Weights sum to 256 per axis, so a sum is at most 255 * 65536.
    /// </summary>
    private sealed class SourceSpaceAccumulator(int targetWidth, int components, AreaTaps plannedColumns)
    {
        private const int FullWeight = AxisWeightOne * AxisWeightOne;
        private readonly int[] _sums = new int[targetWidth * components];
        private readonly int[] _present = new int[targetWidth];
        private readonly byte[] _average = new byte[components];

        // #2350: a whole row's samples over the columns' dense source range, each
        // weighed by its row weight and summed down the footprint's rows; the
        // column taps are applied once per target row, in FoldColumns. Integer
        // sums in another order, so every byte is the same.
        private readonly int[]? _columnSums = plannedColumns.IsDense && !PerTapReductionForTests.Value
            ? new int[plannedColumns.DenseCount * components]
            : null;
        private int _columnRowWeight;

        public void Clear()
        {
            Array.Clear(_sums);
            Array.Clear(_present);
            if (_columnSums != null && _columnRowWeight != 0)
                Array.Clear(_columnSums);
            _columnRowWeight = 0;
        }

        public void AddRow(ReadOnlySpan<byte> samples, long rowStart, AreaTaps columnTaps, int rowWeight)
        {
            var offsets = columnTaps.Offsets;
            var taps = columnTaps.Taps;
            var weights = columnTaps.Weights;
            var rowBytes = (long)components * (taps.Length == 0 ? 0 : taps[^1] + 1);
            if (rowStart >= 0 && rowStart + rowBytes <= samples.Length)
            {
                var row = samples.Slice((int)rowStart);
                if (_columnSums != null && ReferenceEquals(columnTaps, plannedColumns))
                {
                    AddWeightedBytes(
                        row.Slice(columnTaps.DenseFirst * components, _columnSums.Length), _columnSums, rowWeight);
                    _columnRowWeight += rowWeight;
                    return;
                }

                if (components == 4)
                    AddRow4(row, offsets, taps, weights, rowWeight);
                else
                    AddRow3(row, offsets, taps, weights, rowWeight);
                return;
            }

            // Truncated data: check every tap.
            for (var tx = 0; tx < targetWidth; tx++)
            {
                for (var tap = offsets[tx]; tap < offsets[tx + 1]; tap++)
                {
                    var byteOffset = rowStart + ((long)taps[tap] * components);
                    if (byteOffset < 0 || byteOffset + components > samples.Length)
                        continue;
                    var weight = weights[tap] * rowWeight;
                    for (var c = 0; c < components; c++)
                        _sums[(tx * components) + c] += samples[(int)byteOffset + c] * weight;
                    _present[tx] += weight;
                }
            }
        }

        private void AddRow4(ReadOnlySpan<byte> row, int[] offsets, int[] taps, int[] weights, int rowWeight)
        {
            for (var tx = 0; tx < targetWidth; tx++)
            {
                int s0 = 0, s1 = 0, s2 = 0, s3 = 0, all = 0;
                for (var tap = offsets[tx]; tap < offsets[tx + 1]; tap++)
                {
                    var o = taps[tap] * 4;
                    var weight = weights[tap];
                    s0 += row[o] * weight;
                    s1 += row[o + 1] * weight;
                    s2 += row[o + 2] * weight;
                    s3 += row[o + 3] * weight;
                    all += weight;
                }

                var i = tx * 4;
                _sums[i] += s0 * rowWeight;
                _sums[i + 1] += s1 * rowWeight;
                _sums[i + 2] += s2 * rowWeight;
                _sums[i + 3] += s3 * rowWeight;
                _present[tx] += all * rowWeight;
            }
        }

        private void AddRow3(ReadOnlySpan<byte> row, int[] offsets, int[] taps, int[] weights, int rowWeight)
        {
            for (var tx = 0; tx < targetWidth; tx++)
            {
                int s0 = 0, s1 = 0, s2 = 0, all = 0;
                for (var tap = offsets[tx]; tap < offsets[tx + 1]; tap++)
                {
                    var o = taps[tap] * 3;
                    var weight = weights[tap];
                    s0 += row[o] * weight;
                    s1 += row[o + 1] * weight;
                    s2 += row[o + 2] * weight;
                    all += weight;
                }

                var i = tx * 3;
                _sums[i] += s0 * rowWeight;
                _sums[i + 1] += s1 * rowWeight;
                _sums[i + 2] += s2 * rowWeight;
                _present[tx] += all * rowWeight;
            }
        }

        /// <summary>
        /// Converts each target pixel's average through <paramref name="reader"/>
        /// (its colour cache included) and scales it by the share of the footprint
        /// that had data; the rest is opaque black, so alpha is always 255.
        /// </summary>
        public void WriteRow(SourcePixelReader reader, Span<byte> output)
        {
            if (_columnRowWeight != 0)
                FoldColumns();

            for (var tx = 0; tx < targetWidth; tx++)
            {
                var present = _present[tx];
                byte red = 0, green = 0, blue = 0;
                if (present > 0)
                {
                    var half = present / 2;
                    for (var c = 0; c < components; c++)
                        _average[c] = (byte)((_sums[(tx * components) + c] + half) / present);
                    reader.Read(_average, 0, 0, out red, out green, out blue);
                    if (present < FullWeight)
                    {
                        red = (byte)(((long)red * present + (FullWeight / 2)) / FullWeight);
                        green = (byte)(((long)green * present + (FullWeight / 2)) / FullWeight);
                        blue = (byte)(((long)blue * present + (FullWeight / 2)) / FullWeight);
                    }
                }

                var i = tx * 4;
                output[i] = red;
                output[i + 1] = green;
                output[i + 2] = blue;
                output[i + 3] = 255;
            }
        }

        private void FoldColumns()
        {
            var offsets = plannedColumns.Offsets;
            var taps = plannedColumns.Taps;
            var weights = plannedColumns.Weights;
            var first = plannedColumns.DenseFirst;
            var columns = _columnSums!;
            if (components == 4)
            {
                for (var tx = 0; tx < targetWidth; tx++)
                {
                    int s0 = 0, s1 = 0, s2 = 0, s3 = 0;
                    for (var tap = offsets[tx]; tap < offsets[tx + 1]; tap++)
                    {
                        var o = (taps[tap] - first) * 4;
                        var weight = weights[tap];
                        s0 += columns[o] * weight;
                        s1 += columns[o + 1] * weight;
                        s2 += columns[o + 2] * weight;
                        s3 += columns[o + 3] * weight;
                    }

                    var i = tx * 4;
                    _sums[i] += s0;
                    _sums[i + 1] += s1;
                    _sums[i + 2] += s2;
                    _sums[i + 3] += s3;
                    _present[tx] += AxisWeightOne * _columnRowWeight;
                }

                return;
            }

            for (var tx = 0; tx < targetWidth; tx++)
            {
                var i = tx * components;
                for (var tap = offsets[tx]; tap < offsets[tx + 1]; tap++)
                {
                    var o = (taps[tap] - first) * components;
                    var weight = weights[tap];
                    for (var c = 0; c < components; c++)
                        _sums[i + c] += columns[o + c] * weight;
                }

                // Every column tap row of a target pixel weighs AxisWeightOne.
                _present[tx] += AxisWeightOne * _columnRowWeight;
            }
        }
    }

    /// <summary>
    /// <paramref name="sums"/>[i] += <paramref name="bytes"/>[i] * <paramref name="weight"/> (#2350).
    /// </summary>
    internal static void AddWeightedBytes(ReadOnlySpan<byte> bytes, int[] sums, int weight)
    {
        var length = sums.Length;
        var i = 0;
        if (Vector128.IsHardwareAccelerated && length >= 16)
        {
            ref var source = ref MemoryMarshal.GetReference(bytes);
            ref var target = ref MemoryMarshal.GetArrayDataReference(sums);
            var factor = Vector128.Create(weight);
            for (; i <= length - 16; i += 16)
            {
                var packed = Vector128.LoadUnsafe(ref source, (nuint)i);
                var (low, high) = Vector128.Widen(packed);
                var (a, b) = Vector128.Widen(low);
                var (c, d) = Vector128.Widen(high);
                Accumulate(ref target, i, a.AsInt32(), factor);
                Accumulate(ref target, i + 4, b.AsInt32(), factor);
                Accumulate(ref target, i + 8, c.AsInt32(), factor);
                Accumulate(ref target, i + 12, d.AsInt32(), factor);
            }
        }

        for (; i < length; i++)
            sums[i] += bytes[i] * weight;

        static void Accumulate(
            ref int target, int index,
            Vector128<int> values, Vector128<int> factor)
        {
            var at = (nuint)index;
            (Vector128.LoadUnsafe(ref target, at) + (values * factor))
                .StoreUnsafe(ref target, at);
        }
    }

    /// <summary>
    /// Test hook (#2350): reduce with the per-tap gather instead of the separable
    /// column sums, so a test can show the two give the same bytes.
    /// </summary>
    internal static readonly AsyncLocal<bool> PerTapReductionForTests = new();

    /// <summary>Source pixels per axis a reduced target pixel reads at most (#2228).</summary>
    internal const int MaxAreaTapsPerAxis = 16;

    /// <summary>Fixed-point total of one target pixel's tap weights on one axis.</summary>
    private const int AxisWeightOne = 256;

    /// <summary>
    /// For each target index on one axis, the source indices averaged into it and
    /// their weights (summing to <see cref="AxisWeightOne"/>). Target t covers the
    /// source interval [t*S/T, (t+1)*S/T); each source pixel weighs by how much of
    /// it lies inside, a box filter, as mutool and pdftocairo reduce. A whole-pixel
    /// partition instead hands each straddling pixel to one side, which below 2:1
    /// is barely different from point sampling.
    /// <para>
    /// When the interval spans more than <see cref="MaxAreaTapsPerAxis"/> source
    /// pixels, it is cut into that many equal strata with one equally weighted
    /// point in each, jittered within its stratum by a fixed hash. Evenly spaced
    /// points alias with periodic content (1-px lines every 4 px sampled every
    /// 2 px see none of them), and a halftone scan is exactly that; jitter turns
    /// the moiré into noise around the true average.
    /// </para>
    /// </summary>
    private sealed class AreaTaps
    {
        public required int[] Offsets { get; init; }
        public required int[] Taps { get; init; }
        public required int[] Weights { get; init; }

        /// <summary>
        /// True when the taps never decrease and read every source index from
        /// <see cref="DenseFirst"/> on, <see cref="DenseCount"/> of them, with no
        /// gap: a box filter at up to <see cref="MaxAreaTapsPerAxis"/>:1, not the
        /// jittered strata beyond it. The separable reduction (#2350) needs it.
        /// </summary>
        public bool IsDense { get; private init; }
        public int DenseFirst { get; private init; }
        public int DenseCount { get; private init; }

        private static (bool Dense, int First, int Count) Density(int[] taps)
        {
            if (taps.Length == 0)
                return (false, 0, 0);
            for (var i = 1; i < taps.Length; i++)
            {
                var step = taps[i] - taps[i - 1];
                if (step is not (0 or 1))
                    return (false, 0, 0);
            }

            return (true, taps[0], taps[^1] - taps[0] + 1);
        }

        public static AreaTaps Build(int target, int source)
        {
            var offsets = new int[target + 1];
            var taps = new List<int>(Math.Min(source + target, target * MaxAreaTapsPerAxis));
            var weights = new List<int>(taps.Capacity);
            var scale = (double)source / target;
            for (var t = 0; t < target; t++)
            {
                offsets[t] = taps.Count;
                var from = t * scale;
                var to = Math.Min(source, (t + 1) * scale);
                var start = Math.Clamp((int)Math.Floor(from), 0, source - 1);
                var end = Math.Clamp((int)Math.Ceiling(to), start + 1, source);
                if (end - start > MaxAreaTapsPerAxis)
                {
                    for (var k = 0; k < MaxAreaTapsPerAxis; k++)
                    {
                        taps.Add(Math.Min(end - 1, (int)(from + ((k + Jitter(t, k)) * (to - from) / MaxAreaTapsPerAxis))));
                        weights.Add(AxisWeightOne / MaxAreaTapsPerAxis);
                    }

                    continue;
                }

                // Cumulative rounding: each weight is the step between rounded
                // running totals, so they sum to exactly AxisWeightOne and no tap
                // is off by more than one unit.
                var covered = 0.0;
                var assigned = 0;
                for (var s = start; s < end; s++)
                {
                    covered += Math.Min(to, s + 1) - Math.Max(from, s);
                    var runningTotal = (int)Math.Round(covered / (to - from) * AxisWeightOne);
                    if (runningTotal == assigned)
                        continue;
                    taps.Add(s);
                    weights.Add(runningTotal - assigned);
                    assigned = runningTotal;
                }

                // Floating-point slack in the last running total.
                weights[^1] += AxisWeightOne - assigned;
            }

            offsets[target] = taps.Count;
            var tapArray = taps.ToArray();
            var (dense, first, count) = Density(tapArray);
            return new AreaTaps
            {
                Offsets = offsets,
                Taps = tapArray,
                Weights = weights.ToArray(),
                IsDense = dense,
                DenseFirst = first,
                DenseCount = count,
            };
        }

        /// <summary>
        /// Targets [<paramref name="first"/>, <paramref name="first"/> + <paramref name="count"/>)
        /// of these taps, renumbered from 0: the same source indices and weights (#2352).
        /// </summary>
        public AreaTaps Slice(int first, int count)
        {
            var start = Offsets[first];
            var end = Offsets[first + count];
            var offsets = new int[count + 1];
            for (var t = 0; t <= count; t++)
                offsets[t] = Offsets[first + t] - start;
            var taps = Taps[start..end];
            var (dense, denseFirst, denseCount) = Density(taps);
            return new AreaTaps
            {
                Offsets = offsets,
                Taps = taps,
                Weights = Weights[start..end],
                IsDense = dense,
                DenseFirst = denseFirst,
                DenseCount = denseCount,
            };
        }

        /// <summary>A fixed value in [0, 1) for target <paramref name="t"/>, stratum <paramref name="k"/>.</summary>
        private static double Jitter(int t, int k)
        {
            var h = ((uint)t * 0x9E3779B1u) ^ ((uint)k * 0x85EBCA77u);
            h ^= h >> 15;
            h *= 0x2C1B3C6Du;
            h ^= h >> 12;
            return (h & 0xFFFFFF) / (double)0x1000000;
        }
    }

    /// <summary>
    /// One target row's weighted premultiplied RGBA sums. A colour-keyed source
    /// pixel adds only its weight, so a footprint half keyed out comes out half
    /// transparent. Column and row weights each sum to
    /// <see cref="AxisWeightOne"/>, so a full row of sums is at most
    /// 255 * 256 * 256, well inside an int.
    /// </summary>
    private sealed class AreaAccumulator(int targetWidth, AreaTaps? plannedColumns = null)
    {
        private const int FullWeight = AxisWeightOne * AxisWeightOne;
        private readonly int[] _sums = new int[targetWidth * 4];

        // #2350: for a reader with a sample table, each column's table entries
        // summed down the footprint's rows (premultiplied RGBA, each weighed by
        // its row weight); the column taps are applied once per target row.
        // Integer sums in another order, so every byte is the same.
        private readonly int[]? _columnSums = plannedColumns is { IsDense: true } && !PerTapReductionForTests.Value
            ? new int[plannedColumns.DenseCount * 4]
            : null;
        private bool _haveColumns;

        public void Clear()
        {
            Array.Clear(_sums);
            if (_haveColumns)
                Array.Clear(_columnSums!);
            _haveColumns = false;
        }

        public void AddRow(
            SourcePixelReader reader, ReadOnlySpan<byte> samples, long rowStart, AreaTaps columnTaps, int rowWeight)
        {
            var offsets = columnTaps.Offsets;
            var taps = columnTaps.Taps;
            var weights = columnTaps.Weights;
            if (reader.IsBilevel)
            {
                AddBilevelRow(reader, samples, rowStart, offsets, taps, weights, rowWeight);
                return;
            }

            if (reader.HasLut)
            {
                if (_columnSums != null && ReferenceEquals(columnTaps, plannedColumns))
                    AddLutColumns(reader, samples, rowStart, plannedColumns.DenseFirst, rowWeight);
                else
                    AddLutRow(reader, samples, rowStart, offsets, taps, weights, rowWeight);
                return;
            }

            for (var tx = 0; tx < targetWidth; tx++)
            {
                int red = 0, green = 0, blue = 0, alpha = 0;
                for (var tap = offsets[tx]; tap < offsets[tx + 1]; tap++)
                {
                    if (reader.Read(samples, rowStart, taps[tap], out var r, out var g, out var b))
                        continue;
                    var weight = weights[tap];
                    red += r * weight;
                    green += g * weight;
                    blue += b * weight;
                    alpha += 255 * weight;
                }

                var i = tx * 4;
                _sums[i] += red * rowWeight;
                _sums[i + 1] += green * rowWeight;
                _sums[i + 2] += blue * rowWeight;
                _sums[i + 3] += alpha * rowWeight;
            }
        }

        /// <summary>
        /// 1 bpc: a footprint has only two colours, so weigh its 1-bits and mix the
        /// two table entries once per target pixel instead of once per source pixel.
        /// </summary>
        private void AddBilevelRow(
            SourcePixelReader reader, ReadOnlySpan<byte> samples, long rowStart,
            int[] offsets, int[] taps, int[] weights, int rowWeight)
        {
            var zero = reader.BilevelEntry(0);
            var one = reader.BilevelEntry(1);
            for (var tx = 0; tx < targetWidth; tx++)
            {
                int ones = 0, all = 0;
                for (var tap = offsets[tx]; tap < offsets[tx + 1]; tap++)
                {
                    var sx = taps[tap];
                    var byteIndex = rowStart + (sx >> 3);
                    var bit = byteIndex < samples.Length ? (samples[(int)byteIndex] >> (7 - (sx & 7))) & 1 : 0;
                    var weight = weights[tap];
                    ones += bit * weight;
                    all += weight;
                }

                var zeros = all - ones;
                var i = tx * 4;
                Mix(i, zero, zeros, rowWeight);
                Mix(i, one, ones, rowWeight);
            }
        }

        private void Mix(int i, uint entry, int weight, int rowWeight)
        {
            if (weight == 0 || (entry & SourcePixelReader.LutKeyed) != 0)
                return;
            var w = weight * rowWeight;
            _sums[i] += (int)((entry >> 16) & 0xFF) * w;
            _sums[i + 1] += (int)((entry >> 8) & 0xFF) * w;
            _sums[i + 2] += (int)(entry & 0xFF) * w;
            _sums[i + 3] += 255 * w;
        }

        private void AddLutRow(
            SourcePixelReader reader, ReadOnlySpan<byte> samples, long rowStart,
            int[] offsets, int[] taps, int[] weights, int rowWeight)
        {
            for (var tx = 0; tx < targetWidth; tx++)
            {
                int red = 0, green = 0, blue = 0, alpha = 0;
                for (var tap = offsets[tx]; tap < offsets[tx + 1]; tap++)
                {
                    var entry = reader.LutEntry(samples, rowStart, taps[tap]);
                    if ((entry & SourcePixelReader.LutKeyed) != 0)
                        continue;
                    var weight = weights[tap];
                    red += (int)((entry >> 16) & 0xFF) * weight;
                    green += (int)((entry >> 8) & 0xFF) * weight;
                    blue += (int)(entry & 0xFF) * weight;
                    alpha += 255 * weight;
                }

                var i = tx * 4;
                _sums[i] += red * rowWeight;
                _sums[i + 1] += green * rowWeight;
                _sums[i + 2] += blue * rowWeight;
                _sums[i + 3] += alpha * rowWeight;
            }
        }

        private void AddLutColumns(
            SourcePixelReader reader, ReadOnlySpan<byte> samples, long rowStart, int first, int rowWeight)
        {
            var columns = _columnSums!;
            var alpha = 255 * rowWeight;
            var lut = reader.Lut8;
            var start = rowStart + first;
            if (lut != null && start >= 0 && start + (columns.Length / 4) <= samples.Length)
            {
                // 8 bpc, the whole range inside the data: the table entry of each byte.
                var row = samples.Slice((int)start, columns.Length / 4);
                for (int j = 0, i = 0; j < row.Length; j++, i += 4)
                {
                    var sample = row[j];
                    var entry = lut[sample];
                    if ((entry & SourcePixelReader.LutFilled) == 0)
                        entry = reader.FillLut(sample);
                    if ((entry & SourcePixelReader.LutKeyed) != 0)
                        continue;
                    columns[i] += (int)((entry >> 16) & 0xFF) * rowWeight;
                    columns[i + 1] += (int)((entry >> 8) & 0xFF) * rowWeight;
                    columns[i + 2] += (int)(entry & 0xFF) * rowWeight;
                    columns[i + 3] += alpha;
                }

                _haveColumns = true;
                return;
            }

            for (int j = 0, i = 0; i < columns.Length; j++, i += 4)
            {
                var entry = reader.LutEntry(samples, rowStart, first + j);
                if ((entry & SourcePixelReader.LutKeyed) != 0)
                    continue;
                columns[i] += (int)((entry >> 16) & 0xFF) * rowWeight;
                columns[i + 1] += (int)((entry >> 8) & 0xFF) * rowWeight;
                columns[i + 2] += (int)(entry & 0xFF) * rowWeight;
                columns[i + 3] += alpha;
            }

            _haveColumns = true;
        }

        private void FoldColumns()
        {
            var offsets = plannedColumns!.Offsets;
            var taps = plannedColumns.Taps;
            var weights = plannedColumns.Weights;
            var first = plannedColumns.DenseFirst;
            var columns = _columnSums!;
            for (var tx = 0; tx < targetWidth; tx++)
            {
                int red = 0, green = 0, blue = 0, alpha = 0;
                for (var tap = offsets[tx]; tap < offsets[tx + 1]; tap++)
                {
                    var o = (taps[tap] - first) * 4;
                    var weight = weights[tap];
                    red += columns[o] * weight;
                    green += columns[o + 1] * weight;
                    blue += columns[o + 2] * weight;
                    alpha += columns[o + 3] * weight;
                }

                var i = tx * 4;
                _sums[i] += red;
                _sums[i + 1] += green;
                _sums[i + 2] += blue;
                _sums[i + 3] += alpha;
            }
        }

        public void WriteRow(Span<byte> output)
        {
            if (_haveColumns)
                FoldColumns();

            const int half = FullWeight / 2;
            for (var i = 0; i < _sums.Length; i++)
                output[i] = (byte)((_sums[i] + half) / FullWeight);
        }
    }

    /// <summary>
    /// Where a source row starts, in bytes. Rows are byte-aligned at every depth.
    /// 1 bpc reads ONE sample per pixel regardless of components (the pre-#1403
    /// behaviour, kept), so its stride is per pixel.
    /// </summary>
    private readonly record struct SourceRowLayout(long RowBytes)
    {
        public static SourceRowLayout For(int width, int componentsPerPixel, int bitsPerComponent)
            => new(bitsPerComponent switch
            {
                1 => AlignBitsToByte(width) / 8,
                8 => (long)width * componentsPerPixel,
                _ => AlignBitsToByte(checked(width * componentsPerPixel * bitsPerComponent)) / 8,
            });

        public long RowStart(int sourceRow) => sourceRow * RowBytes;
    }

    /// <summary>
    /// Converts one source pixel to RGB through /Decode, the colour space and the
    /// colour key. One instance per thread: it owns scratch arrays and the #2070
    /// memo of the last converted 8-bpc pixel.
    /// </summary>
    private sealed class SourcePixelReader(
        RawSampleImageDecodeRequest request,
        PdfColorSpace colorSpace,
        ImageColorConverter? converter)
    {
        private readonly double _maxSample = Math.Pow(2, request.BitsPerComponent) - 1;
        private readonly int _components = request.ComponentsPerPixel;
        private readonly int _bitsPerComponent = request.BitsPerComponent;
        private readonly double[] _values = new double[request.ComponentsPerPixel];
        private readonly int[]? _rawSamples = request.ColorKeyMask != null ? new int[request.ComponentsPerPixel] : null;
        private readonly bool _memoize = converter != null && request.ComponentsPerPixel <= 4;
        private bool _haveMemo;
        private uint _memoKey;
        private byte _memoRed, _memoGreen, _memoBlue;
        private bool _memoKeyed;
        private const ulong ColourCacheKeyed = 1UL << 25;
        private readonly ulong[]? _colourCache = converter != null && request.ComponentsPerPixel <= 4
            ? new ulong[CmykCacheSize]
            : null;

        private void Remember(uint key, byte red, byte green, byte blue, bool keyed)
        {
            _memoKey = key;
            _memoRed = red;
            _memoGreen = green;
            _memoBlue = blue;
            _memoKeyed = keyed;
            _haveMemo = true;
        }

        // A pixel that is one sample of at most 8 bits (1-bit scans, gray,
        // Indexed, Separation) has at most 256 colours: each is converted once,
        // on first sight, and looked up after. The conversion is a pure function
        // of the sample (/Decode, colour space and colour key are fixed per
        // request), so this is the slow path's answer exactly. A reduction reads
        // every source pixel (#2228), so this is what keeps it near the cost of
        // reading the samples. 1 bpc reads one sample whatever the component
        // count, so it qualifies whatever the count.
        internal const uint LutFilled = 1u << 31;
        internal const uint LutKeyed = 1u << 30;
        private readonly uint[]? _lut =
            (request.BitsPerComponent == 1 || (request.ComponentsPerPixel == 1 && request.BitsPerComponent is 2 or 4 or 8))
                ? new uint[1 << request.BitsPerComponent]
                : null;

        // 8-bit DeviceGray and DeviceRGB without /Decode or a colour key: the
        // samples ARE the device bytes, as TryDecodeFast copies them at 1:1.
        private readonly bool _directRgb = request.BitsPerComponent == 8 && request.DecodeArray == null &&
            request.ColorKeyMask == null && request.ComponentsPerPixel == 3 && colorSpace.Type == PdfColorSpaceType.DeviceRGB;

        /// <summary>
        /// Pixel <paramref name="sx"/> of the row at <paramref name="rowStart"/> in
        /// <paramref name="samples"/>. Past the end of the data an 8 bpc or packed
        /// pixel reads as opaque black and a 1 bpc sample as 0, as this decoder
        /// always has. Returns true when the colour key masks the pixel.
        /// </summary>
        public bool Read(ReadOnlySpan<byte> samples, long rowStart, int sx, out byte red, out byte green, out byte blue)
        {
            red = 0;
            green = 0;
            blue = 0;
            if (_bitsPerComponent == 8)
            {
                var byteOffset = rowStart + ((long)sx * _components);
                if (byteOffset + _components > samples.Length)
                    return false;

                var baseOffset = (int)byteOffset;
                if (_lut != null)
                    return Lookup(samples[baseOffset], out red, out green, out blue);
                if (_directRgb)
                {
                    red = samples[baseOffset];
                    green = samples[baseOffset + 1];
                    blue = samples[baseOffset + 2];
                    return false;
                }

                // #2070: a pixel whose sample bytes equal the previous converted
                // pixel's gets that pixel's colour, and any other first looks in
                // the same direct-mapped cache ConvertCmykRows keeps. Only with
                // the cached converter, which is a pure function of the samples;
                // /Decode and the colour key are fixed per request, so the keyed
                // bit is too. A reduction converts every source pixel it averages
                // (#2228), so without the cache a reduced CMYK image cost several
                // times the full-size decode.
                uint key = 0;
                if (_memoize)
                {
                    for (var component = 0; component < _components; component++)
                        key |= (uint)samples[baseOffset + component] << (8 * component);
                    if (_haveMemo && key == _memoKey)
                    {
                        red = _memoRed;
                        green = _memoGreen;
                        blue = _memoBlue;
                        return _memoKeyed;
                    }

                    var slot = (int)((key * 2654435761u) >> (32 - CmykCacheBits));
                    var entry = _colourCache![slot];
                    if ((entry & CmykCacheValid) != 0 && (uint)(entry >> 32) == key)
                    {
                        red = (byte)entry;
                        green = (byte)(entry >> 8);
                        blue = (byte)(entry >> 16);
                        var cachedKeyed = (entry & ColourCacheKeyed) != 0;
                        Remember(key, red, green, blue, cachedKeyed);
                        return cachedKeyed;
                    }
                }

                for (var component = 0; component < _components; component++)
                    SetSample(component, samples[baseOffset + component]);
                ConvertPixel(colorSpace, converter, _values, out red, out green, out blue);
                if (ConversionCounter.Value is { } counter)
                    Interlocked.Increment(ref counter.Value);
                var keyed = IsKeyed();
                if (_memoize)
                {
                    var slot = (int)((key * 2654435761u) >> (32 - CmykCacheBits));
                    _colourCache![slot] = ((ulong)key << 32) | CmykCacheValid | (keyed ? ColourCacheKeyed : 0) |
                        ((ulong)blue << 16) | ((ulong)green << 8) | red;
                    Remember(key, red, green, blue, keyed);
                }

                return keyed;
            }

            if (_bitsPerComponent > 1)
            {
                var bitOffset = (rowStart * 8) + ((long)sx * _components * _bitsPerComponent);
                if (bitOffset + (_components * _bitsPerComponent) > (long)samples.Length * 8)
                    return false;

                if (_lut != null)
                    return Lookup(ReadPackedImageSample(samples, checked((int)bitOffset), _bitsPerComponent), out red, out green, out blue);

                for (var component = 0; component < _components; component++)
                {
                    SetSample(component, ReadPackedImageSample(
                        samples, checked((int)(bitOffset + (component * _bitsPerComponent))), _bitsPerComponent));
                }

                ConvertPixel(colorSpace, converter, _values, out red, out green, out blue);
                return IsKeyed();
            }

            if (_bitsPerComponent == 1)
            {
                var byteIndex = rowStart + (sx >> 3);
                var sample = byteIndex < samples.Length
                    ? (samples[(int)byteIndex] >> (7 - (sx & 7))) & 1
                    : 0;
                return Lookup(sample, out red, out green, out blue);
            }

            return false;
        }

        public bool HasLut => _lut != null;

        /// <summary>The sample table of an 8 bpc reader, entries filled on first use; null otherwise (#2350).</summary>
        public uint[]? Lut8 => _bitsPerComponent == 8 ? _lut : null;

        /// <summary>Fills and returns the table entry for <paramref name="sample"/> (#2350).</summary>
        public uint FillLut(int sample)
        {
            Lookup(sample, out _, out _, out _);
            return _lut![sample];
        }

        public bool IsBilevel => _bitsPerComponent == 1;

        /// <summary>The table entry for a 1 bpc sample (0 or 1).</summary>
        public uint BilevelEntry(int sample)
        {
            if ((_lut![sample] & LutFilled) == 0)
                Lookup(sample, out _, out _, out _);
            return _lut[sample];
        }

        /// <summary>
        /// <see cref="Read"/> for a reader with a sample table, as one packed entry
        /// (<see cref="LutKeyed"/>, then 8-bit red, green, blue), small enough to
        /// inline into the reduction's inner loop. Same reads past the end of the data.
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public uint LutEntry(ReadOnlySpan<byte> samples, long rowStart, int sx)
        {
            int sample;
            if (_bitsPerComponent == 1)
            {
                var byteIndex = rowStart + (sx >> 3);
                sample = byteIndex < samples.Length ? (samples[(int)byteIndex] >> (7 - (sx & 7))) & 1 : 0;
            }
            else if (_bitsPerComponent == 8)
            {
                var byteIndex = rowStart + sx;
                if (byteIndex >= samples.Length)
                    return LutFilled; // opaque black
                sample = samples[(int)byteIndex];
            }
            else
            {
                var bitOffset = (rowStart * 8) + ((long)sx * _bitsPerComponent);
                if (bitOffset + _bitsPerComponent > (long)samples.Length * 8)
                    return LutFilled; // opaque black
                sample = ReadPackedImageSample(samples, checked((int)bitOffset), _bitsPerComponent);
            }

            var entry = _lut![sample];
            if ((entry & LutFilled) == 0)
            {
                Lookup(sample, out _, out _, out _);
                entry = _lut[sample];
            }

            return entry;
        }

        private bool Lookup(int sample, out byte red, out byte green, out byte blue)
        {
            var entry = _lut![sample];
            if ((entry & LutFilled) == 0)
            {
                SetSample(0, sample);
                ConvertPixel(colorSpace, converter, _values, out red, out green, out blue);
                entry = LutFilled | (IsKeyed() ? LutKeyed : 0) | ((uint)red << 16) | ((uint)green << 8) | blue;
                _lut[sample] = entry;
            }

            red = (byte)(entry >> 16);
            green = (byte)(entry >> 8);
            blue = (byte)entry;
            return (entry & LutKeyed) != 0;
        }

        private void SetSample(int component, int sample)
        {
            if (_rawSamples != null)
                _rawSamples[component] = sample;
            _values[component] = DecodeImageSample(request.DecodeArray, colorSpace, component, sample, _maxSample);
        }

        private bool IsKeyed()
            => _rawSamples != null && IsColorKeyMasked(_rawSamples, request.ColorKeyMask!);
    }

    private delegate void RowRangeAction(int startRow, int endRow);

    /// <summary>
    /// Runs <paramref name="rows"/> as [start, end) row bands (#1208): a single
    /// serial call below <see cref="MinimumParallelRows"/> rows or
    /// <see cref="MinimumParallelPixels"/> pixels, or when
    /// <paramref name="allowParallel"/> is false; otherwise bands of equal
    /// height via Parallel.For, on this decode's share of
    /// <see cref="DecodeWorkerBudget"/> (#2312).
    /// <para>
    /// The caller's thread executes bands itself, so a saturated thread pool —
    /// for instance several GUI page bands decoding at once, each asking for
    /// its own workers — slows this down but cannot deadlock it; the pool's
    /// slow thread injection queues the surplus rather than oversubscribing.
    /// </para>
    /// <para>
    /// Parallel.For wraps a band's exception in an AggregateException. It is
    /// unwrapped here so cancellation still surfaces as
    /// <see cref="OperationCanceledException"/> (the decoders' catch-all would
    /// otherwise report a cancelled decode as a malformed image) and any other
    /// failure reaches that catch-all as it did from the serial loop.
    /// </para>
    /// </summary>
    private static void ForEachRowBand(
        int rows,
        int columns,
        bool allowParallel,
        CancellationToken cancellationToken,
        RowRangeAction action,
        int minimumParallelRows = MinimumParallelRows)
    {
        if (!allowParallel ||
            rows < minimumParallelRows ||
            (long)rows * columns < MinimumParallelPixels)
        {
            action(0, rows);
            return;
        }

        // #2312: the decode workers are one budget for the whole process. The
        // viewer renders up to six page bands at once, each decoding its images;
        // each used to fan out over every core, so one zoom could queue six times
        // the core count and spend the surplus spinning. A decode now takes its
        // share of DecodeWorkerBudget given how many are running, and runs alone
        // on the calling thread when that share is one.
        var running = Interlocked.Increment(ref s_parallelDecodes);
        try
        {
            var workers = Math.Max(1, DecodeWorkerBudget / running);
            if (workers < 2)
            {
                action(0, rows);
                return;
            }

            var rowsPerBand = (rows + (workers * BandsPerProcessor) - 1) / (workers * BandsPerProcessor);
            var bandCount = (rows + rowsPerBand - 1) / rowsPerBand;
            Parallel.For(
                0,
                bandCount,
                new ParallelOptions
                {
                    MaxDegreeOfParallelism = workers,
                    CancellationToken = cancellationToken,
                },
                band =>
                {
                    var startRow = band * rowsPerBand;
                    action(startRow, Math.Min(rows, startRow + rowsPerBand));
                });
        }
        catch (AggregateException aggregate)
        {
            var failures = aggregate.Flatten().InnerExceptions;
            var failure = failures.FirstOrDefault(static e => e is OperationCanceledException) ?? failures[0];
            ExceptionDispatchInfo.Capture(failure).Throw();
            throw;
        }
        finally
        {
            Interlocked.Decrement(ref s_parallelDecodes);
        }
    }

    private static int s_parallelDecodes;

    /// <summary>
    /// #2312: decode workers shared by every concurrent decode in the process.
    /// Measured on a 10-core M-series Mac (NativeAOT CLI, Altona, plans, IRS,
    /// freeculture at 72-1200 dpi): two workers spend 5-16% less CPU than ten.
    /// Most pages render as fast on one core as on ten; where parallel decode
    /// does pay (full-size CMYK at 600-1200 dpi, 6-11% faster on ten cores than
    /// on one), two workers are within 2% of ten.
    /// </summary>
    private static readonly int DecodeWorkerBudget = Math.Min(2, Environment.ProcessorCount);

    private static void ConvertPixel(
        PdfColorSpace colorSpace,
        ImageColorConverter? converter,
        double[] values,
        out byte red,
        out byte green,
        out byte blue)
    {
        if (converter != null)
        {
            var rgb = converter.ToRgb(values);
            red = rgb.R;
            green = rgb.G;
            blue = rgb.B;
            return;
        }

        var converted = colorSpace.ToRgb(values);
        red = (byte)Math.Clamp(converted.R * 255, 0, 255);
        green = (byte)Math.Clamp(converted.G * 255, 0, 255);
        blue = (byte)Math.Clamp(converted.B * 255, 0, 255);
    }

    private static int AlignBitsToByte(int bitCount)
        => ((bitCount + 7) / 8) * 8;

    /// <summary>
    /// F2 (#1207/#1677): a reduced decode that reads source rows one at a time from
    /// <paramref name="source"/> instead of a materialised sample array, so the
    /// source array is never allocated. Only one source row is held. It runs the
    /// same reader and area average as <see cref="DecodeGeneral"/> (#2228), so the
    /// pixels are identical by construction; <c>Samples</c> in
    /// <paramref name="request"/> is ignored. Returns null when the draw is not a
    /// reduction, for a depth it does not handle, or when the source ends before
    /// the last row it needs (the caller falls back to the materialised path, so a
    /// truncated stream keeps #878's semantics).
    /// </summary>
    internal static unsafe SKBitmap? DecodeStreamedSubsampled(Stream source, RawSampleImageDecodeRequest request)
    {
        request.CancellationToken.ThrowIfCancellationRequested();
        if (request.ColorSpace == null || request.Width <= 0 || request.Height <= 0 || request.ComponentsPerPixel <= 0)
            return null;
        if (request.BitsPerComponent is not (1 or 2 or 4 or 8 or 16))
            return null;
        if (IsIdentityIndexedDecodeArray(request.ColorSpace, request.BitsPerComponent, request.DecodeArray))
            request = request with { DecodeArray = null };

        var targetWidth = request.TargetWidth is > 0 ? Math.Min(request.TargetWidth.Value, request.Width) : request.Width;
        var targetHeight = request.TargetHeight is > 0 ? Math.Min(request.TargetHeight.Value, request.Height) : request.Height;
        if (targetWidth >= request.Width && targetHeight >= request.Height)
            return null;

        // #2354: a draw at about 2:1 or smaller reads a level, as every other path does.
        if (TryGetLevelTarget(request, out var level, out var levelTargetWidth, out var levelTargetHeight))
        {
            try
            {
                return DecodeStreamedThroughLevels(
                    source, request, LevelFormatFor(request), level, levelTargetWidth, levelTargetHeight);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex) when (Excise.Core.ExceptionPolicy.IsRecoverable(ex))
            {
                // The materialised path owns the error handling (#878, #1396).
                return null;
            }
        }

        var layout = SourceRowLayout.For(request.Width, request.ComponentsPerPixel, request.BitsPerComponent);
        var plan = new ReductionPlan(
            request,
            request.ColorSpace,
            request.DecodeArray == null ? ImageColorConverter.For(request.ColorSpace) : null,
            layout,
            AreaTaps.Build(targetWidth, request.Width),
            AreaTaps.Build(targetHeight, request.Height),
            targetWidth,
            OutputStride: targetWidth,
            OutputColumn: 0);
        var rowTaps = plan.RowTaps;
        int FirstRow(int ty) => rowTaps.Taps[rowTaps.Offsets[ty]];
        int LastRow(int ty) => rowTaps.Taps[rowTaps.Offsets[ty + 1] - 1];

        // Source rows are buffered a chunk at a time: up to StreamedChunkBytes,
        // and never less than one target row's span. Row taps never decrease,
        // from one target row to the next too (a straddling source row may serve
        // two), so a chunk keeps the rows the next one still needs and reads on.
        var rowBytes = checked((int)layout.RowBytes);
        var widestSpan = 1;
        for (var ty = 0; ty < targetHeight; ty++)
            widestSpan = Math.Max(widestSpan, LastRow(ty) - FirstRow(ty) + 1);
        var capacityRows = Math.Min(request.Height, Math.Max(widestSpan, StreamedChunkBytes / Math.Max(1, rowBytes)));
        var buffer = new byte[checked(capacityRows * rowBytes)];
        var bufferFirst = 0; // source row held at buffer row 0
        var bufferCount = 0;
        var nextSourceRow = 0; // next row the stream yields

        var bitmap = new SKBitmap(targetWidth, targetHeight, SKColorType.Rgba8888, SKAlphaType.Premul);
        var pixels = SkiaBitmapPixelBuffer.GetWritableSpan(bitmap);
        if (pixels.IsEmpty)
        {
            bitmap.Dispose();
            return null;
        }

        try
        {
            var pixelAddress = bitmap.GetPixels();
            var pixelLength = pixels.Length;
            var chunkStart = 0;
            while (chunkStart < targetHeight)
            {
                request.CancellationToken.ThrowIfCancellationRequested();
                var first = FirstRow(chunkStart);
                var chunkEnd = chunkStart + 1;
                while (chunkEnd < targetHeight && LastRow(chunkEnd) - first < capacityRows)
                    chunkEnd++;
                var last = LastRow(chunkEnd - 1);

                // Keep the rows already held that this chunk needs; drop the rest.
                var keep = Math.Max(0, bufferFirst + bufferCount - first);
                if (keep > 0)
                    Buffer.BlockCopy(buffer, (first - bufferFirst) * rowBytes, buffer, 0, keep * rowBytes);
                bufferFirst = first;
                bufferCount = keep;
                while (nextSourceRow <= last)
                {
                    var into = nextSourceRow - bufferFirst;
                    if (into < 0)
                    {
                        // A row no target taps (past 16:1 the taps skip rows).
                        if (!ReadExactly(source, buffer, 0, rowBytes))
                        {
                            bitmap.Dispose();
                            return null;
                        }
                    }
                    else
                    {
                        if (!ReadExactly(source, buffer, into * rowBytes, rowBytes))
                        {
                            bitmap.Dispose();
                            return null;
                        }

                        bufferCount = into + 1;
                    }

                    nextSourceRow++;
                }

                var rowsOrigin = (long)bufferFirst * rowBytes;
                var bandStart = chunkStart;
                ForEachRowBand(
                    chunkEnd - chunkStart,
                    ReductionWorkPerRow(plan.ColumnTaps, rowTaps, targetHeight),
                    allowParallel: plan.Converter != null,
                    request.CancellationToken,
                    (startRow, endRow) => ReduceTargetRows(
                        plan,
                        new SourcePixelReader(request, plan.ColorSpace, plan.Converter),
                        buffer,
                        rowsOrigin,
                        new Span<byte>((void*)pixelAddress, pixelLength),
                        bandStart + startRow,
                        bandStart + endRow),
                    MinimumParallelReducedRows);
                chunkStart = chunkEnd;
            }
        }
        catch (OperationCanceledException)
        {
            bitmap.Dispose();
            throw;
        }
        catch (Exception ex) when (Excise.Core.ExceptionPolicy.IsRecoverable(ex))
        {
            // The materialised path owns the error handling (#878, #1396).
            bitmap.Dispose();
            return null;
        }

        return bitmap;
    }

    private static bool ReadExactly(Stream source, byte[] buffer, int offset, int count)
    {
        var filled = 0;
        while (filled < count)
        {
            var read = source.Read(buffer, offset + filled, count - filled);
            if (read <= 0) return false;
            filled += read;
        }
        return true;
    }

    private static int ReadPackedImageSample(ReadOnlySpan<byte> data, int bitOffset, int bitsPerComponent)
    {
        var sample = 0;
        for (var i = 0; i < bitsPerComponent; i++)
        {
            var absoluteBit = bitOffset + i;
            var byteIndex = absoluteBit / 8;
            if (byteIndex >= data.Length)
                break;

            var bitIndex = 7 - (absoluteBit % 8);
            sample = (sample << 1) | ((data[byteIndex] >> bitIndex) & 1);
        }

        return sample;
    }

    private static double DecodeImageSample(
        double[]? decode,
        PdfColorSpace colorSpace,
        int componentIndex,
        int sample,
        double maxSample)
    {
        var offset = componentIndex * 2;
        if (decode != null && decode.Length >= offset + 2)
        {
            var decodeMinimum = decode[offset];
            var decodeMaximum = decode[offset + 1];
            return maxSample > 0
                ? decodeMinimum + sample * ((decodeMaximum - decodeMinimum) / maxSample)
                : decodeMinimum;
        }

        if (colorSpace.Type == PdfColorSpaceType.Indexed)
            return sample;

        var normalizedByte = maxSample > 0
            ? (byte)Math.Clamp((int)Math.Round(sample * (255.0 / maxSample)), 0, 255)
            : (byte)0;
        return colorSpace.DecodeSampleByte(componentIndex, normalizedByte);
    }

    /// <summary>
    /// Colour-key ranges are tested against raw samples, before colour-space
    /// conversion. A pixel is transparent only when every component is inside
    /// its inclusive range (PDF 32000-1 section 8.9.6.4).
    /// </summary>
    private static bool IsColorKeyMasked(int[] rawSamples, int[] ranges)
    {
        for (var component = 0; component < rawSamples.Length; component++)
        {
            var minimum = ranges[component * 2];
            var maximum = ranges[(component * 2) + 1];
            if (minimum > maximum)
                (minimum, maximum) = (maximum, minimum);
            if (rawSamples[component] < minimum || rawSamples[component] > maximum)
                return false;
        }

        return true;
    }

    private static SKBitmap? CreateGrayBitmap(byte[] data, int width, int height)
    {
        var bitmap = new SKBitmap(width, height, SKColorType.Rgba8888, SKAlphaType.Premul);
        var pixels = SkiaBitmapPixelBuffer.GetWritableSpan(bitmap);
        if (pixels.IsEmpty)
        {
            bitmap.Dispose();
            return null;
        }

        var src = 0;
        var dst = 0;
        for (var i = 0; i < width * height; i++)
        {
            var gray = data[src++];
            pixels[dst++] = gray;
            pixels[dst++] = gray;
            pixels[dst++] = gray;
            pixels[dst++] = 255;
        }

        return bitmap;
    }

    private static SKBitmap? CreateRgbBitmap(byte[] data, int width, int height)
    {
        var bitmap = new SKBitmap(width, height, SKColorType.Rgba8888, SKAlphaType.Premul);
        var pixels = SkiaBitmapPixelBuffer.GetWritableSpan(bitmap);
        if (pixels.IsEmpty)
        {
            bitmap.Dispose();
            return null;
        }

        var src = 0;
        var dst = 0;
        for (var i = 0; i < width * height; i++)
        {
            pixels[dst++] = data[src++];
            pixels[dst++] = data[src++];
            pixels[dst++] = data[src++];
            pixels[dst++] = 255;
        }

        return bitmap;
    }

    /// <summary>
    /// #2310: interprets an opaque decoded JPEG bitmap's grey (1) or RGB (3)
    /// samples through <paramref name="colorSpace"/> IN PLACE, with no /Decode and
    /// no colour key. Each pixel goes through exactly the calls
    /// <see cref="Decode"/> makes for the same samples (DecodeImageSample, then the
    /// cached converter, with the same colour cache), so the colours are
    /// byte-identical to copying the samples out and decoding them; this skips
    /// that copy and the second full-size bitmap. False, with the bitmap
    /// untouched, when it does not apply: a pixel not fully opaque, a colour
    /// type other than RGBA/BGRA 8888, or a space without a cached converter.
    /// </summary>
    internal static unsafe bool TryInterpretOpaqueInPlace(
        SKBitmap bitmap, PdfColorSpace colorSpace, int components, CancellationToken cancellationToken)
    {
        if (components is not (1 or 3) ||
            colorSpace.Type == PdfColorSpaceType.Indexed ||
            bitmap.ColorType is not (SKColorType.Rgba8888 or SKColorType.Bgra8888) ||
            ImageColorConverter.For(colorSpace) is not { } converter)
        {
            return false;
        }

        var pixels = SkiaBitmapPixelBuffer.GetWritableSpan(bitmap);
        if (pixels.IsEmpty)
            return false;

        var width = bitmap.Width;
        var height = bitmap.Height;
        var rowBytes = bitmap.RowBytes;
        if (bitmap.AlphaType != SKAlphaType.Opaque)
        {
            for (var y = 0; y < height; y++)
            {
                var row = pixels.Slice(y * rowBytes, width * 4);
                for (var x = 3; x < row.Length; x += 4)
                {
                    if (row[x] != 255)
                        return false;
                }
            }
        }

        var redOffset = bitmap.ColorType == SKColorType.Rgba8888 ? 0 : 2;
        var decoded = new double[components][];
        for (var component = 0; component < components; component++)
        {
            decoded[component] = new double[256];
            for (var sample = 0; sample < 256; sample++)
                decoded[component][sample] = DecodeImageSample(null, colorSpace, component, sample, 255);
        }

        var pixelAddress = bitmap.GetPixels();
        var pixelLength = pixels.Length;
        if (components == 1)
        {
            var table = new uint[256];
            var value = new double[1];
            for (var sample = 0; sample < 256; sample++)
            {
                value[0] = decoded[0][sample];
                ConvertPixel(colorSpace, converter, value, out var red, out var green, out var blue);
                table[sample] = ((uint)red << 16) | ((uint)green << 8) | blue;
            }

            ForEachRowBand(height, width, allowParallel: true, cancellationToken, (startRow, endRow) =>
            {
                var output = new Span<byte>((void*)pixelAddress, pixelLength);
                for (var y = startRow; y < endRow; y++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var row = output.Slice(y * rowBytes, width * 4);
                    for (var x = 0; x < row.Length; x += 4)
                    {
                        var entry = table[row[x + redOffset]];
                        row[x + redOffset] = (byte)(entry >> 16);
                        row[x + 1] = (byte)(entry >> 8);
                        row[x + 2 - redOffset] = (byte)entry;
                    }
                }
            });
            return true;
        }

        ForEachRowBand(height, width, allowParallel: true, cancellationToken, (startRow, endRow) =>
        {
            var output = new Span<byte>((void*)pixelAddress, pixelLength);
            var values = new double[3];
            var cache = new ulong[CmykCacheSize];
            var havePrevious = false;
            uint previousKey = 0;
            byte r = 0, g = 0, b = 0;
            for (var y = startRow; y < endRow; y++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var row = output.Slice(y * rowBytes, width * 4);
                for (var x = 0; x < row.Length; x += 4)
                {
                    var s0 = row[x + redOffset];
                    var s1 = row[x + 1];
                    var s2 = row[x + 2 - redOffset];
                    var key = s0 | ((uint)s1 << 8) | ((uint)s2 << 16);
                    if (!havePrevious || key != previousKey)
                    {
                        var slot = (int)((key * 2654435761u) >> (32 - CmykCacheBits));
                        var entry = cache[slot];
                        if ((entry & CmykCacheValid) != 0 && (uint)(entry >> 32) == key)
                        {
                            r = (byte)entry;
                            g = (byte)(entry >> 8);
                            b = (byte)(entry >> 16);
                        }
                        else
                        {
                            values[0] = decoded[0][s0];
                            values[1] = decoded[1][s1];
                            values[2] = decoded[2][s2];
                            ConvertPixel(colorSpace, converter, values, out r, out g, out b);
                            cache[slot] = ((ulong)key << 32) | CmykCacheValid | ((ulong)b << 16) | ((ulong)g << 8) | r;
                        }

                        previousKey = key;
                        havePrevious = true;
                    }

                    row[x + redOffset] = r;
                    row[x + 1] = g;
                    row[x + 2 - redOffset] = b;
                }
            }
        });
        return true;
    }

    private static unsafe SKBitmap? CreateCmykBitmap(
        byte[] data,
        int width,
        int height,
        PdfColorSpace colorSpace,
        CancellationToken cancellationToken)
    {
        var bitmap = new SKBitmap(width, height, SKColorType.Rgba8888, SKAlphaType.Premul);
        var pixels = SkiaBitmapPixelBuffer.GetWritableSpan(bitmap);
        if (pixels.IsEmpty)
        {
            bitmap.Dispose();
            return null;
        }

        var converter = ImageColorConverter.For(colorSpace);
        if (converter == null)
        {
            bitmap.Dispose();
            return null;
        }

        // #1208: the converter is a lattice read-only after construction, so
        // disjoint row bands may convert concurrently (see ForEachRowBand).
        var pixelAddress = bitmap.GetPixels();
        var pixelLength = pixels.Length;
        try
        {
            ForEachRowBand(
                height,
                width,
                allowParallel: true,
                cancellationToken,
                (startRow, endRow) => ConvertCmykRows(
                    converter,
                    data,
                    width,
                    new Span<byte>((void*)pixelAddress, pixelLength),
                    startRow,
                    endRow,
                    cancellationToken));
        }
        catch (Exception ex) when (Excise.Core.ExceptionPolicy.IsRecoverable(ex))
        {
            bitmap.Dispose();
            throw;
        }

        return bitmap;
    }

    /// <summary>
    /// Rows <paramref name="startRow"/> (inclusive) to <paramref name="endRow"/>
    /// (exclusive) of <see cref="CreateCmykBitmap"/>: the same per-pixel
    /// arithmetic as the single pass it replaced, starting at the offsets that
    /// pass had reached by <paramref name="startRow"/>.
    /// </summary>
    private static void ConvertCmykRows(
        ImageColorConverter converter,
        byte[] data,
        int width,
        Span<byte> pixels,
        int startRow,
        int endRow,
        CancellationToken cancellationToken)
    {
        var src = startRow * width * 4;
        var dst = startRow * width * 4;
        // #2070: the converter is a pure function of the four sample bytes, so
        // a pixel equal to its left neighbour reuses that neighbour's colour,
        // and any other pixel first looks in a small direct-mapped cache of
        // colours this band already converted. Each entry packs the 32-bit
        // sample key (high half), a valid bit and the RGB bytes, so the most
        // common CMYK value, 0x00000000, cannot read as an empty slot.
        var cache = new ulong[CmykCacheSize];
        var havePrevious = false;
        uint previousKey = 0;
        byte r = 0, g = 0, b = 0;
        for (var row = startRow; row < endRow; row++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            for (var column = 0; column < width; column++)
            {
                var key = (uint)data[src] |
                    ((uint)data[src + 1] << 8) |
                    ((uint)data[src + 2] << 16) |
                    ((uint)data[src + 3] << 24);
                if (!havePrevious || key != previousKey)
                {
                    var slot = (int)((key * 2654435761u) >> (32 - CmykCacheBits));
                    var entry = cache[slot];
                    if ((entry & CmykCacheValid) != 0 && (uint)(entry >> 32) == key)
                    {
                        r = (byte)entry;
                        g = (byte)(entry >> 8);
                        b = (byte)(entry >> 16);
                    }
                    else
                    {
                        (r, g, b) = converter.ToRgb(
                            data[src],
                            data[src + 1],
                            data[src + 2],
                            data[src + 3]);
                        cache[slot] = ((ulong)key << 32) | CmykCacheValid |
                            ((ulong)b << 16) | ((ulong)g << 8) | r;
                    }

                    previousKey = key;
                    havePrevious = true;
                }

                src += 4;
                pixels[dst++] = r;
                pixels[dst++] = g;
                pixels[dst++] = b;
                pixels[dst++] = 255;
            }
        }
    }
}

internal readonly record struct RawSampleImageDecodeRequest(
    byte[] Samples,
    int Width,
    int Height,
    int BitsPerComponent,
    PdfColorSpace? ColorSpace,
    int ComponentsPerPixel,
    double[]? DecodeArray,
    int[]? ColorKeyMask,
    CancellationToken CancellationToken = default,
    // #1403: device-space draw size, when the caller knows it. Null (or >=
    // Width/Height) means "decode at full source resolution" — the default,
    // and always what an unclamped/unknown target gets. A caller passing a
    // smaller value is asking for a downsampled decode; RawSampleImageDecoder
    // still clamps it to the source size itself, so passing a too-large value
    // by mistake can never upscale past source detail.
    int? TargetWidth = null,
    int? TargetHeight = null,
    // #2352: the target pixels a band render can show, in the target grid. A
    // reduced decode fills only these and leaves the rest of the bitmap
    // transparent; the bitmap keeps the whole target size, so it draws exactly
    // where it did. Null fills every pixel.
    SKRectI? TargetWindow = null);

internal static class SkiaBitmapPixelBuffer
{
    public static unsafe Span<byte> GetWritableSpan(SKBitmap bitmap)
    {
        var pointer = bitmap.GetPixels();
        return pointer == IntPtr.Zero
            ? Span<byte>.Empty
            : new Span<byte>((void*)pointer, bitmap.RowBytes * bitmap.Height);
    }
}
