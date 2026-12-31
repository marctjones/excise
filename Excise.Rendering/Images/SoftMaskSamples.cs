using System.Numerics;
using Excise.Core.Document;
using Excise.Objects.Primitives;
using Excise.Rendering.Images.Decoding;
using Excise.Rendering.Resources;
using Excise.Rendering.Skia;
using SkiaSharp;
using static Excise.Rendering.Images.ImageSizes;

namespace Excise.Rendering.Images;

/// <summary>Reads a soft mask's samples as alpha values, one byte a pixel.</summary>
internal static class SoftMaskSamples
{
    internal static bool IsFullyOpaqueSoftMask(PdfDocument? document, PdfStream maskStream, int width, int height)
    {
        if (width <= 0 ||
            height <= 0 ||
            maskStream.ResolveInt(document, "BitsPerComponent", 8) != 8 ||
            DecodeSoftMaskSample(document, maskStream, 255, 8) != 255)
        {
            return false;
        }

        var filters = maskStream.Filters;
        if (filters.Count != 1 ||
            filters[0] is not ("RunLengthDecode" or "RL"))
        {
            return false;
        }

        return RunLengthDecodesToRepeatedByte(maskStream.EncodedData, (long)width * height, 0xff);
    }

    private static bool RunLengthDecodesToRepeatedByte(byte[] data, long expectedLength, byte expectedValue)
    {
        if (data.Length == 0 || expectedLength <= 0)
            return false;

        var decoded = 0L;
        var i = 0;
        while (i < data.Length)
        {
            var length = data[i++];
            if (length == 128)
                break;

            int count;
            if (length < 128)
            {
                count = length + 1;
                if (i + count > data.Length)
                    return false;

                for (var j = 0; j < count; j++)
                {
                    if (data[i + j] != expectedValue)
                        return false;
                }

                i += count;
            }
            else
            {
                count = 257 - length;
                if (i >= data.Length || data[i++] != expectedValue)
                    return false;
            }

            decoded += count;
            if (decoded > expectedLength)
                return false;
        }

        return decoded == expectedLength;
    }

    internal static byte[] ExtractSoftMaskAlpha(SKBitmap maskBitmap, int width, int height, PdfDocument? document, PdfStream maskStream)
    {
        var alpha = new byte[width * height];
        var pixels = maskBitmap.GetPixelSpan();
        if (pixels.IsEmpty)
            return alpha;

        var info = maskBitmap.Info;
        var rowBytes = maskBitmap.RowBytes;
        var decodeTable = CreateSoftMaskDecodeTable(document, maskStream, bitsPerComponent: 8);
        for (int y = 0; y < height; y++)
        {
            var sourceY = Math.Clamp((int)((long)y * info.Height / height), 0, info.Height - 1);
            var sourceRow = sourceY * rowBytes;
            for (int x = 0; x < width; x++)
            {
                var sourceX = Math.Clamp((int)((long)x * info.Width / width), 0, info.Width - 1);
                var pixel = SoftMaskedImage.ReadStraightImagePixel(maskBitmap, info, pixels, sourceRow, sourceX, sourceY);
                var luma = (byte)Math.Clamp(
                    (0.299 * pixel.Red) + (0.587 * pixel.Green) + (0.114 * pixel.Blue),
                    0,
                    255);
                alpha[y * width + x] = decodeTable[luma];
            }
        }

        return alpha;
    }

    private static byte DecodeSoftMaskSample(PdfDocument? document, PdfStream maskStream, int sample, int bitsPerComponent)
    {
        var decode = document != null ? maskStream.ResolveArray(document, "Decode") : maskStream.GetOptional("Decode") as PdfArray;
        var d0 = decode?.Count >= 2 ? decode.NumberAt(0, document) : 0.0;
        var d1 = decode?.Count >= 2 ? decode.NumberAt(1, document, 1) : 1.0;
        var maxSample = Math.Pow(2, bitsPerComponent) - 1;
        var decoded = maxSample > 0
            ? d0 + Math.Clamp(sample, 0, maxSample) * ((d1 - d0) / maxSample)
            : d0;
        return (byte)Math.Clamp((int)Math.Round(decoded * 255), 0, 255);
    }

    internal static SKBitmap CreateSoftMaskLumaBitmap(SoftMaskAlpha mask)
    {
        var pixels = new byte[checked(mask.Width * mask.Height * 4)];
        var dst = 0;
        for (int i = 0; i < mask.Data.Length; i++)
        {
            var alpha = mask.Data[i];
            pixels[dst++] = alpha;
            pixels[dst++] = alpha;
            pixels[dst++] = alpha;
            pixels[dst++] = 255;
        }

        return SkiaBitmapPixelBuffer.CreateFromRgbaBytes(mask.Width, mask.Height, pixels)
               ?? new SKBitmap(mask.Width, mask.Height, SKColorType.Rgba8888, SKAlphaType.Opaque);
    }

    // One target-resolution sampling loop for byte and unpacked int sources (#1966).
    // Closed numeric specializations avoid per-pixel delegates/boxing and never copy the source.
    internal static byte[] CreateSoftMaskAlpha<TSample>(
        ReadOnlySpan<TSample> data, int sourceWidth, int sourceHeight,
        int targetWidth, int targetHeight, PdfDocument? document, PdfStream maskStream)
        where TSample : struct, IBinaryInteger<TSample>
    {
        // #2357: /Decode is read once, not once per pixel, and the column map is shared by
        // every row. Same values: the table is DecodeSoftMaskSample at each clamped sample.
        var decodeTable = CreateSoftMaskDecodeTable(document, maskStream, bitsPerComponent: 8);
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
    internal static byte[] CreateSoftMaskDecodeTable(PdfDocument? document, PdfStream maskStream, int bitsPerComponent)
    {
        var table = new byte[1 << bitsPerComponent];
        for (var sample = 0; sample < table.Length; sample++)
            table[sample] = DecodeSoftMaskSample(document, maskStream, sample, bitsPerComponent);
        return table;
    }
}
