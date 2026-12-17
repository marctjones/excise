using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace Excise.TestSupport;

/// <summary>
/// #2224: an ICC profile whose intent tables cannot be confused with each other, and a
/// one-page PDF that paints with it. Every lut16 (mft2) table maps the whole device range
/// to one Lab colour, so the colour a renderer draws names the tag it read:
/// A2B0 (perceptual) red, A2B1 (media-relative colorimetric) green, A2B2 (saturation) blue.
/// Built byte by byte (ICC.1:2001-04 header, legacy 16-bit Lab encoding), so no profile
/// with a licence travels with the tests.
/// </summary>
internal static class RenderingIntentFixtures
{
    public static readonly (double L, double A, double B) PerceptualLab = (50, 60, 40);
    public static readonly (double L, double A, double B) ColorimetricLab = (60, -50, 40);
    public static readonly (double L, double A, double B) SaturationLab = (50, 0, -50);

    /// <summary>
    /// An RGB-input, Lab-PCS scanner profile carrying the A2B tags named in
    /// <paramref name="intentTags"/> (any of 0, 1, 2), a <c>wtpt</c> of
    /// <paramref name="mediaWhite"/> (D50 when null), and, when
    /// <paramref name="withBToA"/>, B2A tables of the same numbers mapping every Lab to a
    /// constant device colour (tag n gives n+1 / 4 on every channel).
    /// </summary>
    public static byte[] BuildProfile(
        IReadOnlyCollection<int> intentTags,
        (double X, double Y, double Z)? mediaWhite = null,
        bool withBToA = false,
        string colorSpace = "RGB ",
        int deviceChannels = 3,
        (double L, double A, double B)? colorimetricLab = null,
        string deviceClass = "scnr",
        bool eightBit = false)
    {
        var white = mediaWhite ?? (0.9642, 1.0, 0.8249);
        var tags = new List<(string Sig, byte[] Data)>
        {
            ("desc", Desc("excise rendering-intent probe")),
            ("wtpt", Xyz(white.X, white.Y, white.Z)),
        };
        var labs = new[] { PerceptualLab, colorimetricLab ?? ColorimetricLab, SaturationLab };
        foreach (var tag in intentTags)
        {
            var lab = labs[tag];
            tags.Add(($"A2B{tag}", eightBit
                ? ConstantMft1(deviceChannels, Lab8(lab.L, lab.A, lab.B))
                : ConstantMft2(deviceChannels, LegacyLab(lab.L, lab.A, lab.B))));
            if (withBToA)
            {
                var device = new ushort[deviceChannels];
                Array.Fill(device, (ushort)Math.Round((tag + 1) / 4.0 * 65535));
                tags.Add(($"B2A{tag}", eightBit
                    ? ConstantMft1(3, Array.ConvertAll(device, v => (byte)Math.Round(v / 257.0)))
                    : ConstantMft2(3, device)));
            }
        }

        return Assemble(colorSpace, tags, deviceClass);
    }

    /// <summary>A profile whose A2B1 is present but is not a lut16 table (a bare 'mAB ' stub).</summary>
    public static byte[] BuildProfileWithUnreadableColorimetricTag()
    {
        var tags = new List<(string Sig, byte[] Data)>
        {
            ("wtpt", Xyz(0.9642, 1.0, 0.8249)),
            ("A2B0", ConstantMft2(3, LegacyLab(PerceptualLab.L, PerceptualLab.A, PerceptualLab.B))),
            ("A2B1", Encoding.ASCII.GetBytes("mAB \0\0\0\0\u0003\u0003\0\0")),
        };
        return Assemble("RGB ", tags);
    }

    /// <summary>
    /// A one-page PDF (200 x 100 pt) whose resources name the profile <c>/CS0</c>
    /// (<c>[/ICCBased]</c>, <c>/N 3</c>) and ExtGStates <c>/GSP</c> (<c>/RI /Perceptual</c>),
    /// <c>/GSS</c> (<c>/RI /Saturation</c>) and <c>/GSX</c> (no <c>/RI</c>).
    /// </summary>
    public static byte[] BuildPdf(byte[] profile, string content)
    {
        var objects = new List<byte[]>
        {
            Latin1("<< /Type /Catalog /Pages 2 0 R >>"),
            Latin1("<< /Type /Pages /Kids [3 0 R] /Count 1 >>"),
            Latin1("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 100] /Contents 4 0 R " +
                   "/Resources << /ColorSpace << /CS0 [/ICCBased 5 0 R] >> " +
                   "/ExtGState << /GSP << /RI /Perceptual >> /GSS << /RI /Saturation >> /GSX << /LW 1 >> >> >> >>"),
            Stream("", Latin1(content)),
            Stream("/N 3 /Alternate /DeviceRGB ", profile),
        };

        using var ms = new MemoryStream();
        ms.Write(Latin1("%PDF-1.7\n"));
        var offsets = new List<long>();
        for (var i = 0; i < objects.Count; i++)
        {
            offsets.Add(ms.Position);
            ms.Write(Latin1($"{i + 1} 0 obj\n"));
            ms.Write(objects[i]);
            ms.Write(Latin1("\nendobj\n"));
        }

        var xref = ms.Position;
        ms.Write(Latin1($"xref\n0 {objects.Count + 1}\n0000000000 65535 f \n"));
        foreach (var offset in offsets)
            ms.Write(Latin1($"{offset:D10} 00000 n \n"));
        ms.Write(Latin1($"trailer\n<< /Size {objects.Count + 1} /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF\n"));
        return ms.ToArray();
    }

    private static byte[] Stream(string dictEntries, byte[] data)
    {
        using var ms = new MemoryStream();
        ms.Write(Latin1($"<< {dictEntries}/Length {data.Length} >>\nstream\n"));
        ms.Write(data);
        ms.Write(Latin1("\nendstream"));
        return ms.ToArray();
    }

    // ICC.1 §6.5.11 (v2): the 16-bit Lab encoding inside lut16 tables, L 100 at 0xFF00 and
    // a, b zero at 0x8000.
    private static ushort[] LegacyLab(double l, double a, double b) =>
    [
        (ushort)Math.Round(l * 65280 / 100),
        (ushort)Math.Round((a + 128) * 256),
        (ushort)Math.Round((b + 128) * 256),
    ];

    // ICC.1 §6.3.4.2: the 8-bit Lab encoding of a lut8 (mft1) table.
    private static byte[] Lab8(double l, double a, double b) =>
    [
        (byte)Math.Round(l * 255 / 100),
        (byte)Math.Round(a + 128),
        (byte)Math.Round(b + 128),
    ];

    private static byte[] ConstantMft1(int inputChannels, byte[] output)
    {
        using var ms = new MemoryStream();
        ms.Write(Encoding.ASCII.GetBytes("mft1"));
        U32(ms, 0);
        ms.WriteByte((byte)inputChannels);
        ms.WriteByte((byte)output.Length);
        ms.WriteByte(2); // grid points
        ms.WriteByte(0);
        foreach (var m in new[] { 1.0, 0, 0, 0, 1, 0, 0, 0, 1 })
            S15(ms, m);
        for (var c = 0; c < inputChannels; c++)
            for (var i = 0; i < 256; i++)
                ms.WriteByte((byte)i);
        for (var i = 0; i < 1 << inputChannels; i++)
            ms.Write(output);
        for (var c = 0; c < output.Length; c++)
            for (var i = 0; i < 256; i++)
                ms.WriteByte((byte)i);
        return ms.ToArray();
    }

    private static byte[] ConstantMft2(int inputChannels, ushort[] output)
    {
        using var ms = new MemoryStream();
        ms.Write(Encoding.ASCII.GetBytes("mft2"));
        U32(ms, 0);
        ms.WriteByte((byte)inputChannels);
        ms.WriteByte((byte)output.Length);
        ms.WriteByte(2); // grid points
        ms.WriteByte(0);
        foreach (var m in new[] { 1.0, 0, 0, 0, 1, 0, 0, 0, 1 })
            S15(ms, m);
        U16(ms, 2); // input table entries
        U16(ms, 2); // output table entries
        for (var c = 0; c < inputChannels; c++) { U16(ms, 0); U16(ms, 65535); }
        for (var i = 0; i < 1 << inputChannels; i++)
            foreach (var v in output)
                U16(ms, v);
        for (var c = 0; c < output.Length; c++) { U16(ms, 0); U16(ms, 65535); }
        return ms.ToArray();
    }

    private static byte[] Xyz(double x, double y, double z)
    {
        using var ms = new MemoryStream();
        ms.Write(Encoding.ASCII.GetBytes("XYZ "));
        U32(ms, 0);
        S15(ms, x);
        S15(ms, y);
        S15(ms, z);
        return ms.ToArray();
    }

    private static byte[] Desc(string text)
    {
        using var ms = new MemoryStream();
        var ascii = Encoding.ASCII.GetBytes(text + "\0");
        ms.Write(Encoding.ASCII.GetBytes("desc"));
        U32(ms, 0);
        U32(ms, (uint)ascii.Length);
        ms.Write(ascii);
        U32(ms, 0); // Unicode language code
        U32(ms, 0); // Unicode count
        U16(ms, 0); // ScriptCode code
        ms.WriteByte(0); // ScriptCode count
        ms.Write(new byte[67]);
        return ms.ToArray();
    }

    private static byte[] Assemble(string colorSpace, List<(string Sig, byte[] Data)> tags, string deviceClass = "scnr")
    {
        var header = new byte[128];
        Put(header, 4, "none");
        PutU32(header, 8, 0x02100000); // version 2.1
        Put(header, 12, deviceClass);
        Put(header, 16, colorSpace);
        Put(header, 20, "Lab ");
        Put(header, 36, "acsp");
        PutU32(header, 68, (uint)(int)Math.Round(0.9642 * 65536)); // PCS illuminant D50
        PutU32(header, 72, 65536);
        PutU32(header, 76, (uint)(int)Math.Round(0.8249 * 65536));

        var dataStart = 128 + 4 + 12 * tags.Count;
        using var table = new MemoryStream();
        using var data = new MemoryStream();
        foreach (var (sig, bytes) in tags)
        {
            var padded = new byte[(bytes.Length + 3) & ~3];
            bytes.CopyTo(padded, 0);
            table.Write(Encoding.ASCII.GetBytes(sig));
            U32(table, (uint)(dataStart + data.Length));
            U32(table, (uint)bytes.Length);
            data.Write(padded);
        }

        using var profile = new MemoryStream();
        profile.Write(header);
        U32(profile, (uint)tags.Count);
        profile.Write(table.ToArray());
        profile.Write(data.ToArray());
        var result = profile.ToArray();
        PutU32(result, 0, (uint)result.Length);
        return result;
    }

    private static byte[] Latin1(string s) => Encoding.Latin1.GetBytes(s);
    private static void U32(Stream s, uint v) => s.Write([(byte)(v >> 24), (byte)(v >> 16), (byte)(v >> 8), (byte)v]);
    private static void U16(Stream s, int v) => s.Write([(byte)(v >> 8), (byte)v]);
    private static void S15(Stream s, double v) => U32(s, unchecked((uint)(int)Math.Round(v * 65536)));
    private static void Put(byte[] b, int offset, string sig) => Encoding.ASCII.GetBytes(sig).CopyTo(b, offset);

    private static void PutU32(byte[] b, int offset, uint v)
    {
        b[offset] = (byte)(v >> 24);
        b[offset + 1] = (byte)(v >> 16);
        b[offset + 2] = (byte)(v >> 8);
        b[offset + 3] = (byte)v;
    }
}
