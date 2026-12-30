using System.Buffers.Binary;

namespace Excise.Objects.Filters.Jpx;

/// <summary>
/// Rewrites the header of a JPEG 2000 codestream so that it describes only the image's lower
/// resolutions, which are complete images of their own (ISO 15444-1 Annex B.5). The codec then
/// allocates for the small image: asked for a low resolution of the whole codestream, CoreJ2K still
/// allocates and clears every sample of the full tile, 3.4 GB for a scan of 12608 x 16806.
/// </summary>
/// <remarks>
/// Only for one tile at the origin whose packets come resolution by resolution, so that the packets
/// left out are the last ones and no packet header has to be read. The packets stay in the data; a
/// codec stops at the last one the header announces. Anything else returns null, and the caller
/// decodes the codestream as it is.
/// </remarks>
internal static class ReducedCodestream
{
    private const ushort Soc = 0xFF4F, Siz = 0xFF51, Cod = 0xFF52, Qcd = 0xFF5C, Sot = 0xFF90, Sod = 0xFF93;

    /// <param name="codestream">A bare codestream, starting with SOC.</param>
    /// <param name="levels">How many of its wavelet levels to leave out.</param>
    public static byte[]? TryCreate(ReadOnlySpan<byte> codestream, int levels)
    {
        if (levels <= 0 || codestream.Length < 4 || BinaryPrimitives.ReadUInt16BigEndian(codestream) != Soc)
            return null;

        var output = new MemoryStream(codestream.Length);
        output.Write(codestream[..2]);
        bool size = false, coding = false, quantization = false;
        for (var at = 2; at + 4 <= codestream.Length;)
        {
            var marker = BinaryPrimitives.ReadUInt16BigEndian(codestream[at..]);
            if (marker == Sot)
            {
                if (!size || !coding || !quantization || !TilePartsAreUniform(codestream[at..]))
                    return null;
                output.Write(codestream[at..]);
                return output.ToArray();
            }

            var length = BinaryPrimitives.ReadUInt16BigEndian(codestream[(at + 2)..]);
            if (length < 2 || at + 2 + length > codestream.Length)
                return null;
            var segment = codestream.Slice(at, 2 + length).ToArray();
            at += segment.Length;

            byte[]? rewritten;
            switch (marker)
            {
                case Siz:
                    (rewritten, size) = (WithSize(segment, levels), true);
                    break;
                case Cod:
                    (rewritten, coding) = (WithCoding(segment, levels), true);
                    break;
                case Qcd:
                    (rewritten, quantization) = (WithQuantization(segment, levels), true);
                    break;
                // CRG, COM and TLM say nothing about the resolutions.
                case 0xFF63 or 0xFF64 or 0xFF55:
                    rewritten = segment;
                    break;
                // COC, QCC, RGN, POC, PPM, PLM and whatever else: not worth the risk.
                default:
                    return null;
            }

            if (rewritten == null)
                return null;
            output.Write(rewritten);
        }

        return null;
    }

    /// <summary>SIZ (A.5.1): the image and its one tile, divided by 2 a level and rounded up.</summary>
    private static byte[]? WithSize(byte[] segment, int levels)
    {
        if (segment.Length < 40)
            return null;
        var width = Read(6);
        var height = Read(10);
        var atOrigin = Read(14) == 0 && Read(18) == 0 && Read(30) == 0 && Read(34) == 0;
        if (!atOrigin || width == 0 || height == 0 || Read(22) < width || Read(26) < height)
            return null;

        var reducedWidth = (uint)((width + (1L << levels) - 1) >> levels);
        var reducedHeight = (uint)((height + (1L << levels) - 1) >> levels);
        Write(6, reducedWidth);
        Write(10, reducedHeight);
        Write(22, reducedWidth);
        Write(26, reducedHeight);
        return segment;

        uint Read(int offset) => BinaryPrimitives.ReadUInt32BigEndian(segment.AsSpan(offset));
        void Write(int offset, uint value) => BinaryPrimitives.WriteUInt32BigEndian(segment.AsSpan(offset), value);
    }

    /// <summary>COD (A.6.1): fewer levels, and the precinct sizes of those that stay, lowest first.</summary>
    private static byte[]? WithCoding(byte[] segment, int levels)
    {
        if (segment.Length < 14)
            return null;
        var hasPrecincts = (segment[4] & 1) != 0;
        var progression = segment[5];
        var layers = BinaryPrimitives.ReadUInt16BigEndian(segment.AsSpan(6));
        // LRCP with one layer, RLCP and RPCL send every packet of a resolution before the next one's.
        var resolutionFirst = progression is 1 or 2 || (progression == 0 && layers == 1);
        var decomposition = segment[9];
        if (!resolutionFirst || decomposition is 0 or > 32 || decomposition < levels ||
            segment.Length != 14 + (hasPrecincts ? decomposition + 1 : 0))
            return null;

        segment[9] = (byte)(decomposition - levels);
        return Shortened(segment, hasPrecincts ? levels : 0);
    }

    /// <summary>QCD (A.6.4): the steps of the subbands that stay, lowest first, three to a level.</summary>
    private static byte[]? WithQuantization(byte[] segment, int levels)
    {
        if (segment.Length < 6)
            return null;
        var bytesPerLevel = (segment[4] & 0x1F) switch
        {
            0 => 3,  // reversible: one byte a subband
            1 => 0,  // derived from the one step given
            2 => 6,
            _ => -1,
        };
        return bytesPerLevel < 0 || segment.Length - 5 <= bytesPerLevel * levels
            ? null
            : Shortened(segment, bytesPerLevel * levels);
    }

    private static byte[] Shortened(byte[] segment, int bytes)
    {
        var shorter = segment[..^bytes];
        BinaryPrimitives.WriteUInt16BigEndian(shorter.AsSpan(2), (ushort)(shorter.Length - 2));
        return shorter;
    }

    /// <summary>Whether no tile-part has a header of its own beyond comments and packet lengths.</summary>
    private static bool TilePartsAreUniform(ReadOnlySpan<byte> tileParts)
    {
        while (tileParts.Length >= 14 && BinaryPrimitives.ReadUInt16BigEndian(tileParts) == Sot)
        {
            var length = BinaryPrimitives.ReadUInt32BigEndian(tileParts[6..]);
            for (var at = 12; ;)
            {
                if (at + 4 > tileParts.Length)
                    return false;
                var marker = BinaryPrimitives.ReadUInt16BigEndian(tileParts[at..]);
                if (marker == Sod)
                    break;
                if (marker is not (0xFF58 or 0xFF64))
                    return false;
                at += 2 + BinaryPrimitives.ReadUInt16BigEndian(tileParts[(at + 2)..]);
            }

            if (length == 0 || length >= tileParts.Length)
                return true;
            if (length < 14)
                return false;
            tileParts = tileParts[(int)length..];
        }

        return true;
    }
}
