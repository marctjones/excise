using System.Numerics;
using Excise.Core.Primitives;

namespace Excise.Rendering;

internal partial class RenderContext
{
    // One target-resolution sampling loop for byte and unpacked int sources (#1966).
    // Closed numeric specializations avoid per-pixel delegates/boxing and never copy the source.
    internal static byte[] CreateSoftMaskAlpha<TSample>(
        ReadOnlySpan<TSample> data, int sourceWidth, int sourceHeight,
        int targetWidth, int targetHeight, PdfStream maskStream)
        where TSample : struct, IBinaryInteger<TSample>
    {
        // #2357: /Decode is read once, not once per pixel, and the column map is shared by
        // every row. Same values: the table is DecodeSoftMaskSample at each clamped sample.
        var decodeTable = CreateSoftMaskDecodeTable(maskStream, bitsPerComponent: 8);
        var columns = CreateTargetToSourceMap(targetWidth, sourceWidth);
        var alpha = new byte[targetWidth * targetHeight];
        var dst = 0;
        for (int y = 0; y < targetHeight; y++)
        {
            var sourceY = MapTargetToSource(y, targetHeight, sourceHeight);
            var sourceRow = sourceY * sourceWidth;
            for (int x = 0; x < targetWidth; x++)
            {
                var sourceIndex = sourceRow + columns[x];
                var sample = sourceIndex < data.Length ? int.CreateChecked(data[sourceIndex]) : 0;
                alpha[dst++] = decodeTable[Math.Clamp(sample, 0, decodeTable.Length - 1)];
            }
        }
        return alpha;
    }

    /// <summary>
    /// A 1-bit soft mask drawn smaller than its samples: each target value is the exact
    /// average of the samples it covers (#2594), as #2228 did for images. Picking one
    /// sample broke the letters of scanned pages stored as a colour layer behind a 1-bit
    /// mask, and dropped their thin rules.
    /// <para>
    /// The packed bits are read directly, and empty bytes (most of a page of text) are
    /// skipped, because these masks are often a whole page at 400 dpi or more. Weights are
    /// exact integers: rows are measured in 1/targetHeight of a sample and columns in
    /// 1/targetWidth, so a target pixel's weights total sourceWidth * sourceHeight.
    /// Samples missing from <paramref name="data"/> read as 0. /Decode is linear, so it
    /// is applied to the average.
    /// </para>
    /// </summary>
    internal static byte[] AverageOneBitSoftMask(
        ReadOnlySpan<byte> data, int sourceWidth, int sourceHeight, int targetWidth, int targetHeight,
        byte[] decodeTable, CancellationToken cancellationToken)
    {
        var alpha = new byte[targetWidth * targetHeight];
        var columnSums = new int[sourceWidth];
        var stride = (sourceWidth + 7) / 8;
        var total = (long)sourceWidth * sourceHeight;
        int zero = decodeTable[0], one = decodeTable[1];
        var firstColumns = CreateFirstColumns(sourceWidth, targetWidth);
        var rowSums = new long[targetWidth];
        var painted = false;
        for (var y = 0; y < targetHeight; y++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (painted)
                Array.Clear(columnSums);
            painted = false;
            long top = (long)y * sourceHeight, bottom = top + sourceHeight;
            for (var row = top / targetHeight; row * targetHeight < bottom; row++)
            {
                var weight = (int)(Math.Min(bottom, (row + 1) * targetHeight) - Math.Max(top, row * targetHeight));
                var start = row * stride;
                if (start < data.Length)
                    painted |= AddSetBits(data.Slice((int)start, (int)Math.Min(stride, data.Length - start)), weight, columnSums);
            }

            var target = alpha.AsSpan(y * targetWidth, targetWidth);
            if (!painted)
            {
                target.Fill((byte)zero);
                continue;
            }

            FoldColumns(columnSums, firstColumns, targetWidth, rowSums);
            for (var x = 0; x < target.Length; x++)
            {
                var ones = rowSums[x];
                target[x] = ones == 0
                    ? (byte)zero
                    : (byte)(((zero * (total - ones)) + (one * ones) + (total / 2)) / total);
            }
        }

        return alpha;
    }

    /// <summary>
    /// <see cref="AverageOneBitSoftMask"/> for 8-bit samples. <paramref name="data"/> holds
    /// every sample.
    /// </summary>
    internal static byte[] AverageEightBitSoftMask(
        ReadOnlySpan<byte> data, int sourceWidth, int sourceHeight, int targetWidth, int targetHeight,
        byte[] decodeTable, CancellationToken cancellationToken)
    {
        var alpha = new byte[targetWidth * targetHeight];
        var columnSums = new int[sourceWidth];
        var total = (long)sourceWidth * sourceHeight;
        var firstColumns = CreateFirstColumns(sourceWidth, targetWidth);
        var rowSums = new long[targetWidth];
        for (var y = 0; y < targetHeight; y++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Array.Clear(columnSums);
            long top = (long)y * sourceHeight, bottom = top + sourceHeight;
            for (var row = top / targetHeight; row * targetHeight < bottom; row++)
            {
                var weight = (int)(Math.Min(bottom, (row + 1) * targetHeight) - Math.Max(top, row * targetHeight));
                RawSampleImageDecoder.AddWeightedBytes(data.Slice((int)row * sourceWidth, sourceWidth), columnSums, weight);
            }

            FoldColumns(columnSums, firstColumns, targetWidth, rowSums);
            for (var x = 0; x < targetWidth; x++)
                alpha[(y * targetWidth) + x] = decodeTable[(int)((rowSums[x] + (total / 2)) / total)];
        }

        return alpha;
    }

    // The source column each target column starts in, and one past the last.
    private static int[] CreateFirstColumns(int sourceWidth, int targetWidth)
    {
        var first = new int[targetWidth + 1];
        for (var x = 0; x < first.Length; x++)
            first[x] = (int)((long)x * sourceWidth / targetWidth);
        return first;
    }

    /// <summary>
    /// Sums <paramref name="columnSums"/> over each target column's footprint: a share of
    /// each end column, and targetWidth units of every column between them.
    /// </summary>
    private static void FoldColumns(int[] columnSums, int[] firstColumns, int targetWidth, long[] rowSums)
    {
        var sourceWidth = columnSums.Length;
        long left = 0;
        for (var x = 0; x < rowSums.Length; x++, left += sourceWidth)
        {
            var first = firstColumns[x];
            var last = firstColumns[x + 1];
            if (first == last)
            {
                rowSums[x] = (long)columnSums[first] * sourceWidth;
                continue;
            }

            var between = 0L;
            for (var column = first + 1; column < last; column++)
                between += columnSums[column];
            var sum = (between * targetWidth) + (columnSums[first] * (((first + 1L) * targetWidth) - left));
            if (last < sourceWidth)
                sum += columnSums[last] * (left + sourceWidth - ((long)last * targetWidth));
            rowSums[x] = sum;
        }
    }

    /// <summary>Adds <paramref name="weight"/> to each column whose bit is set; false when none is.</summary>
    private static bool AddSetBits(ReadOnlySpan<byte> row, int weight, int[] columnSums)
    {
        var first = row.IndexOfAnyExcept((byte)0);
        if (first < 0)
            return false;

        for (var i = first; i < row.Length; i++)
        {
            int bits = row[i];
            while (bits != 0)
            {
                // The highest set bit is the leftmost sample; padding bits are past the row.
                var bit = BitOperations.Log2((uint)bits);
                var column = (i * 8) + 7 - bit;
                if (column < columnSums.Length)
                    columnSums[column] += weight;
                bits &= ~(1 << bit);
            }
        }

        return true;
    }

    /// <summary>
    /// <see cref="DecodeSoftMaskSample"/> for every sample value of
    /// <paramref name="bitsPerComponent"/> (at most 8): the mask's <c>/Decode</c> resolved once.
    /// </summary>
    internal static byte[] CreateSoftMaskDecodeTable(PdfStream maskStream, int bitsPerComponent)
    {
        var table = new byte[1 << bitsPerComponent];
        for (var sample = 0; sample < table.Length; sample++)
            table[sample] = DecodeSoftMaskSample(maskStream, sample, bitsPerComponent);
        return table;
    }

    /// <summary><see cref="MapTargetToSource"/> for each of <paramref name="targetSize"/> positions.</summary>
    internal static int[] CreateTargetToSourceMap(int targetSize, int sourceSize)
    {
        var map = new int[targetSize];
        for (var i = 0; i < map.Length; i++)
            map[i] = MapTargetToSource(i, targetSize, sourceSize);
        return map;
    }
}
