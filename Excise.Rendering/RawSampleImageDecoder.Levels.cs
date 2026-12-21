using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using Excise.Core.ColorSpaces;
using SkiaSharp;

namespace Excise.Rendering;

/// <summary>
/// #2354: a reduced draw of a raw-sample image reads a shrunk copy of it, not the
/// full-size samples.
/// </summary>
/// <remarks>
/// <para><b>The pixel rule.</b> Level 0 is the source. Level k is the 2×2 box
/// average of level k−1, rounded at each level; each level pixel weighs by the
/// share of the source it covers, so the last pixel of an odd row or column (which
/// covers half as much) weighs half. A draw that shrinks the image by about 2:1 or
/// more on both axes reads the level <see cref="LevelFor"/> picks and box-filters it
/// to the target with weights taken from the true source geometry. Otherwise the
/// draw reduces from the source exactly as <see cref="DecodeGeneral"/> always did.
/// The rule depends only on the source and the target size, never on what is kept,
/// so the viewer (which keeps levels), the CLI (which streams) and a materialised
/// one-shot draw give the same bytes. This mirrors MuPDF's
/// <c>fz_subsample_pixmap</c> followed by a scale.</para>
///
/// <para><b>Two formats.</b> An 8-bpc image in a continuous colour space with no
/// /Decode and no colour key keeps averaged raw samples and converts once per target
/// pixel, as #2306's reduction does. Everything else of at least 8 bits per pixel
/// keeps premultiplied RGBA, converted once while level 1 is built: an Indexed
/// sample is a palette index, and the mean of two indices is an unrelated colour.
/// Images of fewer than 8 bits per pixel (1-bit scans, 4-bit palettes) keep the
/// direct reduction, because an RGBA level would hold more bytes than their
/// samples.</para>
/// </remarks>
internal static partial class RawSampleImageDecoder
{
    /// <summary>
    /// The level a <paramref name="targetWidth"/> x <paramref name="targetHeight"/>
    /// draw of a <paramref name="sourceWidth"/> x <paramref name="sourceHeight"/> image
    /// reads, by MuPDF's rule (<c>fz_get_pixmap_from_image</c>): the largest k up to
    /// <see cref="MaxLevel"/> whose level is still at least two pixels larger than the
    /// target on both axes. 0 means the source. The margin keeps the last step a real
    /// reduction: a level barely larger than the target would smear each edge it
    /// straddles over two target pixels instead of one.
    /// </summary>
    internal static int LevelFor(int sourceWidth, int sourceHeight, int targetWidth, int targetHeight)
    {
        if (targetWidth <= 0 || targetHeight <= 0)
            return 0;
        var level = 0;
        while (level < MaxLevel &&
               (sourceWidth >> (level + 1)) >= (long)targetWidth + 2 &&
               (sourceHeight >> (level + 1)) >= (long)targetHeight + 2)
        {
            level++;
        }

        return level;
    }

    /// <summary>The deepest level kept, as MuPDF's l2factor stops at 6 (64:1).</summary>
    internal const int MaxLevel = 6;

    /// <summary>
    /// How the levels of <paramref name="request"/>'s image are kept, or
    /// <see cref="ImageLevelFormat.None"/> when its reduced draws keep the direct
    /// reduction. Says nothing about the sample array's length: callers check that.
    /// </summary>
    internal static ImageLevelFormat LevelFormatFor(RawSampleImageDecodeRequest request)
    {
        var colorSpace = request.ColorSpace;
        if (colorSpace == null || request.Width <= 0 || request.Height <= 0 || request.ComponentsPerPixel <= 0)
            return ImageLevelFormat.None;
        if (request.BitsPerComponent is not (2 or 4 or 8 or 16) ||
            (long)request.BitsPerComponent * request.ComponentsPerPixel < 8)
        {
            return ImageLevelFormat.None;
        }

        var decodeArray = IsIdentityIndexedDecodeArray(colorSpace, request.BitsPerComponent, request.DecodeArray)
            ? null
            : request.DecodeArray;
        if (request.BitsPerComponent == 8 &&
            decodeArray == null &&
            request.ColorKeyMask == null &&
            request.ComponentsPerPixel is 1 or 3 or 4 &&
            request.ComponentsPerPixel == colorSpace.Components &&
            colorSpace.Type is PdfColorSpaceType.DeviceGray or PdfColorSpaceType.CalGray or
                PdfColorSpaceType.DeviceRGB or PdfColorSpaceType.CalRGB or PdfColorSpaceType.Lab or
                PdfColorSpaceType.DeviceCMYK or PdfColorSpaceType.ICCBased &&
            ImageColorConverter.For(colorSpace) != null)
        {
            return ImageLevelFormat.Samples;
        }

        return ImageLevelFormat.Rgba;
    }

    /// <summary>The bytes one source row takes in <paramref name="request"/>'s sample array.</summary>
    internal static long SourceRowBytes(RawSampleImageDecodeRequest request)
        => SourceRowLayout.For(request.Width, request.ComponentsPerPixel, request.BitsPerComponent).RowBytes;

    /// <summary>
    /// Levels 1..<paramref name="level"/> of <paramref name="request"/>'s image, from
    /// its whole sample array. Null when the image keeps no levels or its samples are
    /// short (a truncated image keeps the direct path and its #878 semantics).
    /// </summary>
    internal static ImageLevels? BuildLevels(RawSampleImageDecodeRequest request, int level)
    {
        request = WithoutIdentityIndexedDecode(request);
        var format = LevelFormatFor(request);
        if (format == ImageLevelFormat.None || level < 1)
            return null;
        var layout = SourceRowLayout.For(request.Width, request.ComponentsPerPixel, request.BitsPerComponent);
        if (request.Samples.LongLength < layout.RowBytes * request.Height)
            return null;

        var channels = format == ImageLevelFormat.Samples ? request.ComponentsPerPixel : 4;
        var levels = new ImageLevels(request.Width, request.Height, format, channels,
            BuildFirstLevel(request, format, layout, request.Samples, rowsOrigin: 0, firstRow: 0, request.Height));
        levels.Get(level);
        return levels;
    }

    /// <summary>
    /// The <paramref name="targetWidth"/> x <paramref name="targetHeight"/> bitmap of
    /// <paramref name="request"/>'s image, read from level
    /// <paramref name="level"/> of <paramref name="levels"/>. <c>Samples</c> in the
    /// request is not read: only its colour space, /Decode and colour key are.
    /// </summary>
    internal static unsafe SKBitmap? DecodeFromLevels(
        ImageLevels levels, RawSampleImageDecodeRequest request, int level, int targetWidth, int targetHeight)
    {
        request = WithoutIdentityIndexedDecode(request);
        var pixelsOfLevel = levels.Get(level);
        var levelWidth = ImageLevels.Dimension(levels.SourceWidth, level);
        var channels = levels.Channels;
        var columnTaps = LevelTaps.Build(targetWidth, levels.SourceWidth, level);
        var rowTaps = LevelTaps.Build(targetHeight, levels.SourceHeight, level);
        var converter = levels.Format == ImageLevelFormat.Samples ? ImageColorConverter.For(request.ColorSpace!) : null;

        var bitmap = new SKBitmap(targetWidth, targetHeight, SKColorType.Rgba8888, SKAlphaType.Premul);
        var pixels = SkiaBitmapPixelBuffer.GetWritableSpan(bitmap);
        if (pixels.IsEmpty)
        {
            bitmap.Dispose();
            return null;
        }

        // #2352: only the target pixels the band can show, from the whole grid's taps;
        // the rest of the bitmap stays transparent.
        var window = FilledWindow(request, targetWidth, targetHeight);
        if (window.Width != targetWidth || window.Height != targetHeight)
        {
            pixels.Clear();
            if (window.IsEmpty)
                return bitmap;
            columnTaps = columnTaps.Slice(window.Left, window.Width);
        }

        var windowWidth = window.Width;
        try
        {
            var pixelAddress = bitmap.GetPixels();
            var pixelLength = pixels.Length;
            ForEachRowBand(
                window.Height,
                windowWidth * Math.Max(1, columnTaps.Taps.Length / Math.Max(1, windowWidth)),
                allowParallel: true,
                request.CancellationToken,
                (startBand, endBand) =>
                {
                    var output = new Span<byte>((void*)pixelAddress, pixelLength);
                    var sums = new int[windowWidth * channels];
                    var average = new byte[channels];
                    var reader = levels.Format == ImageLevelFormat.Samples
                        ? new SourcePixelReader(request, request.ColorSpace!, converter)
                        : null;
                    for (var ty = window.Top + startBand; ty < window.Top + endBand; ty++)
                    {
                        request.CancellationToken.ThrowIfCancellationRequested();
                        Array.Clear(sums);
                        for (var rt = rowTaps.Offsets[ty]; rt < rowTaps.Offsets[ty + 1]; rt++)
                        {
                            var row = new ReadOnlySpan<byte>(
                                pixelsOfLevel, rowTaps.Taps[rt] * levelWidth * channels, levelWidth * channels);
                            AddLevelRow(row, sums, channels, columnTaps, rowTaps.Weights[rt]);
                        }

                        var outRow = output.Slice(((ty * targetWidth) + window.Left) * 4, windowWidth * 4);
                        const int full = AxisWeightOne * AxisWeightOne;
                        const int half = full / 2;
                        if (reader == null)
                        {
                            for (var i = 0; i < sums.Length; i++)
                                outRow[i] = (byte)((sums[i] + half) / full);
                            continue;
                        }

                        for (var tx = 0; tx < windowWidth; tx++)
                        {
                            for (var c = 0; c < channels; c++)
                                average[c] = (byte)((sums[(tx * channels) + c] + half) / full);
                            reader.Read(average, 0, 0, out var red, out var green, out var blue);
                            var o = tx * 4;
                            outRow[o] = red;
                            outRow[o + 1] = green;
                            outRow[o + 2] = blue;
                            outRow[o + 3] = 255;
                        }
                    }
                },
                MinimumParallelReducedRows);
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

    /// <summary>
    /// A draw of a materialised image by the level rule: <see cref="TryDecodeThroughLevels"/>,
    /// else <see cref="Decode"/>. The streamed decode gives the same bytes.
    /// </summary>
    internal static SKBitmap? DecodeForDraw(RawSampleImageDecodeRequest request)
        => TryDecodeThroughLevels(request) ?? Decode(request);

    /// <summary>
    /// The level-reading draw for a caller holding the whole sample array that keeps
    /// nothing: builds the levels it needs and drops them. Null when the draw does not
    /// read a level (the caller decodes directly).
    /// </summary>
    internal static SKBitmap? TryDecodeThroughLevels(RawSampleImageDecodeRequest request)
    {
        if (!TryGetLevelTarget(request, out var level, out var targetWidth, out var targetHeight))
            return null;
        var levels = BuildLevels(request, level);
        return levels == null ? null : DecodeFromLevels(levels, request, level, targetWidth, targetHeight);
    }

    /// <summary>
    /// The target size and level <paramref name="request"/>'s draw reads, when it
    /// reads one: the image keeps levels and <see cref="LevelFor"/> is at least 1.
    /// </summary>
    internal static bool TryGetLevelTarget(
        RawSampleImageDecodeRequest request, out int level, out int targetWidth, out int targetHeight)
    {
        targetWidth = request.TargetWidth is > 0 ? Math.Min(request.TargetWidth.Value, request.Width) : request.Width;
        targetHeight = request.TargetHeight is > 0 ? Math.Min(request.TargetHeight.Value, request.Height) : request.Height;
        level = LevelFor(request.Width, request.Height, targetWidth, targetHeight);
        return level >= 1 && LevelFormatFor(request) != ImageLevelFormat.None;
    }

    private static RawSampleImageDecodeRequest WithoutIdentityIndexedDecode(RawSampleImageDecodeRequest request)
        => IsIdentityIndexedDecodeArray(request.ColorSpace, request.BitsPerComponent, request.DecodeArray)
            ? request with { DecodeArray = null }
            : request;

    /// <summary>
    /// Level 1 rows for source rows [<paramref name="firstRow"/>,
    /// <paramref name="firstRow"/> + <paramref name="rowCount"/>), read from
    /// <paramref name="rows"/> at <c>RowStart(sy) - rowsOrigin</c>.
    /// <paramref name="firstRow"/> is even; an odd count is the image's last row.
    /// </summary>
    private static byte[] BuildFirstLevel(
        RawSampleImageDecodeRequest request,
        ImageLevelFormat format,
        SourceRowLayout layout,
        byte[] rows,
        long rowsOrigin,
        int firstRow,
        int rowCount)
    {
        var width = request.Width;
        var channels = format == ImageLevelFormat.Samples ? request.ComponentsPerPixel : 4;
        var levelWidth = ImageLevels.Dimension(width, 1);
        var levelRows = (rowCount + 1) / 2;
        var level = new byte[checked((long)levelWidth * levelRows * channels)];
        var converter = format == ImageLevelFormat.Rgba && request.DecodeArray == null
            ? ImageColorConverter.For(request.ColorSpace!)
            : null;

        ForEachRowBand(
            levelRows,
            width * 2,
            allowParallel: format == ImageLevelFormat.Samples || converter != null,
            request.CancellationToken,
            (startRow, endRow) =>
            {
                byte[]? top = null, bottom = null;
                SourcePixelReader? reader = null;
                PremultipliedTable? table = null;
                if (format == ImageLevelFormat.Rgba)
                {
                    top = new byte[width * 4];
                    bottom = new byte[width * 4];
                    reader = new SourcePixelReader(request, request.ColorSpace!, converter);
                    if (reader.Lut8 != null)
                        table = new PremultipliedTable(reader);
                }

                for (var ly = startRow; ly < endRow; ly++)
                {
                    request.CancellationToken.ThrowIfCancellationRequested();
                    var sy = firstRow + (ly * 2);
                    var hasSecond = sy + 1 < firstRow + rowCount;
                    ReadOnlySpan<byte> row0, row1;
                    if (format == ImageLevelFormat.Samples)
                    {
                        var rowBytes = width * channels;
                        row0 = new ReadOnlySpan<byte>(rows, checked((int)(layout.RowStart(sy) - rowsOrigin)), rowBytes);
                        row1 = hasSecond
                            ? new ReadOnlySpan<byte>(rows, checked((int)(layout.RowStart(sy + 1) - rowsOrigin)), rowBytes)
                            : default;
                    }
                    else
                    {
                        ConvertRowToPremultiplied(reader!, table, rows, layout.RowStart(sy) - rowsOrigin, width, top!);
                        row0 = top;
                        if (hasSecond)
                            ConvertRowToPremultiplied(reader!, table, rows, layout.RowStart(sy + 1) - rowsOrigin, width, bottom!);
                        row1 = hasSecond ? bottom : default;
                    }

                    CombineRows(
                        row0, row1, rowWeight0: 1, rowWeight1: hasSecond ? 1 : 0, request.Width, previousLevel: 0, channels,
                        new Span<byte>(level, ly * levelWidth * channels, levelWidth * channels));
                }
            },
            MinimumParallelReducedRows);

        return level;
    }

    /// <summary>
    /// The premultiplied RGBA of each 8-bit sample of a reader with a sample table,
    /// packed as the four bytes it is stored as, filled on first sight from the
    /// reader's own table (so a sample the image never holds is never converted).
    /// </summary>
    private sealed class PremultipliedTable(SourcePixelReader reader)
    {
        private readonly uint[] _entries = new uint[256];
        private readonly bool[] _filled = new bool[256];

        public uint this[byte sample]
        {
            get
            {
                if (_filled[sample])
                    return _entries[sample];
                var entry = reader.FillLut(sample);
                var packed = (entry & SourcePixelReader.LutKeyed) != 0
                    ? 0u
                    : ((entry >> 16) & 0xFF) | (((entry >> 8) & 0xFF) << 8) | ((entry & 0xFF) << 16) | (255u << 24);
                if (!BitConverter.IsLittleEndian)
                    packed = System.Buffers.Binary.BinaryPrimitives.ReverseEndianness(packed);
                _entries[sample] = packed;
                _filled[sample] = true;
                return packed;
            }
        }
    }

    /// <summary>One source row as premultiplied RGBA: a colour-keyed pixel is all zero.</summary>
    private static void ConvertRowToPremultiplied(
        SourcePixelReader reader, PremultipliedTable? table, byte[] rows, long rowStart, int width, byte[] destination)
    {
        if (table != null && rowStart >= 0 && rowStart + width <= rows.Length)
        {
            var samples = new ReadOnlySpan<byte>(rows, (int)rowStart, width);
            var packed = MemoryMarshal.Cast<byte, uint>(destination.AsSpan(0, width * 4));
            for (var x = 0; x < samples.Length; x++)
                packed[x] = table[samples[x]];
            return;
        }

        if (reader.HasLut)
        {
            for (int x = 0, o = 0; x < width; x++, o += 4)
            {
                var entry = reader.LutEntry(rows, rowStart, x);
                if ((entry & SourcePixelReader.LutKeyed) != 0)
                {
                    destination[o] = destination[o + 1] = destination[o + 2] = destination[o + 3] = 0;
                    continue;
                }

                destination[o] = (byte)(entry >> 16);
                destination[o + 1] = (byte)(entry >> 8);
                destination[o + 2] = (byte)entry;
                destination[o + 3] = 255;
            }

            return;
        }

        for (int x = 0, o = 0; x < width; x++, o += 4)
        {
            if (reader.Read(rows, rowStart, x, out var red, out var green, out var blue))
            {
                destination[o] = destination[o + 1] = destination[o + 2] = destination[o + 3] = 0;
                continue;
            }

            destination[o] = red;
            destination[o + 1] = green;
            destination[o + 2] = blue;
            destination[o + 3] = 255;
        }
    }

    /// <summary>
    /// One row of level <paramref name="previousLevel"/> + 1 from rows 2y and 2y+1 of
    /// level <paramref name="previousLevel"/> (<paramref name="rowWeight1"/> 0 when
    /// there is no second row). Each input pixel weighs by the source area it covers:
    /// its column's width in source pixels times its row's weight, so only the last,
    /// partly covered column and row weigh less. The average is rounded half up.
    /// </summary>
    internal static void CombineRows(
        ReadOnlySpan<byte> row0,
        ReadOnlySpan<byte> row1,
        long rowWeight0,
        long rowWeight1,
        int sourceWidth,
        int previousLevel,
        int channels,
        Span<byte> output)
    {
        var previousWidth = ImageLevels.Dimension(sourceWidth, previousLevel);
        var outputWidth = ImageLevels.Dimension(sourceWidth, previousLevel + 1);
        long scale = 1L << previousLevel;
        long ColumnWeight(int column) => Math.Min(scale, sourceWidth - (column * scale));

        // Every pixel but the last has two full columns; when the rows weigh the
        // same, the weighted average is the plain one.
        var plainColumns = (previousWidth % 2 == 0 && ColumnWeight(previousWidth - 1) == scale)
            ? outputWidth
            : outputWidth - 1;
        var twoRows = rowWeight1 != 0;
        if (!twoRows || rowWeight0 == rowWeight1)
        {
            var span = plainColumns * 2 * channels;
            var done = channels == 4 ? AveragePlainFourChannel(row0, row1, twoRows, span, output) : 0;
            if (twoRows)
            {
                for (int i = done, o = done / 2; i < span; i += 2 * channels)
                {
                    for (var c = 0; c < channels; c++, o++)
                        output[o] = (byte)((row0[i + c] + row0[i + channels + c] + row1[i + c] + row1[i + channels + c] + 2) >> 2);
                }
            }
            else
            {
                for (int i = done, o = done / 2; i < span; i += 2 * channels)
                {
                    for (var c = 0; c < channels; c++, o++)
                        output[o] = (byte)((row0[i + c] + row0[i + channels + c] + 1) >> 1);
                }
            }
        }
        else
        {
            plainColumns = 0;
        }

        for (var x = plainColumns; x < outputWidth; x++)
        {
            var left = x * 2;
            var right = left + 1 < previousWidth ? left + 1 : -1;
            var leftWeight = ColumnWeight(left);
            var rightWeight = right >= 0 ? ColumnWeight(right) : 0;
            var total = (leftWeight + rightWeight) * (rowWeight0 + rowWeight1);
            for (var c = 0; c < channels; c++)
            {
                long sum = (row0[(left * channels) + c] * leftWeight) * rowWeight0;
                if (right >= 0)
                    sum += (row0[(right * channels) + c] * rightWeight) * rowWeight0;
                if (twoRows)
                {
                    sum += (row1[(left * channels) + c] * leftWeight) * rowWeight1;
                    if (right >= 0)
                        sum += (row1[(right * channels) + c] * rightWeight) * rowWeight1;
                }

                output[(x * channels) + c] = (byte)((sum + (total / 2)) / total);
            }
        }
    }

    /// <summary>
    /// The plain 2×2 (or, for a last odd row, 2×1) average of four-byte pixels, four
    /// input pixels a step: the same rounded integer means as the scalar loop, which
    /// finishes the row from the returned input offset.
    /// </summary>
    private static int AveragePlainFourChannel(
        ReadOnlySpan<byte> row0, ReadOnlySpan<byte> row1, bool twoRows, int span, Span<byte> output)
    {
        if (!Vector128.IsHardwareAccelerated || !BitConverter.IsLittleEndian)
            return 0;

        var i = 0;
        var round = Vector128.Create((ushort)(twoRows ? 2 : 1));
        var shift = twoRows ? 2 : 1;
        for (; i + 16 <= span; i += 16)
        {
            var (low, high) = Vector128.Widen(Vector128.Create(row0.Slice(i, 16)));
            if (twoRows)
            {
                var (low1, high1) = Vector128.Widen(Vector128.Create(row1.Slice(i, 16)));
                low += low1;
                high += high1;
            }

            // low holds input pixels 0 and 1, high pixels 2 and 3, as 64-bit lanes.
            var even = Vector128.Create(low.AsUInt64().ToScalar(), high.AsUInt64().ToScalar()).AsUInt16();
            var odd = Vector128.Create(low.AsUInt64().GetElement(1), high.AsUInt64().GetElement(1)).AsUInt16();
            var mean = Vector128.ShiftRightLogical(even + odd + round, shift);
            MemoryMarshal.Write(output.Slice(i / 2, 8), Vector128.Narrow(mean, mean).AsUInt64().ToScalar());
        }

        return i;
    }

    /// <summary>
    /// <paramref name="sums"/> += each target column's weighted sum of
    /// <paramref name="row"/>'s pixels, times <paramref name="rowWeight"/>.
    /// </summary>
    private static void AddLevelRow(ReadOnlySpan<byte> row, int[] sums, int channels, LevelTaps columns, int rowWeight)
    {
        var offsets = columns.Offsets;
        var taps = columns.Taps;
        var weights = columns.Weights;
        var targetWidth = offsets.Length - 1;
        for (var tx = 0; tx < targetWidth; tx++)
        {
            var o = tx * channels;
            for (var tap = offsets[tx]; tap < offsets[tx + 1]; tap++)
            {
                var weight = weights[tap] * rowWeight;
                var i = taps[tap] * channels;
                for (var c = 0; c < channels; c++)
                    sums[o + c] += row[i + c] * weight;
            }
        }
    }

    /// <summary>
    /// For each target index on one axis, the level pixels it reads and their weights
    /// (summing to <see cref="AxisWeightOne"/>). Target t covers the source interval
    /// [t·S/T, (t+1)·S/T); level pixel j covers [j·2^k, min((j+1)·2^k, S)), and weighs
    /// by the length of the overlap. Weights are rounded cumulatively, as
    /// <see cref="AreaTaps"/> rounds them.
    /// </summary>
    private sealed class LevelTaps
    {
        public required int[] Offsets { get; init; }
        public required int[] Taps { get; init; }
        public required int[] Weights { get; init; }

        public static LevelTaps Build(int target, int source, int level)
        {
            var scale = (double)(1L << level);
            var levelLength = ImageLevels.Dimension(source, level);
            var offsets = new int[target + 1];
            var taps = new List<int>(target * 3);
            var weights = new List<int>(target * 3);
            var step = (double)source / target;
            for (var t = 0; t < target; t++)
            {
                offsets[t] = taps.Count;
                var from = t * step;
                var to = Math.Min(source, (t + 1) * step);
                var start = Math.Clamp((int)Math.Floor(from / scale), 0, levelLength - 1);
                var end = Math.Clamp((int)Math.Ceiling(to / scale), start + 1, levelLength);
                var covered = 0.0;
                var assigned = 0;
                for (var j = start; j < end; j++)
                {
                    var pixelFrom = j * scale;
                    var pixelTo = Math.Min(source, (j + 1) * scale);
                    var overlap = Math.Min(to, pixelTo) - Math.Max(from, pixelFrom);
                    if (overlap <= 0)
                        continue;
                    covered += overlap;
                    var runningTotal = (int)Math.Round(covered / (to - from) * AxisWeightOne);
                    if (runningTotal == assigned)
                        continue;
                    taps.Add(j);
                    weights.Add(runningTotal - assigned);
                    assigned = runningTotal;
                }

                if (taps.Count == offsets[t])
                {
                    taps.Add(start);
                    weights.Add(0);
                }

                weights[^1] += AxisWeightOne - assigned;
            }

            offsets[target] = taps.Count;
            return new LevelTaps { Offsets = offsets, Taps = taps.ToArray(), Weights = weights.ToArray() };
        }

        /// <summary>
        /// Targets [<paramref name="first"/>, <paramref name="first"/> + <paramref name="count"/>)
        /// of these taps, renumbered from 0: the same level pixels and weights (#2352).
        /// </summary>
        public LevelTaps Slice(int first, int count)
        {
            var start = Offsets[first];
            var end = Offsets[first + count];
            var offsets = new int[count + 1];
            for (var t = 0; t <= count; t++)
                offsets[t] = Offsets[first + t] - start;
            return new LevelTaps { Offsets = offsets, Taps = Taps[start..end], Weights = Weights[start..end] };
        }
    }

    /// <summary>
    /// The streamed (#1677 F2) reduced draw through a level: source rows go into
    /// level 1 a chunk at a time and on up to level <c>k</c> one row at a time, so
    /// neither the source nor any level but <c>k</c> is ever whole in memory. The
    /// bytes are <see cref="TryDecodeThroughLevels"/>'s: every level row comes from
    /// the same <see cref="CombineRows"/> on the same inputs. Null when the stream ends
    /// early (the caller falls back to the materialised path and its #878 handling).
    /// </summary>
    private static SKBitmap? DecodeStreamedThroughLevels(
        Stream source, RawSampleImageDecodeRequest request, ImageLevelFormat format, int level, int targetWidth, int targetHeight)
    {
        var layout = SourceRowLayout.For(request.Width, request.ComponentsPerPixel, request.BitsPerComponent);
        var rowBytes = checked((int)layout.RowBytes);
        var channels = format == ImageLevelFormat.Samples ? request.ComponentsPerPixel : 4;

        // An even number of source rows per chunk, so level-1 rows never straddle two.
        var chunkRows = Math.Max(2, StreamedChunkBytes / Math.Max(1, rowBytes)) & ~1;
        chunkRows = Math.Min(chunkRows, request.Height + (request.Height & 1));
        var buffer = new byte[checked(chunkRows * rowBytes)];

        var finalWidth = ImageLevels.Dimension(request.Width, level);
        var finalHeight = ImageLevels.Dimension(request.Height, level);
        var final = new byte[checked((long)finalWidth * finalHeight * channels)];
        var finalRows = 0;
        var cascade = new LevelCascade(request.Width, request.Height, level, channels, final);

        for (var firstRow = 0; firstRow < request.Height; firstRow += chunkRows)
        {
            request.CancellationToken.ThrowIfCancellationRequested();
            var rowCount = Math.Min(chunkRows, request.Height - firstRow);
            if (!ReadExactly(source, buffer, 0, rowCount * rowBytes))
                return null;

            var levelOne = BuildFirstLevel(request, format, layout, buffer, layout.RowStart(firstRow), firstRow, rowCount);
            var levelOneWidthBytes = ImageLevels.Dimension(request.Width, 1) * channels;
            for (var offset = 0; offset < levelOne.Length; offset += levelOneWidthBytes)
                finalRows += cascade.Push(1, new ReadOnlySpan<byte>(levelOne, offset, levelOneWidthBytes));
        }

        finalRows += cascade.Flush();
        if (finalRows != finalHeight)
            return null;

        var levels = ImageLevels.ForSingleLevel(request.Width, request.Height, format, channels, level, final);
        return DecodeFromLevels(levels, request, level, targetWidth, targetHeight);
    }

    /// <summary>
    /// Rows of level 1 in, rows of level <c>k</c> out: each level between holds at most
    /// one row waiting for its pair.
    /// </summary>
    private sealed class LevelCascade(int sourceWidth, int sourceHeight, int finalLevel, int channels, byte[] final)
    {
        private readonly byte[]?[] _pending = new byte[finalLevel + 1][];
        private readonly int[] _rowsSeen = new int[finalLevel + 1];
        private int _finalRows;

        /// <summary>Takes row <c>_rowsSeen[level]</c> of <paramref name="level"/>; returns the final rows it completed.</summary>
        public int Push(int level, ReadOnlySpan<byte> row)
        {
            var rowIndex = _rowsSeen[level]++;
            if (level == finalLevel)
            {
                row.CopyTo(new Span<byte>(final, _finalRows * row.Length, row.Length));
                _finalRows++;
                return 1;
            }

            if (rowIndex % 2 == 0)
            {
                _pending[level] = row.ToArray();
                return 0;
            }

            var next = new byte[ImageLevels.Dimension(sourceWidth, level + 1) * channels];
            CombineRows(
                _pending[level], row, RowWeight(level, rowIndex - 1), RowWeight(level, rowIndex),
                sourceWidth, level, channels, next);
            _pending[level] = null;
            return Push(level + 1, next);
        }

        /// <summary>Pushes each level's unpaired last row on as a row of its own.</summary>
        public int Flush()
        {
            var completed = 0;
            for (var level = 1; level < finalLevel; level++)
            {
                if (_pending[level] is not { } last)
                    continue;
                var next = new byte[ImageLevels.Dimension(sourceWidth, level + 1) * channels];
                CombineRows(
                    last, default, RowWeight(level, _rowsSeen[level] - 1), 0, sourceWidth, level, channels, next);
                _pending[level] = null;
                completed += Push(level + 1, next);
            }

            return completed;
        }

        private long RowWeight(int level, int row)
            => Math.Min(1L << level, sourceHeight - ((long)row << level));
    }
}

internal enum ImageLevelFormat
{
    /// <summary>The image keeps no levels: its reduced draws reduce from the source.</summary>
    None,

    /// <summary>Levels hold averaged raw 8-bit samples, converted once per target pixel.</summary>
    Samples,

    /// <summary>Levels hold premultiplied RGBA.</summary>
    Rgba,
}

/// <summary>
/// Levels 1..n of one image (#2354): see <see cref="RawSampleImageDecoder"/>'s
/// level remarks for the pixel rule. A deeper level is built on first use from the
/// deepest one kept. Thread-safe; a level array is never written once published.
/// </summary>
internal sealed class ImageLevels
{
    private readonly List<byte[]> _levels = new();
    private readonly int _firstLevel;
    private long _bytes;

    internal ImageLevels(int sourceWidth, int sourceHeight, ImageLevelFormat format, int channels, byte[] levelOne)
        : this(sourceWidth, sourceHeight, format, channels, 1, levelOne)
    {
    }

    private ImageLevels(int sourceWidth, int sourceHeight, ImageLevelFormat format, int channels, int firstLevel, byte[] first)
    {
        SourceWidth = sourceWidth;
        SourceHeight = sourceHeight;
        Format = format;
        Channels = channels;
        _firstLevel = firstLevel;
        _levels.Add(first);
        _bytes = first.LongLength;
    }

    /// <summary>A single level, for a streamed draw that keeps nothing.</summary>
    internal static ImageLevels ForSingleLevel(
        int sourceWidth, int sourceHeight, ImageLevelFormat format, int channels, int level, byte[] pixels)
        => new(sourceWidth, sourceHeight, format, channels, level, pixels);

    public int SourceWidth { get; }
    public int SourceHeight { get; }
    public ImageLevelFormat Format { get; }

    /// <summary>Bytes per level pixel: the sample components, or 4 for RGBA.</summary>
    public int Channels { get; }

    /// <summary>The bytes all kept levels hold.</summary>
    public long Bytes
    {
        get
        {
            lock (_levels)
                return _bytes;
        }
    }

    /// <summary>The deepest level kept.</summary>
    public int DeepestLevel
    {
        get
        {
            lock (_levels)
                return _firstLevel + _levels.Count - 1;
        }
    }

    /// <summary>ceil(<paramref name="source"/> / 2^<paramref name="level"/>).</summary>
    public static int Dimension(int source, int level)
        => (int)(((long)source + (1L << level) - 1) >> level);

    /// <summary>Level <paramref name="level"/>'s pixels, rows of Dimension(SourceWidth, level) · Channels bytes.</summary>
    public byte[] Get(int level)
    {
        lock (_levels)
        {
            if (level < _firstLevel)
                throw new ArgumentOutOfRangeException(nameof(level), level, "level not kept");
            while (_firstLevel + _levels.Count - 1 < level)
            {
                var previousLevel = _firstLevel + _levels.Count - 1;
                var next = BuildNext(_levels[^1], previousLevel);
                _levels.Add(next);
                _bytes += next.LongLength;
            }

            return _levels[level - _firstLevel];
        }
    }

    private byte[] BuildNext(byte[] previous, int previousLevel)
    {
        var previousWidth = Dimension(SourceWidth, previousLevel);
        var previousHeight = Dimension(SourceHeight, previousLevel);
        var width = Dimension(SourceWidth, previousLevel + 1);
        var height = Dimension(SourceHeight, previousLevel + 1);
        var rowBytes = previousWidth * Channels;
        var next = new byte[checked((long)width * height * Channels)];
        var scale = 1L << previousLevel;
        for (var y = 0; y < height; y++)
        {
            var top = y * 2;
            var bottom = top + 1 < previousHeight ? top + 1 : -1;
            RawSampleImageDecoder.CombineRows(
                new ReadOnlySpan<byte>(previous, top * rowBytes, rowBytes),
                bottom >= 0 ? new ReadOnlySpan<byte>(previous, bottom * rowBytes, rowBytes) : default,
                Math.Min(scale, SourceHeight - (top * scale)),
                bottom >= 0 ? Math.Min(scale, SourceHeight - (bottom * scale)) : 0,
                SourceWidth,
                previousLevel,
                Channels,
                new Span<byte>(next, y * width * Channels, width * Channels));
        }

        return next;
    }
}
