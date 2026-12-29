// Translated from Microsoft's jxrlib and changed for Excise. See LICENSE-jxrlib.md.

namespace Excise.Formats.Pictures.JpegXr;

/// <summary>
/// Undoes the filter that ran over the edges between blocks before the picture was transformed, so that
/// blocks don't show. It works on every fourth row and column of the grid: on 4 x 4 samples around each
/// corner between blocks, on four in a row along the picture's edges, and on its corners.
/// </summary>
/// <param name="channel">The channel to change.</param>
/// <param name="area">The samples to work in: the picture, or a tile that is closed to its neighbours.</param>
/// <param name="step">1 for the samples themselves, 4 for the coarse ones: the first of each block.</param>
/// <param name="isFirstVersion">Whether the file follows the format from before it became a standard, HD Photo.</param>
internal readonly struct JpegXrOverlap(JpegXrChannel channel, (int Left, int Top, int Right, int Bottom) area, int step, bool isFirstVersion)
{
    private const int StrongStep = 20;

    private readonly int[] _samples = channel.Samples;
    private readonly int _width = channel.Width;

    private int Columns => (area.Right - area.Left) / step;
    private int Rows => (area.Bottom - area.Top) / step;

    private ref int At(int x, int y) => ref _samples[(area.Top + y * step) * _width + area.Left + x * step];

    // ── Blocks of 4 x 4 ─────────────────────────────────────────────────────

    public void UndoFours(CancellationToken cancellation)
    {
        Span<int> p = stackalloc int[16];
        for (var y = 4; y < Rows; y += 4)
        {
            cancellation.ThrowIfCancellationRequested();
            for (var x = 4; x < Columns; x += 4)
                UndoWindow(p, x, y);
            foreach (var x in (ReadOnlySpan<int>)[0, 1, Columns - 2, Columns - 1])
                UndoFour(ref At(x, y - 2), ref At(x, y - 1), ref At(x, y), ref At(x, y + 1));
        }
        foreach (var y in (ReadOnlySpan<int>)[0, 1, Rows - 2, Rows - 1])
            for (var x = 4; x < Columns; x += 4)
                UndoFour(ref At(x - 2, y), ref At(x - 1, y), ref At(x, y), ref At(x + 1, y));
        if (isFirstVersion)
            return;
        foreach (var y in (ReadOnlySpan<int>)[0, Rows - 2])
            foreach (var x in (ReadOnlySpan<int>)[0, Columns - 2])
                UndoFour(ref At(x, y), ref At(x + 1, y), ref At(x, y + 1), ref At(x + 1, y + 1));
    }

    private void UndoWindow(Span<int> p, int x, int y)
    {
        // Four quarters, each counted outward from the corner in the middle.
        var topLeft = p[..4];
        var topRight = p[4..8];
        var bottomLeft = p[8..12];
        var bottomRight = p[12..];
        for (var i = 0; i < 4; i++)
        {
            var (right, down) = (i & 1, i >> 1);
            topLeft[i] = At(x - 1 - right, y - 1 - down);
            topRight[i] = At(x + right, y - 1 - down);
            bottomLeft[i] = At(x - 1 - right, y + down);
            bottomRight[i] = At(x + right, y + down);
            JpegXrTransform.Butterfly(ref topLeft[i], ref topRight[i], ref bottomLeft[i], ref bottomRight[i]);
        }

        RotateBoth(ref bottomRight[0], ref bottomRight[1], ref bottomRight[2], ref bottomRight[3]);
        Rotate(ref bottomLeft[2], ref bottomLeft[3]);
        Rotate(ref bottomLeft[0], ref bottomLeft[1]);
        Rotate(ref topRight[1], ref topRight[3]);
        Rotate(ref topRight[0], ref topRight[2]);

        for (var i = 0; i < 4; i++)
        {
            Scale(ref topLeft[i], ref bottomRight[i]);
            if (step == 1)
                Mix(ref topLeft[i], ref topRight[i], ref bottomLeft[i], ref bottomRight[i]);
            else
                Mix(ref topLeft[i], ref bottomLeft[i], ref topRight[i], ref bottomRight[i]);
        }
        if (isFirstVersion && step == 1)
            for (var i = 0; i < 4; i++)
                Smooth(ref topLeft[i], ref topRight[i], ref bottomLeft[i], ref bottomRight[i], channel.HighpassStepAt(x / 4, y / 4));

        for (var i = 0; i < 4; i++)
        {
            var (right, down) = (i & 1, i >> 1);
            At(x - 1 - right, y - 1 - down) = topLeft[i];
            At(x + right, y - 1 - down) = topRight[i];
            At(x - 1 - right, y + down) = bottomLeft[i];
            At(x + right, y + down) = bottomRight[i];
        }
    }

    private void UndoFour(ref int a, ref int b, ref int c, ref int d)
    {
        a += d;
        b += c;
        d -= (a + 1) >> 1;
        c -= (b + 1) >> 1;
        if (isFirstVersion)
        {
            Rotate(ref c, ref d);
            d += (a + 1) >> 1;
            c += (b + 1) >> 1;
            a -= d - ((d * 3 + 16) >> 5);
            b -= c - ((c * 3 + 16) >> 5);
            d += (a * 3 + 8) >> 4;
            c += (b * 3 + 8) >> 4;
            a += (d * 3 + 16) >> 5;
            b += (c * 3 + 16) >> 5;
            return;
        }
        ScaleEdge(ref a, ref d);
        ScaleEdge(ref b, ref c);
        Rotate(ref c, ref d);
        d += (a + 1) >> 1;
        c += (b + 1) >> 1;
        a -= d;
        b -= c;
    }

    // ── Pairs, for the coarse samples of thinned out channels ───────────────

    /// <summary>These have two coarse samples across a macroblock, so the filter spans two instead of four.</summary>
    public void UndoTwos()
    {
        // In the standard, the corners follow the change of the sample beside them.
        var followsNeighbour = !isFirstVersion && Columns > 2;
        if (followsNeighbour)
            AddNeighbourToCorners(-1);
        for (var y = 2; y < Rows; y += 2)
        {
            for (var x = 2; x < Columns; x += 2)
                UndoSquare(ref At(x - 1, y - 1), ref At(x, y - 1), ref At(x - 1, y), ref At(x, y));
            UndoTwo(ref At(0, y - 1), ref At(0, y));
            UndoTwo(ref At(Columns - 1, y - 1), ref At(Columns - 1, y));
        }
        for (var x = 2; x < Columns; x += 2)
        {
            UndoTwo(ref At(x - 1, 0), ref At(x, 0));
            UndoTwo(ref At(x - 1, Rows - 1), ref At(x, Rows - 1));
        }
        if (followsNeighbour)
            AddNeighbourToCorners(1);
    }

    private void AddNeighbourToCorners(int sign)
    {
        foreach (var y in (ReadOnlySpan<int>)[0, Rows - 1])
        {
            At(0, y) += sign * At(1, y);
            At(Columns - 1, y) += sign * At(Columns - 2, y);
        }
    }

    private void UndoSquare(ref int a, ref int b, ref int c, ref int d)
    {
        a += d;
        b += c;
        d -= (a + 1) >> 1;
        c -= (b + 1) >> 1;

        b += (a + 2) >> 2;
        a += (b + 1) >> 1;
        if (!isFirstVersion)
            a += Correction(b);
        b += (a + 2) >> 2;

        d += (a + 1) >> 1;
        c += (b + 1) >> 1;
        a -= d;
        b -= c;
    }

    private void UndoTwo(ref int a, ref int b)
    {
        if (isFirstVersion)
        {
            b += (a + 4) >> 3;
            a += (b + 2) >> 2;
            b += (a + 4) >> 3;
            return;
        }
        b += (a + 2) >> 2;
        a += (b + 1) >> 1;
        a += Correction(b);
        b += (a + 2) >> 2;
    }

    private static int Correction(int value) => (value >> 5) + (value >> 9) + (value >> 13);

    // ── The steps ───────────────────────────────────────────────────────────

    private static void Rotate(ref int a, ref int b)
    {
        a -= (b + 1) >> 1;
        b += (a + 1) >> 1;
    }

    private static void RotateBoth(ref int a, ref int b, ref int c, ref int d)
    {
        d += a;
        c -= b;
        var half1 = d >> 1;
        var half2 = c >> 1;
        a -= half1;
        b += half2;

        a -= (b * 3 + 6) >> 3;
        b += (a * 3 + 2) >> 2;
        a -= (b * 3 + 4) >> 3;

        b -= half2;
        a += half1;
        c += b;
        d -= a;
    }

    private void Scale(ref int a, ref int d)
    {
        a += d;
        d = (a >> 1) - d;
        a += (d * 3) >> 3;
        d += (a * 3) >> 4;
        if (!isFirstVersion)
            d += (a >> 7) - (a >> 10);
    }

    private static void ScaleEdge(ref int a, ref int d)
    {
        a += d;
        d = (a >> 1) - d;
        a += (d * 3) >> 3;
        d += (a * 3) >> 4;
        d += (a >> 7) - (a >> 10);
        a += (d * 3 + 4) >> 3;
        d -= a >> 1;
        a += d;
        d = -d;
    }

    private static void Mix(ref int a, ref int b, ref int c, ref int d)
    {
        b -= c;
        a += (d * 3 + 4) >> 3;
        d -= b >> 1;
        (c, d) = (d, ((a - b) >> 1) - c);
        a -= d;
        b += c;
    }

    /// <summary>HD Photo's own smoothing, where the finer coefficients are missing or coarse.</summary>
    private static void Smooth(ref int a, ref int b, ref int c, ref int d, int? highpassStep)
    {
        var level = (((a + b + c + d) >> 1) * 595 + 65536) >> 17;
        if (highpassStep is { } known && (known <= StrongStep || Math.Abs((long)level) >= known))
            return;
        var other = (a - b - c + d) >> 1;
        if (level > 0)
            level = other > 0 ? Math.Min(level, other) : 0;
        else if (level < 0)
            level = other < 0 ? Math.Max(level, other) : 0;
        level >>= 1;
        a -= level;
        b += level;
        c += level;
        d -= level;
    }
}
