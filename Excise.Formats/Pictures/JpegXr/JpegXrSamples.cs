// Translated from Microsoft's jxrlib and changed for Excise. See LICENSE-jxrlib.md.

using Excise.Formats.Shared;

namespace Excise.Formats.Pictures.JpegXr;

/// <summary>
/// Turns decoded samples into colours: first into the numbers of the format that the file was made from,
/// then into the bytes of a PDF image.
/// </summary>
internal static class JpegXrSamples
{
    private const int ExtraBits = 3;

    /// <summary>Bytes for the light of colours that are stored in proportion to it, as fixed point and float ones are.</summary>
    private static readonly Lazy<byte[]> Gamma = new(() =>
        [.. Enumerable.Range(0, 65536).Select(i => (byte)Math.Round(255 * SrgbCurve.FromLight(i / 65535.0)))]);

    // ── To the numbers of the original format ───────────────────────────────

    /// <summary>Undoes the change of colours and the centring around zero, in place.</summary>
    public static void Finish(int[][] channels, JpegXrHeader header, JpegXrColor color)
    {
        var plane = header.Plane;
        var depth = header.Depth;
        var extra = plane.Scaled ? ExtraBits : 0;
        var middle = color == JpegXrColor.Rgbe ? 0 : Middle(depth, plane.Shift) << extra;
        var half = !plane.Scaled ? 0 : depth is JpegXrDepth.UInt16 or JpegXrDepth.Bit or JpegXrDepth.BitInverted ? 4 : 3;
        if (depth is JpegXrDepth.Rgb555 or JpegXrDepth.Rgb565 or JpegXrDepth.Rgb101010 && color is not (JpegXrColor.Rgb or JpegXrColor.Gray))
            throw new InvalidDataException("The JPEG XR picture packs colours that cannot be packed.");

        switch (color)
        {
            case JpegXrColor.Rgb or JpegXrColor.Rgbe:
                FromYuv(channels, middle + half);
                break;
            case JpegXrColor.Cmyk:
                FromYuvk(channels, middle, half);
                break;
            default:
                foreach (var samples in channels)
                    for (var i = 0; i < samples.Length; i++)
                        samples[i] += middle + half;
                break;
        }

        for (var channel = 0; channel < channels.Length; channel++)
        {
            // Green has a bit more than red and blue in 5-6-5, and their sum was stored with it.
            var drops = extra + (depth == JpegXrDepth.Rgb565 && channel != 1 ? 1 : 0);
            var samples = channels[channel];
            for (var i = 0; i < samples.Length; i++)
                samples[i] = color == JpegXrColor.Rgbe ? samples[i] >> drops : Limit(samples[i] >> drops, depth, plane, channel);
        }
        if (depth is JpegXrDepth.Rgb555 or JpegXrDepth.Rgb565 or JpegXrDepth.Rgb101010 && channels.Length == 3 && !header.IsBlueFirst)
            for (var i = 0; i < channels[0].Length; i++)
                (channels[0][i], channels[2][i]) = (channels[2][i], channels[0][i]);
    }

    /// <summary>The same for an opacity stored between the colours, which is rounded in its own way.</summary>
    public static void FinishAlpha(int[] samples, JpegXrPlane plane, JpegXrDepth depth)
    {
        var extra = plane.Scaled ? ExtraBits : 0;
        var middle = (Middle(depth, plane.Shift) << extra) + (plane.Scaled ? 4 : 0);
        for (var i = 0; i < samples.Length; i++)
            samples[i] = Limit((samples[i] + middle) >> extra, depth, plane, 0);
    }

    private static int Middle(JpegXrDepth depth, int shift) => depth switch
    {
        JpegXrDepth.UInt8 => 128,
        JpegXrDepth.UInt16 => 32768 >> shift,
        JpegXrDepth.Rgb555 => 16,
        JpegXrDepth.Rgb565 => 32,
        JpegXrDepth.Rgb101010 => 512,
        JpegXrDepth.Bit or JpegXrDepth.BitInverted or JpegXrDepth.Fixed16 or JpegXrDepth.Fixed32
            or JpegXrDepth.Half or JpegXrDepth.Float => 0,
        _ => throw new InvalidDataException("The JPEG XR picture has samples of an unknown kind."),
    };

    private static void FromYuv(int[][] channels, int middle)
    {
        var (first, second, third) = (channels[0], channels[1], channels[2]);
        for (var i = 0; i < first.Length; i++)
        {
            var red = -second[i];
            var blue = third[i];
            var green = first[i] + middle - (red >> 1);
            red -= ((blue + 1) >> 1) - green;
            (first[i], second[i], third[i]) = (red, green, blue + red);
        }
    }

    private static void FromYuvk(int[][] channels, int middle, int half)
    {
        var (first, second, third, fourth) = (channels[0], channels[1], channels[2], channels[3]);
        for (var i = 0; i < first.Length; i++)
        {
            var magenta = middle - first[i];
            var cyan = second[i];
            var yellow = -third[i];
            var black = fourth[i] + half - ((magenta + 1) >> 1);
            magenta -= (cyan >> 1) - black;
            cyan -= ((yellow + 1) >> 1) - magenta;
            (first[i], second[i], third[i], fourth[i]) = (cyan, magenta, yellow + cyan, black);
        }
    }

    private static int Limit(int value, JpegXrDepth depth, JpegXrPlane plane, int channel) => depth switch
    {
        JpegXrDepth.UInt8 => Math.Clamp(value, 0, 255),
        JpegXrDepth.UInt16 => Math.Clamp(value << plane.Shift, 0, 65535),
        JpegXrDepth.Fixed16 => Math.Clamp(value << plane.Shift, short.MinValue, short.MaxValue),
        JpegXrDepth.Fixed32 => value << plane.Shift,
        JpegXrDepth.Half => value < 0 ? (-(value & 0x7fff) & 0x7fff) | 0x8000 : value & 0x7fff,
        JpegXrDepth.Float => ToFloat(value, plane.ExponentBias, plane.Shift),
        JpegXrDepth.Rgb555 => Math.Clamp(value, 0, 31),
        JpegXrDepth.Rgb565 => Math.Clamp(value, 0, channel == 1 ? 63 : 31),
        JpegXrDepth.Rgb101010 => Math.Clamp(value, 0, 1023),
        _ => value,
    };

    /// <summary>The bits of a float from its shorter form in the file: sign, exponent and mantissa in a row.</summary>
    private static int ToFloat(int value, int bias, int mantissaBits)
    {
        var isNegative = value < 0;
        if (isNegative)
            value = -value;
        var one = 1 << mantissaBits;
        var exponent = value >> mantissaBits;
        var mantissa = value & (one - 1);
        if (exponent == 0)
            exponent = 1;
        else
            mantissa |= one;

        exponent += 127 - bias;
        while (mantissa < one && exponent > 1 && mantissa > 0)
        {
            exponent--;
            mantissa <<= 1;
        }
        if (mantissa < one)
            exponent = 0;
        else
            mantissa ^= one;
        return (isNegative ? int.MinValue : 0) | (exponent << 23) | (mantissa << (23 - mantissaBits));
    }

    // ── To bytes ────────────────────────────────────────────────────────────

    /// <summary>Eight bits for each colour, pixel by pixel.</summary>
    /// <param name="header">The picture.</param>
    /// <param name="colors">Its channels.</param>
    /// <param name="multiplier">The opacity that the colours were multiplied by, if they were.</param>
    public static byte[] ToBytes(JpegXrHeader header, JpegXrChannel[] colors, JpegXrChannel? multiplier)
    {
        var bytes = new byte[checked((long)header.Width * header.Height * colors.Length)];
        for (var channel = 0; channel < colors.Length; channel++)
        {
            var toByte = ByteOf(header, channel, colors.Length);
            var target = channel;
            foreach (var (row, alphaRow) in Rows(header, colors[channel], multiplier))
                for (var x = 0; x < header.Width; x++, target += colors.Length)
                {
                    var value = Value(row.Span[x], header);
                    if (!alphaRow.IsEmpty)
                        value /= Value(alphaRow.Span[x], header) is > 0 and var opacity ? opacity : 1;
                    bytes[target] = toByte(value);
                }
        }
        return bytes;
    }

    public static byte[] ToOpacity(JpegXrHeader header, JpegXrChannel alpha)
    {
        var bytes = new byte[checked((long)header.Width * header.Height)];
        var target = 0;
        foreach (var (row, _) in Rows(header, alpha, null))
            foreach (var sample in row.Span)
                bytes[target++] = PlainByte(Value(sample, header));
        return bytes;
    }

    private static IEnumerable<(ReadOnlyMemory<int> Row, ReadOnlyMemory<int> Alpha)> Rows(JpegXrHeader header, JpegXrChannel channel, JpegXrChannel? alpha)
    {
        for (var y = 0; y < header.Height; y++)
        {
            var start = (header.Margin.Top + y) * channel.Width + header.Margin.Left;
            yield return (channel.Samples.AsMemory(start, header.Width), alpha?.Samples.AsMemory(start, header.Width) ?? default);
        }
    }

    private static Func<double, byte> ByteOf(JpegXrHeader header, int channel, int channels)
    {
        if (header.Color == JpegXrColor.Rgbe || header.Depth is JpegXrDepth.Fixed16 or JpegXrDepth.Fixed32 or JpegXrDepth.Half or JpegXrDepth.Float)
            return channels == 4 ? PlainByte : LightByte;
        return PlainByte;
    }

    private static byte PlainByte(double value) => value >= 1 ? (byte)255 : value > 0 ? (byte)(value * 255 + 0.5) : (byte)0;

    private static byte LightByte(double value) => Gamma.Value[value >= 1 ? 65535 : value > 0 ? (int)(value * 65535 + 0.5) : 0];

    /// <summary>A sample where 0 is none of its colour, or black, and 1 is all of it, or white.</summary>
    private static double Value(int sample, JpegXrHeader header)
    {
        if (header.Color == JpegXrColor.Rgbe)
            return sample <= 0 ? 0 : sample >> 7 > 1 ? Math.ScaleB((sample & 0x7f) | 0x80, (sample >> 7) - 136) : Math.ScaleB(sample, 1 - 136);
        return header.Depth switch
        {
            JpegXrDepth.Bit => sample >= 1 ? 1 : 0,
            JpegXrDepth.BitInverted => sample >= 1 ? 0 : 1,
            JpegXrDepth.UInt8 => sample / 255.0,
            JpegXrDepth.UInt16 => sample / 65535.0,
            JpegXrDepth.Fixed16 => sample / 8192.0,
            JpegXrDepth.Fixed32 => sample / 16777216.0,
            JpegXrDepth.Half => (double)BitConverter.UInt16BitsToHalf((ushort)sample),
            JpegXrDepth.Float => BitConverter.Int32BitsToSingle(sample),
            JpegXrDepth.Rgb101010 => sample / 1023.0,
            _ => sample / 31.0,
        };
    }
}
