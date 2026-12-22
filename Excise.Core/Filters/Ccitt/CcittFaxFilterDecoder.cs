using Excise.Core.Primitives;

namespace Excise.Core.Filters.Ccitt;

/// <summary>
/// Decodes PDF /CCITTFaxDecode image data.
/// ISO 32000-2:2020 Section 8.3.5.
/// </summary>
internal sealed class CcittFaxFilterDecoder : AliasedFilterDecoder
{
    private const int EolCode = 0b000000000001;
    private const int EolBitCount = 12;
    private const int EofbCode = (EolCode << EolBitCount) | EolCode;
    private const int EofbBitCount = EolBitCount * 2;
    private const int InitialOutputCapacityLimit = 16 << 20;

    public CcittFaxFilterDecoder()
        : base("CCITTFaxDecode", "CCF")
    {
    }

    public override byte[] Decode(byte[] data, PdfFilterDecodeContext context)
        => DecodeCCITTFax(data, context.DecodeParms, context.Stream, StreamDecodeLimits.MaxDecompressedBytes);

    /// <summary>
    /// <see cref="Decode(byte[], PdfFilterDecodeContext)"/> with an explicit
    /// decode ceiling, for the #2104 bomb tests (the production ceiling is
    /// 512 MiB of real allocation).
    /// </summary>
    internal byte[] Decode(byte[] data, PdfFilterDecodeContext context, long maxDecodedBytes)
        => DecodeCCITTFax(data, context.DecodeParms, context.Stream, maxDecodedBytes);

    /// <summary>
    /// Decode CCITTFaxDecode (Group 3 and Group 4 fax encoding).
    /// ISO 32000-2:2020 Section 8.3.5.
    /// </summary>
    private static byte[] DecodeCCITTFax(byte[] data, PdfDictionary? parms, PdfStream? stream, long maxDecodedBytes)
    {
        try
        {
            int K = parms?.GetInt("K", 0) ?? 0;
            int columns = parms?.GetInt("Columns", 1728) ?? 1728;
            int rows = parms?.GetInt("Rows", 0) ?? 0;
            if (rows <= 0)
                rows = stream?.GetInt("Height", 0) ?? 0;
            bool blackIs1 = parms?.GetBool("BlackIs1", false) ?? false;
            bool endOfLine = parms?.GetBool("EndOfLine", false) ?? false;
            bool encodedByteAlign = parms?.GetBool("EncodedByteAlign", false) ?? false;

            // #2104: one bit of Group 4 (a V0 against an all-white reference
            // row) emits a whole row, so a few bytes and a large /Columns are a
            // bomb. Refuse a declared geometry past the ceiling before the
            // per-row bool[columns] buffers are allocated; the running check in
            // AppendRowToOutput catches the /Rows-absent case.
            StreamDecodeLimits.ThrowIfExceeded(columns, maxDecodedBytes);
            if (rows > 0)
                StreamDecodeLimits.ThrowIfImageExceeds("CCITTFaxDecode image", (columns + 7L) / 8, rows, 1, maxDecodedBytes);

            if (K < 0)
            {
                return DecodeGroup4(data, columns, rows, blackIs1, endOfLine, encodedByteAlign, maxDecodedBytes);
            }
            else if (K == 0)
            {
                return DecodeGroup3_1D(data, columns, rows, blackIs1, encodedByteAlign, maxDecodedBytes);
            }
            else
            {
                return DecodeGroup3_2D(data, columns, rows, K, blackIs1, maxDecodedBytes);
            }
        }
        // #878: an undecodable fax image is no samples; a consumer that needs the exact length (image redaction) refuses it.
        catch (Exception __ex) when (ExceptionPolicy.IsRecoverable(__ex) && !StreamDecodeLimits.IsResourceGuard(__ex))
        {
            return [];
        }
    }

    /// <summary>
    /// Decode Group 4 (Modified READ / MMR) fax data.
    /// </summary>
    private static byte[] DecodeGroup4(
        byte[] data,
        int columns,
        int rows,
        bool blackIs1,
        bool allowRowEndOfLine,
        bool encodedByteAlign,
        long maxDecodedBytes)
    {
        try
        {
            if (rows <= 0)
                return Array.Empty<byte>();

            var reader = new CcittBitReader(data);
            var bytesPerRow = (columns + 7) / 8;
            // Sized for the declared rows, up to a bound: a few bytes can declare a huge
            // image (#2104), and the data may end long before it.
            var output = new List<byte>((int)Math.Min((long)bytesPerRow * rows, InitialOutputCapacityLimit));

            bool[] refRow = new bool[columns];
            // The row being decoded and the reference row trade buffers each row.
            bool[] spareRow = new bool[columns];
            var twoDimensionalState = new CcittTwoDimensionalState();
            int rowsDecoded = 0;

            while (reader.HasBits && (rows == 0 || rowsDecoded < rows))
            {
                if (allowRowEndOfLine)
                {
                    if (TrySkipEofb(reader))
                        break;
                    TrySkipEOL(reader, maxFillBits: 7);
                    if (TrySkipEofb(reader))
                        break;
                }

                int bitsBefore = reader.Position;
                Array.Clear(spareRow);
                var currentRow = DecodeTwoDimensionalRow(reader, refRow, spareRow, twoDimensionalState);
                if (currentRow == null)
                    break;

                // Malformed input: row decoder couldn't make any progress. Stop instead of looping.
                if (reader.Position == bitsBefore)
                    break;

                AppendRowToOutput(output, currentRow, bytesPerRow, blackIs1, maxDecodedBytes);
                spareRow = refRow;
                refRow = currentRow;
                rowsDecoded++;
                if (encodedByteAlign)
                    reader.AlignToByte();
            }

            return output.ToArray();
        }
        // #878: an undecodable fax image is no samples; a consumer that needs the exact length (image redaction) refuses it.
        catch (Exception __ex) when (ExceptionPolicy.IsRecoverable(__ex) && !StreamDecodeLimits.IsResourceGuard(__ex))
        {
            return [];
        }
    }

    /// <summary>
    /// Decode <paramref name="planeCount"/> consecutive Group 4 (MMR) images
    /// of <paramref name="columns"/>x<paramref name="rows"/> from a single
    /// bit stream, each terminated by an EOFB code.
    ///
    /// This is the ISO 14492 Annex C.5 gray-scale layout used by JBIG2
    /// halftone regions with GSMMR=1: the bitplanes are NOT one side-by-side
    /// collective bitmap; they are decoded sequentially from one MMR stream
    /// with EOFB separating the planes (#874).
    ///
    /// Unlike the /CCITTFaxDecode filter entry point, this THROWS on a decode
    /// failure instead of returning empty or zero-padded output: a JBIG2 gray
    /// plane that comes back blank silently renders a blank halftone region
    /// with no diagnostic at all.
    /// </summary>
    /// <returns>
    /// One packed bitmap per plane, in decode order, 1 = black, MSB-first,
    /// rows padded to byte boundaries.
    /// </returns>
    internal byte[][] DecodeSequentialGroup4Planes(byte[] data, int columns, int rows, int planeCount)
    {
        if (columns <= 0 || rows <= 0 || planeCount <= 0)
            throw new ArgumentException("Invalid JBIG2 MMR gray-plane dimensions");

        // #2104: the plane geometry comes from the JBIG2 codestream; refuse it
        // past the decode ceiling before the List preallocates a plane.
        StreamDecodeLimits.ThrowIfExceeded(columns, StreamDecodeLimits.MaxDecompressedBytes);
        StreamDecodeLimits.ThrowIfImageExceeds("JBIG2 MMR gray-scale plane", (columns + 7L) / 8, rows, planeCount, StreamDecodeLimits.MaxDecompressedBytes);

        var reader = new CcittBitReader(data);
        var bytesPerRow = (columns + 7) / 8;
        var planes = new byte[planeCount][];

        for (int plane = 0; plane < planeCount; plane++)
        {
            var output = new List<byte>(bytesPerRow * rows);
            // Each plane is an independent T.6 coding: the reference line
            // resets to all-white at the start of every plane.
            bool[] refRow = new bool[columns];
            var twoDimensionalState = new CcittTwoDimensionalState();

            for (int y = 0; y < rows; y++)
            {
                int bitsBefore = reader.Position;
                var row = DecodeGroup4Row(reader, refRow, columns, twoDimensionalState);
                if (row == null || reader.Position == bitsBefore)
                    throw new InvalidOperationException(
                        $"JBIG2 MMR gray-scale plane {plane} of {planeCount} truncated at row {y} of {rows}.");

                AppendRowToOutput(output, row, bytesPerRow, blackIs1: true, StreamDecodeLimits.MaxDecompressedBytes);
                refRow = row;
            }

            planes[plane] = output.ToArray();

            // EOFB separates the planes. Between planes its absence means the
            // stream has desynced — decoding on would produce garbage with no
            // signal, so fail loudly. After the final plane nothing further is
            // read, so a producer that omits the trailing EOFB is harmless.
            if (!TrySkipEofb(reader) && plane < planeCount - 1)
                throw new InvalidOperationException(
                    $"JBIG2 MMR gray-scale plane {plane} of {planeCount} is not terminated by EOFB.");

            // Encoders pad after the EOFB so each plane starts byte-aligned.
            // Those fill zeros are NOT distinguishable from code bits by the
            // row decoder — four fill zeros followed by two V0 codes reads as
            // one valid VR2 code, silently shifting every later row up by one
            // (observed on pdf.js's bitmap-halftone-10bpp-mmr.pdf, #874).
            // Consume the padding only when it is all zero, so a hypothetical
            // encoder that packs planes bit-continuously still decodes.
            SkipZeroFillToByteBoundary(reader);
        }

        return planes;
    }

    private static void SkipZeroFillToByteBoundary(CcittBitReader reader)
    {
        int fillBits = (8 - (reader.Position % 8)) % 8;
        if (fillBits > 0 && reader.PeekBits(fillBits) == 0)
            reader.ReadBits(fillBits);
    }

    /// <summary>
    /// Decode a single Group 4 row using 2D MMR encoding.
    /// </summary>
    private static bool[]? DecodeGroup4Row(
        CcittBitReader reader,
        bool[] refRow,
        int columns,
        CcittTwoDimensionalState twoDimensionalState)
        => DecodeTwoDimensionalRow(reader, refRow, new bool[columns], twoDimensionalState);

    /// <summary>
    /// Decode a single Group 3 2D row.
    /// </summary>
    private static bool[]? DecodeGroup3_2DRow(CcittBitReader reader, bool[] refRow, int columns)
        => DecodeTwoDimensionalRow(reader, refRow, new bool[columns], new CcittTwoDimensionalState());

    /// <summary>
    /// Decode one T.4/T.6 two-dimensional row using changing-element coordinates into
    /// <paramref name="row"/>, which must be all white (false). Returns the row, or null
    /// at an EOFB that starts the row.
    /// </summary>
    private static bool[]? DecodeTwoDimensionalRow(
        CcittBitReader reader,
        bool[] refRow,
        bool[] row,
        CcittTwoDimensionalState twoDimensionalState)
    {
        int columns = row.Length;
        int a0 = 0;
        bool color = false;

        while (a0 < columns && reader.HasBits)
        {
            if (twoDimensionalState.PendingUncompressedPixels.Count > 0)
            {
                CopyPendingUncompressedPixels(twoDimensionalState, row, ref a0, columns);
                if (a0 >= columns)
                    break;
                if (twoDimensionalState.PendingBasicRunColor.HasValue)
                {
                    color = twoDimensionalState.PendingBasicRunColor.Value;
                    twoDimensionalState.PendingBasicRunColor = null;
                }
                if (twoDimensionalState.InUncompressedMode)
                    continue;
            }
            if (twoDimensionalState.PendingBasicRunColor.HasValue)
            {
                color = twoDimensionalState.PendingBasicRunColor.Value;
                twoDimensionalState.PendingBasicRunColor = null;
            }
            if (twoDimensionalState.InUncompressedMode)
            {
                if (!DecodeUncompressedPixels(reader, row, ref a0, columns, twoDimensionalState, out var nextRunColor))
                    break;
                if (!twoDimensionalState.InUncompressedMode && nextRunColor.HasValue)
                    color = nextRunColor.Value;
                continue;
            }

            int modeBitsBefore = reader.Position;
            var mode = ReadTwoDimensionalMode(reader);
            if (mode.Kind == Ccitt2DModeKind.Invalid)
                mode = TryReadByteAlignedModeAfterFill(reader);
            if (mode.Kind == Ccitt2DModeKind.Invalid ||
                mode.Kind == Ccitt2DModeKind.UnsupportedExtension ||
                mode.Kind == Ccitt2DModeKind.Eofb)
            {
                if (mode.Kind == Ccitt2DModeKind.Eofb && a0 == 0)
                    return null;
                if (mode.Kind != Ccitt2DModeKind.Eofb && a0 > 0)
                    FillRun(row, a0, columns, color);
                if (mode.Kind == Ccitt2DModeKind.Invalid &&
                    a0 > 0 &&
                    reader.Position == modeBitsBefore &&
                    reader.HasBits)
                {
                    reader.ReadBits(1);
                }
                break;
            }
            if (mode.Kind == Ccitt2DModeKind.Uncompressed)
            {
                twoDimensionalState.InUncompressedMode = true;
                continue;
            }

            if (mode.Kind == Ccitt2DModeKind.Pass)
            {
                int b1 = FindChangingElement(refRow, a0, !color);
                int b2 = FindChangingElement(refRow, b1, color);
                FillRun(row, a0, b2, color);
                a0 = b2;
            }
            else if (mode.Kind == Ccitt2DModeKind.Horizontal)
            {
                int len1 = DecodeHuffmanRun(reader, color, color ? CcittTables.BlackTerminating : CcittTables.WhiteTerminating);
                int len2 = DecodeHuffmanRun(reader, !color, !color ? CcittTables.BlackTerminating : CcittTables.WhiteTerminating);
                if (len1 < 0 || len2 < 0)
                    break;

                int firstEnd = Math.Min(a0 + len1, columns);
                int secondEnd = Math.Min(firstEnd + len2, columns);
                FillRun(row, a0, firstEnd, color);
                FillRun(row, firstEnd, secondEnd, !color);
                a0 = secondEnd;
            }
            else
            {
                int b1 = FindChangingElement(refRow, a0, !color);
                int a1 = Math.Clamp(b1 + mode.VerticalOffset, a0, columns);
                FillRun(row, a0, a1, color);
                a0 = a1;
                color = !color;
            }
        }

        return row;
    }

    private static bool DecodeUncompressedPixels(
        CcittBitReader reader,
        bool[] row,
        ref int a0,
        int columns,
        CcittTwoDimensionalState twoDimensionalState,
        out bool? nextRunColor)
    {
        nextRunColor = null;
        int bitsBefore = reader.Position;
        int outputBefore = a0;

        while (a0 < columns)
        {
            CopyPendingUncompressedPixels(twoDimensionalState, row, ref a0, columns);
            if (a0 >= columns || !twoDimensionalState.InUncompressedMode)
                break;

            if (!ReadUncompressedCode(reader, twoDimensionalState, out nextRunColor))
                break;

            if (nextRunColor.HasValue)
            {
                twoDimensionalState.PendingBasicRunColor = nextRunColor.Value;
                CopyPendingUncompressedPixels(twoDimensionalState, row, ref a0, columns);
                if (twoDimensionalState.PendingUncompressedPixels.Count == 0)
                {
                    nextRunColor = twoDimensionalState.PendingBasicRunColor;
                    twoDimensionalState.PendingBasicRunColor = null;
                }
                else
                {
                    nextRunColor = null;
                }
                break;
            }
        }

        return reader.Position != bitsBefore || a0 != outputBefore;
    }

    private static bool ReadUncompressedCode(
        CcittBitReader reader,
        CcittTwoDimensionalState twoDimensionalState,
        out bool? nextRunColor)
    {
        nextRunColor = null;
        int originalPosition = reader.Position;
        int zeroCount = 0;

        while (reader.HasBits && reader.PeekBits(1) == 0)
        {
            reader.ReadBits(1);
            zeroCount++;
            if (zeroCount > 10)
            {
                reader.SetPosition(originalPosition);
                return false;
            }
        }

        if (!reader.HasBits)
        {
            reader.SetPosition(originalPosition);
            return false;
        }

        reader.ReadBits(1);

        if (zeroCount <= 4)
        {
            EnqueueUncompressedPixels(twoDimensionalState, zeroCount, false);
            twoDimensionalState.PendingUncompressedPixels.Enqueue(true);
            return true;
        }

        if (zeroCount == 5)
        {
            EnqueueUncompressedPixels(twoDimensionalState, 5, false);
            return true;
        }

        if (!reader.HasBits)
        {
            reader.SetPosition(originalPosition);
            return false;
        }

        nextRunColor = reader.ReadBits(1) == 1;
        EnqueueUncompressedPixels(twoDimensionalState, zeroCount - 5, false);
        twoDimensionalState.InUncompressedMode = false;
        return true;
    }

    private static void CopyPendingUncompressedPixels(
        CcittTwoDimensionalState twoDimensionalState,
        bool[] row,
        ref int a0,
        int columns)
    {
        while (a0 < columns && twoDimensionalState.PendingUncompressedPixels.Count > 0)
        {
            row[a0++] = twoDimensionalState.PendingUncompressedPixels.Dequeue();
        }
    }

    private static void EnqueueUncompressedPixels(
        CcittTwoDimensionalState twoDimensionalState,
        int count,
        bool color)
    {
        for (int i = 0; i < count; i++)
        {
            twoDimensionalState.PendingUncompressedPixels.Enqueue(color);
        }
    }

    /// <summary>
    /// Decode Group 3 1D (each row independently encoded).
    /// </summary>
    private static byte[] DecodeGroup3_1D(byte[] data, int columns, int rows, bool blackIs1, bool encodedByteAlign, long maxDecodedBytes)
    {
        try
        {
            if (rows <= 0)
                return Array.Empty<byte>();

            var reader = new CcittBitReader(data);
            var output = new List<byte>();
            var bytesPerRow = (columns + 7) / 8;
            int rowsDecoded = 0;

            // A Group 3 stream starts with an EOL (T.4 §4.1.2), accepted whatever /EndOfLine says (§7.4.6).
            TrySkipEOL(reader, maxFillBits: 7);
            while (reader.HasBits && (rows == 0 || rowsDecoded < rows))
            {
                int bitsBefore = reader.Position;
                var row = Decode1DRow(reader, columns, false);
                if (row == null)
                    break;
                if (reader.Position == bitsBefore)
                    break;

                AppendRowToOutput(output, row, bytesPerRow, blackIs1, maxDecodedBytes);
                rowsDecoded++;
                TrySkipEOL(reader, maxFillBits: 7);
                if (encodedByteAlign)
                    reader.AlignToByte();
            }

            return output.ToArray();
        }
        // #878: an undecodable fax image is no samples; a consumer that needs the exact length (image redaction) refuses it.
        catch (Exception __ex) when (ExceptionPolicy.IsRecoverable(__ex) && !StreamDecodeLimits.IsResourceGuard(__ex))
        {
            return [];
        }
    }

    /// <summary>
    /// Decode Group 3 2D (K > 0: mixed 1D/2D encoding).
    /// </summary>
    private static byte[] DecodeGroup3_2D(byte[] data, int columns, int rows, int K, bool blackIs1, long maxDecodedBytes)
    {
        try
        {
            if (rows <= 0)
                return Array.Empty<byte>();

            var reader = new CcittBitReader(data);
            var output = new List<byte>();
            var bytesPerRow = (columns + 7) / 8;

            bool[] refRow = new bool[columns];
            int rowsDecoded = 0;
            int rowsInGroup = 0;

            while (reader.HasBits && (rows == 0 || rowsDecoded < rows))
            {
                int bitsBefore = reader.Position;
                var lineMode = ReadGroup3LineMode(reader);
                if (lineMode == CcittGroup3LineMode.EndOfData)
                    break;

                bool hasTaggedLineMode = lineMode != CcittGroup3LineMode.Untagged;
                bool decodeOneDimensional =
                    lineMode == CcittGroup3LineMode.OneDimensional ||
                    (!hasTaggedLineMode && rowsInGroup == 0);

                if (decodeOneDimensional)
                {
                    var row = Decode1DRow(reader, columns, false);
                    if (row == null)
                        break;
                    if (reader.Position == bitsBefore)
                        break;

                    AppendRowToOutput(output, row, bytesPerRow, blackIs1, maxDecodedBytes);
                    refRow = row;
                    rowsDecoded++;
                    if (!hasTaggedLineMode)
                    {
                        SkipExpectedEOL(reader);
                        rowsInGroup++;
                    }
                    else
                    {
                        rowsInGroup = 1;
                    }
                }
                else if (hasTaggedLineMode || rowsInGroup < K)
                {
                    var row = DecodeGroup3_2DRow(reader, refRow, columns);
                    if (row == null)
                        break;
                    if (reader.Position == bitsBefore)
                        break;

                    AppendRowToOutput(output, row, bytesPerRow, blackIs1, maxDecodedBytes);
                    refRow = row;
                    rowsDecoded++;
                    if (!hasTaggedLineMode)
                    {
                        SkipExpectedEOL(reader);
                        rowsInGroup++;
                    }
                    else
                    {
                        rowsInGroup++;
                    }
                }
                else
                {
                    rowsInGroup = 0;
                }
            }

            return output.ToArray();
        }
        // #878: an undecodable fax image is no samples; a consumer that needs the exact length (image redaction) refuses it.
        catch (Exception __ex) when (ExceptionPolicy.IsRecoverable(__ex) && !StreamDecodeLimits.IsResourceGuard(__ex))
        {
            return [];
        }
    }

    private static CcittGroup3LineMode ReadGroup3LineMode(CcittBitReader reader)
    {
        if (reader.PeekBits(EolBitCount) != EolCode)
            return CcittGroup3LineMode.Untagged;

        reader.ReadBits(EolBitCount);
        if (!reader.HasBits)
            return CcittGroup3LineMode.EndOfData;

        return reader.ReadBits(1) == 1
            ? CcittGroup3LineMode.OneDimensional
            : CcittGroup3LineMode.TwoDimensional;
    }

    private static Ccitt2DMode ReadTwoDimensionalMode(CcittBitReader reader)
    {
        if (reader.PeekBits(1) == 0b1)
        {
            reader.ReadBits(1);
            return new Ccitt2DMode(Ccitt2DModeKind.Vertical, 0);
        }

        int threeBits = reader.PeekBits(3);
        if (threeBits == 0b011)
        {
            reader.ReadBits(3);
            return new Ccitt2DMode(Ccitt2DModeKind.Vertical, 1);
        }
        if (threeBits == 0b010)
        {
            reader.ReadBits(3);
            return new Ccitt2DMode(Ccitt2DModeKind.Vertical, -1);
        }
        if (threeBits == 0b001)
        {
            reader.ReadBits(3);
            return new Ccitt2DMode(Ccitt2DModeKind.Horizontal, 0);
        }

        if (reader.PeekBits(4) == 0b0001)
        {
            reader.ReadBits(4);
            return new Ccitt2DMode(Ccitt2DModeKind.Pass, 0);
        }

        int sixBits = reader.PeekBits(6);
        if (sixBits == 0b000011)
        {
            reader.ReadBits(6);
            return new Ccitt2DMode(Ccitt2DModeKind.Vertical, 2);
        }
        if (sixBits == 0b000010)
        {
            reader.ReadBits(6);
            return new Ccitt2DMode(Ccitt2DModeKind.Vertical, -2);
        }

        if (reader.PeekBits(EofbBitCount) == EofbCode)
        {
            reader.ReadBits(EofbBitCount);
            return new Ccitt2DMode(Ccitt2DModeKind.Eofb, 0);
        }

        int sevenBits = reader.PeekBits(7);
        if (sevenBits == 0b0000011)
        {
            reader.ReadBits(7);
            return new Ccitt2DMode(Ccitt2DModeKind.Vertical, 3);
        }
        if (sevenBits == 0b0000010)
        {
            reader.ReadBits(7);
            return new Ccitt2DMode(Ccitt2DModeKind.Vertical, -3);
        }
        if (sevenBits == 0b0000001)
        {
            int tenBits = reader.PeekBits(10);
            if (tenBits < 0)
                return new Ccitt2DMode(Ccitt2DModeKind.Invalid, 0);

            reader.ReadBits(10);
            return (tenBits & 0b111) == 0b111
                ? new Ccitt2DMode(Ccitt2DModeKind.Uncompressed, 0)
                : new Ccitt2DMode(Ccitt2DModeKind.UnsupportedExtension, 0);
        }

        return new Ccitt2DMode(Ccitt2DModeKind.Invalid, 0);
    }

    private static Ccitt2DMode TryReadByteAlignedModeAfterFill(CcittBitReader reader)
    {
        int originalPosition = reader.Position;
        int fillBits = (8 - (originalPosition % 8)) % 8;
        if (fillBits == 0)
            return new Ccitt2DMode(Ccitt2DModeKind.Invalid, 0);

        if (reader.PeekBits(fillBits) != 0)
            return new Ccitt2DMode(Ccitt2DModeKind.Invalid, 0);

        reader.ReadBits(fillBits);
        var mode = ReadTwoDimensionalMode(reader);
        if (mode.Kind != Ccitt2DModeKind.Invalid)
            return mode;

        reader.SetPosition(originalPosition);
        return mode;
    }

    private readonly record struct Ccitt2DMode(Ccitt2DModeKind Kind, int VerticalOffset);

    private enum Ccitt2DModeKind
    {
        Invalid,
        Eofb,
        Pass,
        Horizontal,
        UnsupportedExtension,
        Uncompressed,
        Vertical
    }

    private sealed class CcittTwoDimensionalState
    {
        public bool InUncompressedMode { get; set; }

        public Queue<bool> PendingUncompressedPixels { get; } = new();

        public bool? PendingBasicRunColor { get; set; }
    }

    private enum CcittGroup3LineMode
    {
        Untagged,
        OneDimensional,
        TwoDimensional,
        EndOfData
    }

    /// <summary>
    /// Decode a 1D row (T4 Huffman-encoded runs).
    /// </summary>
    private static bool[] Decode1DRow(CcittBitReader reader, int columns, bool currentColor)
    {
        var row = new bool[columns];
        int pos = 0;
        bool color = !currentColor;

        while (pos < columns && reader.HasBits)
        {
            color = !color;
            int len = DecodeHuffmanRun(reader, color, CcittTables.WhiteTerminating);
            if (len < 0)
                break;

            int end = Math.Min(pos + len, columns);
            FillRun(row, pos, end, color);
            pos = end;
        }

        return row;
    }

    /// <summary>
    /// Decode a Huffman-encoded run length (T4/T6 tables): makeup codes, then a
    /// terminating code. Returns -1 when no code matches before any makeup code.
    /// </summary>
    private static int DecodeHuffmanRun(CcittBitReader reader, bool color, (int code, int bits)[] terminating)
    {
        _ = terminating; // The colour selects the table.
        var lookup = color ? CcittTables.BlackLookup : CcittTables.WhiteLookup;
        int totalLen = 0;

        while (true)
        {
            // A code is at most 13 bits. Near the end of the data, a code fits only
            // in the bits that remain: pad with zeros and accept only a code that
            // short (a shorter code always wins the table, see BuildLookup).
            int available = reader.RemainingBits;
            int peeked = available >= CcittTables.MaxCodeBits
                ? reader.PeekBits(CcittTables.MaxCodeBits)
                : available >= 2 ? reader.PeekBits(available) << (CcittTables.MaxCodeBits - available) : -1;
            int entry = peeked >= 0 ? lookup[peeked] : 0;
            int bits = entry >> CcittTables.LookupBitsShift;
            if (entry == 0 || bits > available)
                return totalLen > 0 ? totalLen : -1;

            reader.Skip(bits);
            totalLen += entry & CcittTables.LookupRunMask;
            if ((entry & CcittTables.LookupMakeupFlag) == 0)
                return totalLen;
        }
    }

    /// <summary>
    /// The first changing element after <paramref name="startIdx"/> whose colour is
    /// <paramref name="targetColor"/> (T.4 §4.2.1.3.1, b1 and b2), or the row length.
    /// </summary>
    private static int FindChangingElement(bool[] row, int startIdx, bool targetColor)
    {
        int start = startIdx <= 0 ? 0 : Math.Min(startIdx + 1, row.Length);
        bool previousColor = start == 0 ? false : row[start - 1];
        // Two colours: when the run before start already has the target colour, the
        // next change is to the other colour, and the one after it is the target.
        var pixels = System.Runtime.InteropServices.MemoryMarshal.AsBytes(row.AsSpan());
        if (previousColor == targetColor)
        {
            int other = pixels[start..].IndexOf(targetColor ? (byte)0 : (byte)1);
            if (other < 0)
                return row.Length;
            start += other;
        }

        int found = pixels[start..].IndexOf(targetColor ? (byte)1 : (byte)0);
        return found < 0 ? row.Length : start + found;
    }

    private static void FillRun(bool[] row, int start, int end, bool color)
    {
        end = Math.Min(end, row.Length);
        if (start < end)
            row.AsSpan(start, end - start).Fill(color);
    }

    private static bool TrySkipEOL(CcittBitReader reader, int maxFillBits)
    {
        for (int fillBits = 0; fillBits <= maxFillBits; fillBits++)
        {
            int bitsToRead = fillBits + EolBitCount;
            if (reader.PeekBits(bitsToRead) != EolCode)
                continue;

            reader.ReadBits(bitsToRead);
            return true;
        }

        return false;
    }

    private static bool TrySkipEofb(CcittBitReader reader)
    {
        for (int fillBits = 0; fillBits <= 7; fillBits++)
        {
            int bitsToRead = fillBits + EofbBitCount;
            if (reader.PeekBits(bitsToRead) != EofbCode)
                continue;

            reader.ReadBits(bitsToRead);
            return true;
        }

        return false;
    }

    private static void SkipExpectedEOL(CcittBitReader reader)
    {
        for (int i = 0; i < EolBitCount; i++)
        {
            if (!reader.HasBits)
                break;
            int bit = reader.ReadBits(1);
            if (bit != 0)
            {
                for (int j = i + 1; j < EolBitCount; j++)
                {
                    if (reader.HasBits)
                        reader.ReadBits(1);
                }
                break;
            }
        }
    }

    private static void AppendRowToOutput(List<byte> output, bool[] row, int bytesPerRow, bool blackIs1, long maxDecodedBytes)
    {
        StreamDecodeLimits.ThrowIfExceeded(output.Count + (long)bytesPerRow, maxDecodedBytes);
        int at = output.Count;
        System.Runtime.InteropServices.CollectionsMarshal.SetCount(output, at + bytesPerRow);
        var packed = System.Runtime.InteropServices.CollectionsMarshal.AsSpan(output).Slice(at, bytesPerRow);
        var pixels = System.Runtime.InteropServices.MemoryMarshal.AsBytes(row.AsSpan());
        // A pixel is black when true; the sample bit is 1 for black only under BlackIs1.
        // Bits past the row's end keep the padding value (white).
        byte padding = blackIs1 ? (byte)0 : (byte)0xFF;
        for (int i = 0; i < bytesPerRow; i++)
        {
            int first = i * 8;
            int count = Math.Min(8, pixels.Length - first);
            int bits = 0;
            for (int j = 0; j < count; j++)
                bits |= pixels[first + j] << (7 - j);
            int covered = count >= 8 ? 0xFF : (0xFF00 >> count) & 0xFF;
            if (!blackIs1)
                bits = ~bits & covered;
            packed[i] = (byte)((padding & ~covered) | bits);
        }
    }

    /// <summary>
    /// Bit reader for CCITT Fax data (MSB-first).
    /// </summary>
    private class CcittBitReader
    {
        private readonly byte[] _data;
        private int _bitPos;

        public CcittBitReader(byte[] data)
        {
            _data = data;
            _bitPos = 0;
        }

        public bool HasBits => _bitPos < _data.Length * 8;

        public int RemainingBits => (_data.Length * 8) - _bitPos;

        public void Skip(int count) => _bitPos += count;

        public int Position => _bitPos;

        public void SetPosition(int bitPosition)
            => _bitPos = Math.Max(0, Math.Min(bitPosition, _data.Length * 8));

        public int PeekBits(int count)
        {
            if (_bitPos + count > _data.Length * 8)
                return -1;
            if (count <= 0)
                return 0;

            // At most 31 bits from any bit offset: five bytes.
            int byteIdx = _bitPos >> 3;
            int needed = (_bitPos & 7) + count;
            int byteCount = (needed + 7) >> 3;
            ulong window = 0;
            for (int i = 0; i < byteCount; i++)
                window = (window << 8) | _data[byteIdx + i];
            window >>= (byteCount * 8) - needed;
            return (int)(window & ((1UL << count) - 1));
        }

        public int ReadBits(int count)
        {
            int result = PeekBits(count);
            if (result >= 0)
            {
                _bitPos += count;
            }
            return result;
        }

        public void AlignToByte()
        {
            int remainder = _bitPos % 8;
            if (remainder != 0)
                _bitPos += 8 - remainder;
        }
    }

    /// <summary>
    /// CCITT Fax Huffman tables (T.4 / T.6 standard).
    /// </summary>
    private static class CcittTables
    {
        /// <summary>The longest run-length code, in bits (T.4 Tables 2 and 3).</summary>
        public const int MaxCodeBits = 13;
        public const int LookupBitsShift = 24;
        public const int LookupMakeupFlag = 1 << 23;
        public const int LookupRunMask = (1 << 23) - 1;

        /// <summary>
        /// Every 13-bit window to the code it starts with: (bits &lt;&lt; 24) | makeup flag | run
        /// length, or 0 for none. Shorter codes are entered first and a terminating code
        /// before a makeup code of the same length, and an entry never overwrites another:
        /// the order in which a bit-by-bit search would find them.
        /// </summary>
        private static int[] BuildLookup((int code, int bits)[] terminating, Dictionary<int, (int code, int bits)> makeup)
        {
            var lookup = new int[1 << MaxCodeBits];
            for (int bits = 2; bits <= MaxCodeBits; bits++)
            {
                for (int run = 0; run < terminating.Length; run++)
                {
                    if (terminating[run].bits == bits)
                        Enter(lookup, terminating[run].code, bits, run);
                }

                foreach (var (run, code) in makeup)
                {
                    if (code.bits == bits)
                        Enter(lookup, code.code, bits, run | LookupMakeupFlag);
                }
            }

            return lookup;
        }

        private static void Enter(int[] lookup, int code, int bits, int value)
        {
            int shift = MaxCodeBits - bits;
            int first = code << shift;
            int last = first + (1 << shift);
            for (int window = first; window < last; window++)
            {
                if (lookup[window] == 0)
                    lookup[window] = (bits << LookupBitsShift) | value;
            }
        }

        public static readonly (int code, int bits)[] WhiteTerminating = new (int, int)[64]
        {
            (0b00110101, 8), (0b000111, 6), (0b0111, 4), (0b1000, 4),
            (0b1011, 4), (0b1100, 4), (0b1110, 4), (0b1111, 4),
            (0b10011, 5), (0b10100, 5), (0b00111, 5), (0b01000, 5),
            (0b001000, 6), (0b000011, 6), (0b110100, 6), (0b110101, 6),
            (0b101010, 6), (0b101011, 6), (0b0100111, 7), (0b0001100, 7),
            (0b0001000, 7), (0b0010111, 7), (0b0000011, 7), (0b0000100, 7),
            (0b0101000, 7), (0b0101011, 7), (0b0010011, 7), (0b0100100, 7),
            (0b0011000, 7), (0b00000010, 8), (0b00000011, 8), (0b00011010, 8),
            (0b00011011, 8), (0b00010010, 8), (0b00010011, 8), (0b00010100, 8),
            (0b00010101, 8), (0b00010110, 8), (0b00010111, 8), (0b00101000, 8),
            (0b00101001, 8), (0b00101010, 8), (0b00101011, 8), (0b00101100, 8),
            (0b00101101, 8), (0b00000100, 8), (0b00000101, 8), (0b00001010, 8),
            (0b00001011, 8), (0b01010010, 8), (0b01010011, 8), (0b01010100, 8),
            (0b01010101, 8), (0b00100100, 8), (0b00100101, 8), (0b01011000, 8),
            (0b01011001, 8), (0b01011010, 8), (0b01011011, 8), (0b01001010, 8),
            (0b01001011, 8), (0b00110010, 8), (0b00110011, 8), (0b00110100, 8),
        };

        public static readonly (int code, int bits)[] BlackTerminating = new (int, int)[64]
        {
            (0b0000110111, 10), (0b010, 3), (0b11, 2), (0b10, 2),
            (0b011, 3), (0b0011, 4), (0b0010, 4), (0b00011, 5),
            (0b000101, 6), (0b000100, 6), (0b0000100, 7), (0b0000101, 7),
            (0b0000111, 7), (0b00000100, 8), (0b00000111, 8), (0b000011000, 9),
            (0b0000010111, 10), (0b0000011000, 10), (0b0000001000, 10), (0b00001100111, 11),
            (0b00001101000, 11), (0b00001101100, 11), (0b00000110111, 11), (0b00000101000, 11),
            (0b00000010111, 11), (0b00000011000, 11), (0b000011001010, 12), (0b000011001011, 12),
            (0b000011001100, 12), (0b000011001101, 12), (0b000001101000, 12), (0b000001101001, 12),
            (0b000001101010, 12), (0b000001101011, 12), (0b000011010010, 12), (0b000011010011, 12),
            (0b000011010100, 12), (0b000011010101, 12), (0b000011010110, 12), (0b000011010111, 12),
            (0b000001101100, 12), (0b000001101101, 12), (0b000011011010, 12), (0b000011011011, 12),
            (0b000001010100, 12), (0b000001010101, 12), (0b000001010110, 12), (0b000001010111, 12),
            (0b000001100100, 12), (0b000001100101, 12), (0b000001010010, 12), (0b000001010011, 12),
            (0b000000100100, 12), (0b000000110111, 12), (0b000000111000, 12), (0b000000100111, 12),
            (0b000000101000, 12), (0b000001011000, 12), (0b000001011001, 12), (0b000000101011, 12),
            (0b000000101100, 12), (0b000001011010, 12), (0b000001100110, 12), (0b000001100111, 12),
        };

        public static readonly Dictionary<int, (int code, int bits)> WhiteMakeup = new()
        {
            {64,(0b11011, 5)}, {128,(0b10010, 5)}, {192,(0b010111, 6)},
            {256,(0b0110111, 7)}, {320,(0b00110110, 8)}, {384,(0b00110111, 8)},
            {448,(0b01100100, 8)}, {512,(0b01100101, 8)}, {576,(0b01101000, 8)},
            {640,(0b01100111, 8)}, {704,(0b011001100, 9)}, {768,(0b011001101, 9)},
            {832,(0b011010010, 9)}, {896,(0b011010011, 9)}, {960,(0b011010100, 9)},
            {1024,(0b011010101, 9)}, {1088,(0b011010110, 9)}, {1152,(0b011010111, 9)},
            {1216,(0b011011000, 9)}, {1280,(0b011011001, 9)}, {1344,(0b011011010, 9)},
            {1408,(0b011011011, 9)}, {1472,(0b010011000, 9)}, {1536,(0b010011001, 9)},
            {1600,(0b010011010, 9)}, {1664,(0b011000, 6)}, {1728,(0b010011011, 9)},
            {1792,(0b00000001000, 11)}, {1856,(0b00000001100, 11)},
            {1920,(0b00000001101, 11)}, {1984,(0b000000010010, 12)},
            {2048,(0b000000010011, 12)}, {2112,(0b000000010100, 12)},
            {2176,(0b000000010101, 12)}, {2240,(0b000000010110, 12)},
            {2304,(0b000000010111, 12)}, {2368,(0b000000011100, 12)},
            {2432,(0b000000011101, 12)}, {2496,(0b000000011110, 12)},
            {2560,(0b000000011111, 12)},
        };

        public static readonly Dictionary<int, (int code, int bits)> BlackMakeup = new()
        {
            {64,(0b0000001111, 10)}, {128,(0b000011001000, 12)}, {192,(0b000011001001, 12)},
            {256,(0b000001011011, 12)}, {320,(0b000000110011, 12)}, {384,(0b000000110100, 12)},
            {448,(0b000000110101, 12)}, {512,(0b0000001101100, 13)}, {576,(0b0000001101101, 13)},
            {640,(0b0000001001010, 13)}, {704,(0b0000001001011, 13)}, {768,(0b0000001001100, 13)},
            {832,(0b0000001001101, 13)}, {896,(0b0000001110010, 13)}, {960,(0b0000001110011, 13)},
            {1024,(0b0000001110100, 13)}, {1088,(0b0000001110101, 13)}, {1152,(0b0000001110110, 13)},
            {1216,(0b0000001110111, 13)}, {1280,(0b0000001010010, 13)}, {1344,(0b0000001010011, 13)},
            {1408,(0b0000001010100, 13)}, {1472,(0b0000001010101, 13)}, {1536,(0b0000001011010, 13)},
            {1600,(0b0000001011011, 13)}, {1664,(0b0000001100100, 13)}, {1728,(0b0000001100101, 13)},
            {1792,(0b00000001000, 11)}, {1856,(0b00000001100, 11)},
            {1920,(0b00000001101, 11)}, {1984,(0b000000010010, 12)},
            {2048,(0b000000010011, 12)}, {2112,(0b000000010100, 12)},
            {2176,(0b000000010101, 12)}, {2240,(0b000000010110, 12)},
            {2304,(0b000000010111, 12)}, {2368,(0b000000011100, 12)},
            {2432,(0b000000011101, 12)}, {2496,(0b000000011110, 12)},
            {2560,(0b000000011111, 12)},
        };

        public static readonly (int code, int bits)[] Group4Vertical = new (int, int)[7]
        {
            (0b1, 1),
            (0b011, 3),
            (0b010, 3),
            (0b000011, 6),
            (0b000010, 6),
            (0b0000011, 7),
            (0b0000010, 7),
        };

        // Static initialisers run in textual order: these follow the tables they read.
        public static readonly int[] WhiteLookup = BuildLookup(WhiteTerminating, WhiteMakeup);

        public static readonly int[] BlackLookup = BuildLookup(BlackTerminating, BlackMakeup);
    }
}
