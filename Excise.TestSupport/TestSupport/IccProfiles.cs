namespace Excise.TestSupport;

/// <summary>Small, valid ICC v2 profiles, made byte by byte (ICC.1:2001-04).</summary>
internal static class IccProfiles
{
    /// <summary>
    /// A minimal, spec-valid ICC v2 matrix/TRC RGB profile: header (132
    /// bytes) + a 6-entry tag table (rXYZ/gXYZ/bXYZ/rTRC/gTRC/bTRC) + tag
    /// data. Primaries are the standard sRGB-to-XYZ-D50 values (ICC's
    /// reference sRGB profile); exact colorimetry doesn't matter for these
    /// tests, only that the structure is valid enough for excise's evaluator
    /// to parse and evaluate it.
    /// </summary>
    internal static byte[] BuildMatrixRgbProfile(CurveKind rCurve, CurveKind gCurve, CurveKind bCurve)
    {
        var tags = new List<(string Sig, byte[] Data)>
        {
            ("rXYZ", BuildXyzTag(0.4360747, 0.2225045, 0.0139322)),
            ("gXYZ", BuildXyzTag(0.3850649, 0.7168786, 0.0971045)),
            ("bXYZ", BuildXyzTag(0.1430804, 0.0606936, 0.7139721)),
            ("rTRC", BuildCurveTag(rCurve)),
            ("gTRC", BuildCurveTag(gCurve)),
            ("bTRC", BuildCurveTag(bCurve)),
        };
        return BuildProfile("RGB ", tags);
    }

    /// <summary>
    /// A minimal, spec-valid ICC v2 lut16 (mft2) profile with both A2B0
    /// (device -&gt; PCS Lab) and B2A0 (PCS Lab -&gt; device) tags — the
    /// print/CMYK-preview path (#603). <paramref name="inputChannels"/> is
    /// A2B0's device channel count (e.g. 4 for CMYK); B2A0 is built as the
    /// mirror (3-channel Lab in, <paramref name="inputChannels"/>-channel
    /// device out) so the same profile can stand in as its own "output
    /// intent" in tests. Grid points and table sizes are kept at the
    /// smallest values the parser accepts (gridPoints=2, table entries=2)
    /// — colorimetric accuracy doesn't matter here, only that the mft2
    /// structure is valid enough to parse and evaluate.
    /// </summary>
    internal static byte[] BuildLut16CmykProfile(int inputChannels = 4)
    {
        var tags = new List<(string Sig, byte[] Data)>
        {
            ("A2B0", BuildMft2Tag(inputChannels, outputChannels: 3, gridPoints: 2)),
            ("B2A0", BuildMft2Tag(3, outputChannels: inputChannels, gridPoints: 2)),
        };
        return BuildProfile("CMYK", tags);
    }

    internal static byte[] BuildMft2Tag(int inputChannels, int outputChannels, int gridPoints)
    {
        const int inputEntries = 2;
        const int outputEntries = 2;

        using var ms = new MemoryStream();
        WriteAscii(ms, "mft2");
        WriteU32(ms, 0); // reserved
        ms.WriteByte((byte)inputChannels);
        ms.WriteByte((byte)outputChannels);
        ms.WriteByte((byte)gridPoints);
        ms.WriteByte(0); // reserved padding
        ms.Write(new byte[36], 0, 36); // 3x3 e-parameter matrix — unused by excise's evaluator
        WriteU16(ms, inputEntries);
        WriteU16(ms, outputEntries);

        // Input tables: identity-ish 2-entry ramp per channel.
        for (var c = 0; c < inputChannels; c++)
        {
            WriteU16(ms, 0);
            WriteU16(ms, 65535);
        }

        // CLUT: gridPoints^inputChannels entries, each outputChannels wide.
        // Fill with a simple deterministic ramp so output isn't degenerate.
        int clutEntries = 1;
        for (var i = 0; i < inputChannels; i++) clutEntries *= gridPoints;
        for (var i = 0; i < clutEntries; i++)
            for (var c = 0; c < outputChannels; c++)
                WriteU16(ms, (ushort)((i * 7 + c * 4001) % 65536));

        // Output tables: identity-ish 2-entry ramp per channel.
        for (var c = 0; c < outputChannels; c++)
        {
            WriteU16(ms, 0);
            WriteU16(ms, 65535);
        }

        return ms.ToArray();
    }

    internal static byte[] BuildXyzTag(double x, double y, double z)
    {
        using var ms = new MemoryStream();
        WriteAscii(ms, "XYZ ");
        WriteU32(ms, 0); // reserved
        WriteS15Fixed16(ms, x);
        WriteS15Fixed16(ms, y);
        WriteS15Fixed16(ms, z);
        return ms.ToArray();
    }

    internal static byte[] BuildCurveTag(CurveKind kind)
    {
        using var ms = new MemoryStream();
        WriteAscii(ms, "curv");
        WriteU32(ms, 0); // reserved
        switch (kind)
        {
            case CurveKind.Linear:
                WriteU32(ms, 0); // count = 0 -> identity
                break;
            case CurveKind.Gamma:
                WriteU32(ms, 1); // count = 1 -> single u8Fixed8 gamma value
                WriteU16(ms, (ushort)Math.Round(2.2 * 256));
                break;
            case CurveKind.Table:
                ushort[] table = { 0, 8192, 24576, 49152, 65535 };
                WriteU32(ms, (uint)table.Length);
                foreach (var v in table) WriteU16(ms, v);
                break;
        }
        return ms.ToArray();
    }

    /// <summary>
    /// Assembles header + tag table + tag data into one profile byte array.
    /// <paramref name="pcs"/> defaults to "Lab " -- the PCS every existing
    /// test's hand-built profile implicitly needs (#1424 added reading this
    /// field; before that fix it was never even looked at, so these profiles
    /// never specified it and got zero bytes, which also decode as "not XYZ").
    /// </summary>
    internal static byte[] BuildProfile(string colorSpace, List<(string Sig, byte[] Data)> tags, string pcs = "Lab ")
    {
        const int headerSize = 132;
        int tagTableSize = tags.Count * 12;
        int dataStart = headerSize + tagTableSize;

        using var ms = new MemoryStream();
        ms.Write(new byte[headerSize], 0, headerSize); // placeholder header, patched below
        var tableStart = ms.Position;
        ms.Write(new byte[tagTableSize], 0, tagTableSize); // placeholder tag table

        var offsets = new List<(string Sig, int Offset, int Size)>();
        foreach (var (sig, data) in tags)
        {
            offsets.Add((sig, (int)ms.Position, data.Length));
            ms.Write(data, 0, data.Length);
        }

        var bytes = ms.ToArray();

        // Patch header: total size (0-3), colorSpace (16-19), PCS (20-23), tagCount (128-131).
        PatchU32(bytes, 0, (uint)bytes.Length);
        PatchAscii(bytes, 16, colorSpace);
        PatchAscii(bytes, 20, pcs);
        PatchU32(bytes, 128, (uint)tags.Count);

        // Patch tag table.
        for (var i = 0; i < offsets.Count; i++)
        {
            int entryOffset = (int)tableStart + i * 12;
            PatchAscii(bytes, entryOffset, offsets[i].Sig);
            PatchU32(bytes, entryOffset + 4, (uint)offsets[i].Offset);
            PatchU32(bytes, entryOffset + 8, (uint)offsets[i].Size);
        }

        return bytes;
    }

    internal static void WriteAscii(Stream s, string text) => s.Write(System.Text.Encoding.ASCII.GetBytes(text));
    internal static void WriteU32(Stream s, uint v) => s.Write(new[] { (byte)(v >> 24), (byte)(v >> 16), (byte)(v >> 8), (byte)v });
    internal static void WriteU16(Stream s, ushort v) => s.Write(new[] { (byte)(v >> 8), (byte)v });
    internal static void WriteS15Fixed16(Stream s, double v) => WriteU32(s, unchecked((uint)(int)Math.Round(v * 65536.0)));

    internal static void PatchU32(byte[] data, int offset, uint v)
    {
        data[offset] = (byte)(v >> 24); data[offset + 1] = (byte)(v >> 16);
        data[offset + 2] = (byte)(v >> 8); data[offset + 3] = (byte)v;
    }

    internal static void PatchAscii(byte[] data, int offset, string text)
    {
        var b = System.Text.Encoding.ASCII.GetBytes(text.PadRight(4).Substring(0, 4));
        Array.Copy(b, 0, data, offset, 4);
    }
}

/// <summary>How a profile gives a tone curve.</summary>
public enum CurveKind { Linear, Gamma, Table }
