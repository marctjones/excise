namespace Excise.Objects.Filters.Jpx;

/// <summary>
/// JPEG2000 (JPXDecode) decoder for PDF streams.
/// Implements ISO/IEC 15444-1:2019 (JPEG2000 Part 1 - Core coding system).
///
/// SCOPE (v1 - Honest Implementation):
/// - JP2 box container parsing and J2K codestream extraction
/// - Codestream marker parsing: SOC, SIZ, COD, COC, QCD, QCC, SOT, SOD, EOC
/// - Image metadata extraction: width, height, components, bit depth
/// - MQ arithmetic decoder (EBCOT entropy coder, ISO/IEC 15444-1 Annex D)
/// - Tier-1 EBCOT cleanup/significance propagation/magnitude refinement passes (Annex D.1.1)
///
/// NOT IMPLEMENTED (intentional, documented):
/// - Wavelet inverse transform (Annex F - DWT analysis filters)
/// - Tier-2 packet assembly (Annex A - progression orders, layer boundaries)
/// - Color transforms (MCT, RCT - Annex F.3)
/// - Tiling edge/boundary handling
/// - Precinct-based coding
///
/// This results in:
/// - ReadInfo() returns dimensions/components/bpc: FULLY WORKING
/// - Decode() returns NotSupportedException: HONEST about limitations
///
/// Pixel data comes from <see cref="TryDecodeManaged"/>, which runs CoreJ2K
/// (<see cref="Jpeg2000Codec"/>), the one JPEG 2000 decoder (#2366).
/// </summary>
[System.Diagnostics.CodeAnalysis.ExcludeFromCodeCoverage]
internal static class JpxDecoder
{
    /// <summary>
    /// Read image metadata from JPEG2000 codestream without decoding pixels.
    /// Works for JP2 box containers and raw J2K codestreams.
    /// </summary>
    /// <exception cref="ArgumentException">Invalid JPEG2000 data</exception>
    public static (int width, int height, int components, int bpc) ReadInfo(byte[] jpxData)
    {
        if (jpxData == null || jpxData.Length == 0)
            throw new ArgumentException("Empty JPEG2000 data", nameof(jpxData));

        var parser = new CodestreamParser(jpxData);
        var info = parser.ExtractMetadata();
        return (info.Width, info.Height, info.Components, info.BitsPerComponent);
    }

    /// <summary>
    /// Decode JPEG2000 data to pixel array.
    /// Currently returns NotSupportedException for most profiles.
    /// Implement full MQ + wavelet + MCT pipeline to enable.
    /// </summary>
    /// <exception cref="NotSupportedException">Profile not yet implemented</exception>
    public static JpxImage Decode(byte[] jpxData)
    {
        if (jpxData == null || jpxData.Length == 0)
            throw new ArgumentException("Empty JPEG2000 data", nameof(jpxData));

        var parser = new CodestreamParser(jpxData);
        var info = parser.ExtractMetadata();

        // Placeholder: full decode requires wavelet + MCT which are complex.
        // To implement:
        // 1. Parse all COD/COC (coding style) to determine precinct sizes, decomposition levels
        // 2. Parse QCD/QCC (quantization) for step sizes per subband
        // 3. For each tile (SOT...SOD):
        //    a. Parse tier-1 EBCOT codeblocks (MQ arithmetic decode)
        //    b. Assemble tier-2 packets (AOI, layer, precinct ordering)
        //    c. Perform DWT inverse (5/3 reversible or 9/7 irreversible)
        //    d. Apply component transforms (RCT/MCT)
        // 4. Clamp to bit depth, return pixel array

        // For now, return NotSupportedException to avoid silent wrong output
        throw new NotSupportedException(
            $"JPEG2000 full decode not yet implemented. " +
            $"Image is {info.Width}x{info.Height}, {info.Components} components, {info.BitsPerComponent} bpc. " +
            $"Use ReadInfo() to inspect metadata. " +
            $"To enable decoding: implement tier-1 EBCOT (MQ), tier-2 packet assembly, DWT inverse, and color transforms.");
    }

    /// <summary>
    /// Decode JPEG2000 data to one sample plane per component through CoreJ2K, the
    /// one JPEG 2000 decoder (#2360, #2366). Components come back in codestream order
    /// (for a JP2 file, after its channel definitions, palette and colour mapping).
    /// This is intentionally separate from <see cref="Decode"/> so the stream
    /// decompressor keeps its safe pass-through for JPXDecode filters while
    /// renderers opt into pixel decoding for image XObjects.
    /// </summary>
    /// <param name="maxComponents">Return at most this many components.</param>
    /// <param name="maxDecodedBytes">The #2104 decode ceiling; tests that must
    /// reach a real allocation failure lift it.</param>
    /// <param name="reduceFactor">Wavelet levels to drop: each halves both
    /// dimensions, as far as the codestream has levels. The returned
    /// <see cref="JpxImage.Width"/> and <see cref="JpxImage.Height"/> are the
    /// decoded size.</param>
    /// <exception cref="OperationCanceledException">The token was cancelled mid-decode.</exception>
    public static JpxImage? TryDecodeManaged(byte[] jpxData, int? maxComponents = null,
        long maxDecodedBytes = StreamDecodeLimits.MaxDecompressedBytes, int reduceFactor = 0,
        CancellationToken cancellationToken = default)
    {
        if (jpxData == null || jpxData.Length == 0)
            return null;

        try
        {
            var info = ReadInfoOrDefault(jpxData);
            // #2104: the codec allocates the whole (reduced) image. The caller's
            // pixel gate reads the image DICTIONARY's /Width /Height, which the
            // codestream is free to contradict, so budget the codestream's own
            // geometry before handing it over.
            // A codestream drops at most the wavelet levels it has.
            var shift = Math.Clamp(reduceFactor, 0, Math.Clamp(info.DecompositionLevels, 0, 30));
            ThrowIfOverDecodeCeiling(
                info.Width > 0 ? Math.Max(1, info.Width >> shift) : 0,
                info.Height > 0 ? Math.Max(1, info.Height >> shift) : 0,
                info.Components, info.BitsPerComponent, maxDecodedBytes);
            ThrowIfTooShortForLargeImage(info, shift);
            var componentDefinitions = ReadComponentDefinitions(jpxData);
            var planes = DecodePlanes(jpxData, info.DecompositionLevels, shift, maxComponents, maxDecodedBytes, cancellationToken);
            if (planes.Components <= 0 || planes.Data.Length == 0)
                return null;

            return new JpxImage
            {
                Width = planes.Width,
                Height = planes.Height,
                Components = planes.Components,
                BitsPerComponent = planes.BitsPerComponent,
                ComponentData = planes.Data,
                ComponentDefinitions = componentDefinitions,
            };
        }
        catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex) && !StreamDecodeLimits.IsResourceGuard(ex))
        {
            // A codestream the codec cannot decode is a refusal. An
            // OutOfMemoryException is not: it says nothing about the stream, and
            // returning null would draw a wrong picture with a success exit (#1679).
            return null;
        }
    }

    /// <summary>
    /// A JP2 file whose header the codec cannot map (an unsupported colour box, a
    /// malformed cdef) still holds a decodable codestream: retry with that alone.
    /// </summary>
    private static Jpeg2000Codec.Planes DecodePlanes(
        byte[] jpxData, int decompositionLevels, int reduceFactor, int? maxComponents, long maxDecodedBytes,
        CancellationToken cancellationToken)
    {
        try
        {
            if (Jpeg2000Codec.IsJp2(jpxData) && HasOversizedHeaderBox(jpxData, 0, jpxData.Length))
                throw new InvalidDataException("A JP2 header box is longer than the file.");
            return Jpeg2000Codec.Decode(jpxData, decompositionLevels, reduceFactor, maxComponents, maxDecodedBytes, cancellationToken);
        }
        catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex) && !StreamDecodeLimits.IsResourceGuard(ex) &&
                                   TryExtractJp2Codestream(jpxData, out var codestream))
        {
            return Jpeg2000Codec.Decode(codestream, decompositionLevels, reduceFactor, maxComponents, maxDecodedBytes, cancellationToken);
        }
    }

    /// <summary>
    /// The bare <c>jp2c</c> codestream of a JP2 file, or the data unchanged when it
    /// has none (already a raw codestream). #2236: an image whose PDF
    /// <c>/ColorSpace</c> is <c>/Indexed</c> needs the raw palette indices
    /// (ISO 32000-2 §7.4.9: the dictionary's colour space overrides the JPX colour
    /// information). Both codecs apply a JP2 <c>pclr</c> palette, and OpenJPEG an
    /// embedded ICC profile, when handed the JP2 file; neither sees a header in
    /// the bare codestream.
    /// </summary>
    public static byte[] CodestreamWithoutJp2Header(byte[] jpxData)
        => jpxData is { Length: > 0 } && TryExtractJp2Codestream(jpxData, out var codestream)
            ? codestream
            : jpxData;

    /// <summary>
    /// #2104: refuses a JPX image whose declared geometry decodes past
    /// <see cref="StreamDecodeLimits.MaxDecompressedBytes"/>, counted as decoded
    /// sample bytes (1 per sample up to 8 bpc, 2 above), the same unit as every
    /// other decoder's ceiling. The managed codec and the PNM read-back hold an
    /// <c>int</c> per sample, so their real allocation can reach four times the
    /// ceiling; counting it in ints would refuse a 10000 x 10000 RGB image.
    /// Unknown geometry (a SIZ our parser cannot read) is left to the codec.
    /// </summary>
    internal static void ThrowIfOverDecodeCeiling(int width, int height, int components, int bitsPerComponent,
        long maxBytes = StreamDecodeLimits.MaxDecompressedBytes)
        => StreamDecodeLimits.ThrowIfImageExceeds(
            "JPXDecode image", width, height, (long)Math.Max(1, components) * (bitsPerComponent > 8 ? 2 : 1), maxBytes);

    /// <summary>Decoded samples (four bytes each in the codec) above which <see cref="ThrowIfTooShortForLargeImage"/> applies.</summary>
    private const long LargeImageSamples = 64L * 1024 * 1024;

    /// <summary>
    /// #2577: refuses a large image whose tile data cannot hold it. The codec allocates
    /// the whole declared geometry up front, so 239 damaged bytes reserved about 1 GB.
    /// Every code-block of the first component's lowest band carries at least one byte
    /// in any image that is not exactly mid-grey throughout, so fewer tile bytes than
    /// blocks means the picture is not there. A blank page passes: its blocks are few
    /// at the usual five or six levels, and each is coded. Smaller images are left to
    /// the codec, whose cost for them is bounded.
    /// </summary>
    private static void ThrowIfTooShortForLargeImage(ImageMetadata info, int shift)
    {
        if (info.TileDataLength < 0 || info.CodeBlockWidth <= 0 || info.CodeBlockHeight <= 0 ||
            info.Width <= 0 || info.Height <= 0)
            return;

        var samples = Math.Max(1L, info.Width >> shift) * Math.Max(1L, info.Height >> shift) * Math.Max(1, info.Components);
        if (samples <= LargeImageSamples)
            return;

        var levels = Math.Clamp(info.DecompositionLevels, 0, 30);
        var blocks = CeilDiv(CeilDiv(info.Width, 1L << levels), info.CodeBlockWidth)
                   * CeilDiv(CeilDiv(info.Height, 1L << levels), info.CodeBlockHeight);
        if (info.TileDataLength < blocks)
        {
            throw new Excise.Objects.Parsing.PdfParseException(
                $"JPXDecode image declares {info.Width:N0} x {info.Height:N0} x {info.Components:N0} samples but holds " +
                $"{info.TileDataLength:N0} bytes of tile data, too few for the image (#2577) -- refused before allocating.")
            {
                IsResourceGuard = true,
            };
        }

        static long CeilDiv(long a, long b) => (a + b - 1) / b;
    }

    private static ImageMetadata ReadInfoOrDefault(byte[] jpxData)
    {
        try
        {
            return new CodestreamParser(jpxData).ExtractMetadata();
        }
        // Header unreadable: the codec reads the same header next and refuses it.
        catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex))
        {
            return new ImageMetadata { BitsPerComponent = 8 };
        }
    }

    private static bool TryExtractJp2Codestream(byte[] data, out byte[] codestream)
    {
        codestream = Array.Empty<byte>();
        foreach (var box in EnumerateBoxes(data, 0, data.Length))
        {
            if (box.Type == "jp2c")
            {
                var payloadLength = box.PayloadLength;
                codestream = new byte[payloadLength];
                Array.Copy(data, box.PayloadOffset, codestream, 0, payloadLength);
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// The colour facts of a JP2 header (<c>jp2h</c>): every <c>colr</c> box in file
    /// order, whether a <c>pclr</c> palette is present, and the <c>cdef</c> channel
    /// definitions. Read from the bytes as stored, before any are stripped for a
    /// codec, so a decision about what the codec sees never loses them. A raw
    /// codestream has none of these and returns <see cref="Jp2Header.Empty"/>.
    /// </summary>
    public static Jp2Header ReadJp2Header(byte[] jpxData)
    {
        if (jpxData is not { Length: > 0 })
            return Jp2Header.Empty;

        try
        {
            foreach (var topLevel in EnumerateBoxes(jpxData, 0, jpxData.Length))
            {
                if (topLevel.Type != "jp2h")
                    continue;

                var colours = new List<Jp2ColourSpecification>();
                var hasPalette = false;
                var bitsPerComponent = -1;
                IReadOnlyList<JpxComponentDefinition> definitions = Array.Empty<JpxComponentDefinition>();
                foreach (var box in EnumerateBoxes(jpxData, topLevel.PayloadOffset, topLevel.PayloadLength))
                {
                    switch (box.Type)
                    {
                        case "colr" when box.PayloadLength >= 3:
                            var method = jpxData[box.PayloadOffset];
                            var enumerated = method == 1 && box.PayloadLength >= 7
                                ? (int)ReadUInt32BigEndian(jpxData, box.PayloadOffset + 3)
                                : -1;
                            colours.Add(new Jp2ColourSpecification(
                                method,
                                (sbyte)jpxData[box.PayloadOffset + 1],
                                jpxData[box.PayloadOffset + 2],
                                enumerated,
                                jpxData.AsSpan(box.PayloadOffset + 3, box.PayloadLength - 3).ToArray()));
                            break;
                        case "pclr":
                            hasPalette = true;
                            break;
                        case "ihdr" when box.PayloadLength >= 11:
                            // BPC: bit depth minus one in the low 7 bits; 255 means
                            // the components differ (a bpcc box follows).
                            var bpc = jpxData[box.PayloadOffset + 10];
                            bitsPerComponent = bpc == 255 ? -1 : (bpc & 0x7F) + 1;
                            break;
                        case "cdef":
                            definitions = ParseComponentDefinitionBox(jpxData, box.PayloadOffset, box.PayloadLength);
                            break;
                    }
                }

                return new Jp2Header(colours, hasPalette, definitions, bitsPerComponent);
            }
        }
        catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex))
        {
            // A malformed header box is not a colour fact; the codec decides
            // whether the image itself decodes.
        }

        return Jp2Header.Empty;
    }

    private static IReadOnlyList<JpxComponentDefinition> ReadComponentDefinitions(byte[] data)
    {
        foreach (var topLevel in EnumerateBoxes(data, 0, data.Length))
        {
            if (topLevel.Type != "jp2h")
                continue;

            foreach (var box in EnumerateBoxes(data, topLevel.PayloadOffset, topLevel.PayloadLength))
            {
                if (box.Type == "cdef")
                    return ParseComponentDefinitionBox(data, box.PayloadOffset, box.PayloadLength);
            }
        }

        return Array.Empty<JpxComponentDefinition>();
    }

    private static IReadOnlyList<JpxComponentDefinition> ParseComponentDefinitionBox(
        byte[] data,
        int offset,
        int length)
    {
        if (length < 2)
            return Array.Empty<JpxComponentDefinition>();

        var end = offset + length;
        var count = ReadUInt16BigEndian(data, offset);
        var pos = offset + 2;
        var definitions = new List<JpxComponentDefinition>(count);
        for (var i = 0; i < count && pos <= end - 6; i++)
        {
            var componentIndex = ReadUInt16BigEndian(data, pos);
            var type = ReadUInt16BigEndian(data, pos + 2);
            var association = ReadUInt16BigEndian(data, pos + 4);
            definitions.Add(new JpxComponentDefinition(componentIndex, type, association));
            pos += 6;
        }

        return definitions;
    }

    private static IEnumerable<Jp2Box> EnumerateBoxes(byte[] data, int offset, int length)
    {
        if (offset < 0 || length < 0 || offset > data.Length - length)
            yield break;

        var pos = offset;
        var end = offset + length;
        while (pos <= end - 8)
        {
            var start = pos;
            var size = ReadUInt32BigEndian(data, pos);
            pos += 4;
            var type = System.Text.Encoding.ASCII.GetString(data, pos, 4);
            pos += 4;
            var headerSize = 8L;

            if (size == 1)
            {
                if (pos > end - 8)
                    yield break;

                size = ReadUInt64BigEndian(data, pos);
                pos += 8;
                headerSize = 16L;
            }
            else if (size == 0)
            {
                size = (ulong)(end - start);
            }

            if (size < (ulong)headerSize || size > (ulong)(end - start))
                yield break;

            var payloadLength = checked((int)(size - (ulong)headerSize));
            yield return new Jp2Box(type, pos, payloadLength);
            pos = start + (int)size;
        }
    }

    /// <summary>
    /// True when a box before the codestream declares more bytes than there are. The codec allocates
    /// that length before it reads: 2 GB for a 60-byte file.
    /// </summary>
    private static bool HasOversizedHeaderBox(byte[] data, int offset, int length)
    {
        var next = offset;
        foreach (var box in EnumerateBoxes(data, offset, length))
        {
            if (box.Type == "jp2c") return false;
            if (box.Type == "jp2h" && HasOversizedHeaderBox(data, box.PayloadOffset, box.PayloadLength)) return true;
            next = box.PayloadOffset + box.PayloadLength;
        }

        // The walk stops at the first box that does not fit.
        var left = offset + length - next;
        return left >= 8
            && ReadUInt32BigEndian(data, next) > (ulong)left
            && System.Text.Encoding.ASCII.GetString(data, next + 4, 4) != "jp2c";
    }

    private static int ReadUInt16BigEndian(byte[] data, int offset)
        => (data[offset] << 8) | data[offset + 1];

    private static ulong ReadUInt32BigEndian(byte[] data, int offset)
        => ((ulong)data[offset] << 24)
           | ((ulong)data[offset + 1] << 16)
           | ((ulong)data[offset + 2] << 8)
           | data[offset + 3];

    private static ulong ReadUInt64BigEndian(byte[] data, int offset)
    {
        ulong value = 0;
        for (var i = 0; i < 8; i++)
            value = (value << 8) | data[offset + i];
        return value;
    }

    private readonly record struct Jp2Box(string Type, int PayloadOffset, int PayloadLength);
}

/// <summary>
/// Container for decoded JPEG2000 image.
/// Pixels are interleaved by component (C0, C1, ..., Cn, C0, C1, ... for next pixel).
/// </summary>
[System.Diagnostics.CodeAnalysis.ExcludeFromCodeCoverage]
internal sealed class JpxImage
{
    public int Width { get; set; }
    public int Height { get; set; }
    public int Components { get; set; }
    public int BitsPerComponent { get; set; }
    public byte[] Pixels { get; set; } = Array.Empty<byte>();
    public int[][] ComponentData { get; set; } = Array.Empty<int[]>();
    public IReadOnlyList<JpxComponentDefinition> ComponentDefinitions { get; set; } =
        Array.Empty<JpxComponentDefinition>();
}

/// <summary>
/// The colour facts of a JP2 header; see <see cref="JpxDecoder.ReadJp2Header"/>.
/// </summary>
[System.Diagnostics.CodeAnalysis.ExcludeFromCodeCoverage]
internal sealed record Jp2Header(
    IReadOnlyList<Jp2ColourSpecification> ColourSpecifications,
    bool HasPalette,
    IReadOnlyList<JpxComponentDefinition> ComponentDefinitions,
    int BitsPerComponent = -1)
{
    public static readonly Jp2Header Empty = new(
        Array.Empty<Jp2ColourSpecification>(), false, Array.Empty<JpxComponentDefinition>());

    /// <summary>
    /// The <c>colr</c> boxes in the order ISO 32000-2 §7.4.9 asks a processor to try
    /// them: highest precedence first, then best approximation (APPROX 1 is
    /// accurate, 2-4 less so, 0 unspecified and tried last); file order breaks ties.
    /// </summary>
    public IEnumerable<Jp2ColourSpecification> ByPrecedence()
        => ColourSpecifications
            .Select((spec, index) => (spec, index))
            .OrderByDescending(c => c.spec.Precedence)
            .ThenBy(c => c.spec.Approximation is >= 1 and <= 4 ? c.spec.Approximation : 5)
            .ThenBy(c => c.index)
            .Select(c => c.spec);

    /// <summary>
    /// True when the preferred colour specification is sYCC (EnumCS 18): the samples
    /// are YCC, which the codec converts to RGB (with chroma upsampling) before any
    /// colour space reads them (decision D1 in the #2279 design note).
    /// </summary>
    public bool PrefersSycc
        => ByPrecedence().FirstOrDefault() is { Method: 1, EnumeratedColourSpace: EnumeratedSycc };

    /// <summary>ISO/IEC 15444-1 Annex I (colr box): EnumCS 18 is sYCC.</summary>
    public const int EnumeratedSycc = 18;

    /// <summary>True when any <c>colr</c> box names the enumerated space <paramref name="enumerated"/>.</summary>
    public bool HasEnumeratedColourSpace(int enumerated)
        => ColourSpecifications.Any(c => c.Method == 1 && c.EnumeratedColourSpace == enumerated);
}

/// <summary>
/// One JP2/JPX <c>colr</c> box: METH, PREC, APPROX, then for method 1 the EnumCS
/// (and any parameters, e.g. CIELab's), for methods 2/3 an ICC profile.
/// <paramref name="Data"/> is everything after the three header bytes.
/// <paramref name="EnumeratedColourSpace"/> is -1 unless the method is 1.
/// </summary>
[System.Diagnostics.CodeAnalysis.ExcludeFromCodeCoverage]
internal sealed record Jp2ColourSpecification(
    int Method,
    int Precedence,
    int Approximation,
    int EnumeratedColourSpace,
    byte[] Data);

/// <summary>
/// JP2 Component Definition box entry. The JPEG2000 Part 1 cdef box maps
/// codestream component numbers to color channels or opacity channels.
/// Type 0 is color image data; type 1/2 are alpha/opacity data.
/// Association 1, 2, 3 map to the first, second, third color-space channels.
/// </summary>
[System.Diagnostics.CodeAnalysis.ExcludeFromCodeCoverage]
internal readonly record struct JpxComponentDefinition(
    int ComponentIndex,
    int Type,
    int Association);
