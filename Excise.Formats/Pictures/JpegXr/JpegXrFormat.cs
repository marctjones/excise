// Translated from Microsoft's jxrlib and changed for Excise. See LICENSE-jxrlib.md.

namespace Excise.Formats.Pictures.JpegXr;

/// <summary>How the colours are stored inside the file, or which colours come out.</summary>
internal enum JpegXrColor
{
    Gray = 0,
    Yuv420 = 1,
    Yuv422 = 2,
    Yuv444 = 3,
    Cmyk = 4,
    Channels = 6,
    Rgb = 7,
    Rgbe = 8,
}

/// <summary>The kind of number each sample is.</summary>
internal enum JpegXrDepth
{
    Bit = 0,
    UInt8 = 1,
    UInt16 = 2,
    Fixed16 = 3,
    Half = 4,
    Fixed32 = 6,
    Float = 7,
    Rgb555 = 8,
    Rgb101010 = 9,
    Rgb565 = 10,
    BitInverted = 15,
}

/// <summary>Which of the frequency bands the file holds, from all to the coarsest alone.</summary>
internal enum JpegXrBands
{
    All = 0,
    NoFlexbits = 1,
    NoHighpass = 2,
    DcOnly = 3,
}

/// <summary>The quantization of one band: for each index a macroblock can choose, the step of each channel.</summary>
internal sealed record JpegXrQuantizer(int[][] Steps)
{
    /// <summary>Bits of the index that a macroblock states; none if there is no choice.</summary>
    public int IndexBits { get; init; } = Steps.Length switch { < 2 => 0, < 4 => 1, < 6 => 2, < 10 => 3, _ => 4 };

    /// <summary>Reads the steps of all channels.</summary>
    public static int[] ReadSteps(JpegXrBitReader reader, JpegXrPlane plane, bool highpass)
    {
        var channels = plane.Channels;
        var mode = channels > 1 ? reader.Read(2) : 0;
        var indexes = new int[channels];
        Array.Fill(indexes, reader.Read(8));
        if (mode == 1)
            Array.Fill(indexes, reader.Read(8), 1, channels - 1);
        else if (mode > 1)
            for (var i = 1; i < channels; i++)
                indexes[i] = reader.Read(8);

        var steps = new int[channels];
        for (var i = 0; i < channels; i++)
            steps[i] = Step(indexes[i], plane.Scaled, i > 0 && !highpass ? 0 : 1);
        return steps;
    }

    private static int Step(int index, bool scaled, int shift)
    {
        if (index == 0)
            return 1;
        var exponent = (index >> 4) - 1;
        var mantissa = 16 + (index & 15);
        if (scaled)
            return index < 16 ? index << shift : mantissa << (exponent + shift);
        return index switch
        {
            < 32 => (index + 3) >> 2,
            < 48 => (mantissa + 1) >> 1,
            _ => mantissa << (exponent - 2),
        };
    }
}

/// <summary>
/// The header of the picture, or of the opacity stored with it. A quantizer that is not set here
/// is stated by each tile.
/// </summary>
internal sealed class JpegXrPlane
{
    public JpegXrColor Color { get; private init; }

    /// <summary>Whether samples carry three more bits while they are worked on.</summary>
    public bool Scaled { get; private init; }

    public JpegXrBands Bands { get; private init; }
    public int Channels { get; private init; }

    /// <summary>For whole numbers the bits that were dropped, for floats the length of the mantissa.</summary>
    public int Shift { get; private init; }

    public int ExponentBias { get; private init; }
    public JpegXrQuantizer? Dc { get; private set; }
    public JpegXrQuantizer? Lowpass { get; private set; }
    public JpegXrQuantizer? Highpass { get; private set; }

    public bool Subsampled => Color is JpegXrColor.Yuv420 or JpegXrColor.Yuv422;

    /// <summary>Blocks of 4 x 4 samples across a macroblock of a channel.</summary>
    public int BlocksAcross(int channel) => Subsampled && channel > 0 ? 2 : 4;

    public int BlocksDown(int channel) => Color == JpegXrColor.Yuv420 && channel > 0 ? 2 : 4;

    public static JpegXrPlane Read(JpegXrBitReader reader, JpegXrDepth depth)
    {
        var color = (JpegXrColor)reader.Read(3);
        var scaled = reader.ReadFlag();
        var bands = (JpegXrBands)reader.Read(4);
        if (bands > JpegXrBands.DcOnly)
            throw new InvalidDataException("The JPEG XR picture lacks its coarsest band.");

        var channels = 3;
        switch (color)
        {
            case JpegXrColor.Gray:
                channels = 1;
                break;
            case JpegXrColor.Yuv420 or JpegXrColor.Yuv422 or JpegXrColor.Yuv444:
                reader.Skip(8); // where the thinned out samples lie, which no reader uses
                break;
            case JpegXrColor.Channels:
                channels = reader.Read(4) + 1;
                reader.Skip(4);
                break;
            case JpegXrColor.Cmyk:
                channels = 4;
                break;
            default:
                throw new InvalidDataException("The JPEG XR picture has an unknown kind of colour.");
        }

        var shift = depth is JpegXrDepth.UInt16 or JpegXrDepth.Fixed16 or JpegXrDepth.Fixed32 or JpegXrDepth.Float ? reader.Read(8) : 0;
        var bias = depth == JpegXrDepth.Float ? (sbyte)reader.Read(8) : 0;
        if (shift > (depth == JpegXrDepth.Float ? 23 : 31))
            throw new InvalidDataException("The JPEG XR picture has an impossible scale.");

        var plane = new JpegXrPlane
        {
            Color = color, Scaled = scaled, Bands = bands, Channels = channels, Shift = shift, ExponentBias = bias,
        };
        plane.ReadQuantizers(reader);
        reader.AlignToByte();
        return plane;
    }

    private void ReadQuantizers(JpegXrBitReader reader)
    {
        if (reader.ReadFlag())
            Dc = new([JpegXrQuantizer.ReadSteps(reader, this, highpass: false)]);
        if (Bands == JpegXrBands.DcOnly)
            return;

        if (reader.ReadFlag())
            Lowpass = Dc;
        else if (reader.ReadFlag())
            Lowpass = new([JpegXrQuantizer.ReadSteps(reader, this, highpass: false)]);
        if (Bands == JpegXrBands.NoHighpass)
            return;

        if (reader.ReadFlag())
            Highpass = Lowpass;
        else if (reader.ReadFlag())
            Highpass = new([JpegXrQuantizer.ReadSteps(reader, this, highpass: true)]);
    }
}
