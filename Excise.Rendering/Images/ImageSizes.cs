using SkiaSharp;

namespace Excise.Rendering.Images;

/// <summary>How many samples of a picture a draw needs, and which ones.</summary>
internal static class ImageSizes
{
    internal const long MaxExpandedSoftMaskPixels = 32L * 1024L * 1024L;

    // Shared legacy clamp for compressed images and soft masks only (#1969).
    // Raw-sample device sizing deliberately bypasses this policy (#1403).
    internal static (int Width, int Height) ClampBudgetedImageTargetSize(
        int sourceWidth, int sourceHeight, int targetWidth, int targetHeight)
    {
        var width = Math.Clamp(targetWidth, 1, Math.Max(1, sourceWidth));
        var height = Math.Clamp(targetHeight, 1, Math.Max(1, sourceHeight));
        var pixels = (long)width * height;
        if (pixels <= MaxExpandedSoftMaskPixels)
            return (width, height);

        var scale = Math.Sqrt(MaxExpandedSoftMaskPixels / (double)pixels);
        return (
            Math.Max(1, (int)Math.Floor(width * scale)),
            Math.Max(1, (int)Math.Floor(height * scale)));
    }

    internal static SKSizeI GetDecodeSize(int sourceWidth, int sourceHeight, int targetWidth, int targetHeight)
        => new(
            Math.Clamp(targetWidth, 1, sourceWidth),
            Math.Clamp(targetHeight, 1, sourceHeight));

    internal static int MapTargetToSource(int targetPosition, int targetSize, int sourceSize)
        => Math.Clamp((int)(((targetPosition + 0.5) * sourceSize) / targetSize), 0, sourceSize - 1);

    /// <summary><see cref="MapTargetToSource"/> for each of <paramref name="targetSize"/> positions.</summary>
    internal static int[] CreateTargetToSourceMap(int targetSize, int sourceSize)
    {
        var map = new int[targetSize];
        for (var i = 0; i < map.Length; i++)
            map[i] = MapTargetToSource(i, targetSize, sourceSize);
        return map;
    }
}
