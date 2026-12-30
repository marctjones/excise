using System;

namespace Excise.Objects.Filters.Jbig2;

internal static class Jbig2BitmapCompositor
{
    public static void Composite(
        byte[] destination,
        int destinationWidth,
        int destinationHeight,
        byte[] source,
        int sourceWidth,
        int sourceHeight,
        int x,
        int y,
        Jbig2CombinationOperator combinationOperator)
    {
        if (destinationWidth <= 0 || destinationHeight <= 0 || sourceWidth <= 0 || sourceHeight <= 0)
            throw new ArgumentException("Bitmap dimensions must be positive");

        int destinationStride = (destinationWidth + 7) / 8;
        int sourceStride = (sourceWidth + 7) / 8;
        if (destination.Length < destinationStride * destinationHeight)
            throw new ArgumentException("Destination bitmap is shorter than its dimensions require", nameof(destination));
        if (source.Length < sourceStride * sourceHeight)
            throw new ArgumentException("Source bitmap is shorter than its dimensions require", nameof(source));

        Composite(
            new Jbig2Bitmap(destinationWidth, destinationHeight, destination),
            new Jbig2Bitmap(sourceWidth, sourceHeight, source),
            x,
            y,
            combinationOperator);
    }

    public static void Composite(
        Jbig2Bitmap destination,
        Jbig2Bitmap source,
        int x,
        int y,
        Jbig2CombinationOperator combinationOperator)
    {
        ArgumentNullException.ThrowIfNull(destination);
        ArgumentNullException.ThrowIfNull(source);

        // Only the overlap is visited: a pattern can be far larger than the region it falls in.
        int firstRow = (int)Math.Max(0, -(long)y), endRow = (int)Math.Min(source.Height, (long)destination.Height - y);
        int firstColumn = (int)Math.Max(0, -(long)x), endColumn = (int)Math.Min(source.Width, (long)destination.Width - x);
        for (int sourceY = firstRow; sourceY < endRow; sourceY++)
        {
            for (int sourceX = firstColumn; sourceX < endColumn; sourceX++)
            {
                bool sourcePixel = source.GetPixel(sourceX, sourceY);
                bool destinationPixel = destination.GetPixel(x + sourceX, y + sourceY);
                destination.SetPixel(x + sourceX, y + sourceY,
                    Combine(destinationPixel, sourcePixel, combinationOperator));
            }
        }
    }

    private static bool Combine(bool destination, bool source, Jbig2CombinationOperator combinationOperator)
        => combinationOperator switch
        {
            Jbig2CombinationOperator.Or => destination | source,
            Jbig2CombinationOperator.And => destination & source,
            Jbig2CombinationOperator.Xor => destination ^ source,
            Jbig2CombinationOperator.Xnor => !(destination ^ source),
            Jbig2CombinationOperator.Replace => source,
            _ => source,
        };
}
