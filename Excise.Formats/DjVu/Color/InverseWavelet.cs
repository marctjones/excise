namespace Excise.Formats.DjVu.Color;

/// <summary>
/// The inverse of the Dubuc-Deslauriers-Lemire (4, 4) interpolating wavelet transform (10.6.4 of the DjVu 3
/// reference): for scales 16 to 1, the columns and then the rows, each by lifting and then predicting.
/// </summary>
internal static class InverseWavelet
{
    public static void Apply(short[] pixels, int width, int height)
    {
        for (var scale = 16; scale > 0; scale >>= 1)
        {
            Columns(pixels, width, height, scale);
            Rows(pixels, width, height, scale);
        }
    }

    // Lifting: an even value less the smooth estimate of its odd neighbours, which are still differences.
    private static int Lift(int near, int far) => ((9 * near) - far + 16) >> 5;

    // Prediction: an odd value plus the cubic through its four even neighbours.
    private static int Predict(int near, int far) => ((9 * near) - far + 8) >> 4;

    /// <summary>Works on whole rows at a time, which gives the same result as column by column and is faster.</summary>
    private static void Columns(short[] pixels, int width, int height, int scale)
    {
        var last = (height - 1) / scale;
        var zeros = new short[width];

        ReadOnlySpan<short> Row(int k) => k < 0 || k > last ? zeros : pixels.AsSpan(k * scale * width, width);

        for (var k = 0; k <= last; k += 2)
        {
            var row = pixels.AsSpan(k * scale * width, width);
            ReadOnlySpan<short> below3 = Row(k - 3), below = Row(k - 1), above = Row(k + 1), above3 = Row(k + 3);
            for (var x = 0; x < row.Length; x += scale)
                row[x] = (short)(row[x] - Lift(below[x] + above[x], below3[x] + above3[x]));
        }
        for (var k = 1; k <= last; k += 2)
        {
            var row = pixels.AsSpan(k * scale * width, width);
            var below = Row(k - 1);
            if (k - 3 >= 0 && k + 3 <= last)
            {
                ReadOnlySpan<short> below3 = Row(k - 3), above = Row(k + 1), above3 = Row(k + 3);
                for (var x = 0; x < row.Length; x += scale)
                    row[x] = (short)(row[x] + Predict(below[x] + above[x], below3[x] + above3[x]));
            }
            else
            {
                var above = k + 1 <= last ? Row(k + 1) : below;
                for (var x = 0; x < row.Length; x += scale)
                    row[x] = (short)(row[x] + ((below[x] + above[x] + 1) >> 1));
            }
        }
    }

    private static void Rows(short[] pixels, int width, int height, int scale)
    {
        // A copy of the row's values with zeros around them, so that the ends need no special case when lifting.
        const int margin = 3;
        var last = (width - 1) / scale;
        var line = new int[last + 1 + (2 * margin)];
        for (var y = 0; y < height; y += scale)
        {
            var row = pixels.AsSpan(y * width, width);
            for (var k = 0; k <= last; k++)
                line[k + margin] = row[k * scale];

            var c = line.AsSpan(margin);
            for (var k = margin; k <= last + margin; k += 2)
                line[k] -= Lift(line[k - 1] + line[k + 1], line[k - 3] + line[k + 3]);
            for (var k = 1; k <= last; k += 2)
            {
                if (k - 3 >= 0 && k + 3 <= last)
                    c[k] += Predict(c[k - 1] + c[k + 1], c[k - 3] + c[k + 3]);
                else
                    c[k] += (c[k - 1] + (k + 1 <= last ? c[k + 1] : c[k - 1]) + 1) >> 1;
            }

            for (var k = 0; k <= last; k++)
                row[k * scale] = (short)line[k + margin];
        }
    }
}
