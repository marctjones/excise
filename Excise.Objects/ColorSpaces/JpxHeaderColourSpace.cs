using Excise.Objects.Filters.Jpx;
using Excise.Objects.Primitives;

namespace Excise.Objects.ColorSpaces;

/// <summary>
/// How a JPXDecode image's samples are read as colour when the image dictionary has
/// no <c>/ColorSpace</c>. <paramref name="SampleDecode"/>, when present, maps the
/// 8-bit samples to the space's values as a <c>/Decode</c> array does (CIELab's
/// range and offset parameters).
/// </summary>
internal sealed record JpxColourInterpretation(PdfColorSpace ColorSpace, double[]? SampleDecode = null);

/// <summary>
/// ISO 32000-2 §7.4.9: with no <c>/ColorSpace</c>, "the colour space information in
/// the JPEG 2000 data shall be used": the specification with the highest precedence
/// and best approximation that excise supports, falling back past an unsupported ICC
/// profile. Supported: the baseline enumerated spaces sRGB (16), greyscale (17),
/// CIELab (14) and CMYK (12), and grey, RGB or CMYK ICC profiles. sYCC (18) is
/// converted by the codec, which keeps the header for it. Null when nothing is
/// supported: the caller then uses DeviceGray, DeviceRGB or DeviceCMYK by the
/// number of colour channels (#2279 step 4).
/// </summary>
internal static class JpxHeaderColourSpace
{
    public static JpxColourInterpretation? Resolve(Jp2Header header, IPdfObjectSource? doc)
    {
        foreach (var specification in header.ByPrecedence())
        {
            var interpretation = Interpret(specification, header.BitsPerComponent, doc);
            if (interpretation != null)
                return interpretation;
        }

        return null;
    }

    private static JpxColourInterpretation? Interpret(Jp2ColourSpecification specification, int bitsPerComponent, IPdfObjectSource? doc)
    {
        if (specification.Method is 2 or 3)
        {
            return PdfColorSpace.CreateIccBased(specification.Data, doc) is { } icc
                ? new JpxColourInterpretation(icc)
                : null;
        }

        if (specification.Method != 1)
            return null;

        return specification.EnumeratedColourSpace switch
        {
            16 => new JpxColourInterpretation(PdfColorSpace.DeviceRGB),
            17 => new JpxColourInterpretation(PdfColorSpace.DeviceGray),
            12 => new JpxColourInterpretation(PdfColorSpace.DeviceCMYK),
            14 => CieLab(specification.Data, bitsPerComponent),
            _ => null,
        };
    }

    /// <summary>
    /// ISO/IEC 15444-2 Annex M (CIELab, EnumCS 14): EP = RL OL RA OA RB OB IL, and a
    /// sample s of n bits means v = (s - O) * R / (2^n - 1) for each of L*, a*, b*.
    /// Defaults: RL 100, OL 0, RA 170, OA 2^(n-1), RB 200, OB 2^(n-2) + 2^(n-3).
    /// <para>The illuminant IL is not used: L*a*b* is relative to its white, so the
    /// white point is D50, the PDF Lab convention, whatever IL names. Ghostscript, the
    /// one reference that reads this header, draws a D65 image as it draws D50.</para>
    /// </summary>
    private static JpxColourInterpretation CieLab(byte[] data, int bitsPerComponent)
    {
        var n = bitsPerComponent is >= 1 and <= 16 ? bitsPerComponent : 8;
        double max = (1 << n) - 1;
        double rl = 100, ol = 0, ra = 170, oa = 1 << (n - 1), rb = 200, ob = (1 << Math.Max(0, n - 2)) + (1 << Math.Max(0, n - 3));
        if (data.Length >= 4 + (7 * 4))
        {
            rl = U32(data, 4);
            ol = U32(data, 8);
            ra = U32(data, 12);
            oa = U32(data, 16);
            rb = U32(data, 20);
            ob = U32(data, 24);
        }

        double[] decode =
        [
            -ol * rl / max, (max - ol) * rl / max,
            -oa * ra / max, (max - oa) * ra / max,
            -ob * rb / max, (max - ob) * rb / max,
        ];
        var lab = PdfColorSpace.CreateLab([0.9642, 1.0, 0.8249], [decode[2], decode[3], decode[4], decode[5]]);
        return new JpxColourInterpretation(lab, decode);
    }

    private static uint U32(byte[] data, int offset)
        => ((uint)data[offset] << 24) | ((uint)data[offset + 1] << 16) | ((uint)data[offset + 2] << 8) | data[offset + 3];
}
