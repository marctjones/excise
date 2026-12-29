namespace Excise.Formats.Pictures.JpegXr;

/// <summary>
/// The samples of one channel, row by row. Until the last transform the samples of each 4 x 4 block hold
/// its coefficients.
/// </summary>
internal sealed class JpegXrChannel
{
    /// <summary>Where each coefficient of a block lies in its four rows of four.</summary>
    public static ReadOnlySpan<byte> Cell => [0, 1, 4, 5, 3, 2, 7, 6, 12, 13, 8, 9, 15, 14, 11, 10];

    private readonly int _across;

    /// <param name="across">Macroblocks across the picture.</param>
    /// <param name="down">Macroblocks down the picture.</param>
    /// <param name="blocksAcross">Blocks across a macroblock.</param>
    /// <param name="blocksDown">Blocks down a macroblock.</param>
    /// <param name="keepsSteps">Whether the overlap needs the quantization of each macroblock.</param>
    public JpegXrChannel(int across, int down, int blocksAcross, int blocksDown, bool keepsSteps)
    {
        (_across, BlocksAcross, BlocksDown) = (across, blocksAcross, blocksDown);
        (Width, Height) = (across * blocksAcross * 4, down * blocksDown * 4);
        Samples = new int[checked(Width * Height)];
        if (keepsSteps)
            HighpassSteps = new int?[across * down];
    }

    public int[] Samples { get; private set; }
    public int Width { get; private set; }
    public int Height { get; private set; }
    public int BlocksAcross { get; }
    public int BlocksDown { get; }

    /// <summary>The highpass step of each macroblock, null where the file has no such band.</summary>
    public int?[]? HighpassSteps { get; }

    /// <summary>Takes the coefficients of a macroblock, block by block down each column.</summary>
    public void Store(int x, int y, ReadOnlySpan<int> blocks, int? highpassStep)
    {
        for (var block = 0; block < BlocksAcross * BlocksDown; block++)
        {
            var left = (x * BlocksAcross + block / BlocksDown) * 4;
            var top = (y * BlocksDown + block % BlocksDown) * 4;
            var target = Samples.AsSpan(top * Width + left);
            var source = blocks.Slice(block * 16, 16);
            for (var i = 0; i < 16; i++)
                target[(Cell[i] >> 2) * Width + (Cell[i] & 3)] = source[i];
        }
        if (HighpassSteps != null)
            HighpassSteps[y * _across + x] = highpassStep;
    }

    /// <summary>The step that goes with the corner between four blocks, by the block below and to the right of it.</summary>
    public int? HighpassStepAt(int blockX, int blockY)
    {
        var across = (blockX + BlocksAcross / 2) / BlocksAcross;
        var down = (blockY + (BlocksAcross == BlocksDown ? BlocksDown / 2 : 1)) / BlocksDown;
        var rows = HighpassSteps!.Length / _across;
        return HighpassSteps[down < rows ? down * _across + Math.Min(across, _across - 1) : HighpassSteps.Length - 1];
    }

    /// <summary>Fills in the samples that were left out across and down, halfway between their neighbours.</summary>
    public void Enlarge(int width, int height)
    {
        if (Height < height)
        {
            var taller = new int[checked(Width * height)];
            for (var y = 0; y < height; y++)
            {
                var row = Samples.AsSpan(y / 2 * Width, Width);
                var next = (y & 1) == 0 || y == height - 1 ? row : Samples.AsSpan((y / 2 + 1) * Width, Width);
                for (var x = 0; x < Width; x++)
                    taller[y * Width + x] = (y & 1) == 0 ? row[x] : (row[x] + next[x] + 1) >> 1;
            }
            (Samples, Height) = (taller, height);
        }
        if (Width < width)
        {
            var wider = new int[checked(width * Height)];
            for (var y = 0; y < Height; y++)
            {
                var row = Samples.AsSpan(y * Width, Width);
                for (var x = 0; x < width; x++)
                    wider[y * width + x] = (x & 1) == 0 || x == width - 1 ? row[x / 2] : (row[x / 2] + row[x / 2 + 1] + 1) >> 1;
            }
            (Samples, Width) = (wider, width);
        }
    }
}
