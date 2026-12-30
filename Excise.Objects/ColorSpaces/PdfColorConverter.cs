namespace Excise.Objects.ColorSpaces;

/// <summary>
/// Central color-conversion boundary for renderer-preview RGB values.
/// </summary>
internal static partial class PdfColorConverter
{
    /// <summary>XYZ relative to D65 white, to sRGB (0..1).</summary>
    internal static (double R, double G, double B) XyzD65ToSrgb(double x, double y, double z)
    {
        double r = 3.2406 * x - 1.5372 * y - 0.4986 * z;
        double g = -0.9689 * x + 1.8758 * y + 0.0415 * z;
        double b = 0.0557 * x - 0.2040 * y + 1.0570 * z;
        return (Encode(r), Encode(g), Encode(b));

        static double Encode(double value)
        {
            value = Math.Clamp(value, 0, 1);
            return value <= 0.0031308
                ? 12.92 * value
                : 1.055 * Math.Pow(value, 1.0 / 2.4) - 0.055;
        }
    }

    /// <summary>
    /// DeviceCMYK to sRGB (0..1). DeviceCMYK is an uncalibrated output space, so a
    /// screen renderer has to assume a press; mutool, Ghostscript and PDFium all
    /// assume US web offset (SWOP). This is PDFium's conversion: its 9^4 table of
    /// sRGB values at CMYK nodes (<see cref="CmykNodes"/>) and its lookup, ported
    /// from core/fxge/dib/cfx_cmyk_to_srgb.cpp (BSD-style; see LICENSE-pdfium.md
    /// beside this file). On 3,000 random CMYK colours it sits at a median
    /// CIEDE2000 of 0.5 from mutool and Ghostscript, which agree with each other at
    /// 0.4; pdf.js's polynomial was at 2.2 and excise's earlier hand-anchored
    /// formula at 14 (#2193).
    /// </summary>
    public static (double R, double G, double B) DeviceCmykToRgb(
        double c,
        double m,
        double y,
        double k)
    {
        var (r, g, b) = DeviceCmykToRgb(ToByte(c), ToByte(m), ToByte(y), ToByte(k));
        return (r / 255.0, g / 255.0, b / 255.0);
    }

    /// <summary>
    /// PDFium's <c>AdobeCmykToStandardRgb</c>: start at the nearest table node and
    /// add, per channel, the linear step toward the neighbouring node along each
    /// axis, in 8.8 fixed point (nodes are 8192 apart at 13 bits).
    /// </summary>
    public static (byte R, byte G, byte B) DeviceCmykToRgb(byte c, byte m, byte y, byte k)
    {
        var fixC = c << 8;
        var fixM = m << 8;
        var fixY = y << 8;
        var fixK = k << 8;
        var cIndex = (fixC + 4096) >> 13;
        var mIndex = (fixM + 4096) >> 13;
        var yIndex = (fixY + 4096) >> 13;
        var kIndex = (fixK + 4096) >> 13;
        var start = NodeOffset(cIndex, mIndex, yIndex, kIndex);
        var nodes = CmykNodes;
        var fixR = nodes[start] << 8;
        var fixG = nodes[start + 1] << 8;
        var fixB = nodes[start + 2] << 8;

        var c1Index = Neighbour(fixC, cIndex);
        var m1Index = Neighbour(fixM, mIndex);
        var y1Index = Neighbour(fixY, yIndex);
        var k1Index = Neighbour(fixK, kIndex);

        Step(NodeOffset(c1Index, mIndex, yIndex, kIndex), (fixC - (cIndex << 13)) * (cIndex - c1Index));
        Step(NodeOffset(cIndex, m1Index, yIndex, kIndex), (fixM - (mIndex << 13)) * (mIndex - m1Index));
        Step(NodeOffset(cIndex, mIndex, y1Index, kIndex), (fixY - (yIndex << 13)) * (yIndex - y1Index));
        Step(NodeOffset(cIndex, mIndex, yIndex, k1Index), (fixK - (kIndex << 13)) * (kIndex - k1Index));

        return ((byte)(Math.Max(fixR, 0) >> 8), (byte)(Math.Max(fixG, 0) >> 8), (byte)(Math.Max(fixB, 0) >> 8));

        // Integer division truncates toward zero, as in the C++ it is ported from.
        void Step(int neighbour, int rate)
        {
            var n = CmykNodes;
            fixR += (n[start] - n[neighbour]) * rate / 32;
            fixG += (n[start + 1] - n[neighbour + 1]) * rate / 32;
            fixB += (n[start + 2] - n[neighbour + 2]) * rate / 32;
        }
    }

    private static int NodeOffset(int c, int m, int y, int k) => 3 * ((9 * 9 * 9 * c) + (9 * 9 * m) + (9 * y) + k);

    private static int Neighbour(int fix, int index)
    {
        var neighbour = fix >> 13;
        if (neighbour == index)
            neighbour = neighbour == 8 ? neighbour - 1 : neighbour + 1;
        return neighbour;
    }

    // PDFium rounds in float with 0.49999997, the float before 0.5, so that
    // 0.0019607842 maps to 0 exactly as round() does.
    private static byte ToByte(double value)
        => (byte)(int)((float)Math.Clamp(value, 0, 1) * 255f + 0.49999997f);
}
