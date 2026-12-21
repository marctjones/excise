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
