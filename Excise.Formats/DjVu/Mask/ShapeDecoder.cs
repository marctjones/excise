using Excise.Formats.DjVu.Coding;

namespace Excise.Formats.DjVu.Mask;

/// <summary>Decodes the pixels of JB2 shapes, on their own (11.5.9) or as a refinement of another shape (11.5.10).</summary>
internal sealed class ShapeDecoder(ZpDecoder zp)
{
    // Rows are unpacked to a byte per pixel, with white pixels around them for the templates to read.
    private const int Margin = 3;

    private readonly byte[] _direct = new byte[1 << 10];
    private readonly byte[] _refined = new byte[1 << 11];
    private long _pixels;

    /// <summary>Counts a new shape against the limit, so that a few bytes cannot ask for endless work.</summary>
    private Bitmap Create(int width, int height)
    {
        var pixels = (long)width * height;
        _pixels += pixels;
        if (pixels > DjVuLimits.MaskPixels || _pixels > DjVuLimits.ShapePixels)
            throw new DjVuFormatException("The shapes on this DjVu page are too large.");
        return new Bitmap(width, height);
    }

    public Bitmap Decode(int width, int height)
    {
        var shape = Create(width, height);
        var above2 = new byte[width + 2 * Margin];
        var above = new byte[width + 2 * Margin];
        var row = new byte[width + 2 * Margin];
        for (var y = 0; y < height; y++)
        {
            CheckInput();
            // Template: three pixels two rows up, five pixels one row up, two pixels to the left.
            int upper = above2[Margin];
            var middle = (above[Margin] << 1) | above[Margin + 1];
            var left = 0;
            for (var x = Margin; x < width + Margin; x++)
            {
                upper = ((upper << 1) | above2[x + 1]) & 7;
                middle = ((middle << 1) | above[x + 2]) & 31;
                var pixel = zp.Decode(ref _direct[(upper << 7) | (middle << 2) | left]);
                row[x] = (byte)pixel;
                left = ((left << 1) | pixel) & 3;
            }
            shape.WriteRow(y, row.AsSpan(Margin));
            (above2, above, row) = (above, row, above2);
        }
        return shape;
    }

    public Bitmap Refine(Bitmap match, int width, int height)
    {
        var shape = Create(width, height);
        var above = new byte[width + 2 * Margin];
        var row = new byte[width + 2 * Margin];

        // The centers of the two shapes lie on each other. Between two columns the left one is the center,
        // between two rows the lower one.
        var shiftX = Center(match.Width) - Center(width);
        var shiftY = match.Height / 2 - height / 2;
        var span = Math.Max(width, match.Width) * 2 + 4 * Margin;
        var origin = Math.Max(0, -shiftX) + Margin;
        var matchAbove = new byte[span];
        var matchRow = new byte[span];
        var matchBelow = new byte[span];
        ReadMatch(match, shiftY - 1, matchAbove.AsSpan(origin));
        ReadMatch(match, shiftY, matchRow.AsSpan(origin));
        for (var y = 0; y < height; y++)
        {
            CheckInput();
            ReadMatch(match, y + shiftY + 1, matchBelow.AsSpan(origin));
            int upper = above[Margin];
            var left = 0;
            var m = origin + shiftX;
            var middle = (matchRow[m - 1] << 1) | matchRow[m];
            var lower = (matchBelow[m - 1] << 1) | matchBelow[m];
            for (var x = Margin; x < width + Margin; x++, m++)
            {
                upper = ((upper << 1) | above[x + 1]) & 7;
                middle = ((middle << 1) | matchRow[m + 1]) & 7;
                lower = ((lower << 1) | matchBelow[m + 1]) & 7;
                var pixel = zp.Decode(ref _refined[
                    (upper << 8) | (left << 7) | (matchAbove[m] << 6) | (middle << 3) | lower]);
                row[x] = (byte)pixel;
                left = pixel;
            }
            shape.WriteRow(y, row.AsSpan(Margin));
            (above, row) = (row, above);
            (matchAbove, matchRow, matchBelow) = (matchRow, matchBelow, matchAbove);
        }
        return shape;
    }

    private static int Center(int length) => (length - 1) >> 1;

    private static void ReadMatch(Bitmap match, int y, Span<byte> pixels)
    {
        if (y >= 0 && y < match.Height)
            match.ReadRow(y, pixels);
        else
            pixels[..match.Width].Clear();
    }

    private void CheckInput()
    {
        if (zp.RanOut)
            throw new DjVuFormatException("The black and white layer of this DjVu page is cut off.");
    }
}
